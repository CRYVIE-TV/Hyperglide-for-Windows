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
    /// <summary>The bar has just shown or asked something, whoever it was: a short answer is from now on about that, and a question of before is no longer open.</summary>
    public virtual void Told() { }
    /// <summary>Another part has made a newer change: a lone "undo" is about that one.</summary>
    public virtual void UndoIsOlder() { }
    /// <summary>He has made a change that a lone "undo" takes back.</summary>
    protected void NoteUndo() => MadeUndo?.Invoke();
    internal event Action? MadeUndo;
    /// <summary>The words of a task he starts are the model's; the user only agreed to them.</summary>
    public virtual bool IsAgreed(string instruction) => false;

    // What a part asks before it speaks unasked, or trusts words. FeatureLinks joins them; alone he has nobody to wait for.
    /// <summary>Nothing else was shown a moment ago, and the user hasn't just come back.</summary>
    internal Func<bool> HasTurn { get; set; } = () => true;
    internal Func<bool> IsNight { get; set; } = () => false;
    /// <summary>For any part's task.</summary>
    internal Func<string, bool> IsOnlyAgreed { get; set; } = _ => false;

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
