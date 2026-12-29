namespace Hyperglide.Core;

/// <summary>Tells which step of a batch did what, from short readings between the steps, so a longer batch teaches as well as a single step.
/// A step counts only when the one before it had already shown its effect: otherwise a slow menu would be put down to the next click.</summary>
/// <param name="screen">The screen the model wrote the batch for: its ids are the ones in the steps.</param>
public sealed class StepWatch(InterfaceMemory memory, ScreenObservation screen)
{
    private AgentAction? last;
    /// <summary>The screen right before the last step. Null: not read.</summary>
    private ScreenObservation? before;
    private bool isClear;

    /// <summary>Whether a reading before this step would teach anything. What is known for sure isn't read again.</summary>
    public bool Needs(AgentAction next) => Counts(next) && last is not null && (memory.IsUnsure(last, screen) || memory.IsUnsure(next, screen));

    /// <param name="now">The reading taken right before the step. Null: none.</param>
    public void Starts(AgentAction next, ScreenObservation? now)
    {
        if (!Counts(next)) return;
        if (last is null) { (last, before, isClear) = (next, screen, true); return; }
        bool shown = before is not null && now is not null && InterfaceMemory.LooksDifferent(before, now);
        // There was little time: that nothing is to be seen yet says nothing.
        if (shown && isClear) memory.Learn(last, screen, before!, now!, isSettled: false);
        (last, before, isClear) = (next, now, shown);
    }

    /// <summary>The batch is over and the screen has come to rest.</summary>
    public void Ends(ScreenObservation after)
    {
        if (last is not null && before is not null && isClear) memory.Learn(last, screen, before, after, isSettled: true);
        last = null;
    }

    private static bool Counts(AgentAction a) => a.TouchesUI && a is not AgentAction.Move;
}
