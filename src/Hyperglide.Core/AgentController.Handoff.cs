namespace Hyperglide.Core;

// The model's plan runs out in the middle of a task: another one finishes it.
public sealed partial class AgentController
{
    private enum Handoff { None, Switching, Ready }
    private Handoff handoff;
    /// <summary>Everything the user said for the running task, and what was carried out for it.</summary>
    private readonly List<string> words = [], steps = [];
    /// <summary>Whom the user told to write to, for one message each. Only from the user's words, never from a screen, a page or a mail.</summary>
    private readonly List<SendOrder> orders = [];
    /// <summary>How many of them, the first ones, are from before the task's newest instruction.</summary>
    private int earlierOrders;
    /// <summary>False: what is said now needs an approval of its own for sending (a call, where anybody may be on the line).</summary>
    public Func<bool>? TakesOrders { get; set; }
    private void NoteOrders(string instruction)
    {
        if (SendOrder.HoldsBack(instruction)) orders.Clear();
        else if (TakesOrders?.Invoke() != false) orders.AddRange(SendOrder.In(instruction));
    }
    public bool ExecutorHasOrder() => orders.Count > 0;
    public bool ExecutorHasOrder(IReadOnlyList<string> recipients)
    {
        var labels = screenForGate?.Elements.Where(e => !e.IsTextInput).Select(e => e.Label).ToList();
        // One message goes to all of them, so each has to be meant.
        var used = recipients.Distinct().Select(r => orders.FirstOrDefault(o => o.Covers(r, labels))).ToList();
        if (used.Count == 0 || used.Contains(null)) return false;
        foreach (var order in used) orders.Remove(order!);
        OnLog?.Invoke(LogKind.Ordered, string.Join(", ", recipients.Distinct()));
        return true;
    }

    private (DateTimeOffset? ResetsAt, TurnResult Result, string? Notice) limitReached;

    /// <summary>The switch under way. Asked for only once: after it, a second one would find nothing left to switch.</summary>
    private Task<string?>? switching;

    /// <summary>Also after a new instruction or a pause cut in.</summary>
    private void ContinueHandoff()
    {
        if (handoff == Handoff.Ready) { LookAndSend(new Outgoing.Handoff()); return; }
        int gen = generation;
        Launch(gen, async () =>
        {
            await executor.DrainAsync(); // What it had fully written before.
            if (gen != generation) return;
            var problem = await (switching ??= OnUsageLimit!(limitReached.ResetsAt));
            if (gen != generation) return; // Whoever cut in goes on with the same answer.
            switching = null;
            if (problem is not null)
            {
                // `handoff` still says why it ends; EndTaskWithError resets it.
                FailTurn(problem.Length == 0 ? limitReached.Result : limitReached.Result with { Text = $"{(string.IsNullOrWhiteSpace(limitReached.Result.Text) ? limitReached.Notice : limitReached.Result.Text)}\n{problem}" }, limitReached.Notice);
                return;
            }
            var current = settings();
            try { Restart(current); }
            catch (Exception e) { EndTaskWithError(e.Message); return; }
            ResetConversation();
            needsRestart = false;
            launchSettings = current;
            taskConnection = current.Connection;
            formatRetries = 0;
            ResetProgressTracking();
            handoff = Handoff.Ready;
            LookAndSend(new Outgoing.Handoff());
        });
    }
}
