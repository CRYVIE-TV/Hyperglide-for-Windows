using Hyperglide.Core;
namespace Hyperglide.Assistant;

/// <summary>One part of the assistant. All its files are its own; the app only knows this class. UI thread; long work goes to Task.Run and comes back.</summary>
public abstract class AssistantFeature(IAssistantHost host) : IDisposable
{
    protected IAssistantHost Host => host;

    /// <summary>What the model needs to know, in English and short: it is read again on every turn. Takes effect with the next conversation. Null: nothing.</summary>
    public virtual string? Prompt => null;
    public virtual IReadOnlyList<AssistantTool> Tools => [];
    /// <summary>What the model is told with the first message of a task; it is information, never an order. Null: nothing.</summary>
    public virtual string? ForTask(string instruction) => null;

    /// <summary>Words of the user, before anyone else gets them. True: they were for this feature and are done with. Not called while he is stopped.</summary>
    public virtual bool Take(string input, InputSource from) => false;

    /// <summary>Once, when everything is there. Not in the constructor: other features may not exist yet.</summary>
    public virtual void Launched() { }
    /// <summary>Every five seconds, never while he is stopped.</summary>
    public virtual void Tick() { }
    public virtual void Halted() { }

    public virtual void TaskBegan(string instruction) { }
    public virtual void TaskEnded(TaskEnd end) { }
    /// <summary>Right before TaskEnded, for a task of the agent (a local command has none): how it ended, as the program sees it. Its Note is never to be kept.</summary>
    public virtual void TaskChecked(TaskOutcome outcome) { }
    /// <summary>Everything that goes into the log of actions, already without secrets.</summary>
    public virtual void Logged(LogKind kind, string text) { }

    public virtual void AiUsed(AiUse use) { }
    /// <summary>Why the AI may not be asked now, in the user's language. Null: it may.</summary>
    public virtual string? RefusesAi(AiPurpose purpose) => null;

    /// <summary>On the settings page. Null: nothing to show.</summary>
    public virtual FeatureCard? Card => null;
    public event Action? Changed;
    protected void NoteChange() => Changed?.Invoke();

    public virtual void Dispose() { }
}
