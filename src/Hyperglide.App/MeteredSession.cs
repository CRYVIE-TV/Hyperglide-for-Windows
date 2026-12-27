namespace Hyperglide.App;

/// <summary>The same session; every answer is counted on its way.</summary>
internal sealed class MeteredSession(IModelSession inner, Action<TurnResult> used) : IModelSession
{
    private Action<ModelEvent>? handler;
    public Action<ModelEvent>? EventHandler
    {
        get => handler;
        set { handler = value; inner.EventHandler = value is null ? null : e => { if (e is ModelEvent.Result { Turn: var turn }) used(turn); value(e); }; }
    }
    public Action<string?>? TerminationHandler { get => inner.TerminationHandler; set => inner.TerminationHandler = value; }
    public bool IsRunning => inner.IsRunning;
    public bool KeepsEarlierScreens => inner.KeepsEarlierScreens;
    public bool AccountMayHaveChanged => inner.AccountMayHaveChanged;
    public bool AccountHasChanged => inner.AccountHasChanged;
    public void Start() => inner.Start();
    public void Send(string text, byte[]? imageJpeg, MessagePriority? priority) => inner.Send(text, imageJpeg, priority);
    public void Interrupt() => inner.Interrupt();
    public void Restart(ModelLaunchConfig? config) => inner.Restart(config);
    public void Shutdown() => inner.Shutdown();
}
