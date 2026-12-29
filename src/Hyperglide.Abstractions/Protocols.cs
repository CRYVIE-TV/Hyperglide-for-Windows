namespace Hyperglide;

// THREADING: every interface here is used on the UI (WPF dispatcher) thread, like upstream's @MainActor, unless a
// comment says otherwise. Implementations do heavy work on background threads and come back with await.

public enum AgentPhaseKind { Idle, Starting, Thinking, Acting, Confirming, Paused, Error }

public readonly record struct AgentPhase(AgentPhaseKind Kind, string? Message = null)
{
    public static readonly AgentPhase Idle = new(AgentPhaseKind.Idle);
    public static readonly AgentPhase Starting = new(AgentPhaseKind.Starting);
    public static readonly AgentPhase Thinking = new(AgentPhaseKind.Thinking);
    public static readonly AgentPhase Acting = new(AgentPhaseKind.Acting);
    public static readonly AgentPhase Confirming = new(AgentPhaseKind.Confirming);
    public static readonly AgentPhase Paused = new(AgentPhaseKind.Paused);
    public static AgentPhase Error(string message) => new(AgentPhaseKind.Error, message);
    public bool IsBusy => Kind is not (AgentPhaseKind.Idle or AgentPhaseKind.Error);
}

public enum OutcomeKind { Done, Failed, Unsure, Stopped }
/// <summary>What an outcome rests on.</summary>
public enum OutcomeCause
{
    None,
    /// <summary>The model said so itself.</summary>
    Model,
    /// <summary>The model said "done", but its last step had failed or was never run.</summary>
    StepFailed,
    /// <summary>The model said "done" without having seen the screen after its last change, and could not look any more.</summary>
    NotSeen,
    /// <summary>The model said "done", but the screen shows no effect of the last step.</summary>
    NoEffect,
    StepsFailing, Repeating, StepLimit, BadFormat,
    /// <summary>The screen changed under a step that needs consent.</summary>
    Changed,
    UsageLimit, Connection, NoModel, Error, Declined, User,
}
/// <summary>What a task was done with, the weightiest part of it.</summary>
public enum TaskWork { Answer, Open, Tools, Mail, Screen }

/// <summary>How a task of the agent ended, as the program sees it.</summary>
/// <param name="Note">Words of the model or an error: they may quote the screen, so they are shown and never kept.</param>
public sealed record TaskOutcome(OutcomeKind Kind, OutcomeCause Cause = OutcomeCause.None, string? Note = null)
{
    public TaskWork Work { get; init; }
    /// <summary>The app in front at the last look, when the task worked on the screen.</summary>
    public string? AppId { get; init; }
    public int Turns { get; init; }
    /// <summary>The model had to look once more before its "done" counted.</summary>
    public bool LookedAgain { get; init; }
}

public enum InputSource { Typed, Voice }
public enum ScreenshotPolicy { Auto, Always, Never }

public sealed record AgentSettings
{
    public string Model { get; init; } = "haiku";
    public string Effort { get; init; } = "low";
    public int MaxStepsPerTask { get; init; } = 40;
    public ScreenshotPolicy ScreenshotPolicy { get; init; } = ScreenshotPolicy.Auto;
    public string CustomInstructions { get; init; } = "";
    /// <summary>The model answers in the manner of Jarvis, for its replies are read aloud.</summary>
    public bool JarvisMode { get; init; }
    public string ClaudePath { get; init; } = "";
    public int SettleDelayMs { get; init; } = 120;
    public int SparseElementThreshold { get; init; } = 12;
    public bool InstantCommands { get; init; } = true;
    public bool AiActivated { get; init; } = true;
    public ConnectionIdentity? Connection { get; init; }
}

public sealed record ClaudeStatus(string? CliPath = null, string? Version = null, bool LoggedIn = false,
    string? AuthMethod = null, string? Detail = null)
{
    public bool IsInstalled => CliPath is not null;
}

public sealed record TurnMetrics(int? FirstTokenMs = null, int? FirstActionMs = null, int? TurnMs = null,
    int? PerceptionMs = null, int? SettleMs = null);

/// <summary>Builds observations (Platform). needsScreenshot is pure and may be called on any thread.</summary>
public interface IPerceiving
{
    /// <summary>What the next looks shall find in the whole window (`find`). Null: nothing special.</summary>
    string? Wanted { get => null; set { } }
    /// <summary>A quick reading between two steps. It changes no ids and nobody is shown it. Null: not possible.</summary>
    Task<ScreenObservation?> GlanceAsync() => Task.FromResult<ScreenObservation?>(null);
    Task<ScreenObservation> ObserveAsync(bool includeScreenshot, bool wholeDisplay = false);
    Task<ScreenObservation> ObserveAsync(Func<ScreenObservation, bool> needsScreenshot, bool wholeDisplay = false);
}

/// <summary>Runs actions in order, one at a time. See upstream Protocols.swift ActionExecuting for the full contract.</summary>
public interface IActionExecuting
{
    IActionExecutorDelegate? Delegate { get; set; }
    bool IsPaused { get; set; }
    void Enqueue(AgentAction action);
    void EnqueueInstant(AgentAction action) => Enqueue(action);
    Task DrainAsync();
    void CancelAll();
    IReadOnlyList<string> TakeFeedback();
    /// <summary>What was read in the mailbox since the last time: foreign text, for the model's next message only.</summary>
    string? TakeMail() => null;
    /// <summary>What tools gave back since the last time: foreign text, for the model's next message only.</summary>
    string? TakeToolAnswers() => null;
    void TaskEnded() { }
    int? OpenedAppPid => null;
    bool IsIdle => false;
}

public interface IActionExecutorDelegate
{
    void ExecutorWillPerform(AgentAction action, string description);
    /// <summary>The next step is up; nothing of it has been checked or done yet.</summary>
    Task ExecutorIsNextAsync(AgentAction action) => Task.CompletedTask;
    void ExecutorDidFail(AgentAction action, string error);
    Task<bool> ExecutorNeedsConfirmationAsync(string message);
    void ExecutorDidSay(string text);
    /// <summary>Whether the user's own words for this task are the consent to one message to all of `recipients`. That uses the order up.</summary>
    bool ExecutorHasOrder(IReadOnlyList<string> recipients) => false;
    /// <summary>Whether the user told to write to anybody: then opening the place to write needs no question.</summary>
    bool ExecutorHasOrder() => false;
    /// <summary>False where somebody else may be giving the orders (a call), or nobody is there.</summary>
    bool ExecutorTakesOrders() => false;
}

/// <summary>The surface the agent loop reports to (the command bar).</summary>
public interface IAgentUI
{
    void AgentPhaseChanged(AgentPhase phase);
    void AgentActivity(string? text);
    void AgentSaid(string text);
    void AgentSaying(string? text) { }
    void AgentError(string text);
    /// <summary>Right before the task ends: it isn't done, or nobody can tell, and no other call has said so.</summary>
    void AgentOutcome(TaskOutcome outcome) { }
    Task<bool> AgentConfirmAsync(string question);
    void AgentMetrics(TurnMetrics metrics);
    void AgentTaskStarted(string instruction);
    void AgentNeedsAISetup(string instruction) { }
    void AgentInstructionNotSent(string instruction) { }
    void AgentConnectionChanged(string? unsent) { }
}

public enum MessagePriority { Now, Next, Later }

/// <summary>The model backend. EventHandler and TerminationHandler are always raised on the UI thread (capture
/// SynchronizationContext.Current at construction; run inline when there is none, as in unit tests).</summary>
public interface IModelSession
{
    Action<ModelEvent>? EventHandler { get; set; }
    Action<string?>? TerminationHandler { get; set; }
    bool IsRunning { get; }
    void Start();
    void Send(string text, byte[]? imageJpeg, MessagePriority? priority);
    void Interrupt();
    void Restart(ModelLaunchConfig? config);
    void Shutdown();
    bool KeepsEarlierScreens => true;
    bool AccountMayHaveChanged => AccountHasChanged;
    bool AccountHasChanged => false;
}

/// <summary>Upstream ClaudeLaunchConfig. The CLI argument list is built in Hyperglide.Backends.</summary>
public sealed record ModelLaunchConfig(string ExecutablePath, string Model, string Effort, string SystemPrompt,
    string WorkingDirectory, ValueList<string>? ExtraArguments = null);

/// <summary>Upstream ClaudeEvent.</summary>
public abstract record ModelEvent
{
    public sealed record Initialized(string SessionId, string Model) : ModelEvent;
    public sealed record MessageStart : ModelEvent;
    public sealed record BlockStart(string Type) : ModelEvent;
    public sealed record ThinkingDelta : ModelEvent;
    public sealed record TextDelta(string Text) : ModelEvent;
    public sealed record MessageStop : ModelEvent;
    public sealed record Assistant(string Text, bool Synthetic) : ModelEvent;
    public sealed record Result(TurnResult Turn) : ModelEvent;
    public sealed record ControlResponse(string? RequestId, bool Success, string? Error) : ModelEvent;
    public sealed record ControlRequest(string RequestId, string Subtype) : ModelEvent;
    /// <summary>The plan's limit is used up: the service refuses until then (null: it didn't say).</summary>
    public sealed record UsageLimit(DateTimeOffset? ResetsAt) : ModelEvent;
    public sealed record Other(string Type) : ModelEvent;
}

public sealed record TurnResult
{
    public required bool IsError { get; init; }
    public required string Subtype { get; init; }
    public string? Text { get; init; }
    public int? DurationMs { get; init; }
    public int? ApiDurationMs { get; init; }
    public double? CostUSD { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public int? CacheReadTokens { get; init; }
    public int? CacheCreationTokens { get; init; }
    public string? TerminalReason { get; init; }

    public const string ModelApiErrorReason = "model_api_error";
    public const string OutputLimitReason = "max_tokens";
    public const string DataRetentionRefusalReason = "data_retention_required";
    public const string ConnectionChangedReason = "connection_changed";
    public const string ConnectionLostReason = "connection_lost";
    public const string ConnectionUnavailableReason = "connection_unavailable";

    public bool EndedWithTheConnection =>
        TerminalReason is ConnectionChangedReason or ConnectionLostReason or ConnectionUnavailableReason;

    public int? ConversationTokens
    {
        get
        {
            int?[] parts = [InputTokens, CacheReadTokens, CacheCreationTokens, OutputTokens];
            return parts.Any(p => p is not null) ? parts.Sum(p => p ?? 0) : null;
        }
    }

    /// <summary>Claude Code's own words for a used-up plan.</summary>
    public static bool LooksLikeUsageLimit(string? text) => text is not null && System.Text.RegularExpressions.Regex.IsMatch(text,
        @"\b(?:hit your (?:\w+ ){0,2}limit|usage limit reached|out of (?:extra usage|usage credits))\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public bool LooksLikeAuthError
    {
        get
        {
            var t = (Text ?? "").ToLowerInvariant();
            string[] signs = ["not logged in", "/login", "invalid api key", "authentication", "unauthorized", "oauth", "credit balance"];
            return signs.Any(t.Contains) || System.Text.RegularExpressions.Regex.IsMatch(t, "(?<![0-9])401(?![0-9])");
        }
    }
}

/// <summary>What a conversation is held with. Never carries a key or account name. Destination is already redacted.</summary>
public sealed record ConnectionIdentity(string Provider, string Destination = "", ulong CredentialRevision = 0, ulong AccountRevision = 0)
{
    /// <summary>Whether a conversation started under earlier may go on under current.</summary>
    public static bool Continues(ConnectionIdentity? earlier, ConnectionIdentity? current)
    {
        if (earlier is null || current is null) return earlier is null && current is null;
        bool sameAccount = earlier.AccountRevision == current.AccountRevision
            || (earlier.AccountRevision == 0 && current.AccountRevision == 1);
        return sameAccount && earlier.Provider == current.Provider && earlier.Destination == current.Destination
            && earlier.CredentialRevision == current.CredentialRevision;
    }
}
