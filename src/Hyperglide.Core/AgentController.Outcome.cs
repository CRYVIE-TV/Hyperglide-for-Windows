namespace Hyperglide.Core;

// What came of a task: the model says so, and the program lets it stand only as far as it can.
public sealed partial class AgentController
{
    /// <summary>How the last task ended; set before the phase tells of the end. Null: none has ended, or TakeOutcome was called since.</summary>
    public TaskOutcome? LastOutcome { get; private set; }
    /// <summary>LastOutcome, once.</summary>
    public TaskOutcome? TakeOutcome() { var o = LastOutcome; LastOutcome = null; return o; }
    /// <summary>What still speaks against a `done`, in English for the model (open steps of a plan). Asked at most once in a task; null: nothing.</summary>
    public Func<string?>? OpenWork { get; set; }

    /// <summary>The one turn a task may cost for looking at its result has been used.</summary>
    private bool lookedAgain;
    /// <summary>The last step that was to change something, when it failed or never ran and none has worked since.</summary>
    private Failure? badStep;
    private int taskTurns;
    /// <summary>How many commands changed the screen in this task.</summary>
    private int changes;
    private TaskWork work;

    private void ResetOutcome()
    {
        (lookedAgain, badStep, taskTurns, changes, work) = (false, null, 0, 0, TaskWork.Answer);
        LastOutcome = null;
    }

    /// <summary>Pointing and scrolling leave everything as it was.</summary>
    private static bool ChangesScreen(AgentAction action) => action.TouchesUI && action is not (AgentAction.Move or AgentAction.Scroll);

    private bool IsChange(AgentAction action) => ChangesScreen(action) || action is AgentAction.SendMail || action is AgentAction.Use { Tool: var tool } && !IsNote(tool) && !OnlyReads(tool);

    private void NoteWork(AgentAction action)
    {
        var kind = action switch
        {
            AgentAction.Open => TaskWork.Open,
            _ when ChangesScreen(action) => TaskWork.Screen,
            AgentAction.Use { Tool: var tool } when !IsNote(tool) => TaskWork.Tools,
            _ when action.IsMail => TaskWork.Mail,
            _ => TaskWork.Answer,
        };
        if (kind > work) work = kind;
        if (ChangesScreen(action)) changes++;
    }

    /// <summary>The task ends with this. What the user hasn't been told in another way is told now.</summary>
    private void Over(TaskOutcome outcome)
    {
        LastOutcome = outcome with { Work = work, AppId = work >= TaskWork.Screen ? screenForGate?.AppId : null, Turns = taskTurns, LookedAgain = lookedAgain };
        if (outcome.Cause is OutcomeCause.Model or OutcomeCause.StepFailed or OutcomeCause.NotSeen) ui.AgentOutcome(LastOutcome);
    }

    /// <summary>The model ended the task: with a claim, or by just answering (null).</summary>
    private void FinishAsClaimed(AgentAction.Done? claim)
    {
        if (claim is { Outcome: OutcomeKind.Failed or OutcomeKind.Unsure }) FinishTask(new(claim.Outcome, OutcomeCause.Model, claim.Note));
        else if (badStep is { } bad) FinishTask(new(OutcomeKind.Unsure, OutcomeCause.StepFailed, $"{bad.Command}: {bad.Error}"));
        else FinishTask(new(OutcomeKind.Done));
    }

    /// <summary>What to tell the model instead of taking its `done`, once in a task: the screen after its last change is one it never saw, or its own plan has open steps.</summary>
    /// <returns>Lines short enough for the screen block, which cuts each at 200 characters. Empty: nothing speaks against it.</returns>
    private List<string> NotYet(bool unseen, AgentAction.Done claim)
    {
        var lines = new List<string>();
        if (lookedAgain) return lines;
        if (unseen) lines.AddRange(["You ended the task before you saw the screen after your last change. Compare it with what was asked: if all of it is there, reply with done alone and don't repeat your say.", IfNot]);
        if (claim.Outcome == OutcomeKind.Done && OpenWork?.Invoke() is { } open) lines.Add(open);
        lookedAgain = lines.Count > 0;
        return lines;
    }
    private const string IfNot = "If not, do what is missing, or end with done failed \"what is missing\" or done unsure \"what you can't check\". Don't repeat a send or submit that may have worked.";

    /// <summary>The whole task was to open one thing, and the program sees that it is there: no need for the model to look too.</summary>
    private bool IsLoneOpen(TurnState finished) => changes == 1 && finished.UIActions is [AgentAction.Open];
    private static bool ShowsOpened(TurnState finished, int? before, ScreenObservation now) =>
        DoneCheck.IsAppName(((AgentAction.Open)finished.UIActions[0]).What) ? now.AppName.Length > 0 : ScreenFingerprint.Of(now) is { } after && before is not null && after != before;
}
