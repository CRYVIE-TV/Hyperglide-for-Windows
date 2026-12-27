using System.Text;
namespace Hyperglide.Assistant;

/// <summary>One conversation over a session of its own. Null from `open`: no model may start.</summary>
public sealed class AiTalk : IAiTalk
{
    private readonly IModelSession session;
    private readonly Action<TurnResult> used;
    private readonly Func<string?> refusal;
    private readonly CancellationTokenSource stop;
    private TaskCompletionSource<string>? waiting;
    private readonly StringBuilder answer = new();
    private string? whole;
    private bool started, over;

    public AiTalk(IModelSession session, Action<TurnResult> used, Func<string?> refusal, CancellationToken stopping)
    {
        (this.session, this.used, this.refusal) = (session, used, refusal);
        stop = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        session.EventHandler = Take;
        session.TerminationHandler = why => End(new AiException(why ?? L10n.Tr("assistant.ai.ended")));
    }

    public async Task<string> AskAsync(string text, CancellationToken cancel)
    {
        if (waiting is not null) throw new InvalidOperationException("One question at a time.");
        cancel.ThrowIfCancellationRequested();
        stop.Token.ThrowIfCancellationRequested();
        if (over) throw new AiException(L10n.Tr("assistant.ai.ended"));
        if (refusal() is { } no) throw new AiException(no);
        var mine = waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        answer.Clear();
        whole = null;
        try
        {
            if (!started) { session.Start(); started = true; }
            session.Send(text, null, null);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { waiting = null; over = true; throw new AiException(e.Message); }
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, stop.Token);
        // An abandoned answer would be taken for that of the next question.
        using var _ = both.Token.Register(() => End(new OperationCanceledException(both.Token)));
        try { return await mine.Task; }
        finally { if (over) session.Shutdown(); }
    }

    private void Take(ModelEvent e)
    {
        switch (e)
        {
            case ModelEvent.MessageStart: answer.Clear(); break;
            case ModelEvent.TextDelta d: answer.Append(d.Text); break;
            case ModelEvent.Assistant { Text.Length: > 0 } a: whole = a.Text; break;
            case ModelEvent.Result { Turn: var turn }:
                used(turn);
                if (Interlocked.Exchange(ref waiting, null) is not { } asked) return;
                var text = answer.Length > 0 ? answer.ToString() : whole ?? turn.Text ?? "";
                if (turn.IsError || text.Length == 0) { over = true; asked.TrySetException(new AiException(turn.Text is { Length: > 0 } why ? why : L10n.Tr("assistant.ai.ended"))); }
                else asked.TrySetResult(text);
                break;
        }
    }

    private void End(Exception why)
    {
        over = true;
        var asked = Interlocked.Exchange(ref waiting, null);
        if (why is OperationCanceledException c) asked?.TrySetCanceled(c.CancellationToken); else asked?.TrySetException(why);
    }

    public void Dispose()
    {
        stop.Cancel();
        over = true;
        session.EventHandler = null;
        session.TerminationHandler = null;
        session.Shutdown();
        stop.Dispose();
    }
}
