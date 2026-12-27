using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Goals;

// The look at the goals: once a week, or when asked for. What moved, and one question about one goal.
public sealed partial class GoalsFeature
{
    /// <summary>A look that found no good moment for so long is left out; the next one is never nearer than Gap to the last.</summary>
    private static readonly TimeSpan LookKept = TimeSpan.FromDays(3), Silence = TimeSpan.FromMinutes(1), AiTime = TimeSpan.FromSeconds(40);
    private const int Gap = 4, Week = 7;
    private CancellationTokenSource? looking;
    /// <summary>Worded already, but the user had just gone: the AI is not asked again for it.</summary>
    private (DateOnly Look, GoalProposal? Made, DateTimeOffset Moved)? ready;
    internal Task Looking { get; private set; } = Task.CompletedTask;

    private InitiativeFeature Initiative => Host.Feature<InitiativeFeature>();
    private bool IsAtNight(DayOfWeek day, TimeOnly at) => Initiative.Settings.IsNight(Today.AddDays(((int)day - (int)Today.DayOfWeek + 7) % 7).ToDateTime(at));
    private bool IsGoodMoment => turns.IsAtHand && !Initiative.IsNight && !(talked is { } at && IsWithin(at, Silence));
    /// <summary>The question that still stands.</summary>
    private GoalProposal? Open => Data.Open is { } p && ById(p.Goal) is { State: GoalState.Active } ? p : null;

    internal void SetLooks(bool on) { (Data.Looks, Data.SetAt) = (on, Host.Now); Save(); }
    private void SetPlan(DayOfWeek day, TimeOnly at) { (Data.Day, Data.At, Data.Looks, Data.SetAt) = (day, at, true, Host.Now); Save(); }

    public override void Tick()
    {
        if (!Data.IsOn || Host.IsHalted || disposed) return;
        RemindOfDue();
        if (looking is not null || !Data.Looks || Host.IsOnCall || Due() is not { } day || !IsGoodMoment) return;
        Settle(day);
        Begin(null, day);
    }

    /// <summary>The day of the look that should have come by now.</summary>
    private DateOnly? Due()
    {
        var (now, z) = (Host.Now, zone());
        var today = Clock.Day(now, z);
        // The clock was wrong and is right again: a day that is far off can't have been looked at.
        if (Data.LookedFor > today.AddDays(Week) || Data.LookedOn > today.AddDays(Week)) (Data.LookedFor, Data.LookedOn) = (null, null);
        if (Data.SetAt > now) Data.SetAt = now;
        for (var day = today; day > today.AddDays(-Week); day = day.AddDays(-1))
        {
            if (day.DayOfWeek != Data.Day || Clock.At(day, Data.At, z) is var at && at > now) continue;
            return now - at <= LookKept && at >= Data.SetAt && !(Data.LookedFor > day.AddDays(-Week)) && !(Data.LookedOn is { } last && day.DayNumber - last.DayNumber < Gap) && Active.Any(g => g.MadeAt < at) ? day : null;
        }
        return null;
    }

    /// <summary>A question of an earlier look that got no answer.</summary>
    private void Settle(DateOnly day)
    {
        if (Data.Open is not { Look: { } asked } p || asked >= day) return;
        if (!p.IsPause && Open is not null) { Count(GoalAnswer.Unanswered); ById(p.Goal)!.Ignored++; }
        Data.Open = null;
        Save();
    }

    private void Look(Goal? about) => Begin(about, null);
    private void Begin(Goal? about, DateOnly? look)
    {
        looking?.Cancel();
        var mine = looking = CancellationTokenSource.CreateLinkedTokenSource(Host.Stopping);
        Looking = LookAsync(about, look, mine);
    }

    /// <param name="look">The day of the weekly look. Null: the user has asked.</param>
    private async Task LookAsync(Goal? about, DateOnly? look, CancellationTokenSource mine)
    {
        try
        {
            var stop = mine.Token;
            if (about is not null) about.Ignored = 0; // They care about it.
            var (made, moved) = ready is { } r && r.Look == look && IsStill(r.Made, r.Moved) ? (r.Made, r.Moved) : await ProposeAsync(about, look, stop);
            if (stop.IsCancellationRequested || Host.IsHalted || !Data.IsOn || disposed) return;
            if (!IsStill(made, moved)) { if (look is not null) return; made = null; }
            if (look is null ? !turns.IsHere : !Data.Looks || Due() != look || !IsGoodMoment) { ready = look is { } day ? (day, made, moved) : null; return; }
            ready = null;
            // Written down before it is told: it must never come twice.
            if ((look ?? Due()) is { } done) (Data.LookedFor, Data.LookedOn) = (done, Today);
            if (made is not null && made != Data.Open)
            {
                if (made.IsPause) ById(made.Goal)!.WasAskedToPause = true; else if (made.Text != Data.Open?.Text) Count(GoalAnswer.Proposed);
                Data.Open = made;
            }
            Save();
            Tell(about, made);
        }
        finally { if (looking == mine) looking = null; mine.Dispose(); }
    }
    private bool IsStill(GoalProposal? made, DateTimeOffset moved) => made is null || ById(made.Goal) is { State: GoalState.Active } g && g.MovedAt == moved;

    private async Task<(GoalProposal?, DateTimeOffset)> ProposeAsync(Goal? about, DateOnly? look, CancellationToken stop)
    {
        if (look is not null && Active.FirstOrDefault(g => g.Ignored >= GoalPlan.Patience && !g.WasAskedToPause) is { } tired)
            return (new() { Goal = tired.Id, Text = L10n.Tr("goals.pause.question"), IsPause = true, Look = look, At = Host.Now }, tired.MovedAt);
        // Asked again, he has the same answer, and it costs nothing.
        if (Open is { } open && (about is null || about.Id == open.Goal && !open.IsPause))
            return (look is null ? open : new() { Goal = open.Goal, Text = open.Text, CanDo = open.CanDo, Look = look, At = Host.Now }, ById(open.Goal)!.MovedAt);
        if ((about ?? GoalPlan.Choose(Active, Today)) is not { } goal) return (null, default);
        var moved = goal.MovedAt;
        var (text, canDo) = await WordAsync(goal, stop) ?? GoalPlan.Rule(goal);
        return (new() { Goal = goal.Id, Text = text, CanDo = canDo, Look = look, At = Host.Now }, moved);
    }
    /// <summary>One answer of the AI, which gets nothing but this goal. Null: there is none, or it is of no use.</summary>
    private async Task<(string, bool)?> WordAsync(Goal goal, CancellationToken stop)
    {
        try
        {
            using var time = CancellationTokenSource.CreateLinkedTokenSource(stop);
            time.CancelAfter(AiTime);
            using var talk = Host.OpenTalk(GoalPlan.Instructions, AiPurpose.Background);
            return GoalPlan.Read(await talk.AskAsync(GoalPlan.About(goal, Today, zone()), time.Token));
        }
        catch (Exception e) when (e is AiException or OperationCanceledException or InvalidOperationException) { return null; }
    }

    private void Tell(Goal? about, GoalProposal? made)
    {
        var goals = about is not null ? [about] : GoalPlan.InOrder(Active, Today).ToList();
        if (goals.Count == 0) { turns.Tell(L10n.Tr(Data.Goals.Any(g => g.State == GoalState.Paused) ? "goals.none.active" : "goals.none"), "You have no active goals, sir."); return; }
        // The one the question is about is always among those told.
        if (made is not null) goals = [.. goals.OrderBy(g => g.Id == made.Goal ? 0 : 1)];
        var text = L10n.Tr("goals.look") + "\n" + string.Join('\n', goals.Take(Lines).Select(Line)) + (goals.Count > Lines ? "\n" + L10n.Format("goals.more", goals.Count - Lines) : "");
        var aloud = about is null ? $"Here is a look at your {(goals.Count == 1 ? "goal" : "goals")}, sir." : "Here is where that goal stands, sir.";
        if (made is not null)
        {
            var name = ById(made.Goal)!.Name;
            text += "\n\n" + (made.IsPause ? L10n.Format("goals.pause.ask", name) : L10n.Format("goals.propose", name, made.Text) + "\n" + L10n.Tr(made.CanDo ? "goals.propose.do" : "goals.propose.remind"));
            aloud += made.IsPause ? $" {(goals.Count == 1 ? "It" : "One of them")} has been waiting for a while. Shall I pause it?" : " I have a suggestion for the next step. " + (made.CanDo ? "Shall I do it, or remind you?" : "Shall I remind you of it?");
        }
        turns.Tell(text, aloud);
        // In the middle of a task a "yes" is for the task; the question waits on the card.
        if (made is not null && !Host.IsBusy) { told = Host.Now; turns.Asked(); }
    }
    private string Line(Goal g)
    {
        var (now, today) = (Host.Now, Today);
        bool IsNew(DateTimeOffset at) => today.DayNumber - Clock.Day(at, zone()).DayNumber < Week;
        var moves = g.Notes.Where(n => IsNew(n.At)).Select(n => (n.At, n.Text)).Concat(g.Steps.Where(s => s.DoneAt is { } done && IsNew(done) && g.Notes.All(n => n.At != done)).Select(s => (At: s.DoneAt!.Value, s.Text))).OrderByDescending(m => m.At).Select(m => m.Text.TruncatedForDisplay(80)).ToList();
        var state = moves.Count > 0 ? L10n.Format("goals.line.moved", string.Join("; ", moves.Take(3)) + (moves.Count > 3 ? " …" : "")) : IsNew(g.MadeAt) ? L10n.Tr("goals.line.new")
            : IsNew(g.MovedAt) ? L10n.Tr("goals.line.planned") : L10n.Format("goals.line.still", today.DayNumber - Clock.Day(g.MovedAt, zone()).DayNumber);
        return $"• {g.Name}{(g.Date is { } d ? $" ({L10n.Format(d < today ? "goals.date.over" : "goals.date", Written(d))})" : "")}: {state}";
    }

    // ---- The answer

    /// <param name="at">When to remind. Null: tomorrow, at the hour of the look.</param>
    private void Answer(GoalProposal p, GoalReply reply, DateTimeOffset? at = null)
    {
        if (p != Open || ById(p.Goal) is not { } goal || Host.IsHalted || NotInACall()) return;
        told = null;
        if (p.IsPause)
        {
            Data.Open = null;
            if (reply == GoalReply.Yes) { Turn(goal, GoalState.Paused); Host.Tell(L10n.Format("goals.state.changed", goal.Name, StateOf(goal)), "Very well, sir. That goal is paused."); }
            else { Save(); Host.Tell(L10n.Format("goals.pause.kept", goal.Name), "Very well, sir. I will leave it as it is."); }
        }
        else if (reply == GoalReply.No)
        {
            Data.Open = null;
            (goal.NotBefore, goal.Declined) = ((p.Look ?? Today).AddDays(Week), p.Text);
            if (p.Look is not null) goal.Ignored++;
            Count(GoalAnswer.Declined);
            Save();
            Host.Tell(L10n.Tr("goals.declined"), "Very well, sir. Not this week.");
        }
        else if (reply == GoalReply.Remind || !p.CanDo) Remind(goal, p, at ?? Clock.At(Today.AddDays(1), Data.At, zone()));
        else Start(goal, p);
    }
    private void Start(Goal goal, GoalProposal p)
    {
        // Before it begins: the same yes must never start it twice.
        Data.Open = null;
        begun = (p.Text, goal.Id);
        if (!Host.StartTask(p.Text))
        {
            (Data.Open, begun) = (p, null);
            Host.Tell(L10n.Tr("goals.cannot"), "I can not begin that right now, sir.", true);
            return;
        }
        goal.Ignored = 0;
        Count(GoalAnswer.Started);
        Log("started", goal.Name);
        Save();
    }

    // ---- Reminders

    private void Remind(Goal goal, GoalProposal p, DateTimeOffset at)
    {
        if (Data.Reminders.Count >= MostReminders) Data.Reminders.RemoveAt(0);
        Data.Reminders.Add(new() { Goal = goal.Id, Text = p.Text, At = at });
        Data.Open = null;
        goal.Ignored = 0;
        Count(GoalAnswer.Reminded);
        Log("reminder", goal.Name);
        Save();
        Host.Tell(L10n.Format("goals.remind.set", Said.Written(at, Host.Now, zone())), $"Very well, sir. I will remind you {Said.At(at, Host.Now, zone())}.");
    }
    private void RemindOfDue()
    {
        if (Data.Reminders.Count == 0 || Data.Reminders.Where(r => r.At <= Host.Now).ToList() is not { Count: > 0 } due) return;
        foreach (var r in due)
        {
            // A goal that was paused, reached or removed meanwhile needs none.
            if (ById(r.Goal) is { State: GoalState.Active } goal) Initiative.TellUnasked($"goal {goal.Id} {r.At.UtcTicks}", L10n.Format("goals.reminder", goal.Name, r.Text), "Here is a reminder about one of your goals, sir. It is on the screen.", L10n.Tr("goals.reminder.phone"), true); // At an hour the user agreed to: neither the night nor the day's number of notes may hold it back.
            Data.Reminders.Remove(r);
        }
        Save();
    }
}
