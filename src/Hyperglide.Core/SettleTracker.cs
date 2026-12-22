namespace Hyperglide.Core;

/// <param name="RecheckWaits">Waits before each look again while the screen still matches; the last one repeats. Empty: never.</param>
/// <param name="Quiet">After a change first seen on a look again, wait this long and look once more, until two looks in a row match.
/// Null: finish at the first change.</param>
/// <param name="Cap">No look starts later than this after the batch ended.</param>
public sealed record SettlePlan(IReadOnlyList<TimeSpan> RecheckWaits, TimeSpan? Quiet, TimeSpan Cap);

/// <summary>Changed: the screen showed a change (or the goal was met). Unknown: the screens can't be compared.</summary>
public enum SettleOutcome { Changed, Unchanged, Unknown }

/// <summary>Wait: sleep this long, read the screen and Record it. Outcome: use the last read. Exactly one is set.</summary>
public readonly record struct SettleStep(TimeSpan? Wait, SettleOutcome? Outcome)
{
    public static SettleStep After(TimeSpan wait) => new(wait, null);
    public static SettleStep Finish(SettleOutcome outcome) => new(null, outcome);
}

/// <summary>When to read the screen again after a batch of commands, until it shows their effect. The agent loop takes its first
/// look a short fixed delay after the batch, so an app that reacts at once costs nothing extra. Only when that look still matches
/// the screen the batch acted on does it look again, on a growing schedule, until the first change or the cap. A change first seen
/// on such a late look usually means a slow app in the middle of updating, so it then waits for two matching reads in a row. Pure:
/// the caller does the reading and sleeping.</summary>
/// <param name="baseline">The fingerprint of the screen the batch acted on.</param>
public sealed class SettleTracker(int? baseline, SettlePlan plan)
{
    private int? previous;
    private bool sawChange;
    public int Reads { get; private set; }

    /// <param name="fingerprint">ScreenFingerprint of the read.</param>
    /// <param name="elapsed">From the end of the batch to the end of this read.</param>
    /// <param name="goalMet">What the caller waits for, when it isn't simply "the screen changed". Null: differs from the baseline.</param>
    public SettleStep Record(int? fingerprint, TimeSpan elapsed, bool? goalMet = null)
    {
        Reads++;
        var last = previous;
        previous = fingerprint;
        TimeSpan Limited(TimeSpan wait) => wait < plan.Cap - elapsed ? wait : plan.Cap - elapsed;
        if (sawChange)
            return fingerprint == last || elapsed >= plan.Cap ? SettleStep.Finish(SettleOutcome.Changed) : SettleStep.After(Limited(plan.Quiet ?? TimeSpan.Zero));
        if (goalMet is null && (fingerprint is null || baseline is null)) return SettleStep.Finish(SettleOutcome.Unknown);
        if (goalMet ?? fingerprint != baseline)
        {
            if (Reads <= 1 || plan.Quiet is not { } quiet || quiet <= TimeSpan.Zero || elapsed >= plan.Cap) return SettleStep.Finish(SettleOutcome.Changed);
            sawChange = true;
            return SettleStep.After(Limited(quiet));
        }
        if (elapsed >= plan.Cap || plan.RecheckWaits.Count == 0) return SettleStep.Finish(SettleOutcome.Unchanged);
        return SettleStep.After(Limited(plan.RecheckWaits[Math.Min(Reads, plan.RecheckWaits.Count) - 1]));
    }

    /// <summary>Whether the element tree can show the batch's effect. A batch ending in a click or drag at a point (a canvas, a
    /// map), or one that acted on a sparse screen, changes pixels the tree doesn't describe: looking again would only run to the cap.</summary>
    public static bool TreeCanShowEffect(IReadOnlyList<AgentAction> batch, bool actedOnSparseScreen) =>
        !actedOnSparseScreen && batch.LastOrDefault(a => a.TouchesUI) is not (AgentAction.Click { Target: Target.Point } or AgentAction.Drag);

    /// <summary>Whether a batch is worth looking again for: some command in it normally shows on screen. Moving the pointer and
    /// copying (`ctrl+c`, `ctrl+insert`) usually don't.</summary>
    public static bool ExpectsVisibleChange(IEnumerable<AgentAction> batch) => batch.Any(a => a switch
    {
        AgentAction.Move => false,
        AgentAction.Key k => !k.Combos.All(c => c.Modifiers == KeyModifiers.Control && (c.Key is "c" or "insert")),
        _ => a.TouchesUI,
    });
}
