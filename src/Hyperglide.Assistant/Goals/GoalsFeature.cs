using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Goals;

/// <summary>Goals and projects of the user, looked at once a week with one proposed next step. Only the user makes or changes a goal, and he never starts a step by himself.</summary>
public sealed partial class GoalsFeature : AssistantFeature
{
    internal const int Most = 50, MostNotes = 200, LongestName = 120, LongestText = 300, MostReminders = 20, Lines = 5;
    private static readonly TimeSpan UndoFor = TimeSpan.FromMinutes(5), AnswerTime = TimeSpan.FromMinutes(2), CountsKept = TimeSpan.FromDays(365);

    private readonly FeatureStore<GoalsData> store;
    private readonly Func<TimeZoneInfo> zone;
    /// <summary>Shared, so that a note and the look of the same moment don't cover each other.</summary>
    private Turns turns => Initiative.turns;
    private (string What, Action Back, DateTimeOffset At, bool IsNewest)? undo;
    /// <summary>He has just asked: a short answer is meant for him.</summary>
    private DateTimeOffset? told;
    /// <summary>The user last said something, or a task ended: a "yes" soon after may be meant for that.</summary>
    private DateTimeOffset? talked;
    /// <summary>The task that a yes began.</summary>
    private (string Instruction, string Goal)? begun;
    private bool disposed;

    public GoalsFeature(IAssistantHost host) : this(host, null) { }
    internal GoalsFeature(IAssistantHost host, TimeZoneInfo? zone) : base(host)
    {
        this.zone = zone is null ? () => TimeZoneInfo.Local : () => zone;
        store = host.Store<GoalsData>("goals");
    }
    internal GoalsData Data => store.Value;
    private DateOnly Today => Clock.Day(Host.Now, zone());
    private IEnumerable<Goal> Active => Data.Goals.Where(g => g.State == GoalState.Active);
    private Goal? ById(string id) => Data.Goals.FirstOrDefault(g => g.Id == id);
    private void Save() { store.Save(); NoteChange(); }
    private void Log(string key, string name) => Host.Log(LogKind.Goal, L10n.Format("goals.log." + key, name));

    // ---- For the other parts of the assistant

    /// <summary>For the morning report, on the day a goal's date is a week or a day away or has come, and when a step is due. Null: nothing today.</summary>
    public ReportPart? ForReport()
    {
        if (!Data.IsOn || Host.IsHalted || Host.IsOnCall) return null;
        var today = Today;
        List<string> lines = [];
        foreach (var g in GoalPlan.InOrder(Active, today))
        {
            if (g.Date is { } date && Left(date) is { } left) lines.Add($"• {L10n.Format("goals.report.goal", g.Name, left)}");
            foreach (var s in g.OpenSteps.Where(s => s.Due == today)) lines.Add($"• {L10n.Format("goals.report.step", s.Text, g.Name)}");
        }
        string? Left(DateOnly date) => (date.DayNumber - today.DayNumber) switch { 0 => L10n.Tr("goals.report.today"), 1 => L10n.Tr("goals.report.tomorrow"), 7 => L10n.Tr("goals.report.week"), _ => null };
        return lines.Count == 0 ? null : new(L10n.Tr("goals.report"), string.Join('\n', lines.Take(6)) + (lines.Count > 6 ? "\n" + L10n.Format("goals.more", lines.Count - 6) : ""),
            lines.Count == 1 ? "One of your goals needs a look today." : $"{Said.Count(lines.Count)} things about your goals need a look today." is var many ? char.ToUpperInvariant(many[0]) + many[1..] : null);
    }

    /// <summary>What there is, and what became of his proposals since then. At most a year back.</summary>
    public GoalCounts Counts(TimeSpan since)
    {
        int Of(GoalState state) => Data.Goals.Count(g => g.State == state);
        int Got(GoalAnswer answer) => Data.Answers.Count(a => a.Answer == answer && Host.Now - a.At <= since);
        return new(Of(GoalState.Active), Of(GoalState.Paused), Of(GoalState.Reached), Of(GoalState.Dropped), Got(GoalAnswer.Proposed), Got(GoalAnswer.Started), Got(GoalAnswer.Reminded), Got(GoalAnswer.Declined), Got(GoalAnswer.Unanswered));
    }
    private void Count(GoalAnswer answer)
    {
        Data.Answers.RemoveAll(a => Host.Now - a.At > CountsKept);
        Data.Answers.Add(new(Host.Now, answer));
    }

    // ---- Changes. Only by the user's words, by the card, or by a tool after a question

    private void MayUndo(string what, Action back) { undo = (what, back, Host.Now, true); NoteUndo(); }
    public override void UndoIsOlder() { if (undo is { } u) undo = u with { IsNewest = false }; }
    private void Undo()
    {
        if (undo is not { } u) return;
        undo = null;
        u.Back();
        Log("undone", u.What);
        Save();
    }
    private void Change(Goal goal, string log, Action change)
    {
        var before = goal.Copy();
        change();
        // The step was proposed for how things stood; it may be the very one that is done now.
        if (Data.Open?.Goal == goal.Id) Data.Open = null;
        MayUndo(goal.Name, () => goal.Restore(before));
        Log(log, goal.Name);
        Save();
    }

    /// <summary>Why it can't be kept, as a key of the texts. Null: it can.</summary>
    private static string? Wrong(string text, int longest) => text.Length > longest ? "goals.wrong.long" : GoalWords.HoldsSecret(text) ? "goals.wrong.secret" : null;
    private string? WrongGoal(string name, string why, Goal? self = null) => name.Length == 0 ? "goals.wrong.empty" : Wrong(name, LongestName) ?? Wrong(why, LongestText)
        ?? (Data.Goals.Any(g => g != self && g.State is GoalState.Active or GoalState.Paused && GoalWords.IsSame(g.Name, name) && FlatText.Of(g.Name) == FlatText.Of(name)) ? "goals.wrong.known" : self is null && Data.Goals.Count >= Most ? "goals.wrong.full" : null);
    private static string? WrongText(string text) => text.Length == 0 ? "goals.wrong.empty" : Wrong(text, LongestText);

    private Goal Put(GoalWish.Add wish)
    {
        var goal = new Goal { Name = wish.Name, Why = wish.Why, Date = wish.Date, MadeAt = Host.Now, MovedAt = Host.Now };
        Data.Goals.Add(goal);
        MayUndo(goal.Name, () => Data.Goals.Remove(goal));
        Log("added", goal.Name);
        Save();
        return goal;
    }
    /// <summary>What the user did. The step it was goes with it.</summary>
    private GoalStep? Report(Goal goal, string text)
    {
        var step = goal.OpenSteps.Where(s => GoalWords.IsOf(s.Text, text)).ToList() is [var only] ? only : null;
        Change(goal, "moved", () =>
        {
            goal.Notes.Add(new(Host.Now, text));
            if (goal.Notes.Count > MostNotes) goal.Notes.RemoveAt(0);
            if (step is not null) goal.Steps[goal.Steps.IndexOf(step)] = step with { DoneAt = Host.Now };
            Moved(goal);
        });
        return step;
    }
    private void AddStep(Goal goal, string text, DateOnly? due) => Change(goal, "moved", () =>
    {
        goal.Steps.Add(new(text, due, Host.Now));
        if (goal.Steps.Count > MostNotes) goal.Steps.Remove(goal.Steps.FirstOrDefault(s => s.DoneAt is not null) ?? goal.Steps[0]);
        Moved(goal);
    });
    private void EndStep(Goal goal, GoalStep step, bool isDone) => Change(goal, "moved", () =>
    {
        if (goal.Steps.IndexOf(step) is >= 0 and var at) if (isDone) goal.Steps[at] = step with { DoneAt = Host.Now }; else goal.Steps.RemoveAt(at);
        if (isDone) Moved(goal);
    });
    private void Moved(Goal goal) { goal.MovedAt = Host.Now; goal.Ignored = 0; }
    private void Turn(Goal goal, GoalState state) => Change(goal, "state." + state.ToString().ToLowerInvariant(), () =>
    {
        goal.State = state;
        if (state == GoalState.Active) Moved(goal);
    });
    private async Task RemoveAsync(Goal goal)
    {
        if (!await Host.ConfirmAsync(L10n.Format("goals.ask.remove", goal.Name)) || Host.IsHalted || Host.IsOnCall || disposed) return;
        int at = Data.Goals.IndexOf(goal);
        if (at < 0) return;
        Data.Goals.RemoveAt(at);
        MayUndo(goal.Name, () => Data.Goals.Insert(Math.Min(at, Data.Goals.Count), goal));
        Log("removed", goal.Name);
        Save();
        Host.Tell(L10n.Format("goals.removed", goal.Name), "The goal is removed, sir.");
    }
    internal Task Removing { get; private set; } = Task.CompletedTask;

    // ---- The user's words

    public override bool Take(string input, InputSource from)
    {
        // During a task the words are meant for it; the model has tools that ask.
        if (!Data.IsOn || Host.IsHalted || Host.IsBusy) return false;
        var asked = told;
        told = null;
        talked = Host.Now;
        if (undo is { } u)
        {
            if (u.IsNewest && IsWithin(u.At, UndoFor) && ControlRequest.IsUndo(input, true))
            {
                if (NotInACall()) return true;
                Undo();
                Host.Tell(L10n.Format("goals.undone", u.What), "Undone, sir.");
                return true;
            }
            undo = u with { IsNewest = false };
        }
        if (asked is { } at && IsWithin(at, AnswerTime) && !Host.IsOnCall && Open is { } open && GoalWords.ReplyOf(input, Host.Now, zone()) is { } reply) { Answer(open, reply.Reply, reply.At); return true; }
        return GoalWords.Of(input, Host.Now, zone()) is { } wish && Do(wish);
    }
    private bool IsWithin(DateTimeOffset at, TimeSpan time) => Host.Now - at is var age && age >= TimeSpan.Zero && age <= time;
    /// <summary>Whoever holds the phone may not be the user.</summary>
    private bool NotInACall()
    {
        if (!Host.IsOnCall) return false;
        Host.Tell(L10n.Tr("goals.not_in_call"), "That only works at your computer, sir.");
        return true;
    }
    private void Fail(string key, params object[] a) => Host.Tell(L10n.Format(key, a), key == "goals.wrong.secret" ? "I keep no secrets among your goals, sir." : "I could not do that, sir. The reason is on the screen.", true);

    /// <summary>False: no goal of that name, so the words are the assistant's.</summary>
    private bool Do(GoalWish wish)
    {
        // What a goal is called tells nobody in a call that there is one.
        if (Host.IsOnCall && wish is GoalWish.Note or GoalWish.Step or GoalWish.Turn or GoalWish.Remove or GoalWish.Next) return false;
        if (NotInACall()) return true;
        switch (wish)
        {
            case GoalWish.Add add:
                add = add with { Name = GoalWords.Clean(add.Name), Why = GoalWords.Clean(add.Why) };
                if (WrongGoal(add.Name, add.Why) is { } wrong) { Fail(wrong, LongestName); return true; }
                Put(add);
                Host.Tell(L10n.Format("goals.added", Described(add)), "Very well, sir. I have noted your goal.");
                return true;
            case GoalWish.Look: Look(null); return true;
            case GoalWish.List: TellAll(); return true;
            case GoalWish.Switch s:
                SetLooks(s.IsOn);
                Host.Tell(s.IsOn ? L10n.Format("goals.look.on", When(Data.Day, Data.At)) : L10n.Tr("goals.look.off"), s.IsOn ? "Very well, sir. I will look at your goals once a week." : "Very well, sir. No more weekly looks at your goals.");
                return true;
            case GoalWish.Plan p:
                var hour = p.At ?? Data.At;
                if (IsAtNight(p.Day, hour)) { Fail("goals.look.night"); return true; }
                SetPlan(p.Day, hour);
                Host.Tell(L10n.Format("goals.look.on", When(p.Day, hour)), $"Very well, sir. I will look at your goals every {p.Day} at {Said.Time(hour)}.");
                return true;
            case GoalWish.Next n: return One(GoalWords.Find(n.Goal, Active), Look);
            case GoalWish.Note n:
                return One(Meant(n.Goal, g => g.State == GoalState.Active, n.IsSure), g =>
                {
                    var text = GoalWords.Clean(n.Text);
                    if (WrongText(text) is { } no) { Fail(no, LongestText); return; }
                    var step = Report(g, text);
                    Host.Tell(L10n.Format("goals.noted", g.Name, text) + (step is null ? "" : " " + L10n.Format("goals.noted.step", step.Text)), "Well done, sir. I have noted it.");
                });
            case GoalWish.Step s:
                return One(Meant(s.Goal, g => g.State == GoalState.Active), g =>
                {
                    var text = GoalWords.Clean(s.Text);
                    if (WrongText(text) is { } no) { Fail(no, LongestText); return; }
                    AddStep(g, text, s.Due);
                    Host.Tell(L10n.Format("goals.step.added", g.Name, text + (s.Due is { } due ? $" ({L10n.Format("goals.due", Written(due))})" : "")), "Very well, sir. The step is noted.");
                });
            case GoalWish.Turn t:
                return One(Meant(t.Goal, g => g.State != t.State), g =>
                {
                    if (g.State == t.State) { Host.Tell(L10n.Format("goals.state.same", g.Name, StateOf(g)), "It is so already, sir."); return; }
                    Turn(g, t.State);
                    Host.Tell(L10n.Format("goals.state.changed", g.Name, StateOf(g)), t.State switch { GoalState.Reached => "Congratulations, sir. That goal is reached.", GoalState.Paused => "Very well, sir. That goal is paused.", GoalState.Dropped => "Very well, sir. That goal is dropped.", _ => "Very well, sir. That goal is active again." });
                });
            case GoalWish.Remove r: return One(GoalWords.Find(r.Goal, Data.Goals), g => Removing = RemoveAsync(g));
        }
        return false;
    }
    /// <summary>Of several, those the words make sense for.</summary>
    private List<Goal> Meant(string words, Func<Goal, bool> fits, bool isSure = true) => GoalWords.Find(words, Data.Goals, isSure) is var all && all.Where(fits).ToList() is { Count: > 0 } some ? some : all;
    private bool One(List<Goal> found, Action<Goal> act)
    {
        if (found.Count == 0) return false;
        if (found.Count == 1) act(found[0]);
        else Host.Tell(L10n.Tr("goals.which") + "\n" + string.Join('\n', found.Take(8).Select(g => "• " + g.Name)), "Which goal do you mean, sir? They are on the screen.", true);
        return true;
    }

    // ---- Texts

    private static string Written(DateOnly day) => day.ToString(L10n.Language == "pl" ? "d MMMM yyyy" : "MMMM d, yyyy", L10n.Culture);
    private static string When(DayOfWeek day, TimeOnly at) => $"{L10n.Culture.DateTimeFormat.GetDayName(day)}, {Said.Written(at)}";
    private static string StateOf(Goal g) => L10n.Tr("goals.state." + g.State.ToString().ToLowerInvariant());
    private static string Described(GoalWish.Add g) => L10n.Format("goals.quoted", g.Name) + (g.Date is { } d ? $", {L10n.Format("goals.date", Written(d))}" : "") + (g.Why.Length > 0 ? $"\n{L10n.Format("goals.why", g.Why)}" : "");

    private void TellAll()
    {
        var all = GoalPlan.InOrder(Active, Today).Concat(Data.Goals.Where(g => g.State == GoalState.Paused)).ToList();
        if (all.Count == 0) { Host.Tell(L10n.Tr("goals.none"), "You have no goals noted, sir."); return; }
        var lines = all.Take(12).Select(g => "• " + g.Name + (Detail(g) is { Length: > 0 } detail ? " – " + detail : ""));
        Host.Tell(L10n.Tr("goals.list") + "\n" + string.Join('\n', lines) + (all.Count > 12 ? "\n" + L10n.Format("goals.more", all.Count - 12) : ""), $"You have {Said.Count(all.Count, "goal")}, sir. {(all.Count == 1 ? "It is" : "They are")} on the screen.");
    }
    private static string Detail(Goal g) => string.Join(", ", new[] { g.State == GoalState.Active ? "" : StateOf(g), g.Date is { } d ? L10n.Format("goals.date", Written(d)) : "", g.OpenSteps.FirstOrDefault() is { } s ? L10n.Format("goals.next", s.Text) : "" }.Where(t => t.Length > 0));

    // ---- The app's events

    public override void Halted() { told = null; approved = null; begun = null; }
    public override void TaskBegan(string instruction)
    {
        told = null;
        UndoIsOlder();
        if (begun?.Instruction != instruction) begun = null;
    }
    public override void TaskEnded(TaskEnd end) => (begun, approved, told, talked) = (null, null, null, Host.Now);
    /// <summary>His own question sets it after it is told.</summary>
    public override void Told() => told = null;
    public override bool IsAgreed(string instruction) => begun?.Instruction == instruction;
    /// <summary>What another part tells or asks right now must be seen first, and a "yes" after it is no answer to him.</summary>
    public override void Logged(LogKind kind, string text)
    {
        if (kind is LogKind.Schedule or LogKind.Report or LogKind.Question or LogKind.Command or LogKind.Memory or LogKind.Notice or LogKind.Phone or LogKind.Care or LogKind.LongTask) told = null;
        if (kind == LogKind.Question) turns.Taken(); // The schedule and the report take their turn themselves.
    }
    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        looking?.Cancel();
    }
}
