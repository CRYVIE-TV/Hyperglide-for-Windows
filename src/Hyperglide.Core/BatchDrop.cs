namespace Hyperglide.Core;

/// <summary>What an executor does with the rest of a batch once one of its commands failed or was declined. The model plans a
/// batch as a whole: after a failed `click #12` the queued `type "…\n"` would land wherever focus happens to be. So a failure
/// of a command that touches the UI drops every queued command, and every command enqueued after it, until the agent loop
/// reads the feedback (TakeNote) or cancels (Reset). A declined confirmation does the same.</summary>
public sealed class BatchDrop
{
    /// <summary>How many dropped commands the note names; the rest are only counted.</summary>
    internal const int ListedCommands = 5;
    private bool declined;
    private string? failed;
    private readonly List<string> dropped = [];

    /// <summary>Whether later commands are being dropped.</summary>
    public bool IsDropping => declined || failed is not null;
    public IReadOnlyList<string> Dropped => dropped;

    /// <summary>Whether a failure of `action` drops the rest of the batch.</summary>
    public static bool FailureDropsRest(AgentAction action) => action.TouchesUI || action.IsMail || action is AgentAction.Use;

    /// <summary>The user declined. The first reason is kept.</summary>
    public void StartDeclined(IEnumerable<AgentAction> queued)
    {
        if (!IsDropping) declined = true;
        foreach (var action in queued) Drop(action);
    }

    /// <summary>`what`: the short description of the command that failed.</summary>
    public void StartFailed(string what, IEnumerable<AgentAction> queued)
    {
        if (!IsDropping) failed = what;
        foreach (var action in queued) Drop(action);
    }

    /// <summary>Records a command that was dropped instead of queued. Control commands don't count, and neither do questions:
    /// the risk gate adds its own, which the model never wrote.</summary>
    public void Drop(AgentAction action)
    {
        if (!action.IsControl && action is not AgentAction.Confirm) dropped.Add(action.ShortDescription());
    }

    public void Reset() { declined = false; failed = null; dropped.Clear(); }

    /// <summary>The feedback line about what was dropped (null when nothing was), and stops dropping. What matters comes
    /// first: the screen block cuts each feedback line at 200 characters.</summary>
    public string? TakeNote()
    {
        string? note = null;
        if (dropped.Count > 0 && declined) note = $"skipped {dropped.Count} later command(s) after the user declined";
        else if (dropped.Count > 0 && failed is not null)
            note = $"skipped {dropped.Count} later command(s) because “{failed}” failed; don't repeat a step that may have worked. Skipped: "
                + string.Join("; ", dropped.Take(ListedCommands)) + (dropped.Count > ListedCommands ? "; …" : "");
        Reset();
        return note;
    }
}
