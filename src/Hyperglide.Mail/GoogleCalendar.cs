using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
namespace Hyperglide.Mail;

/// <summary>Google Calendar with the mailbox's client but a sign-in, a permission and a token of its own. UI thread.</summary>
public sealed class GoogleCalendar : ICalendar, IDisposable
{
    internal const string TokenName = "calendar.google.token", InfoName = "calendar.google.info";
    internal const string Reads = "https://www.googleapis.com/auth/calendar.events.readonly", Writes = "https://www.googleapis.com/auth/calendar.events";
    private const string Api = "https://www.googleapis.com/calendar/v3/calendars/primary/events";
    private sealed record Info(string Account, bool CanWrite);

    private readonly HttpClient http;
    private readonly ISecretStore secrets;
    private readonly GoogleSignIn google;
    private readonly TimeZoneInfo zone;
    private CancellationTokenSource? connecting;
    private bool wantsWriting;
    private Info? info;

    public GoogleCalendar(ISecretStore secrets, Action<string> openBrowser) : this(secrets, openBrowser, null, null, null) { }
    internal GoogleCalendar(ISecretStore secrets, Action<string> openBrowser, HttpMessageHandler? handler, Func<DateTimeOffset>? now, TimeZoneInfo? zone)
    {
        (this.secrets, this.zone) = (secrets, zone ?? TimeZoneInfo.Local);
        http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 8 << 20 };
        google = new(http, secrets, openBrowser, now ?? (() => DateTimeOffset.UtcNow), new(TokenName, "mail.calendar.", () => [wantsWriting ? Writes : Reads], MayRevoke));
        try
        {
            if (!google.HasToken) return;
            info = secrets.Read(InfoName) is { } kept ? JsonSerializer.Deserialize<Info>(kept) : null;
            Phase = MailPhase.Ready;
        }
        catch (Exception e) when (e is InvalidOperationException or JsonException) { }
    }

    /// <summary>Not while the mailbox is signed in, unless this is surely another account.</summary>
    private bool MayRevoke() => secrets.Read(GoogleSignIn.TokenName) is not { Length: > 0 } || info?.Account is { } a && a.Contains('@') && !a.Equals(MailAccount.Address, StringComparison.OrdinalIgnoreCase);

    // ---- The account

    public bool HasClient { get { try { return google.HasClient; } catch (InvalidOperationException) { return false; } } }
    public MailPhase Phase { get; private set; }
    public string Problem { get; private set; } = "";
    public string Account => info?.Account ?? "";
    public bool CanWrite => info?.CanWrite == true;
    public event Action? Changed;
    private void Put(MailPhase phase, string problem = "") { (Phase, Problem) = (phase, problem); Changed?.Invoke(); }

    public async Task ConnectAsync(bool toWrite)
    {
        if (Phase is MailPhase.Connecting or MailPhase.Ready) return;
        var mine = connecting = new();
        (wantsWriting, info) = (toWrite, null);
        Put(MailPhase.Connecting);
        try
        {
            await google.ConnectAsync("", async token =>
            {
                var answer = await ReadAnswer(await SendAsync(new(HttpMethod.Get, Api + "?maxResults=1"), token, mine.Token), mine.Token);
                info = new(Letter.Visible(Text(answer, "summary"), false).TruncatedTo(100), toWrite);
                secrets.Write(InfoName, JsonSerializer.Serialize(info));
            }, mine.Token);
            Put(MailPhase.Ready);
        }
        catch (OperationCanceledException) { Put(MailPhase.Off, mine.IsCancellationRequested ? "" : L10n.Tr("mail.error.offline")); }
        catch (Exception e) when (e is HttpRequestException or IOException) { Put(MailPhase.Off, L10n.Tr("mail.error.offline")); }
        catch (Exception e) when (e is MailException or InvalidOperationException or ArgumentException or System.Net.Sockets.SocketException) { Put(MailPhase.Off, e.Message); }
        finally { connecting = null; mine.Dispose(); }
    }
    public void CancelConnecting() => connecting?.Cancel();

    public async Task DisconnectAsync()
    {
        connecting?.Cancel();
        try
        {
            bool mayRevoke = MayRevoke();
            var ending = google.DisconnectAsync(false); // Forgets it here before it asks Google.
            info = null;
            secrets.Delete(InfoName);
            Put(MailPhase.Off);
            if (!await ending && Phase == MailPhase.Off) Put(MailPhase.Off, L10n.Tr(mayRevoke ? "mail.calendar.error.revoke" : "mail.calendar.error.kept"));
        }
        catch (InvalidOperationException e) { Put(Phase, e.Message); }
    }

    // ---- Requests

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string token, CancellationToken cancel)
    {
        request.Headers.Authorization = new("Bearer", token);
        return await http.SendAsync(request, cancel);
    }

    private static async Task<JsonElement> ReadAnswer(HttpResponseMessage response, CancellationToken cancel)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancel);
            if (!response.IsSuccessStatusCode)
                throw new MailException(response.StatusCode switch
                {
                    HttpStatusCode.NotFound or HttpStatusCode.Gone => L10n.Tr("mail.calendar.error.gone"),
                    HttpStatusCode.PreconditionFailed => L10n.Tr("mail.calendar.error.changed"),
                    HttpStatusCode.TooManyRequests => L10n.Tr("mail.error.busy"),
                    HttpStatusCode.Forbidden when text.Contains("accessNotConfigured") || text.Contains("SERVICE_DISABLED") => L10n.Tr("mail.calendar.error.disabled"),
                    HttpStatusCode.Forbidden when text.Contains("ateLimitExceeded") => L10n.Tr("mail.error.busy"),
                    HttpStatusCode.Forbidden => L10n.Tr("mail.calendar.error.forbidden"),
                    var other => L10n.Format("mail.error.google", (int)other),
                });
            if (text.Length == 0) return default; // Removed.
            try { return JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { throw new MailException(L10n.Format("mail.error.google", (int)response.StatusCode)); }
        }
    }

    private async Task<JsonElement> AskAsync(Func<HttpRequestMessage> make, CancellationToken cancel)
    {
        if (Phase != MailPhase.Ready) throw new MailException(L10n.Tr(Phase == MailPhase.Expired ? "mail.calendar.error.expired" : "mail.calendar.error.not_connected"));
        bool sent = false;
        try
        {
            var token = await google.TokenAsync(cancel);
            sent = true;
            var response = await SendAsync(make(), token, cancel);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Refused before anything was done with it.
                response.Dispose();
                sent = false;
                token = await google.TokenAsync(cancel, token);
                sent = true;
                response = await SendAsync(make(), token, cancel);
            }
            return await ReadAnswer(response, cancel);
        }
        catch (MailException e) when (e.IsSignedOut) { Put(MailPhase.Expired, e.Message); throw; }
        catch (InvalidOperationException e) { throw new MailException(e.Message); } // The credential store.
        // Offline only when it may have arrived: before that nothing can have happened.
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !cancel.IsCancellationRequested) { throw new MailException(L10n.Tr("mail.error.offline")) { IsOffline = sent }; }
    }
    /// <summary>Not to be stopped halfway, and never tried again by itself.</summary>
    private async Task<JsonElement> WriteAsync(HttpMethod method, string path, object? body, string? mark)
    {
        if (Phase == MailPhase.Ready && !CanWrite) throw new MailException(L10n.Tr("mail.calendar.error.readonly"));
        HttpRequestMessage Make()
        {
            var request = new HttpRequestMessage(method, Api + path + "?sendUpdates=none");
            if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
            if (mark is not null) request.Headers.TryAddWithoutValidation("If-Match", mark);
            return request;
        }
        try { return await AskAsync(Make, CancellationToken.None); }
        catch (MailException e) when (e.IsOffline) { throw new MailException(L10n.Tr("mail.calendar.error.unsure")) { IsOffline = true }; }
    }

    // ---- Events

    public async Task<IReadOnlyList<CalendarEvent>> ListAsync(DateTimeOffset from, DateTimeOffset to, string words, CancellationToken cancel)
    {
        static string Time(DateTimeOffset at) => Uri.EscapeDataString(at.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture));
        var query = $"?singleEvents=true&orderBy=startTime&maxResults={ICalendar.Most}&timeMin={Time(from)}&timeMax={Time(to)}" + (words.Trim().Length > 0 ? "&q=" + Uri.EscapeDataString(words.Trim()) : "");
        var answer = await AskAsync(() => new(HttpMethod.Get, Api + query), cancel);
        return answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? [.. items.EnumerateArray().Select(Read).OfType<CalendarEvent>()] : [];
    }
    public async Task<CalendarEvent> AddAsync(CalendarDraft draft) => Written(await WriteAsync(HttpMethod.Post, "", Body(draft), null));
    public async Task<CalendarEvent> ChangeAsync(CalendarEvent old, CalendarDraft draft) => Written(await WriteAsync(HttpMethod.Patch, "/" + Uri.EscapeDataString(old.Id), Body(draft), old.Mark));
    public Task RemoveAsync(CalendarEvent old) => WriteAsync(HttpMethod.Delete, "/" + Uri.EscapeDataString(old.Id), null, old.Mark);

    private CalendarEvent Written(JsonElement e) => Read(e) ?? throw new MailException(L10n.Tr("mail.calendar.error.unsure"));

    private static Dictionary<string, object?> Body(CalendarDraft d)
    {
        var body = new Dictionary<string, object?>();
        if (d.Title is not null) body["summary"] = d.Title;
        if (d.Place is not null) body["location"] = d.Place;
        if (d.Notes is not null) body["description"] = d.Notes;
        // The other kind must be taken away, or a change from whole days to hours is refused.
        object Time(DateTimeOffset at) => new Dictionary<string, string?> { ["date"] = d.IsAllDay ? at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null, ["dateTime"] = d.IsAllDay ? null : at.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture) };
        if (d.Start is { } start) body["start"] = Time(start);
        if (d.End is { } end) body["end"] = Time(end);
        return body;
    }

    private static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private CalendarEvent? Read(JsonElement e)
    {
        if (Text(e, "id") is not { Length: > 0 } id || Text(e, "status") == "cancelled" || !e.TryGetProperty("start", out var from) || !e.TryGetProperty("end", out var to)) return null;
        bool isAllDay = Text(from, "date").Length > 0;
        if (Time(from) is not { } start || Time(to) is not { } end) return null;
        int guests = e.TryGetProperty("attendees", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().Count(a => !(a.ValueKind == JsonValueKind.Object && a.TryGetProperty("self", out var self) && self.ValueKind == JsonValueKind.True)) : 0;
        return new(id, Text(e, "etag"), Text(e, "summary"), start, end, isAllDay, Text(e, "location"), Text(e, "description"), Text(e, "recurringEventId").Length > 0, guests);

        DateTimeOffset? Time(JsonElement at)
        {
            if (isAllDay) return DateTime.TryParseExact(Text(at, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? new(day, zone.GetUtcOffset(day)) : null;
            return DateTimeOffset.TryParse(Text(at, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? TimeZoneInfo.ConvertTime(time, zone) : null;
        }
    }

    public void Dispose() { connecting?.Cancel(); http.Dispose(); }
}

file static class Shortened { public static string TruncatedTo(this string text, int longest) => text.Length <= longest ? text : text[..longest]; }
