using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
namespace Hyperglide.Assistant.Research;

/// <param name="Date">Of its last change or its publishing, as the page itself says.</param>
/// <param name="Links">With their texts, the page's own ones first come first.</param>
internal sealed record WebPage(Uri Address, string Title, DateOnly? Date, string Text, IReadOnlyList<(string Text, Uri Address)> Links);

/// <summary>Fetches public pages as text. No cookies, no sign-in, no scripts, nothing about the user. Any thread.</summary>
internal sealed class WebReader : IDisposable
{
    public const int MostBytes = 2_000_000, MostRedirects = 5;
    /// <summary>Says honestly that it is a program, and nothing about whose.</summary>
    public const string Agent = "DesktopAssistant/1.0 (reads single pages its user asks about; not a crawler)";
    private readonly HttpClient client;
    public TimeSpan Longest { get; init; } = TimeSpan.FromSeconds(20);

    public WebReader(HttpMessageHandler handler) => client = Client(handler);

    public static HttpClient Client(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Agent);
        return client;
    }

    /// <summary>Connects only to public addresses. It looks at the one really connected to: a name may lead elsewhere a moment after it was checked.</summary>
    internal static SocketsHttpHandler Guarded(Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<IPEndPoint, CancellationToken, Task<Stream>> connect, Func<IReadOnlyList<IPAddress>>? mine = null) => new()
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, AutomaticDecompression = DecompressionMethods.All, // Behind a proxy the address couldn't be seen.
        ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(2), MaxConnectionsPerServer = 2, MaxResponseHeadersLength = 64,
        ConnectCallback = async (context, cancel) =>
        {
            var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
            if (port is not (80 or 443)) throw new ToolException("only the usual web ports can be used");
            var found = IPAddress.TryParse(host.Trim('[', ']'), out var ip) ? [ip] : await resolve(host, cancel);
            if (found.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
            // One private address among public ones is no accident either.
            var near = mine?.Invoke() ?? [];
            if (!found.All(a => WebAddress.IsPublic(a) && !WebAddress.IsNear(a, near))) throw WebAddress.NotPublic();
            Exception? last = null;
            foreach (var address in found.OrderBy(a => a.AddressFamily == AddressFamily.InterNetworkV6).Take(4))
            {
                using var some = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                some.CancelAfter(TimeSpan.FromSeconds(4));
                try { return await connect(new(address, port), some.Token); }
                catch (Exception e) when (e is SocketException or IOException || e is OperationCanceledException && !cancel.IsCancellationRequested) { last = e; }
            }
            throw new HttpRequestException("no connection", last);
        },
    };
    /// <summary>Asked for every connection: they change with the network.</summary>
    internal static IReadOnlyList<IPAddress> OwnAddresses()
    {
        try { return [.. NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)]; }
        catch (NetworkInformationException) { return []; }
    }
    internal static async Task<Stream> ConnectAsync(IPEndPoint to, CancellationToken cancel)
    {
        var socket = new Socket(to.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(to, cancel);
            if (socket.RemoteEndPoint is not IPEndPoint there || !WebAddress.IsPublic(there.Address)) throw WebAddress.NotPublic();
            return new NetworkStream(socket, true);
        }
        catch { socket.Dispose(); throw; }
    }

    /// <summary>Throws ToolException with what is wrong, in English for the model.</summary>
    public async Task<WebPage> ReadAsync(Uri address, CancellationToken cancel)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(Longest);
        try { return await GoAsync(address, time.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new ToolException("the site took too long"); }
        catch (Exception e) when (Refusal(e) is { } refusal) { throw refusal; }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or SocketException) { throw new ToolException("the site can't be reached"); }
    }
    private static ToolException? Refusal(Exception? e) { for (; e is not null; e = e.InnerException) if (e is ToolException t) return t; return null; }

    private async Task<WebPage> GoAsync(Uri address, CancellationToken cancel)
    {
        var plain = new HashSet<string>(); // Sites that only have http.
        for (int hop = 0; hop <= MostRedirects; hop++)
        {
            address = WebAddress.Checked(address);
            bool isUpgraded = address.Scheme == Uri.UriSchemeHttp && !plain.Contains(address.IdnHost);
            if (isUpgraded) address = new UriBuilder(address) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
            HttpResponseMessage response;
            try { response = await GetAsync(address, cancel); }
            catch (HttpRequestException e) when (isUpgraded && Refusal(e) is null)
            {
                plain.Add(address.IdnHost);
                response = await GetAsync(address = new UriBuilder(address) { Scheme = Uri.UriSchemeHttp, Port = -1 }.Uri, cancel);
            }
            using (response)
            {
                int status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    if (response.Headers.Location is not { } to) throw new ToolException("the site leads nowhere");
                    if (!Uri.TryCreate(address, to, out var there)) throw new ToolException("the site leads nowhere");
                    var next = WebAddress.Checked(there);
                    // It insists on http: then https would go round in circles.
                    if (next.Scheme == Uri.UriSchemeHttp && address.Scheme == Uri.UriSchemeHttps && WebAddress.Key(next) == WebAddress.Key(address)) plain.Add(next.IdnHost);
                    address = next;
                    continue;
                }
                if (status != 200) throw new ToolException(status is 401 or 402 or 403 or 407 or 429 or 451 ? $"the site doesn't let programs in here (answer {status}); use another source" : $"the site answered {status}");
                var (bytes, isWhole) = await BytesAsync(response.Content, cancel);
                return Page(address, response.Content.Headers.ContentType, bytes, isWhole);
            }
        }
        throw new ToolException("the site leads on and on");
    }

    private async Task<HttpResponseMessage> GetAsync(Uri address, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,text/plain;q=0.8,application/json;q=0.7");
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if ((int)response.StatusCode == 200 && Kind(response.Content.Headers.ContentType) is null) { response.Dispose(); throw new ToolException("that is no page of text"); }
        return response;
    }
    private enum TextKind { Html, Plain }
    private static TextKind? Kind(MediaTypeHeaderValue? type) => type?.MediaType?.ToLowerInvariant() switch
    {
        "text/html" or "application/xhtml+xml" => TextKind.Html, "text/plain" or "application/json" => TextKind.Plain, _ => null,
    };

    /// <summary>What comes after the limit is left out; it counts unpacked, so that a small file can't become a huge one.</summary>
    internal static async Task<(byte[] Bytes, bool IsWhole)> BytesAsync(HttpContent content, CancellationToken cancel, int most = MostBytes)
    {
        await using var from = await content.ReadAsStreamAsync(cancel);
        var all = new MemoryStream();
        var part = new byte[32 * 1024];
        while (await from.ReadAsync(part, cancel) is > 0 and var n)
        {
            if (all.Length + n > most) { all.Write(part, 0, most - (int)all.Length); return (all.ToArray(), false); }
            all.Write(part, 0, n);
        }
        return (all.ToArray(), true);
    }

    private static WebPage Page(Uri address, MediaTypeHeaderValue? type, byte[] bytes, bool isWhole)
    {
        var text = Decoded(bytes, type?.CharSet, address.IdnHost);
        var page = Kind(type) == TextKind.Html ? HtmlText.Read(text, address) : new(address, "", null, HtmlText.Clean(text), []);
        if (page.Text.Length < 40) throw new ToolException("the page shows no text without running its scripts; use another source");
        return isWhole ? page : page with { Text = page.Text + "\n(the page is longer; the rest was not fetched)" };
    }

    internal static string Decoded(byte[] bytes, string? charset, string host)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        var named = Named(charset) ?? Named(HtmlText.CharsetIn(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 4096))));
        if (named is not null) return named.GetString(bytes);
        // The last letter may be cut in half by the limit.
        try { return new UTF8Encoding(false, true).GetString(bytes, 0, Math.Max(0, bytes.Length - (bytes.Length >= MostBytes ? 4 : 0))); }
        catch (DecoderFallbackException) { return Named(host.EndsWith(".pl", StringComparison.OrdinalIgnoreCase) ? "windows-1250" : "windows-1252")!.GetString(bytes); }
    }
    private static Encoding? Named(string? name)
    {
        name = name?.Trim(' ', '"', '\'').ToLowerInvariant();
        if (string.IsNullOrEmpty(name)) return null;
        if (name is "utf8") return Encoding.UTF8;
        if (name is "iso-8859-1" or "latin1" or "us-ascii" or "ascii") name = "windows-1252"; // As browsers do.
        if (name is "cp1250" or "win-1250") name = "windows-1250";
        try { return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return null; }
    }

    public void Dispose() => client.Dispose();
}
