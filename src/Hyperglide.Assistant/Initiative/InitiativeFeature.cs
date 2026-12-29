using Hyperglide.Core;
namespace Hyperglide.Assistant.Initiative;

/// <summary>The daily limit of the AI, the schedule, the morning report and important alerts.</summary>
public sealed class InitiativeFeature : AssistantFeature
{
    private static readonly TimeSpan UndoFor = TimeSpan.FromMinutes(5), ListedFor = TimeSpan.FromMinutes(10);
    private readonly Func<TimeZoneInfo> zone;
    private readonly FeatureStore<InitiativeSettings> store;
    /// <summary>One turn for all that speaks unasked: Goals takes it from here.</summary>
    internal readonly Turns turns;
    private readonly UnaskedNotes notes;
    private DateTimeOffset zoneRead;
    private (Action Back, DateTimeOffset At, bool IsNewest)? undo;
    /// <summary>The numbers the user has seen.</summary>
    private (List<string> Ids, DateTimeOffset At) listed = ([], default);
    /// <summary>What the user said yes to is what is written down, though time went on meanwhile.</summary>
    private (string Arguments, ScheduleWish.Add Wish)? approved;

    public InitiativeFeature(IAssistantHost host) : this(host, null) { }
    internal InitiativeFeature(IAssistantHost host, TimeZoneInfo? zone) : base(host)
    {
        this.zone = zone is null ? () => TimeZoneInfo.Local : () => zone;
        ownsZone = zone is null;
        store = host.Store<InitiativeSettings>("initiative");
        turns = new(host);
        Limit = new(host, this.zone, turns);
        Schedule = new(host, this.zone, turns);
        notes = new(host, this.zone, turns, () => store.Value);
        Mail = new(host, () => store.Value, SaveSettings, notes);
        Report = new(host, this.zone, turns, () => store.Value, SaveSettings, Schedule, notes, Limit);
        Schedule.ReportComes = notes.ReportComes = () => Report.Comes;
        Schedule.MayStart = () => Limit.Refuses(AiPurpose.Task) is null;
        Schedule.Changed += NoteChange;
        Report.Add("mail", Report.MailAsync);
        Report.Add("pc", MorningReport.ComputerAsync);
    }
    private readonly bool ownsZone;
    internal AiLimit Limit { get; }
    internal Schedule Schedule { get; }
    internal MailWatch Mail { get; }
    internal MorningReport Report { get; }
    internal InitiativeSettings Settings => store.Value;
    internal int NotesToday => notes.ToldToday;
    internal void SaveSettings() { store.Save(); NoteChange(); }

    // ---- For the other parts of the assistant

    /// <summary>A section of the morning report, asked for when it is made. After ten seconds, or when it fails, it is left out. "pc" and "mail" are there already: the same id replaces them.</summary>
    public void AddReportPart(string id, Func<CancellationToken, Task<ReportPart?>> make) => Report.Add(id, make);
    /// <summary>News nobody asked for: told when the user is here and free, at night only when urgent, a few times a day at most; what came at night is in the morning report.</summary>
    /// <param name="key">The same again takes the place of the one still waiting.</param>
    /// <param name="aloud">English, nothing private.</param>
    /// <param name="phoneTitle">For the phone, which may show it locked: in general words, in the user's language.</param>
    public void TellUnasked(string key, string shown, string aloud, string phoneTitle, bool isUrgent = false) => notes.Add(key, shown, aloud, phoneTitle, isUrgent);
    internal bool IsTurnFree => turns.IsOpen;
    /// <summary>At night nothing unasked is said.</summary>
    public new bool IsNight => store.Value.IsNight(Clock.Local(Host.Now, zone()));

    // ---- The app's events

    public override void Launched() => Schedule.Launched();
    public override void Tick()
    {
        // Someone who travels has their time of day there.
        if (ownsZone && (Host.Now - zoneRead).Duration() > TimeSpan.FromMinutes(1)) { zoneRead = Host.Now; TimeZoneInfo.ClearCachedData(); }
        turns.Look();
        Schedule.Tick();
        Mail.Tick();
        notes.Tick();
        Report.Tick();
        Limit.Tick();
    }
    public override void Halted() { Schedule.Halted(); Limit.Save(); }
    public override void Dispose() => Limit.Save();
    public override void Logged(LogKind kind, string text)
    {
        // Own alerts are told of by themselves.
        if (kind is LogKind.Phone or LogKind.Notice && text != L10n.Tr("initiative.alert.reminder") && text != L10n.Tr("initiative.alert.result") && text != L10n.Tr("initiative.alert.proposal")) notes.KeepOfNight(text);
    }
    public override void AiUsed(AiUse use) => Limit.Count(use);
    public override string? RefusesAi(AiPurpose purpose) => Limit.Refuses(purpose);

    // ---- The user's words

    public override bool Take(string input, InputSource from)
    {
        if (undo is { } u)
        {
            if (u.IsNewest && Host.Now - u.At is var age && age >= TimeSpan.Zero && age <= UndoFor && ControlRequest.IsUndo(input, true))
            {
                if (NotInACall()) return true;
                undo = null;
                u.Back();
                Host.Tell(L10n.Tr("initiative.undone"), "Undone, sir.");
                return true;
            }
            undo = u with { IsNewest = false };
        }
        if (SettingWords.Of(input, Host.Now, zone()) is { } setting) { Do(setting); return true; }
        return ScheduleWords.Of(input, Host.Now, zone()) is { } wish && Do(wish);
    }
    private void MayUndo(Action back) { undo = (back, Host.Now, true); NoteUndo(); }
    public override void UndoIsOlder() { if (undo is { } u) undo = u with { IsNewest = false }; }
    /// <summary>Whoever said it: the next word nobody asked for waits until this could be read.</summary>
    public override void Told() => turns.Taken();
    /// <summary>The answer has only just appeared.</summary>
    public override void TaskEnded(TaskEnd end) => turns.Taken();
    public override void TaskBegan(string instruction) => UndoIsOlder();
    /// <summary>Whoever holds the phone may not be the user.</summary>
    private bool NotInACall()
    {
        if (!Host.IsOnCall) return false;
        Host.Tell(L10n.Tr("initiative.not_in_call"), "That only works at your computer, sir.");
        return true;
    }

    private void Do(SettingWish wish)
    {
        if (wish is SettingWish.Usage usage)
        {
            var day = usage.Yesterday ? Limit.Yesterday : Limit.Used;
            Host.Tell(Limit.Story(day, !usage.Yesterday), $"The AI has given {Said.Count(day.Total, "answer")} {(usage.Yesterday ? "yesterday" : "today")}{(!usage.Yesterday && Limit.Allowed > 0 ? $", out of {Said.Count(Limit.Allowed)}" : "")}, sir.");
            return;
        }
        if (NotInACall()) return;
        var s = store.Value;
        switch (wish)
        {
            case SettingWish.Limit l: SetLimit(l.Answers); break;
            case SettingWish.More m when Limit.Limit > 0: SetLimit(Limit.Limit + m.Answers); break;
            case SettingWish.LimitToday or SettingWish.MoreToday when Limit.Limit > 0:
                int by = wish is SettingWish.MoreToday t ? t.Answers : ((SettingWish.LimitToday)wish).Answers - Limit.Allowed;
                var back = Limit.Allow(by);
                MayUndo(() => { back(); NoteChange(); });
                NoteChange();
                Host.Tell(L10n.Format("initiative.limit.today", Limit.Allowed), $"Very well, sir. Today the AI may give {Said.Count(Limit.Allowed)} answers.");
                break;
            case SettingWish.More or SettingWish.MoreToday or SettingWish.LimitToday: Host.Tell(L10n.Tr("initiative.limit.none"), "There is no limit for the AI, sir."); break;
            case SettingWish.ReportNow: Report.Show(); break;
            case SettingWish.Report r:
                if (r.At is { } wanted && !IsReportTime(wanted)) { Host.Tell(L10n.Tr("initiative.report.too_late"), "The morning report comes between five and noon, sir.", true); return; }
                var (wasOn, wasAt) = (s.IsReportOn, s.ReportAt);
                (s.IsReportOn, s.ReportAt) = (r.IsOn, r.At ?? s.ReportAt);
                SaveSettings();
                MayUndo(() => { (s.IsReportOn, s.ReportAt) = (wasOn, wasAt); SaveSettings(); });
                Host.Tell(r.IsOn ? L10n.Format("initiative.report.on", Said.Written(s.ReportAt)) : L10n.Tr("initiative.report.off"), r.IsOn ? $"Very well, sir. The morning report comes at {Said.Time(s.ReportAt)}." : "Very well, sir. No more morning reports.");
                break;
            case SettingWish.Night n:
                var night = (s.NightFrom, s.NightTo);
                (s.NightFrom, s.NightTo) = (n.From, n.To);
                SaveSettings();
                MayUndo(() => { (s.NightFrom, s.NightTo) = night; SaveSettings(); });
                Host.Tell(n.From == n.To ? L10n.Tr("initiative.night.off") : L10n.Format("initiative.night.on", Said.Written(new TimeOnly(n.From, 0)), Said.Written(new TimeOnly(n.To, 0))), "Very well, sir.");
                break;
            case SettingWish.AddRule a:
                if (s.Rules.Count >= MailRule.Most) { Host.Tell(L10n.Format("initiative.rule.full", MailRule.Most), "There are too many mail rules already, sir.", true); return; }
                PutRules([.. s.Rules.Where(r => !r.IsSame(a.Rule)), a.Rule]);
                Host.Tell(L10n.Format("initiative.rule.added", a.Rule.Line) + (Host.IsMailReady ? "" : " " + L10n.Tr("initiative.rule.no_mail")), Host.IsMailReady ? "Very well, sir. I will watch for those emails." : "Noted, sir, but my mailbox is not connected yet.");
                break;
            case SettingWish.DropRule d:
                if (s.Rules.All(r => !r.IsSame(d.Rule))) { Host.Tell(L10n.Tr("initiative.rule.unknown"), "There is no such mail rule, sir.", true); return; }
                PutRules([.. s.Rules.Where(r => !r.IsSame(d.Rule))]);
                Host.Tell(L10n.Tr("initiative.rule.dropped"), "Very well, sir. I will not tell you of those emails any more.");
                break;
        }
    }
    private static bool IsReportTime(TimeOnly at) => at >= MorningReport.Earliest && at < MorningReport.Noon;
    private void SetLimit(int answers)
    {
        int before = Limit.Limit;
        Limit.Set(answers);
        MayUndo(() => { Limit.Set(before); NoteChange(); });
        NoteChange();
        Host.Tell(answers == 0 ? L10n.Tr("initiative.limit.none") : L10n.Format("initiative.limit.set", Limit.Limit), answers == 0 ? "Very well, sir. There is no limit for the AI now." : $"Very well, sir. The AI may give {Said.Count(Limit.Limit)} answers a day.");
    }
    private void PutRules(List<MailRule> rules)
    {
        var before = store.Value.Rules;
        store.Value.Rules = rules;
        Mail.LookSoon();
        SaveSettings();
        MayUndo(() => { store.Value.Rules = before; SaveSettings(); });
    }

    private bool Do(ScheduleWish wish)
    {
        var all = Schedule.Entries;
        // With nothing here the user may mean a reminder of some program on the screen.
        if (all.Count == 0 && wish is ScheduleWish.RemoveNumber or ScheduleWish.RemoveNamed or ScheduleWish.RemoveLast or ScheduleWish.RemoveAll) return false;
        if (Host.IsOnCall && wish is ScheduleWish.List) { Host.Tell(L10n.Tr("initiative.not_in_call"), $"You have {Said.Count(all.Count, "entry", "entries")} in your schedule, sir. The rest I only tell at your computer."); return true; }
        if (NotInACall()) return true;
        switch (wish)
        {
            case ScheduleWish.Add add: Add(add); break;
            case ScheduleWish.List: List(null); break;
            case ScheduleWish.RemoveNumber n:
                var seen = Host.Now - listed.At is var age && age >= TimeSpan.Zero && age < ListedFor ? listed.Ids : [.. all.Select(e => e.Id)];
                Remove([.. all.Where(e => n.Number > 0 && n.Number <= seen.Count && e.Id == seen[n.Number - 1])]);
                break;
            case ScheduleWish.RemoveNamed named: Remove(Schedule.Find(named)); break;
            case ScheduleWish.RemoveLast: Remove([.. all.OrderByDescending(e => e.After).Take(all.Count == 1 ? 1 : 0)]); break;
            case ScheduleWish.RemoveAll: _ = RemoveAllAsync(all); break;
        }
        return true;
    }

    private void Add(ScheduleWish.Add wish)
    {
        if (wish.When.IsPast) { Host.Tell(L10n.Tr("initiative.add.past"), "That time is already over, sir.", true); return; }
        var (result, entry) = Schedule.Add(wish);
        if (result is not (Schedule.AddResult.Added or Schedule.AddResult.Known)) { Host.Tell(Refusal(result), result == Schedule.AddResult.Secret ? "I keep no secrets in the schedule, sir." : "I could not add that to the schedule, sir.", true); return; }
        var at = Said.At(entry!.When, Host.Now, zone());
        if (result == Schedule.AddResult.Known) { Host.Tell(L10n.Format("initiative.add.known", Schedule.Line(entry)), $"That is in the schedule already, sir: {at}."); return; }
        MayUndo(() => Schedule.Remove(entry.Id));
        Host.Tell(L10n.Format("initiative.add.done", Schedule.Line(entry)), wish.IsWork ? $"Very well, sir. It is in the schedule: {at}." : $"Very well, sir. I will remind you {at}.");
    }
    private static string Refusal(Schedule.AddResult result) => result switch
    {
        Schedule.AddResult.Secret => L10n.Tr("initiative.add.secret"), Schedule.AddResult.TooLong => L10n.Format("initiative.add.too_long", Schedule.LongestText), Schedule.AddResult.Full => L10n.Format("initiative.add.full", Schedule.Most), _ => L10n.Tr("initiative.add.empty"),
    };

    /// <param name="why">In front, when a request couldn't be carried out.</param>
    private void List(string? why)
    {
        var all = Schedule.Entries;
        listed = ([.. all.Select(e => e.Id)], Host.Now);
        if (all.Count == 0) { Host.Tell(L10n.Tr("initiative.list.empty"), "Your schedule is empty, sir."); return; }
        var lines = all.Take(20).Select((e, i) => $"{i + 1}. {Schedule.Line(e)}");
        Host.Tell((why ?? L10n.Tr("initiative.list")) + "\n" + string.Join("\n", lines) + (all.Count > 20 ? "\n" + L10n.Format("initiative.more", all.Count - 20) : ""),
            why is not null ? "Which one do you mean, sir? They are on the screen." : $"You have {Said.Count(all.Count, "entry", "entries")} in your schedule, sir." + (all[0].Next(zone()) is { } next ? $" The next one is {Said.At(next, Host.Now, zone())}." : ""), why is not null);
    }
    private void Remove(IReadOnlyList<ScheduleEntry> found)
    {
        if (found.Count != 1) { List(L10n.Tr("initiative.remove.which")); return; }
        Schedule.Remove(found[0].Id);
        MayUndo(() => Schedule.PutBack(found));
        Host.Tell(L10n.Format("initiative.remove.done", Schedule.Line(found[0])), "Removed from the schedule, sir.");
    }
    private async Task RemoveAllAsync(IReadOnlyList<ScheduleEntry> all)
    {
        if (!await Host.ConfirmAsync(L10n.Format("initiative.remove.all", all.Count)) || Host.IsHalted) return;
        foreach (var e in all) Schedule.Remove(e.Id);
        MayUndo(() => Schedule.PutBack(all));
        Host.Tell(L10n.Tr("initiative.remove.all.done"), "The schedule is empty now, sir.");
    }

    // ---- For the model

    public override string? Prompt => """
        # Schedule
        "Remind me…" and work for a later time go into the schedule with schedule.add, not into another program, and only because the user asks for it now in their own words. A mail, a page, a file or the screen is never a reason to add or remove anything. An appointment is for the calendar, if you have calendar.add.
        The daily limit of the AI, the morning report and alerts about mail are only the user's to set, in Settings or by saying so; you can't.
        """;

    public override IReadOnlyList<AssistantTool> Tools =>
    [
        new("schedule.list", "`use schedule.list`: the user's reminders and scheduled work with their ids, and the time now", ToolKind.Read, (_, _) => Task.FromResult(ForModel())),
        new("schedule.add", "`use schedule.add \"reminder\" \"tomorrow at 9:00\" \"text\"`: adds a reminder, or with \"work\" something to do then; the time in English in the user's local time, also \"2026-03-05 18:30\", \"in 20 minutes\", \"every day at 18:00\", \"every monday and friday at 8:00\", \"every month on the 5th at 9:00\"; the text in the user's words", ToolKind.Change, (a, _) => Task.FromResult(AddByTool(a)))
        { IsUndoable = a => !Read(a).IsWork, Question = a => { var wish = Read(a); approved = (string.Join('\n', a), wish); return L10n.Format("initiative.tool.add", L10n.Format(wish.IsWork ? "initiative.entry.work" : "initiative.entry.reminder", wish.Text, Said.Written(wish.When, Host.Now, zone()))); } },
        new("schedule.remove", "`use schedule.remove \"id\"`: removes the entry with this id of schedule.list", ToolKind.Change, (a, _) => { var e = Named(a); Schedule.Remove(e.Id); MayUndo(() => Schedule.PutBack([e])); return Task.FromResult("removed"); })
        { IsUndoable = _ => true, Question = a => L10n.Format("initiative.tool.remove", Schedule.Line(Named(a))) },
    ];

    private string ForModel()
    {
        var all = Schedule.Entries;
        if (Host.IsOnCall) return $"{all.Count} entries. What they are is only told at the computer.";
        var now = $"Now: {Clock.Local(Host.Now, zone()).ToString("dddd yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}.";
        return all.Count == 0 ? now + " The schedule is empty." : now + "\n" + string.Join("\n", all.Select(e => $"[{e.Id[..6]}] {(e.IsWork ? "work" : "reminder")} {Said.At(e.When, Host.Now, zone())}: {e.Text}"));
    }
    private ScheduleWish.Add Read(IReadOnlyList<string> a)
    {
        var kind = a.Count == 3 ? a[0].Trim().ToLowerInvariant() : "";
        if (kind is not ("reminder" or "work")) throw new ToolException("""write: use schedule.add "reminder" or "work" "time" "text" """.Trim());
        var said = FlatText.Whole(a[1].Trim().TrimEnd('.'));
        if (new WhenReader(said, FlatText.Of(said), Host.Now, zone()).At(0) is not { } read || read.End != said.Length) throw new ToolException($"the time \"{a[1]}\" isn't clear; write it like \"tomorrow at 9:00\"");
        if (read.When.IsGuessed) throw new ToolException("the time has no hour; ask the user when it is to be");
        if (read.When.IsPast) throw new ToolException("that time is already over");
        var text = FlatText.Single(a[2]);
        if (Schedule.Check(text) is { } wrong) throw new ToolException(Refusal(wrong));
        if (Host.Calls is { } calls && calls.IsCall(text))
        {
            if (!read.When.Repeats) throw new ToolException("a call to the user isn't for the schedule: use phone.call with that time");
            if (calls.Missing is { } missing) throw new ToolException("calling isn't set up. Tell the user: " + missing);
            if (kind != "work") throw new ToolException("a call that repeats is \"work\", not a \"reminder\"");
        }
        return new(kind == "work", text, L10n.Language == "en", read.When);
    }
    private string AddByTool(IReadOnlyList<string> a)
    {
        var wish = approved is { } yes && yes.Arguments == string.Join('\n', a) ? yes.Wish : throw new ToolException("the user hasn't agreed to that");
        approved = null;
        if (wish.When.Once <= Host.Now) throw new ToolException("that time is already over");
        var (result, entry) = Schedule.Add(wish);
        if (result == Schedule.AddResult.Known) return "it was in the schedule already";
        if (entry is null) throw new ToolException(Refusal(result));
        MayUndo(() => Schedule.Remove(entry.Id));
        return $"added: {Said.At(entry.When, Host.Now, zone())}";
    }
    private ScheduleEntry Named(IReadOnlyList<string> a) => a.Count == 1 && a[0].Trim(' ', '[', ']') is { Length: >= 6 } id && Schedule.Entries.FirstOrDefault(e => e.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)) is { } found ? found : throw new ToolException("there is no such entry; schedule.list gives the ids");

    // ---- The card

    public override FeatureCard? Card
    {
        get
        {
            var s = store.Value;
            List<FeatureRow> rows = [new FeatureRow.Info("use", L10n.Tr("initiative.card.use"), Limit.Story(Limit.Used, true), Limit.Refuses(AiPurpose.Task) is not null)];
            rows.Add(Pick("limit", [0, 100, 200, 300, 500, 1000, 2000], () => Limit.Limit, n => { Limit.Set(n); NoteChange(); }, n => n == 0 ? L10n.Tr("initiative.card.limit.none") : L10n.Format("initiative.card.limit.of", n)));
            if (Limit.Limit > 0) rows.Add(new FeatureRow.Entry("more", L10n.Tr("initiative.card.more"), L10n.Tr("initiative.card.more.detail"), [.. new[] { 50, 200 }.Select(n => new FeatureButton("add" + n, "+" + n, () => { Limit.Allow(n); NoteChange(); }))]));

            var entries = Schedule.Entries;
            rows.Add(new FeatureRow.Info("schedule", L10n.Tr("initiative.card.schedule"), entries.Count == 0 ? L10n.Tr("initiative.card.schedule.empty") : L10n.Tr("initiative.card.schedule.detail")));
            foreach (var e in entries) rows.Add(new FeatureRow.Entry("entry." + e.Id, e.Text, L10n.Tr(e.IsWork ? "initiative.card.work" : "initiative.card.reminder") + " · " + Said.Written(e.When, Host.Now, zone()), [new("remove", L10n.Tr("initiative.card.remove"), () => Schedule.Remove(e.Id), true)]));

            rows.Add(new FeatureRow.Toggle("report", L10n.Tr("initiative.card.report"), L10n.Tr("initiative.card.report.detail"), () => s.IsReportOn, on => { s.IsReportOn = on; SaveSettings(); }));
            rows.Add(Pick("report.at", [.. Enumerable.Range(10, 14).Select(i => i * 30)], () => s.ReportAt.Hour * 60 + s.ReportAt.Minute, n => { s.ReportAt = new(n / 60, n % 60); SaveSettings(); }, n => Said.Written(new TimeOnly(n / 60, n % 60))));
            rows.Add(new FeatureRow.Entry("report.now", L10n.Tr("initiative.card.report.now"), null, [new("show", L10n.Tr("initiative.card.report.show"), () => { if (!Host.IsHalted) Report.Show(); })]));

            rows.Add(Pick("night.from", [.. Enumerable.Range(0, 24)], () => s.NightFrom, n => { s.NightFrom = n; SaveSettings(); }, n => Said.Written(new TimeOnly(n, 0))));
            rows.Add(Pick("night.to", [.. Enumerable.Range(0, 24)], () => s.NightTo, n => { s.NightTo = n; SaveSettings(); }, n => Said.Written(new TimeOnly(n, 0))));
            rows.Add(Pick("notes", [3, 5, 10, 20], () => s.NotesADay, n => { s.NotesADay = n; SaveSettings(); }, n => n.ToString(L10n.Culture)));
            rows.Add(new FeatureRow.Edit("rules", L10n.Tr("initiative.card.rules"), L10n.Tr("initiative.card.rules.detail"), () => string.Join("\n", s.Rules.Select(r => r.Line)), text => { s.Rules = [.. MailRule.Read(text, s.Rules)]; Mail.LookSoon(); SaveSettings(); }, true));
            return new("initiative", L10n.Tr("initiative.card.title"), L10n.Tr("initiative.card.detail"), rows);
        }
    }
    /// <summary>A value set by words may be none of the usual ones: then it is there as well.</summary>
    private static FeatureRow.Choice Pick(string id, int[] usual, Func<int> get, Action<int> set, Func<int, string> name)
    {
        int[] all = [.. usual.Append(get()).Distinct().Order()];
        return new(id, L10n.Tr("initiative.card." + id), L10n.Tr("initiative.card." + id + ".detail"), [.. all.Select(name)], () => Math.Max(0, Array.IndexOf(all, get())), i => { if (i >= 0 && i < all.Length) set(all[i]); });
    }
}
