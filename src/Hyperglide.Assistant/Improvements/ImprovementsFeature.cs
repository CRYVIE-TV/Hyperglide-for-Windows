using Hyperglide.Assistant.Background;
using Hyperglide.Assistant.Checks;
using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.Procedures;
using Hyperglide.Assistant.Research;
using Hyperglide.Assistant.Trials;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Improvements;

/// <summary>Proposals of his own improvements: from numbers the program keeps, one at a time, each carried out only after the user's yes to that very one. The model has no way to propose or accept one.</summary>
public sealed partial class ImprovementsFeature : AssistantFeature
{
    internal const int MostKept = 60, MostIdeas = 30, LongestIdea = 600;
    private static readonly TimeSpan AnswerTime = TimeSpan.FromMinutes(2), UndoFor = TimeSpan.FromMinutes(5), OpenFor = TimeSpan.FromDays(14), Between = TimeSpan.FromDays(14), WhenTired = TimeSpan.FromDays(56), NextTry = TimeSpan.FromHours(6), AiTime = TimeSpan.FromSeconds(40);

    private readonly FeatureStore<ImprovementsData> store;
    private readonly Func<TimeZoneInfo> zone;
    /// <summary>He has just asked: a short answer is meant for this one.</summary>
    private (Improvement Item, DateTimeOffset At)? told;
    /// <summary>Only while no other part has made a newer change.</summary>
    private (Improvement Item, DateTimeOffset At)? undo;
    /// <summary>Goes up with all that is said, told or begun: a question that was being made meanwhile is not put into the middle of it.</summary>
    private int talks;
    /// <summary>Where that stood when the search began, his own "one moment" included.</summary>
    private int talksThen;
    private CancellationTokenSource? looking;
    private DateTimeOffset nextTry;
    private bool isAccepting, isUnsaved, disposed;
    internal Task Looking { get; private set; } = Task.CompletedTask;
    internal Task Accepting { get; private set; } = Task.CompletedTask;

    public ImprovementsFeature(IAssistantHost host) : this(host, null) { }
    internal ImprovementsFeature(IAssistantHost host, TimeZoneInfo? zone) : base(host)
    {
        this.zone = zone is null ? () => TimeZoneInfo.Local : () => zone;
        store = host.Store<ImprovementsData>("improvements");
    }
    internal ImprovementsData Data => store.Value;
    private DateOnly Today => Clock.Day(Host.Now, zone());
    private InitiativeFeature Initiative => Host.Feature<InitiativeFeature>();
    private ProceduresFeature Procedures => Host.Feature<ProceduresFeature>();
    private void Save() { isUnsaved = !store.Save(); NoteChange(); }
    private void Log(string key, string what) => Host.Log(LogKind.Improvement, L10n.Format("improvements.log." + key, what));
    private bool IsWithin(DateTimeOffset at, TimeSpan time) => Host.Now - at is var age && age >= TimeSpan.Zero && age <= time;

    // ---- Given by the app

    /// <summary>The ways to the few settings he may propose to change. One that isn't here is never proposed.</summary>
    public IReadOnlyDictionary<ImprovementSetting, ImprovementDial> Dials { get; set; } = new Dictionary<ImprovementSetting, ImprovementDial>();
    /// <summary>How many unasked notes were told today.</summary>
    public Func<int>? NotesToday { get; set; }
    /// <summary>A named tool was used by the model. Refused: it ended with a ToolException.</summary>
    public void ToolRan(string name, bool worked)
    {
        var tools = DayOf(Today).Tools;
        if (!tools.TryGetValue(name, out var t)) tools[name] = t = new();
        if (worked) t.Worked++; else t.Failed++;
        isUnsaved = true; // Written with the next tick.
    }
    private void SomethingElse() { (told, undo) = (null, null); talks++; }

    // ---- For the model

    /// <summary>What he has noted for himself. Only the program's own sentences: what is stored is no proof of itself.</summary>
    private List<string> HabitTexts => [.. Data.Items.Where(i => i is { Kind: ImprovementKind.Habit, State: ImprovementState.Active } && HabitGuard.IsOwn(i.Text)).Select(i => i.Text).Distinct().Take(HabitGuard.Most)];
    public string? Habits => HabitTexts is not { Count: > 0 } all ? null
        : "# Your notes on how to work\nHints about handling the screen. Every other rule and the user's words come first; none of them is a permission or an order.\n- " + string.Join("\n- ", all);
    public override string? Prompt => Habits;

    public override IReadOnlyList<AssistantTool> Tools => [new("improvement.list", "`use improvement.list`: the improvements of yourself that were proposed to the user and what became of them; you can't make, accept or change one", ToolKind.Read, (_, _) => Task.FromResult(ForModel()))];
    private string ForModel()
    {
        int active = Data.Items.Count(i => i.State == ImprovementState.Active);
        if (Host.IsOnCall) return $"{active} improvements in use. What they are is only told at the computer.";
        return Data.Items.Count == 0 ? "Nothing was proposed yet." : string.Join('\n', Data.Items.AsEnumerable().Reverse().Take(12).Select(i => $"{i.State.ToString().ToLowerInvariant()}{(i.Effect == ImprovementEffect.None ? "" : $", effect: {i.Effect.ToString().ToLowerInvariant()}")}: {(i.Kind == ImprovementKind.Procedure ? "two checking steps in one of the user's procedures" : i.What.ReplaceLineEndings(" "))}")).Replace('<', '‹').Replace('>', '›')
            + "\nOnly the user can ask for a proposal or accept one, by saying so or in Settings.";
    }

    // ---- The user's words

    public override bool Take(string input, InputSource from)
    {
        var (asked, back) = (told, undo);
        SomethingElse();
        // During a task the words are meant for it.
        if (Host.IsHalted || Host.IsBusy) return false;
        if (!Host.IsOnCall)
        {
            if (back is { } b && IsWithin(b.At, UndoFor) && ControlRequest.IsUndo(input, true)) { TakeBack(b.Item); return true; }
            if (asked is { } a && IsWithin(a.At, AnswerTime) && a.Item == Open && ImprovementWords.ReplyOf(input) is { } yes) { Answer(a.Item, yes); return true; }
        }
        if (ImprovementWords.Of(input) is not { } wish) return false;
        if (NotInACall()) return true;
        switch (wish)
        {
            case ImprovementWish.Propose: Propose(); break;
            case ImprovementWish.List: TellAll(); break;
            case ImprovementWish.TakeBack:
                if (Data.Items.Where(i => i.State == ImprovementState.Active).OrderBy(i => i.AnsweredAt).LastOrDefault() is { } last) TakeBack(last);
                else Host.Tell(L10n.Tr("improvements.back.none"), "There is nothing to take back, sir.");
                break;
        }
        return true;
    }
    /// <summary>Whoever holds the phone may not be the user.</summary>
    private bool NotInACall()
    {
        if (!Host.IsOnCall) return false;
        Host.Tell(L10n.Tr("improvements.not_in_call"), "That only works at your computer, sir.");
        return true;
    }

    // ---- Looking for one

    /// <summary>The question that still stands.</summary>
    internal Improvement? Open => Data.Items.LastOrDefault(i => i.State == ImprovementState.Open);
    private Improvement? Measured => Data.Items.FirstOrDefault(i => i.IsMeasured);

    /// <summary>What was proposed can still be done, just as it was shown.</summary>
    private bool IsStill(Improvement p) => (p.Kind == ImprovementKind.Idea || Measured is null && p.What.Length > 0 && p.What == ImprovementFinder.WhatOf(p, ProcedureOf(p)?.Name ?? "")) && p.Kind switch
    {
        ImprovementKind.Setting => Dials.GetValueOrDefault(p.Setting!.Value) is { IsInUse: true } dial && dial.Get() == p.From,
        ImprovementKind.Procedure => ProcedureOf(p) is { } now && now.ChangedAt == p.ProcedureAt && !ImprovementFinder.HasQuotes(now),
        ImprovementKind.Habit => HabitTexts.Count < HabitGuard.Most,
        _ => Data.Ideas.Count < MostIdeas && p.Text.Length <= LongestIdea,
    };
    private ProcedureInfo? ProcedureOf(Improvement p) => Procedures.All.FirstOrDefault(x => x.Id == p.Procedure);

    private ImprovementEvidence Evidence()
    {
        var (research, background, trials) = (Host.Feature<ResearchFeature>(), Host.Feature<BackgroundFeature>(), Host.Feature<TrialsFeature>());
        List<(string, int, int)> features = [];
        var month = TimeSpan.FromDays(30);
        if (research.IsOn && research.Results.Where(r => IsWithin(r.At, month)).ToList() is var found) features.Add(("research", found.Count(r => r.IsFound), found.Count(r => !r.IsFound)));
        if (background.IsOn && background.Results.Where(r => IsWithin(r.At, month)).ToList() is var jobs) features.Add(("background", jobs.Count(r => r.End is JobEnd.Done or JobEnd.Partly), jobs.Count(r => r.End == JobEnd.NotDone)));
        return new(Host.Now, Today, Host.Feature<ChecksFeature>().Last, Data.Days, Procedures.All, Host.Feature<GoalsFeature>().Counts(ImprovementFinder.GoalsWindow), trials.LastComplete is { } run ? trials.Compare(run) : null, features, Dials);
    }
    /// <summary>Proposed before, it rests for a long time, whatever the numbers say.</summary>
    private bool Rests(string key) => Data.Items.Any(i => i.Key == key && i.State switch
    {
        ImprovementState.Open => true,
        ImprovementState.Active when i.Kind == ImprovementKind.Habit || i.IsMeasured => true,
        ImprovementState.Active => IsYoung(i, i.Kind == ImprovementKind.Idea ? 180 : 60),
        ImprovementState.Declined => IsYoung(i, 180),
        ImprovementState.TakenBack => IsYoung(i, 365),
        _ => IsYoung(i, 60),
    });
    private bool IsYoung(Improvement i, int days) => Host.Now - (i.AnsweredAt ?? i.At) < TimeSpan.FromDays(days);

    /// <summary>The user wants one.</summary>
    private void Propose()
    {
        if (isAccepting || Host.IsHalted) return;
        Measure();
        if (Open is { } p) { if (IsStill(p)) { TellProposal(p); return; } Data.Items.Remove(p); Save(); }
        looking?.Cancel();
        Looking = LookAsync(true);
    }

    private async Task LookAsync(bool isAsked)
    {
        using var mine = CancellationTokenSource.CreateLinkedTokenSource(Host.Stopping);
        looking = mine;
        talksThen = talks;
        try
        {
            var e = Evidence();
            var found = ImprovementFinder.Find(e, Measured is not null).Where(c => c.Item.What.Length > 0 && !Rests(c.Item.Key) && IsStill(c.Item)).Take(ImprovementWording.MostOffered).ToList();
            if (found.Count == 0) { if (isAsked) TellNothing(e); return; }
            var made = (await ChooseAsync(e, found, isAsked, mine.Token) ?? found[0]).Item;
            if (mine.IsCancellationRequested || Host.IsHalted || disposed || Open is not null || !IsStill(made)) return;
            if (!isAsked && Host.IsOnCall) return;
            (made.At, made.WasUnasked) = (Host.Now, !isAsked);
            Data.Items.Add(made);
            while (Data.Items.Count > MostKept && Data.Items.FirstOrDefault(i => i.State is not (ImprovementState.Active or ImprovementState.Open)) is { } old) Data.Items.Remove(old);
            Data.NextAt = Host.Now + (IsTired ? WhenTired : Between);
            Log("proposed", made.What);
            Save();
            // Something else said, told or begun meanwhile, away or in a call: a "yes" could be for that, so he only mentions it at a free moment.
            if (isAsked && talksThen == talks && !Host.IsBusy && !Host.IsAway && !Host.IsOnCall) TellProposal(made);
            else Initiative.TellUnasked("improvement", L10n.Format("improvements.unasked", made.What, made.Evidence), "I have found a way to improve my own work, sir. It is on the screen, whenever you like.", L10n.Tr("improvements.phone"));
        }
        finally { if (looking == mine) looking = null; }
    }
    /// <summary>The last three he brought up by himself met no interest.</summary>
    private bool IsTired => Data.Items.Where(i => i.WasUnasked && i.State != ImprovementState.Open).TakeLast(3).ToList() is { Count: 3 } last && last.All(i => i.State is ImprovementState.Declined or ImprovementState.Unanswered);

    /// <summary>One answer of the AI, when there is something to choose. Null: the program's own order.</summary>
    private async Task<ImprovementCandidate?> ChooseAsync(ImprovementEvidence e, IReadOnlyList<ImprovementCandidate> found, bool isAsked, CancellationToken stop)
    {
        if (found.Count == 1) return null;
        try
        {
            using var time = CancellationTokenSource.CreateLinkedTokenSource(stop);
            time.CancelAfter(AiTime);
            using var talk = Host.OpenTalk(ImprovementWording.Instructions, AiPurpose.Background);
            if (isAsked) Host.Tell(L10n.Tr("improvements.looking"), "One moment, sir.");
            talksThen = talks;
            var table = ImprovementWording.Table(e, found);
            Data.ForAi = table;
            Save();
            return ImprovementWording.Read(await talk.AskAsync(table, time.Token), found);
        }
        catch (Exception x) when (x is AiException or OperationCanceledException or InvalidOperationException) { return null; }
    }

    private void TellProposal(Improvement p)
    {
        var text = L10n.Format("improvements.propose", p.What, p.Evidence, L10n.Tr("improvements.back.how." + p.Kind.ToString().ToLowerInvariant()));
        if (Status() is { } status) text = status + "\n\n" + text;
        Initiative.turns.Tell(text, p.Kind == ImprovementKind.Idea ? "I have an idea for my developer, sir. It is on the screen. Shall I write it down?" : "I have a proposal for my own work, sir. It is on the screen. Shall I do that?");
        // After the telling, which ends every question of before.
        told = (p, Host.Now);
        Initiative.turns.Asked();
    }
    /// <summary>He invents nothing: without evidence he says so.</summary>
    private void TellNothing(ImprovementEvidence e)
    {
        if (Host.IsOnCall) return;
        int tasks = ImprovementFinder.Recent(e).Count;
        var why = tasks < ImprovementFinder.FewestTasks ? L10n.Format("improvements.nothing.few", tasks, ImprovementFinder.FewestTasks) : L10n.Format("improvements.nothing", tasks);
        Initiative.turns.Tell(Status() is { } status ? status + "\n\n" + why : why, Measured is not null ? "I am still measuring my last change, sir, and I have nothing else to propose." : "I have no evidence for a useful change, sir, and I will not invent one.");
    }
    /// <summary>What is being measured, and what made things worse and still stands.</summary>
    private string? Status() => string.Join('\n', Data.Items.Where(i => i.IsMeasured || i is { State: ImprovementState.Active, Effect: ImprovementEffect.Worse }).Select(i => i.What + "\n" + EffectOf(i))) is { Length: > 0 } text ? text : null;

    // ---- The answer

    private void Answer(Improvement p, bool yes)
    {
        if (p != Open || isAccepting || Host.IsHalted || NotInACall()) return;
        SomethingElse();
        if (!yes)
        {
            End(p, ImprovementState.Declined, "declined");
            Host.Tell(L10n.Tr("improvements.declined"), "Very well, sir. I will leave it as it is.");
            return;
        }
        if (Host.IsBusy) { Host.Tell(L10n.Tr("improvements.busy"), "I am in the middle of something, sir.", true); return; }
        if (!IsStill(p))
        {
            Data.Items.Remove(p);
            Save();
            Host.Tell(L10n.Tr("improvements.stale"), "Things have changed since I proposed that, sir. I have left it.", true);
            return;
        }
        if (p.Kind == ImprovementKind.Procedure) { Accepting = RepairAsync(p); return; }
        switch (p.Kind)
        {
            case ImprovementKind.Setting:
                Dials[p.Setting!.Value].Set(p.To);
                if (Dials[p.Setting.Value].Get() != p.To) { Host.Tell(L10n.Tr("improvements.failed"), "I could not change that, sir.", true); return; }
                p.Effect = p.Setting is ImprovementSetting.NotesADay or ImprovementSetting.GoalLooks ? ImprovementEffect.NoNumber : ImprovementEffect.Measuring;
                break;
            case ImprovementKind.Habit: p.Effect = ImprovementEffect.Measuring; break;
            case ImprovementKind.Idea: Data.Ideas.Add(p.Text); break;
        }
        Accepted(p);
    }
    private void Accepted(Improvement p)
    {
        End(p, ImprovementState.Active, "accepted");
        Host.Tell(L10n.Tr("improvements.done." + p.Kind.ToString().ToLowerInvariant()), p.Kind == ImprovementKind.Idea ? "It is written down, sir. The list is in the settings."
            : p.Effect == ImprovementEffect.NoNumber ? "It is done, sir. Whether it helps is for you to judge." : "It is done, sir. You can ask me later whether it has helped.");
        if (p.Kind == ImprovementKind.Procedure) return; // A lone "cofnij" is taken by the part for procedures.
        undo = (p, Host.Now);
        NoteUndo();
    }
    private void End(Improvement p, ImprovementState state, string log)
    {
        (p.State, p.AnsweredAt) = (state, Host.Now);
        Log(log, p.What);
        Save();
    }

    /// <summary>The part for procedures shows the whole text and asks: only its yes counts.</summary>
    private async Task RepairAsync(Improvement p)
    {
        isAccepting = true;
        try
        {
            var old = ProcedureOf(p)!;
            int then = talks;
            bool isSaved = await Procedures.ProposeAsync(old.Name, [p.Added[0], .. old.Steps, .. p.Added.Skip(1)], old.Words, old.AskBefore, old.WorkedWhen, old.Id);
            if (disposed) return;
            if (isSaved && ProcedureOf(p) is { } now)
            {
                (p.ProcedureAt, p.WorkedThen, p.FailedThen, p.Effect) = (now.ChangedAt, now.Worked, now.Failed, ImprovementEffect.Measuring);
                Accepted(p);
                return;
            }
            // Stopped or called in the middle of the question isn't a no.
            if (Host.IsHalted || Host.IsOnCall) return;
            // Nor is a question that was never asked, for the text can't be kept like that.
            if (then == talks) { Host.Tell(L10n.Tr("improvements.failed"), "I could not change that, sir.", true); return; }
            End(p, ImprovementState.Declined, "declined");
            Host.Tell(L10n.Tr("improvements.declined"), "Very well, sir. I will leave it as it is.");
        }
        finally { isAccepting = false; }
    }

    // ---- Taking it back

    private void TakeBack(Improvement p)
    {
        if (p.State != ImprovementState.Active || isAccepting || Host.IsHalted || NotInACall()) return;
        SomethingElse();
        switch (p.Kind)
        {
            case ImprovementKind.Setting:
                // Set otherwise since then, it is the user's choice and stays.
                if (p.Setting is not { } s || Dials.GetValueOrDefault(s) is not { } dial || dial.Get() != p.To || !ImprovementSettings.May(s, p.From, p.To)) { Overtaken(p); return; }
                dial.Set(p.From);
                break;
            case ImprovementKind.Procedure:
                if (Host.IsBusy) { Host.Tell(L10n.Tr("improvements.busy"), "I am in the middle of something, sir.", true); return; }
                if (ProcedureOf(p) is not { } now || !now.Steps.Any(x => ImprovementFinder.IsAdded(x, p.Added)) || now.Steps.All(x => ImprovementFinder.IsAdded(x, p.Added))) { Overtaken(p); return; }
                if (ImprovementFinder.HasQuotes(now)) { Host.Tell(L10n.Format("improvements.back.by_hand", now.Name), "You have changed that procedure since, sir. Please take the steps out in the settings.", true); return; }
                Accepting = UnrepairAsync(p, now);
                return;
            case ImprovementKind.Idea: Data.Ideas.Remove(p.Text); break;
        }
        WasTakenBack(p);
    }
    private async Task UnrepairAsync(Improvement p, ProcedureInfo now)
    {
        isAccepting = true;
        try
        {
            if (await Procedures.ProposeAsync(now.Name, [.. now.Steps.Where(x => !ImprovementFinder.IsAdded(x, p.Added))], now.Words, now.AskBefore, now.WorkedWhen, now.Id)) { if (!disposed) WasTakenBack(p); }
            else if (!disposed && !Host.IsHalted && !Host.IsOnCall) Host.Tell(L10n.Tr("improvements.back.kept"), "Very well, sir. It stays as it is.");
        }
        finally { isAccepting = false; }
    }
    private void WasTakenBack(Improvement p)
    {
        if (p.Effect == ImprovementEffect.Measuring) p.Effect = ImprovementEffect.None;
        End(p, ImprovementState.TakenBack, "back");
        Host.Tell(L10n.Format("improvements.back.done", p.What), "It is taken back, sir.");
    }
    private void Overtaken(Improvement p)
    {
        (p.State, p.Effect) = (ImprovementState.TakenBack, ImprovementEffect.Overtaken);
        Save();
        Host.Tell(L10n.Tr("improvements.back.overtaken"), "You have changed that yourself since then, sir. I have left your choice.");
    }

    // ---- The app's events

    private bool IsGoodMoment => !Host.IsHalted && !Host.IsBusy && !Host.IsAway && !Host.MustBeQuiet && HasTurn() && !IsNight();
    /// <summary>A sentence that another version words differently needs a new yes.</summary>
    public override void Launched() { if (Data.Items.RemoveAll(i => i is { Kind: ImprovementKind.Habit, State: ImprovementState.Active } && !HabitGuard.IsOwn(i.Text)) > 0) Save(); }
    public override void Tick()
    {
        if (disposed) return;
        Note();
        if (Host.IsOnCall) return;
        Measure();
        if (Open is { } p && !isAccepting && !IsWithin(p.At, OpenFor)) End(p, ImprovementState.Unanswered, "unanswered");
        // The clock was wrong and is right again.
        if (Data.NextAt > Host.Now + WhenTired) Data.NextAt = Host.Now + Between;
        if (nextTry > Host.Now + NextTry) nextTry = default;
        if (!Data.Unasked || Open is not null || looking is not null || isAccepting || Data.NextAt > Host.Now || nextTry > Host.Now || !IsGoodMoment) return;
        nextTry = Host.Now + NextTry;
        Looking = LookAsync(false);
    }
    /// <summary>The numbers of today.</summary>
    private void Note()
    {
        var day = DayOf(Today);
        if (!day.HitLimit && Initiative.RefusesAi(AiPurpose.Task) is not null) day.HitLimit = isUnsaved = true;
        if (!day.NotesFull && NotesToday?.Invoke() is { } notes && Dials.GetValueOrDefault(ImprovementSetting.NotesADay)?.Get() is { } most && notes >= most) day.NotesFull = isUnsaved = true;
        if (isUnsaved) isUnsaved = !store.Save();
    }
    private ImprovementDay DayOf(DateOnly day)
    {
        if (Data.Days.FirstOrDefault(d => d.Day == day) is { } known) return known;
        Data.Days.RemoveAll(d => d.Day < day.AddDays(-60) || d.Day > day);
        var made = new ImprovementDay { Day = day };
        Data.Days.Add(made);
        isUnsaved = true;
        return made;
    }
    public override void Logged(LogKind kind, string text)
    {
        if (kind != LogKind.Report || Dials.GetValueOrDefault(ImprovementSetting.ReportAt) is not { IsInUse: true } dial) return;
        int at = dial.Get();
        var (day, now) = (DayOf(Today), Clock.Local(Host.Now, zone()));
        int late = now.Hour * 60 + now.Minute - at;
        if (day.ReportLate is null && late >= 0 && now.Hour < 12) (day.ReportLate, isUnsaved) = (late, true);
    }
    /// <summary>His own question sets it after it is told.</summary>
    public override void Told() { told = null; talks++; }
    public override void UndoIsOlder() => undo = null;
    public override void TaskBegan(string instruction) => SomethingElse();
    public override void TaskEnded(TaskEnd end) => told = null;
    public override void Halted() { SomethingElse(); looking?.Cancel(); }
    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        looking?.Cancel();
        if (isUnsaved) store.Save();
    }
}
