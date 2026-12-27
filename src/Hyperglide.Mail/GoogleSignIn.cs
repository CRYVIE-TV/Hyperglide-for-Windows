using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Mail;

/// <summary>What another part than the mailbox signs in for, with a token of its own. The user's client is the same.</summary>
/// <param name="Texts">Where its own words begin: "mail.calendar.".</param>
/// <param name="MayRevoke">Google ends everything the account gave this client at once, so also the mailbox's access.</param>
internal sealed record GooglePurpose(string TokenName, string Texts, Func<string[]> Scopes, Func<bool> MayRevoke);

/// <summary>Google's sign-in for installed programs: in the user's own browser, with PKCE, back to a port of this PC. Hyperglide never sees the password. The refresh
/// token and the client's keys are kept in Windows' credential store, the access token in memory only. Nothing of it is ever logged or put into a message.</summary>
internal sealed partial class GoogleSignIn(HttpClient http, ISecretStore secrets, Action<string> openBrowser, Func<DateTimeOffset> now, GooglePurpose? purpose = null)
{
    /// <summary>Sending and reading. Neither deletes, nor changes anything in the account.</summary>
    public static readonly string[] Scopes = ["https://www.googleapis.com/auth/gmail.send", "https://www.googleapis.com/auth/gmail.readonly"];
    internal const string ClientName = "mail.google.client", TokenName = "mail.google.token";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    internal TimeSpan Patience { get; set; } = TimeSpan.FromMinutes(5);

    private string TokenPlace => purpose?.TokenName ?? TokenName;
    private string[] Wanted => purpose?.Scopes() ?? Scopes;
    private string Own(string name) => L10n.Tr((purpose?.Texts ?? "mail.") + name);

    private sealed record Client(string Id, string Secret);
    private (string Token, DateTimeOffset Until)? access;
    private readonly SemaphoreSlim renewing = new(1, 1);
    /// <summary>Counts sign-ins and sign-outs: an answer that belongs to an earlier one is dropped.</summary>
    private int generation;

    public bool HasClient => secrets.Read(ClientName) is { Length: > 0 };
    public bool HasToken => secrets.Read(TokenPlace) is { Length: > 0 };

    [GeneratedRegex(@"^[A-Za-z0-9-]+\.apps\.googleusercontent\.com$")] private static partial Regex ClientId();
    [GeneratedRegex(@"^[\x21-\x7E]{10,200}$")] private static partial Regex ClientSecret();

    public void SaveClient(string id, string secret)
    {
        (id, secret) = (id.Trim(), secret.Trim());
        if (!ClientId().IsMatch(id)) throw new ArgumentException(L10n.Tr("mail.client.bad_id"));
        if (!ClientSecret().IsMatch(secret)) throw new ArgumentException(L10n.Tr("mail.client.bad_secret"));
        secrets.Write(ClientName, JsonSerializer.Serialize(new Client(id, secret)));
        Forget(); // Another client's token is of no use.
    }

    private Client ReadClient()
    {
        try { if (secrets.Read(ClientName) is { Length: > 0 } text && JsonSerializer.Deserialize<Client>(text) is { Id: not null, Secret: not null } c) return c; }
        catch (JsonException) { }
        throw new MailException(Own("error.no_client"));
    }

    private static string Url64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Asks in the browser. `check` gets the new access token and says whose account it is about before anything is kept.</summary>
    public async Task ConnectAsync(string address, Func<string, Task> check, CancellationToken cancel)
    {
        var client = ReadClient();
        int mine = ++generation;
        var scopes = Wanted;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var back = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        string verifier = Url64(RandomNumberGenerator.GetBytes(48)), state = Url64(RandomNumberGenerator.GetBytes(24));
        openBrowser("https://accounts.google.com/o/oauth2/v2/auth?" + Form(("client_id", client.Id), ("redirect_uri", back), ("response_type", "code"), ("scope", string.Join(' ', scopes)),
            ("state", state), ("code_challenge", Url64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))), ("code_challenge_method", "S256"), ("access_type", "offline"), purpose is null ? ("prompt", "consent") : ("prompt", "consent select_account")) + (address.Length > 0 ? "&" + Form(("login_hint", address)) : ""));

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Patience);
        string code;
        try { code = await WaitAsync(listener, state, Own("page.done"), limit.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new MailException(L10n.Tr("mail.error.timeout")); }

        var (_, answer) = await PostAsync(TokenUrl, cancel, ("client_id", client.Id), ("client_secret", client.Secret), ("code", code), ("code_verifier", verifier), ("grant_type", "authorization_code"), ("redirect_uri", back));
        if (Text(answer, "access_token") is not { } token || Text(answer, "refresh_token") is not { } refresh) throw new MailException(L10n.Tr("mail.error.sign_in"));
        try
        {
            // Google lets the user untick each permission.
            var granted = (Text(answer, "scope") ?? "").Split(' ');
            if (!scopes.All(granted.Contains)) throw new MailException(Own("error.scopes"));
            await check(token);
            if (mine != generation) throw new OperationCanceledException();
            secrets.Write(TokenPlace, refresh);
        }
        catch { if (MayRevoke) await RevokeAsync(refresh); throw; }
        access = (token, now() + Lifetime(answer));
    }

    private static TimeSpan Lifetime(JsonElement answer) => TimeSpan.FromSeconds(answer.TryGetProperty("expires_in", out var s) && s.TryGetInt32(out int n) ? Math.Clamp(n, 0, 7200) - 60 : 0);
    private static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    private static string Form(params (string Name, string Value)[] fields) => string.Join('&', fields.Select(f => f.Name + "=" + Uri.EscapeDataString(f.Value)));

    /// <summary>The browser's way back. Anything else that knocks on the port is sent away and changes nothing.</summary>
    private static async Task<string> WaitAsync(TcpListener listener, string state, string done, CancellationToken cancel)
    {
        while (true)
        {
            using var caller = await listener.AcceptTcpClientAsync(cancel);
            try
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                patience.CancelAfter(TimeSpan.FromSeconds(5));
                var stream = caller.GetStream();
                var buffer = new byte[8192];
                int read = 0;
                while (read < buffer.Length && !buffer.AsSpan(0, read).Contains((byte)'\n') && await stream.ReadAsync(buffer.AsMemory(read), patience.Token) is > 0 and var n) read += n;
                var line = Encoding.ASCII.GetString(buffer, 0, read).Split('\n')[0].Split(' ');
                var query = line.Length > 1 && line[0] == "GET" && line[1].IndexOf('?') is >= 0 and var q
                    ? line[1][(q + 1)..].Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1])) : [];
                bool ours = query.TryGetValue("state", out var got) && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(got), Encoding.UTF8.GetBytes(state));
                var code = ours ? query.GetValueOrDefault("code") : null;
                var page = Encoding.UTF8.GetBytes(!ours ? "" : $"<!doctype html><meta charset=utf-8><title>Hyperglide</title><p style=\"font:18px system-ui;margin:3em\">{WebUtility.HtmlEncode(code is null ? L10n.Tr("mail.page.refused") : done)}</p>");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(ours ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n"), patience.Token);
                await stream.WriteAsync(page, patience.Token);
                if (ours) return code ?? throw new MailException(L10n.Tr("mail.error.refused"));
            }
            catch (Exception e) when (e is IOException or SocketException or UriFormatException || e is OperationCanceledException && !cancel.IsCancellationRequested) { }
        }
    }

    /// <summary>For one request. MailException when the user has to sign in again.</summary>
    /// <param name="refused">Google no longer took this one.</param>
    public async Task<string> TokenAsync(CancellationToken cancel, string? refused = null)
    {
        await renewing.WaitAsync(cancel);
        try
        {
            if (access is { } a && a.Token != refused && now() < a.Until) return a.Token;
            access = null;
            if (secrets.Read(TokenPlace) is not { Length: > 0 } refresh) throw new MailException(Own("error.not_connected"));
            var client = ReadClient();
            int mine = generation;
            var (status, answer) = await PostAsync(TokenUrl, cancel, ("client_id", client.Id), ("client_secret", client.Secret), ("refresh_token", refresh), ("grant_type", "refresh_token"));
            if (mine != generation) throw new MailException(Own("error.not_connected"));
            if (Text(answer, "access_token") is { } token)
            {
                access = (token, now() + Lifetime(answer));
                return token;
            }
            // The calendar isn't told when the user puts in another client.
            if (Text(answer, "error") is "invalid_grant" || purpose is not null && Text(answer, "error") is "unauthorized_client" or "invalid_client")
            {
                Forget();
                throw new MailException(Own("error.expired")) { IsSignedOut = true };
            }
            throw new MailException(L10n.Format("mail.error.google", (int)status));
        }
        finally { renewing.Release(); }
    }

    private bool MayRevoke => purpose?.MayRevoke() ?? true;
    private void Forget() { generation++; access = null; secrets.Delete(TokenPlace); }

    /// <summary>Forgets the access here first, then asks Google to end it. The client's keys stay for the next sign-in unless `all`.</summary>
    /// <returns>Whether Google confirmed.</returns>
    public async Task<bool> DisconnectAsync(bool all)
    {
        var refresh = secrets.Read(TokenPlace);
        bool mayRevoke = MayRevoke;
        Forget();
        if (all) secrets.Delete(ClientName);
        return refresh is not { Length: > 0 } || mayRevoke && await RevokeAsync(refresh);
    }

    private async Task<bool> RevokeAsync(string token)
    {
        try { return (await PostAsync("https://oauth2.googleapis.com/revoke", default, ("token", token))).Status == HttpStatusCode.OK; }
        catch (MailException) { return false; }
    }

    private async Task<(HttpStatusCode Status, JsonElement Answer)> PostAsync(string url, CancellationToken cancel, params (string Name, string Value)[] fields)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(Form(fields), Encoding.UTF8, new MediaTypeHeaderValue("application/x-www-form-urlencoded")) };
            using var response = await http.SendAsync(request, cancel);
            var text = await response.Content.ReadAsStringAsync(cancel);
            try { return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone()); }
            catch (JsonException) { return (response.StatusCode, default); }
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !cancel.IsCancellationRequested) { throw new MailException(L10n.Tr("mail.error.offline")); }
    }
}
