using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hyperglide.Assistant.Care;
namespace Hyperglide.Assistant.Tools;

/// <summary>Calls what the user described on the card. Neither the secret nor the address ever stands in what it gives back or throws.</summary>
internal sealed partial class ConnectionCaller : IDisposable
{
    public const int LongestText = 2000, LongestFree = 200, LongestAnswer = 4000;
    private const int MostRead = 64 << 10;
    private const string Place = "{text}";
    private readonly HttpClient http;
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(15);

    public ConnectionCaller(HttpMessageHandler? handler = null) =>
        // No redirect is followed: it could carry the secret or the words to somebody else. No proxy: it would see http in the open.
        http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10), MaxResponseHeadersLength = 64, ConnectCallback = OpenAsync }) { Timeout = Timeout.InfiniteTimeSpan };
    public void Dispose() => http.Dispose();

    /// <summary>A name in the home's network must lead there, whoever answers for it.</summary>
    private static async ValueTask<Stream> OpenAsync(SocketsHttpConnectionContext context, CancellationToken cancel)
    {
        var all = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancel);
        if (context.InitialRequestMessage.RequestUri?.Scheme == Uri.UriSchemeHttp) all = [.. all.Where(IsPrivate)];
        if (all.Length == 0) throw new HttpRequestException("no private address");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(all, context.DnsEndPoint.Port, cancel); return new NetworkStream(socket, true); }
        catch { socket.Dispose(); throw; }
    }
    internal static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return address.IsIPv6UniqueLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168;
    }

    // ---- What the user typed

    /// <summary>What is still wrong with it, in the user's language. Null: it can be used.</summary>
    public static string? Problem(Connection c)
    {
        if (c.Name.Length == 0) return L10n.Tr("tools.connect.bad.name");
        if (Address(c, "x") is not { } uri || Address(c, "y")?.GetLeftPart(UriPartial.Path) != uri.GetLeftPart(UriPartial.Path)) return L10n.Tr("tools.connect.bad.address");
        if (uri.Scheme == Uri.UriSchemeHttp && !IsAtHome(uri)) return L10n.Tr("tools.connect.bad.http");
        if ((c.HeaderName.Length > 0) != (c.Secret.Length > 0)) return L10n.Tr("tools.connect.bad.header");
        if (c.HeaderName.Length > 0 && (!HeaderName().IsMatch(c.HeaderName) || Barred.Contains(c.HeaderName) || !HeaderValue().IsMatch(c.Secret))) return L10n.Tr("tools.connect.bad.header");
        if (c.IsPost && c.Body.Length > 0)
            // A quotation mark in the text shows whether the place is really inside a string.
            try { using var _ = JsonDocument.Parse(Filled(c.Body, "a\"b")); } catch (JsonException) { return L10n.Tr("tools.connect.bad.body"); }
        return null;
    }
    private static Uri? Address(Connection c, string text) => c.Address.Length < 2000 && !c.Address.Any(ch => ch <= ' ' || char.IsControl(ch)) && Uri.TryCreate(c.Address.Replace(Place, Uri.EscapeDataString(text)), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri is { Host.Length: > 0, UserInfo.Length: 0, Fragment.Length: 0 } ? uri : null;
    private static bool IsAtHome(Uri uri) => uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 ? IPAddress.TryParse(uri.DnsSafeHost, out var ip) && IsPrivate(ip)
        : !uri.Host.Contains('.') || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase);
    private static string Filled(string body, string text) => body.Replace(Place, JsonEncodedText.Encode(text).ToString());
    private static readonly HashSet<string> Barred = new(StringComparer.OrdinalIgnoreCase) { "Host", "Content-Length", "Content-Type", "Transfer-Encoding", "Connection", "Upgrade", "Expect", "TE", "Trailer" };
    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+.^_`|~-]{1,100}\z")] private static partial Regex HeaderName();
    [GeneratedRegex(@"^[\x21-\x7E]([\x20-\x7E]{0,1998}[\x21-\x7E])?\z")] private static partial Regex HeaderValue();

    public static bool TakesText(Connection c) => c.Address.Contains(Place) || c.IsPost && c.Body.Contains(Place);
    /// <summary>With the port when it is an unusual one.</summary>
    public static string Host(Connection c) => Address(c, "x") is { } uri ? uri.IdnHost + (uri.IsDefaultPort ? "" : ":" + uri.Port) : "";

    // ---- The call

    public async Task<string> CallAsync(Connection c, string text, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Patience);
        try
        {
            using var request = new HttpRequestMessage(c.IsPost ? HttpMethod.Post : HttpMethod.Get, Address(c, text)!);
            if (c.HeaderName.Length > 0) request.Headers.TryAddWithoutValidation(c.HeaderName, c.Secret);
            if (c.IsPost) request.Content = c.Body.Length > 0 ? new StringContent(Filled(c.Body, text), Encoding.UTF8, new MediaTypeHeaderValue("application/json")) : new ByteArrayContent([]);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            int status = (int)response.StatusCode;
            if (status is >= 300 and < 400) throw new ToolException($"it answered with a redirect ({status}), which is not followed; the user should put the final address on the card");
            var (answer, isCut) = await ReadAsync(response.Content, limit.Token);
            answer = WithoutSecrets(c, answer);
            if (answer.Length > LongestAnswer) (answer, isCut) = (answer[..LongestAnswer], true);
            if (!response.IsSuccessStatusCode) throw new ToolException($"it answered with error {status}");
            return $"answered {status}" + (answer.Length == 0 ? ", without words" : ":\n" + answer + (isCut ? "\n(cut short)" : ""));
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new ToolException("no answer in time" + (c.IsReading ? "" : "; it may have worked all the same, so don't simply repeat it")); }
        // The words of the exception may hold the address.
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or InvalidOperationException) { throw new ToolException("the service can't be reached, or the connection broke" + (c.IsReading ? "" : "; it may have worked all the same, so don't simply repeat it")); }
    }

    private static async Task<(string Text, bool IsCut)> ReadAsync(HttpContent content, CancellationToken cancel)
    {
        await using var stream = await content.ReadAsStreamAsync(cancel);
        var data = new byte[MostRead + 1];
        int length = await stream.ReadAtLeastAsync(data, data.Length, false, cancel);
        var text = Encoding.UTF8.GetString(data, 0, Math.Min(length, MostRead));
        if (text.Contains('\0')) return ("(no text)", false);
        return (string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Select(l => CareText.Plain(l.Replace('\t', ' ')))).Trim(), length > MostRead);
    }

    /// <summary>A service may send back what it got.</summary>
    private static string WithoutSecrets(Connection c, string answer)
    {
        List<string> all = [c.Secret, .. c.Secret.Split(' ')];
        if (Address(c, "x") is { } uri)
        {
            all.AddRange(c.Address.Split(Place));
            // The number of a webhook in its path, a key among the questions.
            all.AddRange(uri.AbsolutePath.Split('/').Where(p => p.Length >= 12));
            all.AddRange(uri.Query.TrimStart('?').Split('&').Select(q => q[(q.IndexOf('=') + 1)..]));
        }
        foreach (var secret in all.Where(s => s.Length >= 5).Distinct().OrderByDescending(s => s.Length).ToList())
            foreach (var form in new[] { secret, JsonEncodedText.Encode(secret).ToString(), Uri.EscapeDataString(secret), Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)) })
                answer = answer.Replace(form, "(hidden)", StringComparison.OrdinalIgnoreCase);
        return answer;
    }
}
