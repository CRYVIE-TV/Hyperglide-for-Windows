using System.Text.RegularExpressions;
namespace Hyperglide.Phone;

/// <summary>What one app had to tell since it was told last.</summary>
public sealed record NoticeGroup(WatchedApp App, IReadOnlyList<Notice> Notices)
{
    /// <summary>Who wrote, each once.</summary>
    public IReadOnlyList<string> Senders => [.. Notices.Select(NoticeCenter.Sender).Where(s => s.Length > 0).Distinct()];
}

public sealed class NoticeSources
{
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    /// <summary>A film, a recording, a call, a task, a question: it waits.</summary>
    public required Func<bool> MustBeQuiet { get; init; }
    /// <summary>Nobody is at the PC: it waits as well, and the phone may tell.</summary>
    public required Func<bool> IsAway { get; init; }
    public required Func<WatchedApp, bool> IsInFront { get; init; }
    public required Action<IReadOnlyList<NoticeGroup>> Announce { get; init; }
    public required Action<Alert> Raise { get; init; }
}

/// <summary>Decides which notifications of other apps the user hears of, and when. Their words are kept in memory only, for some hours, and are given to nobody but the screen of
/// this PC. UI thread.</summary>
public sealed partial class NoticeCenter(AppSettings settings, NoticeSources sources)
{
    public static readonly TimeSpan Settles = TimeSpan.FromSeconds(4), LongestSeries = TimeSpan.FromSeconds(15), Kept = TimeSpan.FromHours(12), KeptTold = TimeSpan.FromHours(1), JustNow = TimeSpan.FromMinutes(2), UsualMute = TimeSpan.FromHours(1);
    private const int Most = 100;
    private sealed class Item(Notice notice, string app, DateTimeOffset at)
    {
        public Notice Notice => notice;
        public string App => app;
        public DateTimeOffset At => at;
        /// <summary>When the user asked for it.</summary>
        public DateTimeOffset? Told { get; set; }
    }
    private readonly List<Item> kept = [], waiting = [];
    private readonly Dictionary<string, DateTimeOffset> muted = [];
    private HashSet<(string, uint, DateTimeOffset)>? seen;
    private DateTimeOffset lastTold = DateTimeOffset.MinValue;

    [GeneratedRegex(@"\s*\((?<where>[^()]*(?:\([^()]*\)[^()]*)*)\)\s*$")] private static partial Regex Where();
    /// <summary>Discord puts invisible marks of the writing direction around every name.</summary>
    [GeneratedRegex(@"[\u200E\u200F\u202A-\u202E\u2066-\u2069]")] private static partial Regex Marks();
    private static string Plain(string text) => Marks().Replace(text, "");
    /// <summary>"Ala (#general, Our server)" in Discord.</summary>
    internal static bool IsInChannel(string title) => Where().Match(Plain(title)) is { Success: true } m && m.Groups["where"].Value.TrimStart().StartsWith('#');
    public static string Sender(Notice notice)
    {
        var name = Where().Replace(Plain(notice.Title).ReplaceLineEndings(" "), "").Trim();
        return name.Length > 40 ? name[..39] + "…" : name;
    }

    private WatchedApp? Watched(string id) => settings.ReadNotifications ? settings.WatchedApps.FirstOrDefault(a => a.Id == id) : null;
    public IReadOnlySet<string> Apps => settings.WatchedApps.Select(a => a.Id).ToHashSet();

    /// <summary>Forgets everything, as when it is switched off.</summary>
    public void Clear() { kept.Clear(); waiting.Clear(); muted.Clear(); seen = null; }

    /// <summary>All that Windows shows now. What was there at the first look is old.</summary>
    public void Take(IReadOnlyList<Notice> shown)
    {
        var before = seen;
        seen = [.. shown.Select(n => (n.App, n.Id, n.At))];
        if (before is null) return;
        var now = sources.Now();
        foreach (var n in shown.OrderBy(n => n.At))
        {
            if (before.Contains((n.App, n.Id, n.At)) || Watched(n.App) is not { } app || n.Title.Length + n.Body.Length == 0) continue;
            if (app.HasChannels && !app.All && IsInChannel(n.Title)) continue;
            var item = new Item(n, n.App, now);
            kept.Add(item);
            if (kept.Count > Most) kept.RemoveAt(0);
            if (IsMuted(app.Id)) continue;
            if (!sources.IsInFront(app)) waiting.Add(item);
            if (app.Phone) sources.Raise(ForPhone(app, n) with { StillMatters = () => item.Told is null && kept.Contains(item) });
        }
    }

    /// <summary>In general terms: it goes through a server and may show on the lock screen.</summary>
    private Alert ForPhone(WatchedApp app, Notice n)
    {
        var from = settings.SayNoticeSender && Sender(n) is { Length: > 0 } sender ? $"{app.Name}: {sender}" : app.Name;
        return new("notice " + app.Id, AlertWay.Notify, $"You have new messages on {app.Name}.", L10n.Tr("phone.notice.push"), from, "");
    }

    /// <summary>Every few seconds.</summary>
    public void Tick()
    {
        var now = sources.Now();
        bool IsOver(Item i) => Watched(i.App) is null || now - i.At > Kept || i.Told is { } told && now - told > KeptTold;
        kept.RemoveAll(IsOver);
        waiting.RemoveAll(i => !kept.Contains(i) || i.Told is not null || IsMuted(i.App));
        if (waiting.Count == 0 || now - waiting[^1].At < Settles && now - waiting[0].At < LongestSeries || sources.IsAway() || sources.MustBeQuiet()) return;
        var groups = Grouped(waiting);
        waiting.Clear();
        lastTold = now;
        sources.Announce(groups);
    }
    private IReadOnlyList<NoticeGroup> Grouped(IEnumerable<Item> items) => [.. items.GroupBy(i => i.App).Select(g => (App: Watched(g.Key), Items: g)).Where(g => g.App is not null).Select(g => new NoticeGroup(g.App!, [.. g.Items.Select(i => i.Notice)]))];

    private bool IsMuted(string app) => muted.TryGetValue(app, out var until) && sources.Now() < until;

    // ---- What the user asks for

    /// <summary>Whether it is about these notifications at all. If not, the words are somebody else's to read.</summary>
    public bool Understands(NoticeRequest request) => settings.ReadNotifications && Meant(request).Count > 0
        && (!request.IsBare || sources.Now() - lastTold < JustNow && kept.Count > 0);
    private List<WatchedApp> Meant(NoticeRequest request) => [.. settings.WatchedApps.Where(a => request.Names(a.Name))];

    /// <summary>What he hasn't been asked for yet; to read, also what he was asked for last.</summary>
    public IReadOnlyList<NoticeGroup> Give(NoticeRequest request)
    {
        var now = sources.Now();
        var meant = Meant(request).Select(a => a.Id).ToHashSet();
        var mine = kept.Where(i => meant.Contains(i.App)).ToList();
        var fresh = mine.Where(i => i.Told is null).ToList();
        if (fresh.Count == 0 && request.Wish == NoticeWish.Read && mine.Max(i => i.Told) is { } last) fresh = [.. mine.Where(i => i.Told == last)];
        foreach (var i in fresh) i.Told = now;
        if (fresh.Count > 0) lastTold = now;
        return Grouped(fresh);
    }

    /// <summary>Until when it is quiet now, and which apps.</summary>
    public (IReadOnlyList<WatchedApp> Apps, DateTimeOffset Until) Mute(NoticeRequest request)
    {
        var apps = Meant(request);
        var until = sources.Now() + (request.For ?? UsualMute);
        foreach (var app in apps) muted[app.Id] = until;
        return (apps, until);
    }
    public IReadOnlyList<WatchedApp> Unmute(NoticeRequest request)
    {
        var apps = Meant(request);
        foreach (var app in apps) muted.Remove(app.Id);
        return apps;
    }
}

/// <summary>What is written and said about notifications.</summary>
public static class NoticeText
{
    private const int Lines = 6, Longest = 240;
    private static readonly string[] Numbers = ["no", "a", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

    public static string Written(IReadOnlyList<NoticeGroup> groups, NoticeDetail detail) => string.Join("\n", groups.Select(g => Written(g, detail)));
    private static string Written(NoticeGroup g, NoticeDetail detail)
    {
        var head = L10n.Format("phone.notice.count", g.App.Name, g.Notices.Count);
        if (detail == NoticeDetail.Sender && g.Senders.Count > 0) return head + " (" + Some(g.Senders, 4) + ")";
        if (detail != NoticeDetail.Text) return head;
        var lines = g.Notices.TakeLast(Lines).Select(n => "• " + Short(NoticeCenter.Sender(n) is { Length: > 0 } who ? $"{who}: {n.Body}" : n.Body)).ToList();
        if (g.Notices.Count > Lines) lines.Insert(0, "…");
        return head + "\n" + string.Join("\n", lines);
    }
    private static string Some(IReadOnlyList<string> all, int most) => string.Join(", ", all.Take(most)) + (all.Count > most ? "…" : "");
    private static string Short(string text)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > Longest ? text[..(Longest - 1)] + "…" : text;
    }

    /// <summary>In English, the one language of his voice. Never the words of a message.</summary>
    public static string Spoken(IReadOnlyList<NoticeGroup> groups, bool senders)
    {
        if (groups.Count == 0) return "Nothing new, sir.";
        return "You have " + string.Join(", and ", groups.Select(g => $"{Number(g.Notices.Count)} new {(g.Notices.Count == 1 ? "message" : "messages")} on {g.App.Name}"
            + (senders && g.Senders.Count is > 0 and <= 3 ? " from " + string.Join(" and ", g.Senders) : ""))) + ", sir.";
    }
    private static string Number(int n) => n < Numbers.Length ? Numbers[n] : n.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
