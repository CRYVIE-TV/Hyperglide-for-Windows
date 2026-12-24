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
    public Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;
}

/// <summary>Decides whether the user is away, and what reaches them how: urgent things ring, small ones are a notification, at night
/// everything is. UI thread.</summary>
public sealed class AlertCenter(AppSettings settings, AlertSources sources) : IDisposable
{
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(10), LongestFilm = TimeSpan.FromHours(3), RetryAfter = TimeSpan.FromMinutes(3), SameAgain = TimeSpan.FromMinutes(10), Held = TimeSpan.FromMinutes(30);
    public const int CallsAnHour = 3, CallsADay = 8;
    private readonly List<DateTimeOffset> calls = [];
    private readonly Dictionary<string, DateTimeOffset> told = [];
    private readonly List<(Alert Alert, DateTimeOffset At)> held = [];
    private readonly List<Alert> stories = [];
    private readonly SemaphoreSlim line = new(1, 1);
    private readonly CancellationTokenSource stop = new();
    private DateTimeOffset answeredAt = DateTimeOffset.MinValue;
    private int rang;

    public bool IsAway { get; private set; }
    /// <summary>The user is back: what happened meanwhile, and how many calls went unanswered or not.</summary>
    public Action<IReadOnlyList<Alert>, int>? OnReturned { get; set; }
    /// <summary>A call the user asked for couldn't be made.</summary>
    public Action<CallResult>? OnCallFailed { get; set; }
    /// <summary>Someone at the PC, and the phone got nothing.</summary>
    public Action<Alert>? OnUnheard { get; set; }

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
        if (DateTimeOffset.TryParse(settings.PlannedCallAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var planned) && planned <= now)
        {
            settings.PlannedCallAt = "";
            if (now - planned < TimeSpan.FromHours(1)) Raise(Asked("You asked me to call you at this time.")); // Longer ago the PC was off.
        }
    }

    public static Alert Asked(string spoken) => new("asked", AlertWay.Call, spoken, L10n.Tr("phone.alert.asked.title"), L10n.Tr("phone.alert.open"), "") { IsAsked = true };
    public void PlanCall(TimeSpan after) => settings.PlannedCallAt = (sources.Now() + after).ToString("O", CultureInfo.InvariantCulture);

    public void Raise(Alert alert)
    {
        if (alert.IsAsked) { _ = DeliverAsync(alert); return; }
        if (!settings.PhoneAlerts) return;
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
        var now = sources.Now();
        calls.RemoveAll(c => now - c > TimeSpan.FromDays(1));
        return alert.Way == AlertWay.Call && !IsQuiet(now) && !sources.IsPhoneOpen() && now - answeredAt > TimeSpan.FromMinutes(5)
            && calls.Count < CallsADay && calls.Count(c => now - c < TimeSpan.FromHours(1)) < CallsAnHour;
    }
    /// <summary>Back at the PC, or no longer true: nothing more is sent.</summary>
    private bool IsOver(Alert alert) => stop.IsCancellationRequested || !alert.StillMatters() || !alert.IsAsked && !alert.IsAnywhere && !IsAway;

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
            bool sent = await sources.Notify(alert.Title, alert.Body);
            if (alert.IsAsked && result != CallResult.Answered && !stop.IsCancellationRequested) OnCallFailed?.Invoke(result ?? CallResult.WrongAccount);
            if (alert.IsAnywhere && !sent && result != CallResult.Answered && !IsAway && !stop.IsCancellationRequested) OnUnheard?.Invoke(alert);
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose() => stop.Cancel();
}
