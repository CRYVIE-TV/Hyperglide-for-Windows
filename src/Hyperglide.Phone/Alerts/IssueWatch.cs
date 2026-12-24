using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Phone;

/// <summary>Looks for new comments under one public issue on GitHub, signed in nowhere and without writing anything. Only who wrote is used, never what: the text is a
/// stranger's and goes neither to the assistant nor into a call.</summary>
public sealed partial class IssueWatch(AppSettings settings, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null) : IDisposable
{
    /// <summary>GitHub allows 60 requests an hour.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Longest = TimeSpan.FromHours(1);
    private readonly HttpClient http = new(handler ?? new SocketsHttpHandler()) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8 << 20 };
    private readonly Func<DateTimeOffset> now = now ?? (() => DateTimeOffset.Now);
    private DateTimeOffset next = DateTimeOffset.MinValue;
    private IssueLink? asked;
    private bool isLooking;

    [GeneratedRegex("^[A-Za-z0-9-]{1,39}(?:\\[bot\\])?$")] private static partial Regex Login();

    /// <summary>Call it as often as you like: it asks every few minutes. UI thread.</summary>
    public async Task<Alert?> LookAsync(CancellationToken cancel = default)
    {
        if (isLooking || !settings.PhoneAlerts || IssueLink.Of(settings.WatchedIssue) is not { } link) return null;
        var seen = IssueSeen.Of(settings.WatchedIssueState) is { } s && s.Link == link ? s : null;
        if (now() < next && asked == link) return null;
        (isLooking, next, asked) = (true, now() + Every, link);
        try
        {
            if (seen is null || seen.Opener.Length == 0)
            {
                // The first look: what is there already is no news.
                var (issue, at) = await Get($"https://api.github.com/repos/{link.Repository}/issues/{link.Number}", cancel);
                if (at is { } time && IssueLink.Of(settings.WatchedIssue) == link)
                    settings.WatchedIssueState = new IssueSeen(link, issue is { } i ? Name(i) ?? "" : "", time).Text;
                return null;
            }
            var since = seen.Seen.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var (found, _) = await Get($"https://api.github.com/repos/{link.Repository}/issues/{link.Number}/comments?per_page=100&since={since}", cancel);
            if (found is not { ValueKind: JsonValueKind.Array } comments || IssueLink.Of(settings.WatchedIssue) != link) return null;
            // An old comment that was only changed comes along too, with its old time.
            var fresh = comments.EnumerateArray().Select(c => (Who: Name(c) ?? "?", At: c.GetProperty("created_at").GetDateTimeOffset())).Where(c => c.At > seen.Seen).OrderBy(c => c.At).ToList();
            if (fresh.Count == 0) return null;
            settings.WatchedIssueState = (seen with { Seen = fresh[^1].At }).Text; // Before it is told: never the same comment twice.
            var theirs = fresh.Where(c => !c.Who.Equals(seen.Opener, StringComparison.OrdinalIgnoreCase)).ToList();
            return theirs.Count == 0 ? null : Of(link, theirs[^1].Who, theirs[^1].At);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException || e is OperationCanceledException && !cancel.IsCancellationRequested) { return null; } // The next look finds it.
        finally { isLooking = false; }
    }

    internal static Alert Of(IssueLink link, string who, DateTimeOffset at)
    {
        var text = L10n.Format("phone.alert.reply.body", who, link.ToString());
        return new("reply " + link + at.UtcTicks, AlertWay.Call, who == "?" ? "Someone has replied to your issue on GitHub." : $"{who} has replied to your issue on GitHub.", L10n.Tr("phone.alert.reply.title"), text, text)
        { IsAnywhere = true, Closing = "You can read it on GitHub." };
    }

    /// <summary>Null when the name isn't one GitHub gives: it is read aloud and shown.</summary>
    private static string? Name(JsonElement of) => of.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object && u.GetProperty("login").GetString() is { } name && Login().IsMatch(name) ? name : null;

    /// <summary>The answer and GitHub's own time. No answer but a time: there is no such public issue.</summary>
    private async Task<(JsonElement? Answer, DateTimeOffset? At)> Get(string address, CancellationToken cancel)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, address);
        ask.Headers.UserAgent.ParseAdd("issue-watch"); // GitHub wants a name; nothing about the user.
        ask.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var got = await http.SendAsync(ask, cancel);
        var at = got.Headers.Date ?? now();
        if (got.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return (null, at);
        if (got.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            var wait = got.Headers.RetryAfter?.Delta ?? (got.Headers.TryGetValues("x-ratelimit-reset", out var reset) && long.TryParse(reset.First(), NumberStyles.None, CultureInfo.InvariantCulture, out var until) && until < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(until) - at : Longest);
            next = now() + (wait < Every ? Every : wait > Longest ? Longest : wait);
            return (null, null);
        }
        if (!got.IsSuccessStatusCode) return (null, null);
        using var json = JsonDocument.Parse(await got.Content.ReadAsStringAsync(cancel));
        return (json.RootElement.Clone(), at);
    }

    public void Dispose() => http.Dispose();
}
