namespace Hyperglide.Core;

// The model's plan runs out in the middle of a task: another one finishes it.
public sealed partial class AgentController
{
    private enum Handoff { None, Switching, Ready }
    private Handoff handoff;
    /// <summary>Everything the user said for the running task, and what was carried out for it.</summary>
    private readonly List<string> words = [], steps = [];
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
                handoff = Handoff.None;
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
