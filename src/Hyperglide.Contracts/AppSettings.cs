using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
namespace Hyperglide;

public enum MouseSpeed { Instant, Fast, Balanced, Deliberate }
public enum ProviderImageMode { Automatic, Always, Never }
public enum AIActivationState { Unconfigured, Skipped, Activated }
public enum BarAnchor { Leading, Center, Trailing }
/// <summary>What Hyperglide looks like: the bar along the top of the screen, or Jarvis as a sphere with the same panel beside him.</summary>
public enum InterfaceMode { Bar, Avatar }

/// <summary>User preferences: %LOCALAPPDATA%\Hyperglide\settings.json, written atomically shortly after a change.
/// Written on the UI thread, read on any. Collections are replaced, never mutated. Provider logic (readiness, activation, catalog) is in
/// Hyperglide.Settings. An instance with a null path is an in-memory draft or test instance and never writes.</summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    public const string UnselectedModelId = "";
    public const string AstraClipModelId = "codex/gpt-6.3-astra";
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string? path;
    private readonly JsonObject values;
    private readonly Dictionary<string, object?> cache = [];
    private Timer? saveTimer;
    private readonly Lock gate = new(), writing = new();
    private const int SaveDelayMs = 300, SaveRetryMs = 3000;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppSettings(string? path = null)
    {
        this.path = path;
        values = Load(path);
    }
    public static string DefaultPath => Path.Combine(ProductName.DataFolder, "settings.json");

    private static JsonObject Load(string? path)
    {
        if (path is null || !File.Exists(path)) return [];
        if (Parse(FileRetry.Run(() => File.ReadAllText(path))) is { } saved) return saved;
        // Kept, so nothing the user saved is lost silently.
        try { File.Copy(path, path + ".damaged", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { return Parse(File.ReadAllText(path + ".bak")) ?? []; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
    /// <summary>Null when it is damaged. A name that comes twice shows only when the object is looked into.</summary>
    private static JsonObject? Parse(string text)
    {
        try { return JsonNode.Parse(text) is JsonObject o && o.Count >= 0 && !o.ContainsKey("") ? o : null; }
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
    }

    private T Get<T>(T fallback, [CallerMemberName] string name = "")
    {
        lock (gate)
        {
            if (cache.TryGetValue(name, out var c)) return (T)c!;
            T value = fallback;
            if (values[Key(name)] is { } node)
                try { value = node.Deserialize<T>(Json) ?? fallback; } catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
            cache[name] = value;
            return value;
        }
    }
    private void Put<T>(T value, [CallerMemberName] string name = "")
    {
        lock (gate)
        {
            if (EqualityComparer<T>.Default.Equals(Get(value, name), value) && values.ContainsKey(Key(name))) return;
            cache[name] = value;
            values[Key(name)] = JsonSerializer.SerializeToNode(value, Json);
        }
        PropertyChanged?.Invoke(this, new(name));
        if (path is not null) (saveTimer ??= new Timer(_ => Save())).Change(SaveDelayMs, Timeout.Infinite);
    }
    /// <summary>On a timer thread, where an exception would end the app: a file still blocked is tried again later.</summary>
    private void Save()
    {
        try { Flush(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { saveTimer?.Change(SaveRetryMs, Timeout.Infinite); }
    }
    private static string Key(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    /// <summary>Writes pending changes now (also called on exit).</summary>
    public void Flush()
    {
        if (path is null) return;
        lock (writing) // Not the gate: a blocked file must not hold up the UI thread's next change.
        {
            string json;
            lock (gate) json = values.ToJsonString(Json);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            FileRetry.Run(() => FileRetry.WriteThrough(temp, System.Text.Encoding.UTF8.GetBytes(json)));
            FileRetry.Replace(temp, path);
            // A second copy, for a disk that lost the first. Not needed to go on.
            try { FileRetry.WriteThrough(path + ".bak", System.Text.Encoding.UTF8.GetBytes(json)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
    public AppSettings MakeDraft()
    {
        var draft = new AppSettings();
        lock (gate) foreach (var (k, v) in values) draft.values[k] = v?.DeepClone();
        return draft;
    }

    // AI
    public string Model { get => Get("sonnet"); set => Put(value); }
    public AIActivationState AiActivationState { get => Get(AIActivationState.Unconfigured); set => Put(value); }
    public Dictionary<string, string> ProviderBaseUrls { get => Get(new Dictionary<string, string>()); set => Put(value); }
    public Dictionary<string, ProviderImageMode> ProviderImageModes { get => Get(new Dictionary<string, ProviderImageMode>()); set => Put(value); }
    /// <summary>Last model per provider id ("claude" for Claude Code), without the provider prefix.</summary>
    public Dictionary<string, string> ProviderModels { get => Get(new Dictionary<string, string>()); set => Put(value); }
    public HashSet<string> HiddenProviders { get => Get(new HashSet<string>()); set => Put(value); }
    public HashSet<string> SavedProviders { get => Get(new HashSet<string>()); set => Put(value); }
    public string Effort { get => Get("low"); set => Put(value); }
    public Dictionary<string, string> CodexEfforts { get => Get(new Dictionary<string, string>()); set => Put(value); }
    public Dictionary<string, string> LearnedReasoningEfforts { get => Get(new Dictionary<string, string>()); set => Put(value); }
    /// <summary>When Claude's plan is used up, FallbackProvider goes on, until the plan is renewed.</summary>
    public bool SwitchOnLimit { get => Get(false); set => Put(value); }
    public string FallbackProvider { get => Get("codex"); set => Put(value); }
    /// <summary>While the other one stands in: the model to come back to, and when (ISO 8601).</summary>
    public string ReturnToModel { get => Get(""); set => Put(value); }
    public string ReturnAt { get => Get(""); set => Put(value); }
    public string CustomInstructions { get => Get(""); set => Put(value); }
    public string ClaudePath { get => Get(""); set => Put(value); }
    public string CodexPath { get => Get(""); set => Put(value); }
    public ScreenshotPolicy ScreenshotPolicy { get => Get(ScreenshotPolicy.Auto); set => Put(value); }
    /// <summary>1024, 1280 or 1568.</summary>
    public int ScreenshotWidth { get => Get(1280) is 1024 or 1280 or 1568 ? Get(1280) : 1280; set => Put(value); }
    public bool CropScreenshotsToWindow { get => Get(true); set => Put(value); }
    public int MaxStepsPerTask { get => Math.Clamp(Get(80), 1, 500); set => Put(value); }
    public bool InstantCommands { get => Get(true); set => Put(value); }
    public bool ModelInterpretsCommands { get => Get(true); set => Put(value); }
    public bool HasSeenInterpretationNotice { get => Get(false); set => Put(value); }

    // Voice
    /// <summary>"pl", "en-US", …; "" = the Windows display language.</summary>
    public string VoiceLocale { get => Get(""); set => Put(value); }
    public string VoiceInputDeviceId { get => Get(""); set => Put(value); }
    public string VoiceInputDeviceName { get => Get(""); set => Put(value); }
    /// <summary>Hyperglide doesn't open this PC's microphone, not even after a restart, until the user takes it back. Other programs keep theirs, and a call has the phone's.</summary>
    public bool MicrophoneMuted { get => Get(false); set => Put(value); }
    public bool PushToTalk { get => Get(true); set => Put(value); }
    public VoiceCommitMode VoiceCommitMode { get => Get(VoiceCommitMode.Auto); set => Put(value); }
    public double VoiceCommitPause { get => Math.Clamp(Get(0.7), 0.3, 5); set => Put(value); }
    public VoiceAccuracy VoiceAccuracy { get => Get(VoiceAccuracy.ParakeetV3); set => Put(value); }
    public bool SpeakReplies { get => Get(false); set => Put(value); }
    /// <summary>Questions and errors are read as well while <see cref="SpeakReplies"/> is on, and replies are in the manner of Jarvis.</summary>
    public bool JarvisMode { get => Get(false); set => Put(value); }
    /// <summary>Whatever is read aloud is read by Jarvis, so the model has to write it for him, in English.</summary>
    public bool AnswersAsJarvis => JarvisMode || SpeakReplies;
    /// <summary>The microphone stays open and "Jarvis" begins an instruction.</summary>
    public bool WakeWord { get => Get(false); set => Put(value); }
    public WakeSensitivity WakeSensitivity { get => Get(WakeSensitivity.Normal); set => Put(value); }
    /// <summary>A question about a step can also be answered aloud: the microphone opens for the answer.</summary>
    public bool ConfirmByVoice { get => Get(false); set => Put(value); }
    /// <summary>What the loudspeakers play is taken out of what the microphone hears.</summary>
    public bool CancelEcho { get => Get(true); set => Put(value); }
    /// <summary>Only the voice whose sample was recorded is obeyed.</summary>
    public bool OnlyMyVoice { get => Get(false); set => Put(value); }

    // Commands
    public List<CommandAlias> CommandAliases { get => Get(new List<CommandAlias>()); set => Put(value); }
    public HashSet<CommandFamily> DisabledCommands { get => Get(new HashSet<CommandFamily>()); set => Put(value.Where(f => f.CanBeDisabled()).ToHashSet()); }

    // Shortcuts ("" = switched off)
    public string HotKeyText { get => Get(HotKeyCombo.ControlAltSpace.StorageString); set => Put(value); }
    public string ConversationHotKeyText { get => Get(HotKeyCombo.ControlAltD.StorageString); set => Put(value); }
    public string AstraClipHotKeyText { get => Get(HotKeyCombo.ControlAltV.StorageString); set => Put(value); }
    public string HaltHotKeyText { get => Get(HotKeyCombo.ControlAltQ.StorageString); set => Put(value); }
    public string MuteHotKeyText { get => Get(HotKeyCombo.ControlAltJ.StorageString); set => Put(value); }
    public HotKeyCombo? HotKey(ShortcutRole role) => role switch
    {
        ShortcutRole.Glide => HotKeyCombo.Parse(HotKeyText) ?? HotKeyCombo.ControlAltSpace,
        ShortcutRole.Conversation => HotKeyCombo.Parse(ConversationHotKeyText),
        ShortcutRole.Halt => HotKeyCombo.Parse(HaltHotKeyText),
        ShortcutRole.Mute => HotKeyCombo.Parse(MuteHotKeyText),
        _ => HotKeyCombo.Parse(AstraClipHotKeyText),
    };
    public void SetHotKey(ShortcutRole role, HotKeyCombo? combo)
    {
        var s = combo?.StorageString ?? "";
        if (role == ShortcutRole.Glide) { if (combo is not null) HotKeyText = s; }
        else if (role == ShortcutRole.Conversation) ConversationHotKeyText = s;
        else if (role == ShortcutRole.Halt) HaltHotKeyText = s;
        else if (role == ShortcutRole.Mute) MuteHotKeyText = s;
        else AstraClipHotKeyText = s;
    }

    // Astra clips
    public bool AstraClipConsent { get => Get(false); set => Put(value); }

    // Behavior
    public MouseSpeed MouseSpeed { get => Get(MouseSpeed.Fast); set => Put(value); }
    public bool KeepAnnotations { get => Get(false); set => Put(value); }
    public bool DismissOnMouseMove { get => Get(true); set => Put(value); }
    public bool PresentationMode { get => Get(false); set => Put(value); }
    public bool PauseOnUserInput { get => Get(true); set => Put(value); }
    public bool ConfirmEveryChange { get => Get(false); set => Put(value); }
    public BarAnchor BarAnchor { get => Get(BarAnchor.Center); set => Put(value); }
    /// <summary>What was said is kept on this PC, and a new conversation is told of it.</summary>
    public bool RememberConversations { get => Get(false); set => Put(value); }
    /// <summary>What the user told him to remember goes to the AI with their tasks.</summary>
    public bool UseFacts { get => Get(true); set => Put(value); }
    /// <summary>He also keeps lasting facts from an ordinary conversation, unasked.</summary>
    public bool LearnFacts { get => Get(true); set => Put(value); }
    /// <summary>The user stopped everything. Nothing starts again before they say so, also after a restart.</summary>
    public bool Halted { get => Get(false); set => Put(value); }
    /// <summary>What buttons and menus turned out to do is kept on this PC for the next task.</summary>
    public bool LearnInterfaces { get => Get(true); set => Put(value); }
    /// <summary>Notifications of the apps in WatchedApps are read and told of.</summary>
    public bool ReadNotifications { get => Get(false); set => Put(value); }
    public IReadOnlyList<WatchedApp> WatchedApps { get => Get<IReadOnlyList<WatchedApp>>([]); set => Put(value); }
    public NoticeDetail NoticeDetail { get => Get(NoticeDetail.Count); set => Put(value); }
    /// <summary>Who wrote is also said aloud and shown on the phone, where others may hear or see it.</summary>
    public bool SayNoticeSender { get => Get(false); set => Put(value); }
    /// <summary>The page for the phone, over Tailscale only.</summary>
    public bool PhoneAccess { get => Get(false); set => Put(value); }
    /// <summary>The address Tailscale was told to pass on to Hyperglide, until that is taken back. Kept, so that a later start can still do it.</summary>
    public string PhoneServedAt { get => Get(""); set => Put(value); }
    /// <summary>The Linphone account Jarvis calls from, and the user's own. The password is in the credential store.</summary>
    public string JarvisSipName { get => Get(""); set => Put(value); }
    public string UserSipName { get => Get(""); set => Put(value); }
    /// <summary>Where Jarvis writes to the user. It is told to no AI model.</summary>
    public string UserMailAddress { get => Get(""); set => Put(value); }
    /// <summary>While nobody is at the PC: a notification, and urgent things ring unless CallOnlyWhenAsked.</summary>
    public bool PhoneAlerts { get => Get(false); set => Put(value); }
    /// <summary>Then what he has to tell on his own account is a notification, however urgent.</summary>
    public bool CallOnlyWhenAsked { get => Get(true); set => Put(value); }
    /// <summary>Hours of the day between which only a call the user asked for rings. The same twice: none.</summary>
    public int QuietFrom { get => Get(22); set => Put(value); }
    public int QuietTo { get => Get(8); set => Put(value); }
    /// <summary>In a call the user can answer him and give him tasks; and he takes nothing before the call code was entered.</summary>
    public bool TalkInCalls { get => Get(false); set => Put(value); }
    /// <summary>The user can ring him from their own Linphone account. Only together with TalkInCalls.</summary>
    public bool ReceiveCalls { get => Get(false); set => Put(value); }
    public bool CallCodeFirst { get => Get(false); set => Put(value); }
    /// <summary>What happened meanwhile is also said aloud when the user is back.</summary>
    public bool SpeakSummary { get => Get(true); set => Put(value); }
    /// <summary>The times of the calls the user asked for, with semicolons between them; empty when there is none.</summary>
    public string PlannedCallAt { get => Get(""); set => Put(value); }
    /// <summary>The link of an issue on GitHub: a comment by anyone but who opened it rings. And what of it was seen (IssueSeen).</summary>
    public string WatchedIssue { get => Get(""); set => Put(value); }
    public string WatchedIssueState { get => Get(""); set => Put(value); }
    public InterfaceMode Interface { get => Get(InterfaceMode.Bar); set => Put(value); }
    /// <summary>As the interface the sphere is also there while nothing happens, unless it is told otherwise.</summary>
    public bool AvatarStays { get => Get(true); set => Put(value); }
    /// <summary>Jarvis as a sphere of light on the desktop, besides the bar: its size in 1/96 inch, and also there while nothing happens.</summary>
    public bool ShowSphere { get => Get(false); set => Put(value); }
    public int SphereSide { get => Get(300); set => Put(value); }
    public double SphereOpacity { get => Get(1.0); set => Put(value); }
    public bool SphereStays { get => Get(false); set => Put(value); }
    /// <summary>Its middle as a share of the screen; null: the lower right corner of the main screen.</summary>
    public double? SphereX { get => Get<double?>(null); set => Put(value); }
    public double? SphereY { get => Get<double?>(null); set => Put(value); }
    public string SphereScreen { get => Get(""); set => Put(value); }
    /// <summary>Programs during which it is gone, besides anything in full screen.</summary>
    public string SphereAwayFrom { get => Get(""); set => Put(value); }
    public bool HasCompletedOnboarding { get => Get(false); set => Put(value); }
    public InterfaceLanguage InterfaceLanguage { get => Get(InterfaceLanguage.System); set { Put(value); if (path is not null) L10n.SetSelection(value); } }

    // Recording (OBS Studio WebSocket; the password is in ISecretStore under "obs-websocket")
    public string ObsAddress { get => Get("ws://127.0.0.1:4455"); set => Put(value); }

    public bool IsAIActivated => AiActivationState == AIActivationState.Activated;
    public string BarModelId => IsAIActivated ? Model : UnselectedModelId;
    public static TimeSpan GlideDuration(MouseSpeed s) => TimeSpan.FromMilliseconds(s switch { MouseSpeed.Instant => 0, MouseSpeed.Fast => 70, MouseSpeed.Balanced => 180, _ => 450 });

    public AgentSettings AgentSettings(ConnectionIdentity? connection = null) => new()
    {
        Model = Model, Effort = Effort, MaxStepsPerTask = MaxStepsPerTask, ScreenshotPolicy = ScreenshotPolicy,
        CustomInstructions = CustomInstructions, JarvisMode = AnswersAsJarvis, ClaudePath = ClaudePath, InstantCommands = InstantCommands,
        AiActivated = IsAIActivated, Connection = connection,
    };
}
