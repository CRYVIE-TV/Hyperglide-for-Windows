using Hyperglide.Core;
namespace Hyperglide.Assistant.Initiative;

internal sealed class ScheduleEntry
{
    public string Id { get; set; } = "";
    public bool IsWork { get; set; }
    public string Text { get; set; } = "";
    /// <summary>In words the voice can say.</summary>
    public bool IsEnglish { get; set; }
    public DateTimeOffset? Once { get; set; }
    public List<DayOfWeek> Days { get; set; } = [];
    public int DayOfMonth { get; set; }
    public TimeOnly Time { get; set; }
    /// <summary>All up to here is done with.</summary>
    public DateTimeOffset After { get; set; }
    public DateOnly? LastDay { get; set; }

    public When When => new() { Once = Once, Days = Days, DayOfMonth = DayOfMonth, Time = Time };
    public DateTimeOffset? Next(TimeZoneInfo zone) => Once ?? When.Next(After, LastDay, zone);
}
internal enum WaitKind { Reminder, Work, Proposal, Result, Missed }
/// <summary>Its time has come, but the user hasn't heard of it yet.</summary>
internal sealed class Waiting
{
    public string Entry { get; set; } = "";
    public WaitKind Kind { get; set; }
    public bool IsWork { get; set; }
    public string Text { get; set; } = "";
    public bool IsEnglish { get; set; }
    public DateTimeOffset At { get; set; }
    public string Result { get; set; } = "";
    public bool IsAlerted { get; set; }
    public bool IsNudged { get; set; }
    public bool IsSpoken { get; set; }
    /// <summary>It was shown when nobody may have been looking: it comes again once the user is back.</summary>
    public bool IsShown { get; set; }
    /// <summary>He has begun to prepare it: never a second time.</summary>
    public bool IsTried { get; set; }
    /// <summary>How often it was missed.</summary>
    public int Times { get; set; } = 1;
}
internal sealed class ScheduleData
{
    public List<ScheduleEntry> Entries { get; set; } = [];
    public List<Waiting> Waiting { get; set; } = [];
}

/// <summary>Reminders and work at a time. Everything due is written down before anything happens, so nothing comes twice, also after a crash. UI thread.</summary>
internal sealed class Schedule
{
    public const int Most = 100, LongestText = 300;
    /// <summary>Later than this it was missed: nobody is reminded of what is long over, and no work starts out of the blue.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromMinutes(15), ProposalKept = TimeSpan.FromHours(12), QuietFor = TimeSpan.FromMinutes(5), BusyFor = TimeSpan.FromMinutes(2);
    private readonly IAssistantHost host;
    private readonly Func<TimeZoneInfo> zone;
    private readonly Turns turns;
    private readonly FeatureStore<ScheduleData> store;
    private readonly WorkRunner runner;
    private bool stopped, isAsking, isRunning;

    public Schedule(IAssistantHost host, Func<TimeZoneInfo> zone, Turns turns)
    {
        (this.host, this.zone, this.turns) = (host, zone, turns);
        store = host.Store<ScheduleData>("schedule");
        runner = new(host);
    }
    /// <summary>Stopped before this start: what was due since then was missed.</summary>
    public void Launched() => stopped = host.IsHalted;

    public event Action? Changed;
    /// <summary>The morning report will tell of what was missed.</summary>
    public Func<bool> ReportComes { get; set; } = () => false;
    /// <summary>A yes would be for nothing while the day's limit is reached: the question waits.</summary>
    public Func<bool> MayStart { get; set; } = () => true;
    public Task Running { get; private set; } = Task.CompletedTask;
    /// <summary>What work may read without the user, by the words of its entry.</summary>
    public Func<string, CancellationToken, Task<IReadOnlyList<Research.ReadingTool>>>? ToolsFor { get; set; }

    /// <summary>The next one first.</summary>
    public IReadOnlyList<ScheduleEntry> Entries => [.. store.Value.Entries.OrderBy(e => e.Next(zone()) ?? DateTimeOffset.MaxValue)];
    public IReadOnlyList<Waiting> Missed => [.. store.Value.Waiting.Where(w => w.Kind == WaitKind.Missed)];
    private void Save() { store.Save(); Changed?.Invoke(); }

    // ---- Entries

    public enum AddResult { Added, Secret, TooLong, Full, Empty, Known }
    public (AddResult Result, ScheduleEntry? Entry) Add(ScheduleWish.Add wish)
    {
        var text = FlatText.Single(wish.Text);
        if (Check(text) is { } wrong) return (wrong, null);
        var when = wish.When;
        var entry = new ScheduleEntry { Id = Guid.NewGuid().ToString("N"), IsWork = wish.IsWork, Text = text, IsEnglish = wish.IsEnglish && Said.IsReadable(text), Once = when.Once, Days = [.. when.Days], DayOfMonth = when.DayOfMonth, Time = when.Time, After = host.Now };
        if (store.Value.Entries.FirstOrDefault(e => e.IsWork == entry.IsWork && FlatText.Of(e.Text) == FlatText.Of(text) && e.Once == entry.Once && (e.Once is not null || e.Time == entry.Time && e.DayOfMonth == entry.DayOfMonth && e.Days.ToHashSet().SetEquals(entry.Days))) is { } same) return (AddResult.Known, same);
        store.Value.Entries.Add(entry);
        Save();
        host.Log(LogKind.Schedule, L10n.Format("initiative.log.added", Line(entry)));
        return (AddResult.Added, entry);
    }
    public AddResult? Check(string text) => text.Length == 0 ? AddResult.Empty : text.Length > LongestText ? AddResult.TooLong : ConversationMemory.HoldsSecret(text) ? AddResult.Secret : store.Value.Entries.Count >= Most ? AddResult.Full : null;

    public bool Remove(string id)
    {
        if (store.Value.Entries.FirstOrDefault(e => e.Id == id) is not { } entry) return false;
        host.Log(LogKind.Schedule, L10n.Format("initiative.log.removed", Line(entry)));
        store.Value.Entries.Remove(entry);
        // What it had already set off goes with it, but not what is only news.
        store.Value.Waiting.RemoveAll(w => w.Entry == id && w.Kind is WaitKind.Work or WaitKind.Proposal or WaitKind.Reminder);
        Save();
        return true;
    }
    /// <summary>Taken back: as it was, and nothing that has gone by meanwhile.</summary>
    public void PutBack(IEnumerable<ScheduleEntry> entries)
    {
        foreach (var e in entries) if (store.Value.Entries.All(x => x.Id != e.Id)) { if (e.Once is null) e.After = host.Now; store.Value.Entries.Add(e); }
        Save();
    }

    /// <summary>Those in which every word that means something occurs, whatever its ending; or those at that time.</summary>
    public IReadOnlyList<ScheduleEntry> Find(ScheduleWish.RemoveNamed named)
    {
        if (named.At is { } at)
        {
            var time = at.Once is { } o ? TimeOnly.FromDateTime(Clock.Local(o, zone())) : at.Time;
            return [.. Entries.Where(e => (e.Once is { } once ? TimeOnly.FromDateTime(Clock.Local(once, zone())) : e.Time) == time)];
        }
        static string Stem(string w) => w.Any(char.IsDigit) || w.Length < 4 ? w : w.Length > 5 ? w[..^2] : w[..^1];
        static string[] Words(string t) => FlatText.Of(t).Split([' ', ',', '.', ':', ';', '-', '"', '!', '?', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        var wanted = Words(named.Words).Where(w => w.Length >= 3 || w.Any(char.IsDigit)).Select(Stem).ToList();
        return wanted.Count == 0 ? [] : [.. Entries.Where(e => { var has = Words(e.Text); return wanted.All(w => has.Any(h => h.StartsWith(w, StringComparison.Ordinal))); })];
    }

    public string Line(ScheduleEntry e) => L10n.Format(e.IsWork ? "initiative.entry.work" : "initiative.entry.reminder", e.Text, Said.Written(e.When, host.Now, zone()));
    /// <summary>What is still to come today, the next one first.</summary>
    public IReadOnlyList<(ScheduleEntry Entry, DateTimeOffset At)> Today()
    {
        var today = Clock.Day(host.Now, zone());
        return [.. Entries.Select(e => (Entry: e, At: e.Next(zone()))).Where(x => x.At is { } at && at > host.Now && Clock.Day(at, zone()) == today).Select(x => (x.Entry, x.At!.Value))];
    }

    // ---- When it is time

    /// <summary>After a full stop nothing that was due starts by itself: it was missed.</summary>
    public void Halted() => stopped = true;

    public void Tick()
    {
        var (now, data) = (host.Now, store.Value);
        bool after = stopped, changed = false;
        stopped = false;
        foreach (var e in data.Entries.ToList()) changed |= TakeDue(e, now, after);
        foreach (var w in data.Waiting.ToList())
            if (w.Kind is WaitKind.Work or WaitKind.Proposal && !isAsking && (after || now - w.At > ProposalKept) || w.Kind == WaitKind.Reminder && after) { Miss(w); changed = true; }
        if (changed) Save();
        Deliver(now);
    }

    private bool TakeDue(ScheduleEntry e, DateTimeOffset now, bool after)
    {
        var z = zone();
        // The clock was wrong and is right again: a day that hasn't come can't be done with.
        if (e.LastDay > Clock.Day(now, z).AddDays(1)) e.LastDay = null;
        if (e.After > now) e.After = now;
        if (now - e.After > TimeSpan.FromDays(400)) e.After = now.AddDays(-400);
        DateTimeOffset? due = null, before = null;
        int times = 0;
        while (e.Next(z) is { } at && at <= now)
        {
            (before, due, times) = (due, at, times + 1);
            if (e.Once is not null) break;
            (e.After, e.LastDay) = (at, Clock.Day(at, z));
        }
        if (due is not { } when) return false;
        if (e.Once is not null) store.Value.Entries.Remove(e); else e.After = now;
        bool missed = after || now - when > Late;
        Waiting Of(DateTimeOffset at, WaitKind kind, int count) => new() { Entry = e.Id, Kind = kind, IsWork = e.IsWork, Text = e.Text, IsEnglish = e.IsEnglish, At = at, Times = count };
        // One of a kind: work that was never answered doesn't pile up.
        store.Value.Waiting.RemoveAll(w => w.Entry == e.Id && w.Kind is WaitKind.Work or WaitKind.Proposal && !isAsking);
        if (missed || times > 1) AddMissed(Of(missed ? when : before ?? when, WaitKind.Missed, missed ? times : times - 1));
        if (!missed) store.Value.Waiting.Add(Of(when, e.IsWork ? WaitKind.Work : WaitKind.Reminder, 1));
        return true;
    }
    private void AddMissed(Waiting w)
    {
        if (store.Value.Waiting.FirstOrDefault(x => x.Kind == WaitKind.Missed && x.Entry == w.Entry) is { } same) { same.Times += w.Times; same.At = w.At; }
        else store.Value.Waiting.Add(w);
        host.Log(LogKind.Schedule, L10n.Format("initiative.log.missed", w.Text));
    }
    private void Miss(Waiting w) { store.Value.Waiting.Remove(w); w.Kind = WaitKind.Missed; AddMissed(w); }

    private void Drop(IEnumerable<Waiting> told) { foreach (var w in told.ToList()) store.Value.Waiting.Remove(w); Save(); }

    private void Deliver(DateTimeOffset now)
    {
        var all = store.Value.Waiting;
        if (all.Count == 0 || host.IsHalted) return;
        // "Zadzwoń do mnie" needs neither the model nor another question: the user said yes to it when it was planned.
        foreach (var call in all.Where(w => w.Kind is WaitKind.Work or WaitKind.Proposal && !isAsking && !isRunning && host.Calls?.IsCall(w.Text) == true).ToList())
        {
            Drop([call]);
            if (host.Calls!.Missing is not { } missing) { host.Calls.At(now); host.Log(LogKind.Schedule, L10n.Format("initiative.log.called", call.Text)); continue; }
            if (host.IsAway) host.Alert($"schedule {call.Entry} {call.At.UtcTicks} call", L10n.Tr("initiative.alert.proposal"), missing, "I should have called you, but calling is not set up.");
            else host.Tell(missing, "I should have called you, sir, but calling is not set up. What is missing is on your screen.", true);
        }
        if (!isRunning && all.FirstOrDefault(w => w.Kind == WaitKind.Work) is { } work)
        {
            if (work.IsTried) { work.Kind = WaitKind.Proposal; Save(); } // The program ended in the middle.
            else { work.IsTried = true; Save(); Running = PrepareAsync(work); }
        }
        if (host.IsOnCall) return; // Whoever holds the phone may not be the user.
        if (host.IsAway) { Alert(all); return; }
        var reminders = all.Where(w => w.Kind == WaitKind.Reminder && (!w.IsShown || turns.IsAtHand)).OrderBy(w => w.At).ToList();
        if (reminders.Count > 0) { Remind(reminders, now); return; }
        if (!turns.IsFree) return;
        if (all.FirstOrDefault(w => w.Kind == WaitKind.Result) is { } result)
        {
            Drop([result]);
            turns.Tell(L10n.Format("initiative.work.result", result.Text, result.Result), "The scheduled work is done, sir. The result is on the screen.");
        }
        else if (all.FirstOrDefault(w => w.Kind == WaitKind.Proposal) is { } proposal) { if (!isAsking && turns.IsAtHand && MayStart()) Running = AskAsync(proposal); }
        else if (Missed is { Count: > 0 } missed && !ReportComes())
        {
            Drop(missed);
            turns.Tell(L10n.Tr("initiative.missed") + "\n" + string.Join("\n", missed.Take(8).Select(MissedLine)) + (missed.Count > 8 ? "\n" + L10n.Format("initiative.more", missed.Count - 8) : ""), $"You have missed {Said.Count(missed.Count, "scheduled entry", "scheduled entries")}, sir. {(missed.Count == 1 ? "It is" : "They are")} on the screen.");
        }
    }
    public string MissedLine(Waiting w) => "• " + L10n.Format(w.IsWork ? "initiative.entry.work" : "initiative.entry.reminder", w.Text, Said.Written(w.At, host.Now, zone())) + (w.Times > 1 ? " " + L10n.Format("initiative.times", w.Times) : "");
    /// <summary>The report has told of them.</summary>
    public void MissedWereTold(IReadOnlyList<Waiting> told) => Drop(told);

    private void Alert(List<Waiting> all)
    {
        foreach (var w in all.Where(w => !w.IsAlerted && w.Kind is WaitKind.Reminder or WaitKind.Proposal or WaitKind.Result).ToList())
        {
            w.IsAlerted = true;
            Save();
            var key = $"schedule {w.Entry} {w.At.UtcTicks} {w.Kind}";
            if (w.Kind == WaitKind.Reminder) host.Alert(key, L10n.Tr("initiative.alert.reminder"), w.Text, "You have a reminder.");
            else if (w.Kind == WaitKind.Result) host.Alert(key, L10n.Tr("initiative.alert.result"), "", "The scheduled work is done.");
            else host.Alert(key, L10n.Tr("initiative.alert.proposal"), "", "Scheduled work is waiting for your word.");
        }
    }

    private void Remind(List<Waiting> reminders, DateTimeOffset now)
    {
        if (!turns.IsFree)
        {
            // A film or a long task doesn't swallow it: a word now, and the whole when it is over.
            foreach (var w in reminders.Where(w => !w.IsNudged && (host.MustBeQuiet ? now - w.At >= QuietFor : host.IsBusy && now - w.At >= BusyFor)).Take(1))
            {
                (w.IsNudged, w.IsSpoken) = (true, !host.MustBeQuiet);
                Save();
                if (host.MustBeQuiet) host.Tell(L10n.Tr("initiative.reminder.waits"));
                else host.Tell(L10n.Format("initiative.reminder", w.Text), Aloud([w]));
            }
            return;
        }
        var aloud = reminders.All(w => w.IsSpoken) ? null : Aloud(reminders);
        foreach (var w in reminders.Where(w => !w.IsShown)) host.Log(LogKind.Schedule, L10n.Format("initiative.log.reminded", w.Text));
        // The bar goes away by itself. Whoever has only just got up finds it again, or hears of it on the phone.
        if (turns.IsAtHand) Drop(reminders);
        else { foreach (var w in reminders) w.IsShown = w.IsSpoken = true; Save(); }
        bool late = now - reminders[0].At > TimeSpan.FromMinutes(2);
        turns.Tell(string.Join("\n", reminders.Select(w => L10n.Format("initiative.reminder", w.Text) + (late ? " (" + Said.Written(w.At, now, zone()) + ")" : ""))), aloud);
    }
    private static string Aloud(IReadOnlyList<Waiting> reminders) => reminders.Count > 1 ? $"You have {Said.Count(reminders.Count, "reminder")}, sir. They are on the screen."
        : reminders[0].IsEnglish ? $"Here is your reminder, sir: {reminders[0].Text.TrimEnd('.')}." : "Here is your reminder, sir. It is on the screen.";

    // ---- Work

    /// <summary>Without the screen and without changing anything; what needs more is put to the user.</summary>
    private async Task PrepareAsync(Waiting work)
    {
        isRunning = true;
        try
        {
            var found = await runner.PrepareAsync(work.Text, ToolsFor, host.Stopping);
            // Removed, or stopped, meanwhile.
            if (!store.Value.Waiting.Contains(work) || work.Kind != WaitKind.Work || stopped || host.IsHalted) return;
            (work.Kind, work.Result) = found is null ? (WaitKind.Proposal, "") : (WaitKind.Result, found);
            host.Log(LogKind.Schedule, L10n.Format(found is null ? "initiative.log.proposed" : "initiative.log.prepared", work.Text));
            Save();
        }
        finally { isRunning = false; }
    }

    private async Task AskAsync(Waiting work)
    {
        isAsking = true;
        try
        {
            bool yes = await host.ConfirmAsync(L10n.Format("initiative.work.ask", Said.Written(work.At, host.Now, zone()), work.Text));
            if (stopped || host.IsHalted || !store.Value.Waiting.Contains(work)) return;
            Drop([work]); // Before it starts: it must never run twice.
            turns.Taken();
            if (!yes) return;
            if (host.StartTask(work.Text)) host.Log(LogKind.Schedule, L10n.Format("initiative.log.started", work.Text));
            else turns.Tell(L10n.Format("initiative.work.not_started", work.Text), "I could not start that now, sir.", true);
        }
        finally { isAsking = false; }
    }
}
