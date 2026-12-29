using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
namespace Hyperglide.Mail;

/// <summary>Jarvis's own mailbox at Gmail. Writes nothing without PrepareAsync, whose Question the user approves first unless they ordered it (ActionExecutor). UI thread.</summary>
public sealed class Mailbox : IMailbox, IMailing, IDisposable
{
    private const string Api = "https://gmail.googleapis.com/gmail/v1/users/me/", Upload = "https://gmail.googleapis.com/upload/gmail/v1/users/me/messages/send?uploadType=multipart";
    private const int Listed = 10, SmallMessage = 2 << 20;
    private readonly AppSettings settings;
    private readonly HttpClient http;
    private readonly GoogleSignIn google;
    /// <summary>The model names messages by short numbers, the same one for the same message until the app ends.</summary>
    private readonly List<string> numbers = [];
    private CancellationTokenSource? connecting;

    public Mailbox(AppSettings settings, ISecretStore secrets, Action<string> openBrowser) : this(settings, secrets, openBrowser, null, null) { }
    internal Mailbox(AppSettings settings, ISecretStore secrets, Action<string> openBrowser, HttpMessageHandler? handler, Func<DateTimeOffset>? now)
    {
        this.settings = settings;
        http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(100), MaxResponseContentBufferSize = 16 << 20 };
        google = new(http, secrets, openBrowser, now ?? (() => DateTimeOffset.UtcNow));
        try { Phase = google.HasToken ? MailPhase.Ready : MailPhase.Off; }
        catch (InvalidOperationException) { }
    }
    internal GoogleSignIn Google => google;

    // ---- The account

    public string Address => MailAccount.Address;
    public MailPhase Phase { get; private set; }
    public string Problem { get; private set; } = "";
    public bool HasClient { get { try { return google.HasClient; } catch (InvalidOperationException) { return false; } } }
    public event Action? Changed;
    private void Put(MailPhase phase, string problem = "") { (Phase, Problem) = (phase, problem); Changed?.Invoke(); }

    public void SaveClient(string id, string secret) { google.SaveClient(id, secret); Put(MailPhase.Off); }

    public async Task ConnectAsync()
    {
        if (Phase == MailPhase.Connecting) return;
        var mine = connecting = new();
        Put(MailPhase.Connecting);
        try
        {
            await google.ConnectAsync(Address, async token =>
            {
                var profile = await ReadAnswer(await SendAsync(new(HttpMethod.Get, Api + "profile"), token, mine.Token), mine.Token);
                var account = profile.TryGetProperty("emailAddress", out var a) ? a.GetString() ?? "" : "";
                // Whoever is signed in to the browser may be the user themself: their account is never used.
                if (!account.Equals(Address, StringComparison.OrdinalIgnoreCase)) throw new MailException(L10n.Format("mail.error.other_account", account, Address));
            }, mine.Token);
            Put(MailPhase.Ready);
        }
        catch (OperationCanceledException) { Put(MailPhase.Off, mine.IsCancellationRequested ? "" : L10n.Tr("mail.error.offline")); }
        catch (Exception e) when (e is HttpRequestException or IOException) { Put(MailPhase.Off, L10n.Tr("mail.error.offline")); }
        catch (Exception e) when (e is MailException or InvalidOperationException or ArgumentException or System.Net.Sockets.SocketException) { Put(MailPhase.Off, e.Message); }
        finally { connecting = null; mine.Dispose(); }
    }
    public void CancelConnecting() => connecting?.Cancel();

    public async Task DisconnectAsync(bool all)
    {
        connecting?.Cancel();
        try
        {
            bool confirmed = await google.DisconnectAsync(all);
            Put(MailPhase.Off, confirmed ? "" : L10n.Tr("mail.error.revoke"));
        }
        catch (InvalidOperationException e) { Put(Phase, e.Message); }
    }

    // ---- Requests

    private static HttpRequestMessage Get(string path) => new(HttpMethod.Get, Api + path);

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string token, CancellationToken cancel)
    {
        request.Headers.Authorization = new("Bearer", token);
        return await http.SendAsync(request, cancel);
    }

    private static async Task<JsonElement> ReadAnswer(HttpResponseMessage response, CancellationToken cancel)
    {
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new MailException(response.StatusCode switch
                {
                    HttpStatusCode.NotFound => L10n.Tr("mail.error.gone"),
                    HttpStatusCode.TooManyRequests => L10n.Tr("mail.error.busy"),
                    _ => L10n.Format("mail.error.google", (int)response.StatusCode),
                });
            try { return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel)).RootElement.Clone(); }
            catch (JsonException) { throw new MailException(L10n.Format("mail.error.google", (int)response.StatusCode)); }
        }
    }

    private async Task<JsonElement> AskAsync(Func<HttpRequestMessage> make, CancellationToken cancel)
    {
        try
        {
            var token = await google.TokenAsync(cancel);
            var response = await SendAsync(make(), token, cancel);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Refused before anything was done with it.
                response.Dispose();
                response = await SendAsync(make(), await google.TokenAsync(cancel, token), cancel);
            }
            return await ReadAnswer(response, cancel);
        }
        catch (MailException e) when (e.IsSignedOut) { Put(MailPhase.Expired, e.Message); throw; }
        catch (InvalidOperationException e) { throw new MailException(e.Message); } // The credential store.
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !cancel.IsCancellationRequested) { throw new MailException(L10n.Tr("mail.error.offline")) { IsOffline = true }; }
    }

    // ---- Writing

    public async Task<PreparedMail> PrepareAsync(AgentAction.SendMail mail, CancellationToken cancel)
    {
        if (Phase != MailPhase.Ready) throw new MailException(L10n.Tr(Phase == MailPhase.Expired ? "mail.error.expired" : "mail.error.not_connected"));
        var user = settings.UserMailAddress;
        var to = Letter.Addresses(mail.To, user);
        var cc = Letter.Addresses(mail.Cc, user).Except(to, StringComparer.OrdinalIgnoreCase).ToList();
        (string, string, string, string)? answers = null;
        if (mail.ReplyTo is { } number)
        {
            var original = await FetchAsync(number, "metadata&metadataHeaders=From&metadataHeaders=Reply-To&metadataHeaders=Subject&metadataHeaders=Message-ID&metadataHeaders=References", cancel);
            answers = (original.Thread, Ids(original.Header("Message-ID")), Ids(original.Header("References")), $"{Letter.Visible(original.Header("From"), false)} – {Letter.Visible(original.Header("Subject"), false)}");
            if (to.Count == 0) to = Letter.Addresses(original.Sender, user);
        }
        if (to.Count == 0) throw new MailException(L10n.Tr("mail.error.no_recipient"));
        if (to.Count + cc.Count > Letter.MostRecipients) throw new MailException(L10n.Format("mail.error.too_many", Letter.MostRecipients));
        var (subject, body) = (Letter.Visible(mail.Subject, false), Letter.Visible(mail.Body, true));
        // Never cut: what is approved is what goes out.
        if (subject.Length > Letter.LongestSubject || body.Length > Letter.LongestBody) throw new MailException(L10n.Tr("mail.error.too_long"));
        var letter = new Letter(Address, to, cc, subject, body, await FilesAsync(mail.Files, cancel)) { Answers = answers };
        return new(letter.Question, letter.Thread(), letter.Mime(), [.. to, .. cc], letter.Files.Count > 0);
    }

    /// <summary>Only things that look like message ids, as they go into headers of ours.</summary>
    private static string Ids(string header) => string.Join(' ', header.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(i => i.Length is > 2 and < 500 && i[0] == '<' && i[^1] == '>' && i.All(c => c is > ' ' and <= '~')).TakeLast(20));

    private static async Task<List<Attachment>> FilesAsync(IEnumerable<string> paths, CancellationToken cancel)
    {
        var files = new List<Attachment>();
        long total = 0;
        foreach (var path in paths)
        {
            // A network path would sign in to somebody's server just by being looked at.
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) throw new MailException(L10n.Format("mail.error.file_path", Letter.Visible(path, false)));
            var full = Path.GetFullPath(path);
            if (full.StartsWith(ProductName.DataFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new MailException(L10n.Format("mail.error.file_own", full));
            try
            {
                var info = new FileInfo(full);
                if (!info.Exists) throw new MailException(L10n.Format("mail.error.file_missing", full));
                if ((total += info.Length) > Letter.MostBytes) throw new MailException(L10n.Tr("mail.error.files_big"));
                // Read now: what is approved goes out, whatever happens to the file meanwhile.
                files.Add(new(full, info.Name, await File.ReadAllBytesAsync(full, cancel)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new MailException(L10n.Format("mail.error.file_read", full)); }
        }
        return files.Sum(f => (long)f.Data.Length) > Letter.MostBytes ? throw new MailException(L10n.Tr("mail.error.files_big")) : files;
    }

    public async Task SendAsync(PreparedMail mail)
    {
        HttpRequestMessage Make()
        {
            if (mail.Mime.Length <= SmallMessage)
            {
                var raw = Convert.ToBase64String(mail.Mime).Replace('+', '-').Replace('/', '_');
                return new(HttpMethod.Post, Api + "messages/send") { Content = Json(mail.Thread is null ? new { raw } : new { raw, threadId = mail.Thread }) };
            }
            var message = new ByteArrayContent(mail.Mime);
            message.Headers.ContentType = new("message/rfc822");
            return new(HttpMethod.Post, Upload) { Content = new MultipartContent("related") { Json(mail.Thread is null ? new { } : new { threadId = mail.Thread }), message } };
        }
        // Not to be stopped halfway, and never tried again by itself: nobody could tell whether it went out twice.
        try { await AskAsync(Make, CancellationToken.None); }
        catch (MailException e) when (e.IsOffline) { throw new MailException(L10n.Tr("mail.error.unsure")); }
    }
    private static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

    // ---- Reading

    private int NumberOf(string id)
    {
        if (!numbers.Contains(id)) numbers.Add(id);
        return numbers.IndexOf(id) + 1;
    }

    private async Task<Received> FetchAsync(int number, string format, CancellationToken cancel)
    {
        if (number < 1 || number > numbers.Count) throw new MailException(L10n.Format("mail.error.number", number));
        return new(await AskAsync(() => Get($"messages/{Uri.EscapeDataString(numbers[number - 1])}?format={format}"), cancel));
    }

    public async Task<string> ListAsync(string query, CancellationToken cancel)
    {
        query = Letter.Visible(query, false);
        var found = await AskAsync(() => Get($"messages?maxResults={Listed}" + (query.Length == 0 ? "&labelIds=INBOX" : "&q=" + Uri.EscapeDataString(query))), cancel);
        var lines = new List<string>();
        if (found.TryGetProperty("messages", out var all))
            foreach (var id in all.EnumerateArray().Select(m => m.GetProperty("id").GetString()!).Take(Listed))
            {
                int number = NumberOf(id);
                try { lines.Add((await FetchAsync(number, "metadata&metadataHeaders=From&metadataHeaders=Subject&metadataHeaders=Date&metadataHeaders=Authentication-Results", cancel)).Line(number, settings.UserMailAddress)); }
                catch (MailException e) when (e.Message == L10n.Tr("mail.error.gone")) { }
            }
        return lines.Count == 0 ? "no messages found" : string.Join('\n', lines);
    }

    public async Task<string> ReadAsync(int number, CancellationToken cancel) => (await FetchAsync(number, "full", cancel)).Whole(number, settings.UserMailAddress);

    public void Dispose() { connecting?.Cancel(); http.Dispose(); }
}

internal static class LetterThread { public static string? Thread(this Letter l) => l.Answers is { Thread.Length: > 0 } a ? a.Thread : null; }
