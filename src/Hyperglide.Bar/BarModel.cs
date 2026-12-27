using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
namespace Hyperglide.Bar;

public enum MessageRole { User, Agent, Error }

/// <summary>One entry of the conversation. IsSteer: a follow-up sent while the task ran. Source: local feedback and clips,
/// which have no question in the chat.</summary>
public sealed record BarMessage(MessageRole Role, string Text, bool IsSteer = false, BarOutcome? Source = null)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string SourceTitle => Role switch
    {
        MessageRole.User => L10n.Tr("bar.message.you"),
        MessageRole.Error => L10n.Tr("bar.message.error"),
        _ => Source == BarOutcome.Described ? L10n.Tr("bar.message.astra_clip") : Brand.Name,
    };
    public string DisplayText => Source == BarOutcome.Described && Text.StartsWith("Astra: ") ? Text[7..] : Text;
    public bool Answers(BarMessage? previous) => Role != MessageRole.User && Source is null && previous?.Role == MessageRole.User;
}

/// <summary>A question with its answer; a steer, an unanswered command or a clip may stand alone.</summary>
public sealed record HybridTurn(BarMessage? Question, BarMessage Message)
{
    public static List<HybridTurn> Group(IReadOnlyList<BarMessage> messages)
    {
        var result = new List<HybridTurn>();
        foreach (var m in messages)
        {
            if (m.Answers(result.LastOrDefault()?.Message))
            {
                var question = result[^1].Message;
                result[^1] = new(question, m);
            }
            else result.Add(new(null, m));
        }
        return result;
    }

    /// <summary>Only an explicit, consecutive numbered list of 2 to 20 lines becomes badges. Never renumbers a reply.</summary>
    public static IReadOnlyList<string>? Steps(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length is < 2 or > 20) return null;
        var result = new List<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            string n = (i + 1).ToString();
            if (!lines[i].StartsWith(n + ". ") && !lines[i].StartsWith(n + ") ")) return null;
            var body = lines[i][(n.Length + 2)..].Trim();
            if (body.Length == 0) return null;
            result.Add(body);
        }
        return result;
    }
}

/// <summary>State behind the bar. Driven by CommandPanel; the view redraws after Changed.</summary>
public sealed partial class BarModel
{
    private const int MessageLimit = 200;
    private readonly List<BarMessage> messages = [];
    private (BarMessage Message, bool Join)? preview;
    private string input = "", modelId = "", effort = "", hotKeyName = "", muteKeyName = "";
    private AgentPhase phase = AgentPhase.Idle;
    private bool isListening, isPushToTalkSession, confirmationRefused, confirmationPrivate, confirmationHears, panelIsKey, isHovered, taskDragged,
        escapeArmed, errorDismissed, pushToTalk = true, hybridBar, historyExpanded, newThreadNotice, isOnScreen, showsEffortDial, microphoneMuted;
    private string? liveTranscript, activity, confirmation, setupHint, setupHintActionTitle, checkingModelId, settlingTranscript;
    private Guid? confirmationId;
    private TurnMetrics? metrics;
    private BarOutcome? outcome;
    private BarClipStatus? clipStatus;
    private BarAnchor anchor = BarAnchor.Center;
    private DockSide? dock;
    private double voicePause = 0.7, maxCardHeight = double.PositiveInfinity, maxWidth = double.PositiveInfinity;
    private double? taskStartedAt;
    private IReadOnlyList<ModelMenuSection> modelSections = [];
    private IReadOnlyList<string> effortOptions = [];

    /// <summary>Raised synchronously after any change.</summary>
    public event Action? Changed;

    public string Input { get => input; set => Set(ref input, value); }
    public AgentPhase Phase { get => phase; set => Set(ref phase, value); }
    public bool IsListening { get => isListening; set => Set(ref isListening, value); }
    public bool IsPushToTalkSession { get => isPushToTalkSession; set => Set(ref isPushToTalkSession, value); }
    public string? LiveTranscript { get => liveTranscript; set => Set(ref liveTranscript, value); }
    public double VoicePause { get => voicePause; set => Set(ref voicePause, value); }
    public string? Activity { get => activity; set => Set(ref activity, value); }
    public string? Confirmation { get => confirmation; set => Set(ref confirmation, value); }
    /// <summary>The card on show: an answer for an older or withdrawn one is ignored.</summary>
    public Guid? ConfirmationId { get => confirmationId; set => Set(ref confirmationId, value); }
    /// <summary>The last approval wasn't conscious input: the card stays and says so.</summary>
    public bool ConfirmationAttemptRefused { get => confirmationRefused; set => Set(ref confirmationRefused, value); }
    /// <summary>The microphone is open for a spoken yes or no.</summary>
    public bool ConfirmationHearsAnswer { get => confirmationHears; set => Set(ref confirmationHears, value); }
    public bool ConfirmationPrivateInCapture { get => confirmationPrivate; set => Set(ref confirmationPrivate, value); }
    public bool PanelIsKey { get => panelIsKey; set => Set(ref panelIsKey, value); }
    public TurnMetrics? Metrics { get => metrics; set => Set(ref metrics, value); }
    public string? SetupHint { get => setupHint; set => Set(ref setupHint, value); }
    public string? SetupHintActionTitle { get => setupHintActionTitle; set => Set(ref setupHintActionTitle, value); }
    public Action? SetupHintAction { get; set; }
    /// <summary>What was just noted about the user, with a way back.</summary>
    public string? MemoryNote { get; private set; }
    public Action? MemoryUndo { get; private set; }
    public void SetMemoryNote(string? text, Action? undo = null) { if (text is null && MemoryNote is null) return; (MemoryNote, MemoryUndo) = (text, undo); Raise(); }
    public bool ShowsMemoryNote => MemoryNote is not null && !phase.IsBusy && !isListening && confirmation is null && clipStatus is null;
    public string ModelId { get => modelId; set => Set(ref modelId, value); }
    /// <summary>A picked model still being checked: nothing is sent, Try Again waits, the pill keeps the previous model.</summary>
    public string? CheckingModelId { get => checkingModelId; set => Set(ref checkingModelId, value); }
    public bool IsHovered { get => isHovered; set => Set(ref isHovered, value); }
    /// <summary>Words just committed by voice, dimmed until the task picks them up.</summary>
    public string? SettlingTranscript { get => settlingTranscript; set => Set(ref settlingTranscript, value); }
    public BarOutcome? Outcome { get => outcome; set => Set(ref outcome, value); }
    public BarClipStatus? ClipStatus { get => clipStatus; set => Set(ref clipStatus, value); }
    public BarAnchor Anchor { get => anchor; set => Set(ref anchor, value); }
    public bool TaskDragged { get => taskDragged; set => Set(ref taskDragged, value); }
    public bool EscapeArmed { get => escapeArmed; set => Set(ref escapeArmed, value); }
    public bool ErrorDismissed { get => errorDismissed; set => Set(ref errorDismissed, value); }
    public double? TaskStartedAt { get => taskStartedAt; set => Set(ref taskStartedAt, value); }
    public string HotKeyName { get => hotKeyName; set => Set(ref hotKeyName, value); }
    public string MuteKeyName { get => muteKeyName; set => Set(ref muteKeyName, value); }
    public bool MicrophoneMuted { get => microphoneMuted; set => Set(ref microphoneMuted, value); }
    public bool PushToTalk { get => pushToTalk; set => Set(ref pushToTalk, value); }
    public bool HybridBar { get => hybridBar; set => Set(ref hybridBar, value); }
    public bool HistoryExpanded { get => historyExpanded; set => Set(ref historyExpanded, value); }
    public bool NewThreadNotice { get => newThreadNotice; set => Set(ref newThreadNotice, value); }
    public double MaxCardHeight { get => maxCardHeight; set => Set(ref maxCardHeight, value); }
    /// <summary>Beside the sphere instead of along the top of the screen; null: along the top.</summary>
    public DockSide? Dock { get => dock; set => Set(ref dock, value); }
    public double MaxWidth { get => maxWidth; set => Set(ref maxWidth, value); }
    public bool IsOnScreen { get => isOnScreen; set => Set(ref isOnScreen, value); }
    public IReadOnlyList<ModelMenuSection> ModelSections { get => modelSections; set { modelSections = value; Raise(); } }
    public IReadOnlyList<string> EffortOptions
    {
        get => effortOptions;
        set { if (!effortOptions.SequenceEqual(value)) { effortOptions = value; Raise(); } }
    }
    public string Effort { get => effort; set => Set(ref effort, value); }
    public bool ShowsEffortDial { get => showsEffortDial; set => Set(ref showsEffortDial, value); }

    public BarSurface Surface { get; private set; } = BarSurface.Resting;
    public IReadOnlyList<BarMessage> Messages => messages;
    /// <summary>A stop was requested during this task: it ends as Stopped.</summary>
    public bool StopRequested { get; set; }
    /// <summary>The bar appeared by itself; it hides again when Finished collapses.</summary>
    public bool AutoShown { get; set; }
    /// <summary>The error that ended the current task. Errors shown while idle get no Try Again.</summary>
    public Guid? TaskErrorId { get; set; }

    private void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise();
    }

    private void Raise()
    {
        RefreshSurface();
        Changed?.Invoke();
    }

    private void RefreshSurface()
    {
        var next = BarSurfaces.Resolve(new(confirmation is not null, isListening, settlingTranscript is not null, phase.IsBusy, panelIsKey,
            input.Length > 0, messages.LastOrDefault()?.Role == MessageRole.Error, errorDismissed, messages.Count, outcome is not null,
            clipStatus is not null, messages.Count == 1 && LatestReply is not null));
        if (next == Surface) return;
        Surface = next;
        if (showsEffortDial && !ShowsComposerToolbar && !(UsesHybridCard && next is BarSurface.Finished or BarSurface.Listening)) showsEffortDial = false;
        if (historyExpanded && !UsesHybridCard) historyExpanded = false;
    }

    // ---- Conversation

    public void Append(MessageRole role, string text, bool isSteer = false, bool joinReply = false, BarOutcome? source = null)
    {
        var trimmed = text.Trim();
        var pending = preview;
        if (role == MessageRole.Agent) preview = null;
        if (trimmed.Length > 0)
        {
            var message = new BarMessage(role, trimmed, isSteer, source);
            if (role == MessageRole.Agent && pending is { } p) message = message with { Id = p.Message.Id };
            if (!Join(message, messages, joinReply))
            {
                messages.Add(message);
                if (messages.Count > MessageLimit) messages.RemoveRange(0, messages.Count - MessageLimit);
            }
            if (role == MessageRole.Error) errorDismissed = false;
        }
        else if (pending is null) return;
        Raise();
    }

    private static bool Join(BarMessage message, List<BarMessage> to, bool join)
    {
        if (!join || message.Role != MessageRole.Agent || to.LastOrDefault() is not { Role: MessageRole.Agent } last) return false;
        to[^1] = last with { Text = last.Text + "\n\n" + message.Text };
        return true;
    }

    /// <summary>The text so far of a reply still being written; null takes it away again. Never part of Messages, so a
    /// reply given up halfway leaves nothing behind; the complete one takes over its place and id.</summary>
    public void ShowReplyPreview(string? text, bool joinReply)
    {
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            if (preview is null) return;
            preview = null;
        }
        else preview = ((preview?.Message ?? new(MessageRole.Agent, "")) with { Text = trimmed }, joinReply);
        Raise();
    }

    public IReadOnlyList<BarMessage> ShownMessages
    {
        get
        {
            if (preview is not { } p) return messages;
            var shown = new List<BarMessage>(messages);
            if (!Join(p.Message, shown, p.Join)) shown.Add(p.Message);
            return shown;
        }
    }

    public void ResetConversation(string? instruction)
    {
        historyExpanded = false;
        preview = null;
        messages.Clear();
        if (instruction is not null) Append(MessageRole.User, instruction); else Raise();
    }

    /// <summary>A new request never appears to have the previous request's answer.</summary>
    public BarMessage? LatestReply => ShownMessages.LastOrDefault() is { Role: MessageRole.Agent } m ? m : null;
    public BarMessage? NewestError => ShownMessages.LastOrDefault() is { Role: MessageRole.Error } m ? m : null;
    public BarMessage? LatestQuestion
    {
        get
        {
            var shown = ShownMessages;
            return shown.Count > 1 && shown[^1].Role == MessageRole.Agent && shown[^1].Answers(shown[^2]) ? shown[^2] : null;
        }
    }

    /// <summary>What Try Again runs: the task's own instruction (never a steer), while its error is still the newest message.</summary>
    public string? RetryInstruction => phase.Kind == AgentPhaseKind.Error && messages.LastOrDefault() is { Role: MessageRole.Error } last && last.Id == TaskErrorId
        ? messages.LastOrDefault(m => m is { Role: MessageRole.User, IsSteer: false })?.Text : null;

    public BarMessage? VoiceReply
    {
        get
        {
            if (hybridBar && Surface == BarSurface.Listening && isPushToTalkSession) return null;
            if (!errorDismissed && NewestError is { } error) return error;
            // A fresh hold starts small. Resuming a conversation brings its last answer back.
            return outcome is not null || (isListening && !isPushToTalkSession) ? LatestReply : null;
        }
    }

    // ---- What is shown

    public bool ShowsComposerToolbar => BarComposer.ShowsToolbar(Surface, panelIsKey, isListening, phase.IsBusy);
    public bool CanSend => !string.IsNullOrWhiteSpace(input);

    public string? LatencyText
    {
        get
        {
            static string Seconds(int ms) => L10n.Format("bar.seconds_short", (ms / 1000.0).ToString("0.0", L10n.Culture));
            return metrics?.FirstActionMs is { } a ? L10n.Format("bar.latency.first_action", Seconds(a))
                : metrics?.FirstTokenMs is { } t ? L10n.Format("bar.latency.first_token", Seconds(t))
                : metrics?.TurnMs is { } u ? L10n.Format("bar.latency.turn", Seconds(u)) : null;
        }
    }

    public string PauseText => L10n.Format("bar.seconds_short", voicePause.ToString("0.##", L10n.Culture));

    /// <summary>The activity without element ids: <c>Click #12 “Send”</c> reads <c>Click “Send”</c>.</summary>
    public string? DisplayActivity => string.IsNullOrWhiteSpace(activity) ? null : StripElementIds(activity.Trim());
    public static string StripElementIds(string text) => ElementId().Replace(text, "");
    [GeneratedRegex(@"#\d+\s*(?=[“„""])")] private static partial Regex ElementId();

    public (string Text, bool Emphasized) Headline => Surface switch
    {
        BarSurface.Confirming => (L10n.Tr("bar.headline.confirm"), true),
        BarSurface.Error => (L10n.Tr(TaskErrorId is not null && NewestError?.Id == TaskErrorId ? "bar.headline.error_task" : "bar.headline.error_attention"), true),
        BarSurface.Finished => (outcome switch
        {
            BarOutcome.Stopped => L10n.Tr("bar.headline.stopped"),
            BarOutcome.Described => L10n.Tr("bar.message.astra_clip"),
            BarOutcome.Local => Brand.Name,
            _ => LatestReply is null ? L10n.Tr("bar.headline.done") : Brand.Name,
        }, true),
        BarSurface.Clip => (clipStatus?.Title ?? "Astra", true),
        _ when phase.Kind == AgentPhaseKind.Paused => (L10n.Tr("bar.headline.paused"), false),
        _ when DisplayActivity is { } a => (a, true),
        _ => (L10n.Tr(phase.Kind == AgentPhaseKind.Starting ? "bar.headline.starting" : "bar.headline.thinking"), false),
    };

    public string TaskLabel => escapeArmed ? L10n.Tr("bar.task_label.escape_armed")
        : phase.Kind == AgentPhaseKind.Paused ? L10n.Tr("bar.task_label.paused")
        : DisplayActivity ?? L10n.Tr(phase.Kind switch
        {
            AgentPhaseKind.Starting => "bar.task_label.starting",
            AgentPhaseKind.Thinking => "bar.task_label.thinking",
            _ => "bar.task_label.working",
        });

    /// <summary>Task, permission, error and clip controls keep their own surfaces.</summary>
    public bool UsesHybridCard => hybridBar && Surface switch
    {
        BarSurface.Typing => setupHint is null,
        BarSurface.Finished or BarSurface.Conversation => LatestReply is not null && outcome != BarOutcome.Stopped,
        BarSurface.Listening or BarSurface.Transcribing => !isPushToTalkSession && NewestError is null,
        _ => false,
    };

    public bool CompactTask => hybridBar && Surface == BarSurface.Working && LatestReply is null;
    /// <summary>Parking a task never changes where the user placed the conversation.</summary>
    public BarAnchor DisplayAnchor => CompactTask && !taskDragged ? BarAnchor.Trailing : anchor;

    public bool ShowsHistory => UsesHybridCard ? historyExpanded && LatestReply is not null
        : Surface == BarSurface.Conversation || (Surface == BarSurface.Steering && panelIsKey && ShownMessages.Count > 1);

    public bool ShowsModelCheck => checkingModelId is not null && !phase.IsBusy && confirmation is null && clipStatus is null
        && !(isListening && isPushToTalkSession);

    /// <summary>Whether anything shows below the rows.</summary>
    public bool SheetIsVisible => UsesHybridCard
        ? LatestReply is not null || ShowsMemoryNote || (setupHint is not null && !phase.IsBusy && !isListening && confirmation is null && clipStatus is null)
        : Surface switch
        {
            BarSurface.Resting or BarSurface.Clip => false,
            BarSurface.Listening or BarSurface.Transcribing => VoiceReply is not null,
            BarSurface.Typing => setupHint is not null || ShowsMemoryNote,
            BarSurface.Working => LatestReply is not null,
            BarSurface.Finished => LatestReply is not null || setupHint is not null || ShowsMemoryNote,
            BarSurface.Steering => ShowsHistory || LatestReply is not null,
            BarSurface.Error => NewestError is not null,
            _ => true,
        };

    public static readonly SizeD DictationSize = new(440, 136);

    /// <summary>The voice surfaces' own size; null elsewhere.</summary>
    public SizeD? VoiceSize => Surface != BarSurface.Listening || UsesHybridCard ? null
        : !isPushToTalkSession ? DictationSize
        : new(VoiceReply is null ? VoicePillShape.Size.Width : DictationSize.Width, VoicePillShape.Size.Height);

    public double Width => Math.Min(maxWidth, CompactTask ? BarSurfaces.CompactTaskWidth
        : UsesHybridCard ? BarSurfaces.HybridWidth : VoiceSize?.Width ?? Surface.Width());
}
