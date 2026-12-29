using System.Windows.Media;
namespace Hyperglide;

// All members are used on the WPF dispatcher thread unless a comment says otherwise.
// All points and rectangles are PHYSICAL screen pixels (see Geometry.cs).

public static class SyntheticInput
{
    /// <summary>dwExtraInfo of every SendInput event Hyperglide posts, so low-level hooks can tell it from the user's.</summary>
    public const nint EventTag = 0x46524545;
}

public static class Brand
{
    public const string Name = ProductName.Display;
    public static readonly Color Accent = Color.FromRgb(0xFF, 0x6B, 0x29);
    public static readonly Color AccentSoft = Color.FromArgb(0x2E, 0xFF, 0x6B, 0x29);
    public static string Version => typeof(Brand).Assembly.GetName().Version?.ToString(3) ?? "dev";
}

// ---- Perception -> actuation

/// <summary>An element of the latest observation. NativeElement is the live UI Automation element (type private to Platform).</summary>
public sealed record ResolvedElement(UIElementInfo Info, object? NativeElement, int Pid);

public interface IElementResolving
{
    ResolvedElement? Resolve(int elementId);
    Canvas CurrentCanvas { get; }
    ScreenObservation? LastObservation { get; }
    /// <summary>Whether the place looks as it did on the picture the last observation was read from. Null: it wasn't read from one.</summary>
    Task<bool?> LooksSameAsync(RectD place) => Task.FromResult<bool?>(null);
}

/// <summary>Perception engine extras the app wires up.</summary>
public interface IPerceptionEngine : IPerceiving, IElementResolving
{
    /// <summary>Windows of this process are never the "front app": the last other foreground window is used.</summary>
    void NoteTaskStarted();
    void StopCapture();
    /// <summary>One frame of the monitor under the cursor (or of the front window), JPEG or PNG. Null when capture fails.</summary>
    Task<byte[]?> CaptureStillAsync(bool frontWindowOnly, bool png);
}

// ---- Overlay

public sealed record ResolvedAnnotation(AnnotationKind Kind, RectD? Rect, ValueList<PointD> Points, string? Label,
    Color? Color, int? ElementId, bool UsesFallbackLabel = false)
{
    public bool IsStep => Kind is not (AnnotationKind.Note or AnnotationKind.Path) && !string.IsNullOrWhiteSpace(Label);

    public bool MarksSameTarget(ResolvedAnnotation other)
    {
        if (Kind is AnnotationKind.Note or AnnotationKind.Path || other.Kind is AnnotationKind.Note or AnnotationKind.Path) return false;
        if (Rect is not { IsEmpty: false } a || other.Rect is not { IsEmpty: false } b) return false;
        double shared = a.Intersection(b).Area;
        if (shared <= 0) return false;
        if (ElementId is { } id && id == other.ElementId) return true;
        return shared >= 0.8 * (a.Area + b.Area - shared);
    }
}

public interface IOverlayPresenting
{
    Guid ShowAnnotation(ResolvedAnnotation annotation);
    void RemoveAnnotation(Guid id);
    void ClearAnnotations();
    void MoveAgentCursor(PointD point, TimeSpan duration);
    void ShowClickRipple(PointD point);
    void HideAgentCursor();
    void SetWorking(bool working);
    /// <summary>Starts the 8 s expiry (unless the settings keep drawings).</summary>
    void TaskEnded();
    /// <summary>Real pointer travel from the activity monitor; dismisses drawings past 6 px when the setting is on.</summary>
    void UserPointerMoved(PointD point);
    /// <summary>The agent moved the pointer: new origin, no dismissal.</summary>
    void AgentPointerMoved(PointD point);
    bool HasAnnotations { get; }
}

// ---- Command bar

public enum SettingsSection { Ai, Voice, Transcription, Commands, Shortcuts, AstraClips, Behavior, Phone, Control, Permissions, Assistant, About }

/// <summary>Where the AI settings open. ProviderId only with Provider.</summary>
public enum SettingsAITargetKind { Overview, Catalog, Connections, Provider }
public sealed record SettingsAITarget(SettingsAITargetKind Kind, string? ProviderId = null)
{
    public static readonly SettingsAITarget Overview = new(SettingsAITargetKind.Overview);
    public static readonly SettingsAITarget Catalog = new(SettingsAITargetKind.Catalog);
    public static readonly SettingsAITarget Connections = new(SettingsAITargetKind.Connections);
    public static SettingsAITarget Provider(string id) => new(SettingsAITargetKind.Provider, id);
}

public interface IPanelDelegate
{
    void PanelSubmitted(string text);
    void PanelRequestedStop();
    void PanelToggledVoice();
    void PanelCancelledVoice();
    void PanelRequestedNewConversation();
    void PanelRequestedSettings();
    void PanelRequestedAISetup(SettingsAITarget target);
    void PanelSelectedModel(string modelId);
    void PanelSelectedEffort(string level);
    void PanelRequestedShelf();
}

/// <summary>One model in the bar's menu, and a provider's group of them. Built by the Settings project's provider
/// catalog, shown by the bar.</summary>
public sealed record ModelMenuChoice(string Id, string Name, string Detail);
public sealed record ModelMenuSection(string Id, string Title, IReadOnlyList<ModelMenuChoice> Choices);

/// <summary>What the bar needs to know about models; implemented in Hyperglide.Settings.</summary>
public interface IModelCatalog
{
    IReadOnlyList<ModelMenuSection> MenuSections { get; }
    string DisplayName(string modelId);
    /// <summary>Levels low to high; empty = no level picker.</summary>
    IReadOnlyList<string> EffortOptions(string modelId);
    string SelectedEffort(string modelId);
    string EffortLabel(string level);
    string EffortDetail(string level);
    /// <summary>The model a quick choice is checking now, or null.</summary>
    string? CheckingModelId { get; }
    event Action? Changed;
}

/// <summary>The floating command bar, also the agent loop's IAgentUI.</summary>
public interface IPanelPresenting : IAgentUI
{
    IPanelDelegate? Delegate { get; set; }
    bool IsVisible { get; }
    bool IsFocused { get; }
    void Show();
    void Hide();
    void Toggle();
    void FocusInput();
    void SetListening(bool listening);
    void SetVoiceLevel(float level);
    void SetLiveTranscript(string? text);
    /// <summary>"" = no AI chosen yet.</summary>
    void SetModel(string modelId);
    void SetSetupHint(string? text, string? actionTitle = null, Action? action = null);
    void PreserveDraftIfEmpty(string text);
    void VoiceCommitted(string text);
    void BeginVoiceTranscribing(string preview);
    void ClearVoiceTranscribing();
    void NoteStopRequested();
    /// <summary>A short status line that isn't part of a task (a local command's answer).</summary>
    void ShowLocalMessage(string text, bool isError = false);
    /// <summary>Escape handled by the app's global monitor. True when the bar consumed it.</summary>
    bool HandleGlobalEscape();
    void ClearConversation();
}

public interface ITrayIcon : IDisposable
{
    void SetBusy(bool busy);
    void ShowNotification(string title, string text);
}
/// <summary>Menu actions of the tray icon, supplied by the app.</summary>
public sealed record TrayActions(Action ToggleBar, Action Stop, Action ToggleConversation, Action NewConversation,
    Action ShowShelf, Action OpenSettings, Action ShowOnboarding, Action Quit, Func<bool> CanStop, Func<bool> IsConversationOn);

// ---- Voice

public enum SpeechListeningMode { Continuous, PushToTalk }

public abstract record SpeechCommitResult
{
    public sealed record Empty : SpeechCommitResult;
    public sealed record Committed(string Text) : SpeechCommitResult;
    public sealed record Transcribing(string Preview) : SpeechCommitResult;
}

public interface ISpeechListening
{
    bool IsListening { get; }
    Action<string>? OnPartial { get; set; }
    Action<string>? OnUtterance { get; set; }
    Action? OnCommitEmpty { get; set; }
    /// <summary>0…1, about 20 times a second.</summary>
    Action<float>? OnLevel { get; set; }
    Action<string>? OnError { get; set; }
    /// <summary>Key went down: open the microphone now, so the first word isn't lost. Dropped by CancelPreRoll.</summary>
    void BeginPreRoll();
    void CancelPreRoll();
    Task StartAsync(SpeechListeningMode mode);
    void Stop();
    SpeechCommitResult StopAndCommit();
    void CancelPendingDeliveries();
}

public enum VoiceModelPhase { NotInstalled, Downloading, Preparing, Ready, Failed }
public sealed record VoiceModelState(VoiceModelPhase Phase, double Progress = 0, string? Error = null);

public interface IVoiceModelStore
{
    VoiceModelState State(VoiceAccuracy model);
    string SizeText(VoiceAccuracy model);
    /// <summary>Downloads after an explicit user action, verifies and loads.</summary>
    Task DownloadAsync(VoiceAccuracy model);
    void CancelDownload(VoiceAccuracy model);
    void Delete(VoiceAccuracy model);
    /// <summary>Loads the selected installed model in the background.</summary>
    void Prepare();
    event Action? Changed;
}

public sealed record AudioInputDevice(string Id, string Name, bool IsDefault);
/// <summary>The six-second input test in Settings: reports level and transcript, sends nothing.</summary>
public interface IMicrophoneCheck
{
    IReadOnlyList<AudioInputDevice> Devices();
    /// <summary>Calls back on the UI thread when an input comes, goes or becomes Windows' default, until disposed.</summary>
    IDisposable? Watch(Action changed) => null;
    Task<string?> RunAsync(TimeSpan duration, Action<float> onLevel, CancellationToken cancel);
}

/// <summary>The downloadable voice of Jarvis. There is no other: without it nothing is read aloud.</summary>
public interface IJarvisVoice
{
    VoiceModelState State { get; }
    string SizeText { get; }
    /// <summary>After an explicit user action. Never throws; the state says what failed.</summary>
    Task DownloadAsync();
    void CancelDownload();
    void Delete();
    event Action? Changed;
}

public enum VoiceSampleResult { Saved, TooLittle, SeveralVoices, Failed }

/// <summary>Knows the user by voice, from a sample recorded in Settings. All on this PC. UI thread.</summary>
public interface IOwnerVoice
{
    /// <summary>The downloadable model that compares voices.</summary>
    VoiceModelState State { get; }
    string SizeText { get; }
    bool HasSample { get; }
    /// <summary>After an explicit user action. Never throws; the state says what failed.</summary>
    Task DownloadAsync();
    void CancelDownload();
    /// <summary>Only what makes the voice recognizable is kept, not the recording.</summary>
    Task<VoiceSampleResult> RecordAsync(TimeSpan duration, Action<float> onLevel, CancellationToken cancel);
    /// <summary>Deletes the sample and the model.</summary>
    void Forget();
    event Action? Changed;
}

public interface IReplySpeaker { void Speak(string text); void Stop(); }

/// <summary>Held: records the screen and system sound, then asks GPT-6.3 Astra through Codex.</summary>
public interface IAstraClips
{
    bool IsRecording { get; }
    bool IsBusy { get; }
    void Begin();
    void End();
    void Cancel();
    Action<string>? OnStatus { get; set; }
    Action<string>? OnResult { get; set; }
    Action<string>? OnError { get; set; }
}

// ---- Input

public interface IUserActivityMonitoring
{
    bool AgentActive { get; set; }
    Action? OnUserTakeover { get; set; }
    Action? OnUserIdle { get; set; }
    Action? OnEscape { get; set; }
    Action? OnDoubleEscape { get; set; }
    /// <summary>Every real pointer move (throttled to about 30 a second).</summary>
    Action<PointD>? OnPointerMoved { get; set; }
    void Start();
    void Stop();
}

public interface IGlobalHotKeys : IDisposable
{
    /// <summary>Registers or replaces a role's shortcut (null = off). Null result = fine; otherwise a localized problem
    /// and the previous shortcut stays. onUp fires when the main key or any modifier is released.</summary>
    string? Set(ShortcutRole role, HotKeyCombo? combo, Action onDown, Action onUp);
    /// <summary>While true no shortcut fires (recording one in Settings).</summary>
    bool Suspended { get; set; }
}

// ---- Permissions and system

/// <summary>Windows has no Accessibility or Screen Recording switch. What can be missing: microphone access, and
/// reading or controlling elevated windows while Hyperglide itself is not elevated.</summary>
public enum PermissionKind { Microphone, ElevatedApps }
public enum PermissionState { Granted, Denied, NotDetermined }
public interface IPermissionsProviding
{
    PermissionState State(PermissionKind kind);
    void OpenSystemSettings(PermissionKind kind);
    bool RestartElevated();
}

/// <summary>HKCU Run key.</summary>
public interface ILoginItem { bool IsEnabled { get; set; } }

/// <summary>Secrets in Windows Credential Manager. Throws on failure; never logs values. Any thread.</summary>
public interface ISecretStore
{
    string? Read(string name);
    void Write(string name, string value);
    void Delete(string name);
}

public interface ISettingsWindow { void Show(SettingsSection? section = null, SettingsAITarget? target = null); void Close(); bool IsOpen { get; } }
public interface IOnboardingWindow { void Show(); bool IsOpen { get; } }

// ---- Local (Polish and English) commands

public enum LocalCommandOutcome { NotACommand, Handled, Failed }
public sealed record LocalCommandResult(LocalCommandOutcome Outcome, string? Message = null)
{
    public static readonly LocalCommandResult NotACommand = new(LocalCommandOutcome.NotACommand);
}
/// <summary>Everything typed or said goes here before the agent. Implemented in Hyperglide.Commands.</summary>
public interface ILocalCommands
{
    Task<LocalCommandResult> TryRunAsync(string text, InputSource source, CancellationToken cancel);
    /// <summary>What a phrase would do, for Settings' preview; nil-like empty string when it goes to the assistant.</summary>
    string Preview(string text);
    void ShowShelf();
}
/// <summary>What local commands ask of the app. Implemented by Hyperglide.App.</summary>
public interface ILocalCommandHost
{
    AppSettings Settings { get; }
    Task<string?> SelectModelAsync(string modelId);
    string? SelectEffort(string level);
    void OpenSettings(SettingsSection? section);
    void NewConversation();
    void SetConversation(bool on);
    void HideBar();
    void ClearDrawings();
    void StopTask();
    void SubmitToAgent(string instruction);
    Task<bool> ConfirmAsync(string question);
    bool IsTaskRunning { get; }
}

// ---- Access from the phone

public enum PhonePhase { Off, Checking, NoTailscale, TailscaleOff, SignedOut, NoCertificates, PortTaken, AddressTaken, Public, Failed, Ready }
public sealed record PhoneStatus(PhonePhase Phase, string Host = "", bool IsPaired = false, bool IsConnected = false);
/// <summary>What pairs a phone: a code, the page's address, and both as a picture to scan.</summary>
public sealed record PhoneInvite(string Code, string Address, DateTimeOffset Until, byte[] Picture);
public interface IPhoneCenter
{
    PhoneStatus Status { get; }
    event Action? Changed;
    Task SetOnAsync(bool on);
    Task CheckAsync();
    /// <summary>A new code, in place of the one before; null when the page isn't up.</summary>
    PhoneInvite? Invite();
    void Unpair();
    void HangUp();
    /// <summary>The phone's page has allowed notifications.</summary>
    bool CanNotify { get; }
    Task<bool> TestNotificationAsync();
}

public enum CallPhase { Idle, Dialing, Ringing, Answered }
/// <summary>PhoneOffline: the account exists, but no app is signed in to it. Silent: answered, but the two found no common sound.</summary>
public enum CallResult { Answered, NoAnswer, Declined, Cancelled, WrongAccount, NoSuchPhone, PhoneOffline, Refused, Unreachable, Silent }

/// <summary>Whether Jarvis can be rung. WrongAccount: the service turned it down, and it isn't tried again until something changes.</summary>
public enum CallReception { Off, Connecting, Ready, WrongAccount, Unreachable }

/// <summary>Calls the user's phone over Linphone, from an account of Jarvis' own to the user's, and takes calls the other way. UI thread.</summary>
public interface IPhoneCalls
{
    CallPhase Phase { get; }
    /// <summary>What became of the last call, and what the service said.</summary>
    CallResult? Last { get; }
    string Detail { get; }
    /// <summary>Sound came back from the phone in the last call.</summary>
    bool HeardPhone { get; }
    bool HasPassword { get; }
    /// <summary>Kept in Windows' credential store. Empty: deleted.</summary>
    void SavePassword(string password);
    /// <summary>4 to 8 digits, pressed on the phone to approve a risky step in a call. Kept in the credential store. Empty: deleted.
    /// ArgumentException for anything else.</summary>
    void SaveCode(string code);
    bool HasCode { get; }
    /// <summary>Both names and the password are there.</summary>
    bool IsReady { get; }
    CallReception Reception { get; }
    /// <summary>A real call, in which the user talks with him.</summary>
    Task<CallResult> TalkAsync();
    Task<CallResult> TryAsync();
    void HangUp();
    event Action? Changed;
}
