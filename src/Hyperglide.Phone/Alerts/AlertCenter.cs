using System.Globalization;
namespace Hyperglide.Phone;

public enum AlertWay { Call, Notify }

/// <summary>Something the user should hear of while away.</summary>
/// <param name="Key">The same thing again within ten minutes is told once.</param>
/// <param name="Spoken">Said on the phone and in the summary: a sentence in English, in general terms only.</param>
/// <param name="Title">Of the notification, which may show on the lock screen: general as well.</param>
/// <param name="Story">For the summary on this PC when the user is back.</param>
public sealed record Alert(string Key, AlertWay Way, string Spoken, string Title, string Body, string Story)
{
    public string Words => $"Good day, sir. This is Jarvis. {Spoken} {Closing} Goodbye.";
    /// <summary>How the task went, short and already without what may not be said on an open line. Told only to whoever may be told.</summary>
    public string Result { get; init; } = "";
    /// <summary>For a call in which he only speaks. English: that is the one voice it has.</summary>
    public string WordsWith(string result) => result.Length == 0 ? Words : $"Good day, sir. This is Jarvis. {Spoken} {result} Goodbye.";
    public string Closing { get; init; } = "The details are on my page.";
    /// <summary>Told at once also to someone at the PC. Quiet hours and limits stay.</summary>
    public bool IsAnywhere { get; init; }
    /// <summary>The user asked for this call: it comes at any hour, wherever they are, and never counts as too many.</summary>
    public bool IsAsked { get; init; }
    /// <summary>Asked before every try.</summary>
    public Func<bool> StillMatters { get; init; } = () => true;
}

public sealed class AlertSources
{
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    /// <summary>Since the user's own mouse or keyboard last did anything.</summary>
    public required Func<TimeSpan> Idle { get; init; }
    /// <summary>Locked, asleep or with its display off.</summary>
    public required Func<bool> IsDark { get; init; }
    public required Func<bool> IsFullScreen { get; init; }
    /// <summary>The phone's page is open: it shows everything itself.</summary>
    public required Func<bool> IsPhoneOpen { get; init; }
    public required Func<bool> MayCall { get; init; }
    public required Func<Alert, Task<CallResult>> Call { get; init; }
    /// <summary>The user talked with him in the latest call: nothing more has to be sent.</summary>
    public Func<bool> HasTalked { get; init; } = () => false;
    /// <summary>False when no notification could be sent.</summary>
    public required Func<string, string, Task<bool>> Notify { get; init; }
    /// <summary>He is on the phone already: a planned call waits until he isn't.</summary>
    public Func<bool> IsLineBusy { get; init; } = () => false;
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;
    public Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;
}

/// <summary>Decides whether the user is away, and what reaches them how: urgent things ring, small ones are a notification, at night
/// everything is. UI thread.</summary>
public sealed class AlertCenter(AppSettings settings, AlertSources sources) : IDisposable
{
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(10), LongestFilm = TimeSpan.FromHours(3), RetryAfter = TimeSpan.FromMinutes(3), LatestCall = TimeSpan.FromHours(1), SameAgain = TimeSpan.FromMinutes(10), Held = TimeSpan.FromMinutes(30);
    public const int CallsAnHour = 3, CallsADay = 8;
    private readonly List<DateTimeOffset> calls = [];
    private readonly Dictionary<string, DateTimeOffset> told = [];
    private readonly List<(Alert Alert, DateTimeOffset At)> held = [];
    private readonly List<Alert> stories = [];
    /// <summary>Notifications that couldn't be sent, as while Tailscale or the network is down: tried again until the user is back.</summary>
    private readonly List<(Alert Alert, DateTimeOffset Since, DateTimeOffset Next)> unsent = [];
    private readonly SemaphoreSlim line = new(1, 1);
    private readonly CancellationTokenSource stop = new();
    private DateTimeOffset answeredAt = DateTimeOffset.MinValue;
    /// <summary>The latest call the user asked for: a newer one takes the place of the one before, so its second try is never made.</summary>
    private Alert? asked;
    private int rang;

    public bool IsAway { get; private set; }
    /// <summary>A call the user asked for is on its way, or waits for its second try.</summary>
    public bool IsCalling => asked is not null;
    /// <summary>The user is back: what happened meanwhile, and how many calls went unanswered or not.</summary>
    public Action<IReadOnlyList<Alert>, int>? OnReturned { get; set; }
    /// <summary>A call the user asked for couldn't be made.</summary>
    public Action<CallResult>? OnCallFailed { get; set; }
    /// <summary>Someone at the PC, and the phone got nothing.</summary>
    public Action<Alert>? OnUnheard { get; set; }

    /// <summary>Calls whose time went by more than an hour ago, with the PC or the program off: nobody is rung in the middle of something else.</summary>
    public Action<IReadOnlyList<DateTimeOffset>>? OnMissed { get; set; }

    /// <summary>Every few seconds.</summary>
    public void Tick()
    {
        var now = sources.Now();
        var idle = sources.Idle();
        bool dark = sources.IsDark(), away = dark || idle >= AwayAfter && !(idle < LongestFilm && sources.IsFullScreen());
        if (away) IsAway = true;
        else if (IsAway && idle < AwayAfter)
        {
            IsAway = false;
            var (seen, count) = (stories.ToList(), rang);
            stories.Clear();
            rang = 0;
            if (seen.Count > 0) OnReturned?.Invoke(seen, count);
        }
        foreach (var item in held.ToList())
        {
            bool seen = now - idle > item.At; // The user has touched the PC since.
            if (!seen && !IsAway && now - item.At < Held && item.Alert.StillMatters()) continue;
            held.Remove(item);
            if (!seen && IsAway && item.Alert.StillMatters()) Go(item.Alert);
        }
        SendAgain(now);
        CallAsPlanned(now);
    }

    private void SendAgain(DateTimeOffset now)
    {
        foreach (var item in unsent.Where(u => u.Next <= now).ToList())
        {
            unsent.Remove(item);
            if (IsAway && !settings.Halted && now - item.Since < LatestCall && item.Alert.StillMatters()) _ = SendAsync(item.Alert, item.Since);
        }
    }
    private async Task<bool> SendAsync(Alert alert, DateTimeOffset since)
    {
        bool sent = await sources.Notify(alert.Title, alert.Body);
        if (!sent && IsAway && !stop.IsCancellationRequested) unsent.Add((alert, since, sources.Now() + RetryAfter));
        return sent;
    }

    // ---- Planned calls. Kept in the settings, so they outlive the program.

    /// <summary>The next one first.</summary>
    public IReadOnlyList<DateTimeOffset> Planned => [.. settings.PlannedCallAt.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => DateTimeOffset.TryParse(p, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : (DateTimeOffset?)null).OfType<DateTimeOffset>().Order()];
    private void Keep(IEnumerable<DateTimeOffset> planned) => settings.PlannedCallAt = string.Join(';', planned.Order().Select(p => p.ToString("O", CultureInfo.InvariantCulture)));

    private void CallAsPlanned(DateTimeOffset now)
    {
        if (settings.PlannedCallAt.Length == 0) return;
        var all = Planned;
        var due = all.Where(p => p <= now).ToList();
        if (due.Count == 0 || sources.IsLineBusy()) return;
        Keep(all.Skip(due.Count)); // First: whatever happens, none comes twice.
        var missed = due.Where(p => now - p >= LatestCall).ToList();
        if (missed.Count < due.Count)
            Raise(Asked(now - due[^1] < TimeSpan.FromMinutes(2) ? "You asked me to call you at this time." : $"You asked me to call you {PlannedTime.Said(due[^1], now, sources.Zone)}. I am sorry to be late."));
        if (missed.Count == 0) return;
        OnMissed?.Invoke(missed);
        _ = sources.Notify(L10n.Tr("phone.alert.missed.title"), L10n.Format("phone.call.missed", string.Join("; ", missed.Select(Written))));
    }
    public string Written(DateTimeOffset at) => PlannedTime.Written(at, sources.Now(), sources.Zone);
    public string Said(DateTimeOffset at) => PlannedTime.Said(at, sources.Now(), sources.Zone);

    /// <summary>Gives when it will be; null when that time is over.</summary>
    public DateTimeOffset? PlanCall(ClockTime time) => time.Next(sources.Now(), sources.Zone) is { } at ? PlanCall(at) : null;
    public DateTimeOffset PlanCall(TimeSpan after) => PlanCall(sources.Now() + after);
    private DateTimeOffset PlanCall(DateTimeOffset at)
    {
        var all = Planned;
        if (!all.Any(p => (p - at).Duration() < TimeSpan.FromMinutes(1))) Keep(all.Append(at));
        return at;
    }

    /// <summary>The planned calls a request to cancel names: by time or by place in the list. Several only when the words fit several.</summary>
    public IReadOnlyList<DateTimeOffset> Named(CallRequest request)
    {
        var all = Planned;
        if (request.At is { } at) return [.. all.Where(p => at.Names(p, sources.Now(), sources.Zone))];
        return request.Number > 0 ? [.. all.Skip(request.Number - 1).Take(1)] : all;
    }
    public void Unplan(DateTimeOffset at) => Keep(Planned.Where(p => p != at));

    public static Alert Asked(string spoken) => new("asked", AlertWay.Call, spoken, L10n.Tr("phone.alert.asked.title"), L10n.Tr("phone.alert.open"), "") { IsAsked = true };
    /// <summary>The user wants no call after all. False: none was planned or waiting for its second try.</summary>
    public bool CancelAsked()
    {
        bool was = asked is not null || settings.PlannedCallAt.Length > 0;
        (asked, settings.PlannedCallAt) = (null, "");
        return was;
    }

    public void Raise(Alert alert)
    {
        if (alert.IsAsked) { asked = alert; _ = DeliverAsync(alert); return; }
        if (!settings.PhoneAlerts || settings.Halted) return;
        // Someone who has just left counts as here for ten minutes: it waits to see.
        if (IsAway || alert.IsAnywhere) Go(alert); else held.Add((alert, sources.Now()));
    }

    private void Go(Alert alert)
    {
        var now = sources.Now();
        if (told.TryGetValue(alert.Key, out var before) && now - before < SameAgain) return;
        told[alert.Key] = now;
        if (alert.Story.Length > 0 && IsAway) stories.Add(alert);
        _ = DeliverAsync(alert);
    }

    public bool IsQuiet(DateTimeOffset at)
    {
        int from = settings.QuietFrom, to = settings.QuietTo, hour = at.Hour;
        return from != to && (from < to ? hour >= from && hour < to : hour >= from || hour < to);
    }

    private bool MayRing(Alert alert)
    {
        if (!sources.MayCall()) return false;
        if (alert.IsAsked) return true;
        if (settings.CallOnlyWhenAsked) return false;
        var now = sources.Now();
        calls.RemoveAll(c => now - c > TimeSpan.FromDays(1));
        return alert.Way == AlertWay.Call && !IsQuiet(now) && !sources.IsPhoneOpen() && now - answeredAt > TimeSpan.FromMinutes(5)
            && calls.Count < CallsADay && calls.Count(c => now - c < TimeSpan.FromHours(1)) < CallsAnHour;
    }
    /// <summary>Back at the PC, or no longer true: nothing more is sent.</summary>
    private bool IsOver(Alert alert) => stop.IsCancellationRequested || settings.Halted || !alert.StillMatters() || alert.IsAsked && !ReferenceEquals(alert, asked) || !alert.IsAsked && !alert.IsAnywhere && !IsAway;

    private async Task DeliverAsync(Alert alert)
    {
        CallResult? result = null;
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await line.WaitAsync(stop.Token);
                try
                {
                    if (IsOver(alert)) return;
                    if (!MayRing(alert)) break;
                    if (!alert.IsAsked) calls.Add(sources.Now());
                    if (IsAway || alert.IsAsked) rang++;
                    result = await sources.Call(alert);
                    if (result == CallResult.Answered) answeredAt = sources.Now();
                }
                finally { line.Release(); }
                if (attempt == 1 || result is not (CallResult.NoAnswer or CallResult.PhoneOffline or CallResult.Unreachable or CallResult.Refused)) break;
                await sources.Wait(RetryAfter, stop.Token);
            }
            if (IsOver(alert) || result == CallResult.Answered && sources.HasTalked()) return;
            // After an answered call as well: it leads to the page, where the talking is private.
            bool sent = await SendAsync(alert, sources.Now());
            if (alert.IsAsked && result != CallResult.Answered && !stop.IsCancellationRequested) OnCallFailed?.Invoke(result ?? CallResult.WrongAccount);
            if (alert.IsAnywhere && !sent && result != CallResult.Answered && !IsAway && !stop.IsCancellationRequested) OnUnheard?.Invoke(alert);
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(alert, asked)) asked = null; }
    }

    public void Dispose() => stop.Cancel();
}
