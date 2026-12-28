namespace Hyperglide.Bar;

/// <summary>What the panel needs from its window; tests and the demo's snapshots use OffscreenBarWindow.</summary>
internal interface IBarWindow : IDisposable
{
    bool HasKeyboard { get; }
    /// <summary>On screen and not fading out.</summary>
    bool IsShown { get; }
    /// <summary>Never activates.</summary>
    void Show();
    void Hide();
    /// <summary>Takes the keyboard from whatever app has it and puts the caret at the end of the field.</summary>
    void TakeKeyboard();
    void FocusField();
    /// <summary>Hands the keyboard back to the app the user came from.</summary>
    void ReturnKeyboard();
    void SetClickThrough(bool on);
    void SetHiddenFromCapture(bool hidden);
    void Reposition();
    /// <summary>Physical pixels.</summary>
    RectD Frame { get; }
    /// <summary>The key or click being handled right now, null outside of one.</summary>
    InputStamp? CurrentInput { get; }
    bool ScreenReaderRunning { get; }
}

/// <summary>No desktop, no keyboard: focus is simulated.</summary>
internal sealed class OffscreenBarWindow(CommandPanel panel) : IBarWindow
{
    public bool HasKeyboard { get; private set; }
    public bool IsShown { get; private set; }
    public bool ClickThrough { get; private set; }
    public bool HiddenFromCapture { get; private set; }
    public RectD Frame { get; set; } = new(0, 0, 520, 44);
    public InputStamp? CurrentInput { get; set; }
    public bool ScreenReaderRunning { get; set; }
    public void Show() => IsShown = true;
    public void Hide() { IsShown = false; Key(false); panel.WindowGone(); }
    public void TakeKeyboard() => Key(true);
    public void FocusField() { }
    public void ReturnKeyboard() => Key(false);
    public void SetClickThrough(bool on) => ClickThrough = on;
    public void SetHiddenFromCapture(bool hidden) => HiddenFromCapture = hidden;
    public void Reposition() { }
    public void Dispose() { }
    private void Key(bool on) { if (HasKeyboard == on) return; HasKeyboard = on; panel.KeyboardMoved(on); }
}

/// <summary>The floating command bar: takes typing without staying in the way of the user's app, and is the agent loop's
/// IAgentUI. Everything on the dispatcher thread.</summary>
public sealed class CommandPanel : IPanelPresenting, IDisposable
{
    /// <summary>Enter or a click this soon after a card appears was already on its way: it doesn't approve.</summary>
    public const double ConfirmDelay = 0.4;
    /// <summary>How long a card stays open before it expires as declined.</summary>
    public const double ConfirmTimeout = 60;
    /// <summary>A question may reach the user on the phone: then it waits this long.</summary>
    public const double LongConfirmTimeout = 30 * 60;
    /// <summary>Characters. A longer one, such as a whole email, takes more than ConfirmTimeout to read.</summary>
    private const int LongQuestion = 300;
    private double confirmTimeout = ConfirmTimeout;
    /// <summary>Asked when the ordinary time is up: nobody is at the PC to answer.</summary>
    public Func<bool>? QuestionMayWait { get; set; }
    /// <summary>How long the bar stays click-through after the agent's pointer arrives under it.</summary>
    private const double ClickThroughSlack = 0.6;

    private readonly AppSettings settings;
    private readonly IModelCatalog catalog;
    private readonly StudioMode studio;
    private readonly BarPreferences preferences;
    private readonly IBarClock clock;
    private readonly EscapeArming escapeArming = new();
    private readonly Dictionary<string, IDisposable> timers = [];
    private TaskCompletionSource<bool>? confirming;
    private Guid? confirmToken;
    private double confirmShownAt, hoverSuppressedUntil, lastActivityAt = double.NegativeInfinity;
    private bool wasKeyBeforeConfirm, skipNextReturnResign, toldAboutKeyboard;
    private string? pendingActivity, restoredForPreviousConnection;
    private ConnectionIdentity? restoredConnection;
    private BarSurface lastSurface;

    internal BarModel Model { get; } = new();
    internal VoiceMeter Meter { get; } = new();
    internal IBarWindow Window { get; }
    internal IModelCatalog Catalog => catalog;
    internal IBarClock Clock => clock;
    internal StudioMode Studio => studio;

    public CommandPanel(AppSettings settings, IModelCatalog catalog, StudioMode studio, BarPreferences? preferences = null)
        : this(settings, catalog, studio, preferences ?? new(), SystemBarClock.Shared, p => new BarWindow(p)) { }

    internal CommandPanel(AppSettings settings, IModelCatalog catalog, StudioMode studio, BarPreferences preferences, IBarClock clock,
        Func<CommandPanel, IBarWindow> window)
    {
        (this.settings, this.catalog, this.studio, this.preferences, this.clock) = (settings, catalog, studio, preferences, clock);
        Model.Anchor = settings.BarAnchor;
        Model.HotKeyName = settings.HotKey(ShortcutRole.Glide)?.DisplayName ?? "";
        Model.MuteKeyName = settings.HotKey(ShortcutRole.Mute)?.DisplayName ?? "";
        Model.MicrophoneMuted = settings.MicrophoneMuted;
        Model.PushToTalk = settings.PushToTalk;
        Model.VoicePause = settings.VoiceCommitPause;
        Model.HybridBar = preferences.HybridBar;
        Look.AnimationsChoice = preferences.AnimationsChoice;
        Model.ModelId = settings.BarModelId;
        CatalogChanged();
        Window = window(this);
        ApplyCaptureVisibility();
        Model.Changed += ModelChanged;
        settings.PropertyChanged += SettingChanged;
        catalog.Changed += CatalogChanged;
        studio.Changed += ApplyCaptureVisibility;
        preferences.Changed += PreferencesChanged;
        AgentPointer.WillMove += AgentPointerWillMove;
    }

    public void Dispose()
    {
        ResolveConfirmation(false, restoreFocus: false);
        foreach (var t in timers.Values) t.Dispose();
        timers.Clear();
        settings.PropertyChanged -= SettingChanged;
        catalog.Changed -= CatalogChanged;
        studio.Changed -= ApplyCaptureVisibility;
        preferences.Changed -= PreferencesChanged;
        AgentPointer.WillMove -= AgentPointerWillMove;
        Window.Dispose();
    }

    // ---- Wiring beyond IPanelPresenting

    /// <summary>Gives up the model being checked (Escape or Cancel). The previous model and the draft stay.</summary>
    public Action? CancelModelCheck { get; set; }
    /// <summary>Asked before Try again repeats what is shown (AgentController.MayRepeatWhatIsShown).</summary>
    public Func<bool>? MayRetry { get; set; }
    /// <summary>Words on show that aren't sent yet: live, or being finished.</summary>
    public string? Heard => Model.LiveTranscript ?? Model.SettlingTranscript;
    /// <summary>What a task would be held with now, so words restored after a changed connection never go to yet another one.</summary>
    public Func<ConnectionIdentity?>? CurrentConnection { get; set; }
    /// <summary>The bar is about to take the keyboard: the last moment to see where the user worked.</summary>
    public Action? OnWillTakeKeyboard { get; set; }
    public Action? OnLostKeyboard { get; set; }
    /// <summary>A question waits for an answer: nothing should hide the bar.</summary>
    public bool HasPendingConfirmation => confirmToken is not null;
    /// <summary>The quiet after which spoken words go out, when it isn't the setting's pause.</summary>
    public void SetVoicePause(double seconds) => Model.VoicePause = seconds;
    public bool IsCheckingModel => Model.CheckingModelId is not null || catalog.CheckingModelId is not null;

    public IPanelDelegate? Delegate { get; set; }

    /// <summary>The square the sphere is drawn in, while the panel belongs beside it; null: the bar along the top. In pixels. Only the place
    /// and the look change: what is shown, typed and asked stays.</summary>
    public RectD? Sphere { get; private set; }
    public void DockTo(RectD? sphere)
    {
        if (Sphere == sphere) return;
        Sphere = sphere;
        Window.Reposition();
    }
    /// <summary>The panel was dragged beside the sphere: where his middle belongs, and whether it was let go.</summary>
    public Action<PointD, bool>? OnSphereDragged { get; set; }

    /// <summary>Something the user should know now, also when nothing shows. Never over a question, a task or words being heard.</summary>
    public void ShowNotice(string text)
    {
        if (HasPendingConfirmation || Model.IsListening || Model.SettlingTranscript is not null || Model.ClipStatus is not null) return;
        if (Model.Phase.IsBusy) AgentActivity(text); else ShowResult(text, BarOutcome.Local, true);
    }

    public bool IsVisible => Window.IsShown;
    public bool IsFocused => Window.HasKeyboard;

    private void After(string name, double seconds, Action action)
    {
        Cancel(name);
        timers[name] = clock.After(seconds, () => { timers.Remove(name); action(); });
    }
    private void Cancel(string name) { if (timers.Remove(name, out var t)) t.Dispose(); }

    private void SettingChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.Model) or nameof(AppSettings.AiActivationState): SetModel(settings.BarModelId); break;
            case nameof(AppSettings.HotKeyText): Model.HotKeyName = settings.HotKey(ShortcutRole.Glide)?.DisplayName ?? ""; break;
            case nameof(AppSettings.MuteHotKeyText): Model.MuteKeyName = settings.HotKey(ShortcutRole.Mute)?.DisplayName ?? ""; break;
            case nameof(AppSettings.MicrophoneMuted): Model.MicrophoneMuted = settings.MicrophoneMuted; break;
            // Whoever asked, and however he was stopped: a yes after "resume" must not reach what was asked before.
            case nameof(AppSettings.Halted) when settings.Halted: ResolveConfirmation(false); break;
            case nameof(AppSettings.PushToTalk): Model.PushToTalk = settings.PushToTalk; break;
            case nameof(AppSettings.VoiceCommitPause): Model.VoicePause = settings.VoiceCommitPause; break;
            case nameof(AppSettings.BarAnchor) when Model.Anchor != settings.BarAnchor:
                Model.Anchor = settings.BarAnchor;
                Window.Reposition();
                break;
        }
    }

    private void PreferencesChanged()
    {
        Look.AnimationsChoice = preferences.AnimationsChoice;
        if (Model.HybridBar == preferences.HybridBar) return;
        Model.HistoryExpanded = Model.ShowsEffortDial = false;
        Model.HybridBar = preferences.HybridBar;
    }

    private void CatalogChanged()
    {
        Model.ModelSections = catalog.MenuSections;
        Model.CheckingModelId = catalog.CheckingModelId;
        RefreshEffort();
    }

    private void ModelChanged()
    {
        if (lastSurface == Model.Surface) return;
        lastSurface = Model.Surface;
        ApplyCaptureVisibility();
    }

    /// <summary>The bar is left out of screenshots and recordings unless the user shows it in them, and a question never appears in one.</summary>
    private void ApplyCaptureVisibility()
    {
        bool deciding = HasPendingConfirmation || Model.Surface == BarSurface.Confirming;
        Window?.SetHiddenFromCapture(!studio.ShowBarInCapture || deciding);
        Model.ConfirmationPrivateInCapture = HasPendingConfirmation && (studio.IsActive || studio.ShowBarInCapture);
    }

    // ---- Showing and focus

    public void Show()
    {
        if (IsVisible) return;
        CatalogChanged();
        Model.IsOnScreen = true;
        Window.Show();
    }

    public void Hide()
    {
        Model.HistoryExpanded = Model.ShowsEffortDial = false;
        ClearNewThreadNotice();
        ClearMemoryNote();
        ResolveConfirmation(false, restoreFocus: false);
        // Hiding ends listening and a clip being recorded; a clip already sent brings the bar back with its description.
        if (Model.IsListening || Model.ClipStatus?.IsCapturing == true) Delegate?.PanelCancelledVoice();
        if (!IsVisible) return;
        Model.AutoShown = false;
        Model.IsHovered = false;
        Meter.Reset();
        Window.Hide();
    }

    /// <summary>Called by the window once it is really gone from the screen.</summary>
    internal void WindowGone()
    {
        Model.PanelIsKey = false;
        Model.IsOnScreen = false;
    }

    public void Toggle()
    {
        if (!HasPendingConfirmation && IsVisible && IsFocused) Hide(); else FocusInput();
    }

    public void FocusInput()
    {
        if (!IsFocused) WillTakeKeyboard();
        Show();
        Model.AutoShown = false; // The user opened it: it no longer hides by itself.
        Window.TakeKeyboard();
    }

    /// <summary>Gives the keyboard back without hiding the bar, before the agent acts in the user's app.</summary>
    public void ResignKeyFocus() => Window.ReturnKeyboard();

    private void WillTakeKeyboard()
    {
        toldAboutKeyboard = true;
        OnWillTakeKeyboard?.Invoke();
        After("keyboard", 1, () => { if (!IsFocused) LostKeyboard(); });
    }

    private void LostKeyboard()
    {
        if (!toldAboutKeyboard) return;
        toldAboutKeyboard = false;
        OnLostKeyboard?.Invoke();
    }

    /// <summary>The window got the keyboard or lost it.</summary>
    internal void KeyboardMoved(bool hasKeyboard)
    {
        if (!hasKeyboard) LostKeyboard();
        else if (!toldAboutKeyboard) WillTakeKeyboard();
        if (IsVisible) Model.PanelIsKey = hasKeyboard;
    }

    internal void RowClicked() => FocusInput();

    internal void DragEnded(BarAnchor anchor)
    {
        if (Model.CompactTask) Model.TaskDragged = true;
        Model.Anchor = anchor;
        settings.BarAnchor = anchor;
    }

    // ---- Voice

    public void SetListening(bool listening) => SetListening(listening, false);
    /// <summary>pushToTalk: a held shortcut, shown as the small waveform.</summary>
    public void SetListening(bool listening, bool pushToTalk)
    {
        Model.IsPushToTalkSession = listening && pushToTalk;
        if (listening) Model.ShowsEffortDial = false;
        Model.IsListening = listening;
        if (!listening) Meter.Reset();
    }

    public void SetVoiceLevel(float level) { if (Model.IsListening && IsVisible) Meter.Update(level); }

    public void SetLiveTranscript(string? text)
    {
        Model.LiveTranscript = string.IsNullOrEmpty(text) ? null : text;
        if (Model.LiveTranscript is not null) ClearVoiceTranscribing();
    }

    public void VoiceCommitted(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return;
        if (Model.Phase.IsBusy) Model.Append(MessageRole.User, trimmed, isSteer: true);
        else BeginVoiceTranscribing(trimmed);
    }

    public void BeginVoiceTranscribing(string preview)
    {
        if (Model.Phase.IsBusy) return;
        Model.SettlingTranscript = preview.Trim();
        After("settle", BarTiming.SettleTimeout, () => Model.SettlingTranscript = null);
    }

    public void ClearVoiceTranscribing()
    {
        Cancel("settle");
        Model.SettlingTranscript = null;
    }

    /// <summary>The global conversation shortcut: the bar comes up without the keyboard. A waiting question covers the
    /// listening state, so nothing starts under it.</summary>
    public void ToggleConversation()
    {
        if (!Model.IsListening && HasPendingConfirmation) return;
        Show();
        ToggleVoiceFromKeyboard();
    }

    /// <summary>Only Hyperglide's own use of the microphone.</summary>
    internal void ToggleMute() => settings.MicrophoneMuted = !settings.MicrophoneMuted;
    internal void ToggleVoice() => Delegate?.PanelToggledVoice();
    internal void ToggleVoiceFromKeyboard()
    {
        bool wasListening = Model.IsListening;
        ToggleVoice();
        if (wasListening && IsFocused) Window.FocusField();
    }

    // ---- Models

    public void SetModel(string modelId)
    {
        if (Model.ModelId != modelId) Model.ShowsEffortDial = false;
        Model.ModelId = modelId;
        RefreshEffort();
    }

    private void RefreshEffort()
    {
        Model.EffortOptions = Model.ModelId.Length == 0 ? [] : catalog.EffortOptions(Model.ModelId);
        Model.Effort = Model.ModelId.Length == 0 ? "" : catalog.SelectedEffort(Model.ModelId);
    }

    internal void SelectModel(string id)
    {
        Delegate?.PanelSelectedModel(id);
        CatalogChanged();
        SetModel(settings.BarModelId);
        RefocusAfterMenu();
    }

    internal void SelectEffort(string level)
    {
        // Not while a picked model is checked, a task runs or a clip is under way: the pill stays as it was.
        if (!IsCheckingModel && !Model.Phase.IsBusy && Model.ClipStatus is null) Delegate?.PanelSelectedEffort(level);
        RefreshEffort();
    }

    internal void CancelCheck()
    {
        CancelModelCheck?.Invoke();
        // Without the hook, or when it couldn't cancel, the catalog still says what is true.
        CatalogChanged();
        SetModel(settings.BarModelId);
        RefocusAfterMenu();
    }

    /// <summary>While a picked model is checked nothing goes out: text stays in the field. False, changing nothing, otherwise.</summary>
    public bool HoldDraftWhileCheckingModel(string text)
    {
        if (!IsCheckingModel) return false;
        PreserveDraftIfEmpty(text);
        return true;
    }

    internal void RefocusAfterMenu() { if (IsFocused) Window.FocusField(); }

    // ---- Hints, drafts, local messages

    public void SetSetupHint(string? text, string? actionTitle = null, Action? action = null)
    {
        var value = string.IsNullOrWhiteSpace(text) ? null : text;
        var title = value is null || string.IsNullOrWhiteSpace(actionTitle) ? null : actionTitle;
        Model.SetupHintAction = title is null ? null : action;
        Model.SetupHintActionTitle = title;
        Model.SetupHint = value;
    }

    public void PreserveDraftIfEmpty(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return;
        skipNextReturnResign = true;
        if (Model.CanSend) return;
        Model.Input = trimmed;
        restoredForPreviousConnection = null; // Kept for setup: the words stay until the user sends them.
    }

    public void SetClipStatus(BarClipStatus? status)
    {
        Model.ClipStatus = status;
        if (status is not null) ClearVoiceTranscribing();
    }

    /// <summary>A clip's description, shown like a finished task's reply. autoShown: the clip opened the bar, so it hides
    /// again after the description collapses. Display only, never an instruction.</summary>
    public void ShowClipResult(string text, bool autoShown) => ShowResult(text, BarOutcome.Described, autoShown);

    /// <summary>Something was shown that the user may answer to; right before it stands there.</summary>
    public event Action? Told;
    public void ShowLocalMessage(string text, bool isError = false)
    {
        ClearVoiceTranscribing();
        // A successful Hide or Start must not bring the dismissed bar back.
        if (text.Length == 0 || !(IsVisible || isError) || HasPendingConfirmation) return;
        Told?.Invoke();
        if (Model.Phase.IsBusy) AgentActivity(text);
        else if (isError) { Show(); AgentError(text); }
        else ShowResult(text, BarOutcome.Local, false);
    }

    private void ShowResult(string text, BarOutcome outcome, bool autoShown)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || Model.Phase.IsBusy) return;
        Model.ClipStatus = null;
        ClearVoiceTranscribing();
        Model.Append(MessageRole.Agent, trimmed, source: outcome);
        Model.Outcome = outcome;
        bool wasVisible = IsVisible;
        Show();
        if (!wasVisible || autoShown) Model.AutoShown = true;
        StartCollapseTimer();
    }

    /// <summary>What Jarvis has just noted about the user. It stays until the next task, or until the bar goes.</summary>
    public void ShowMemoryNote(string text, Action undo)
    {
        Told?.Invoke();
        Model.SetMemoryNote(text, undo);
        if (Model.Phase.IsBusy) return; // Shown when the task has ended.
        bool wasVisible = IsVisible;
        Show();
        if (!wasVisible) Model.AutoShown = true;
        StartCollapseTimer();
    }
    public void ClearMemoryNote() => Model.SetMemoryNote(null);

    public void NoteStopRequested() => Model.StopRequested = true;

    public void ClearConversation()
    {
        Cancel("collapse");
        Model.ResetConversation(null);
        Model.Outcome = null;
        Model.TaskErrorId = null;
        Model.Metrics = null;
        ClearVoiceTranscribing();
        Model.NewThreadNotice = true;
        After("notice", BarTiming.NewThreadNotice, () => Model.NewThreadNotice = false);
        RefocusAfterMenu();
    }

    private void ClearNewThreadNotice()
    {
        Cancel("notice");
        Model.NewThreadNotice = false;
    }

    internal void RequestNewConversation()
    {
        if (HasPendingConfirmation) return;
        if (Model.Phase.IsBusy) AgentActivity(L10n.Tr("local_cmd.msg.busy_new_conversation"));
        else Delegate?.PanelRequestedNewConversation();
    }

    // ---- IAgentUI

    public void AgentPhaseChanged(AgentPhase phase)
    {
        bool wasBusy = Model.Phase.IsBusy, isError = phase.Kind == AgentPhaseKind.Error;
        // The agent reports the message just before switching to Error: that message ended the task.
        if (isError && Model.Phase != phase) Model.TaskErrorId = Model.Messages.LastOrDefault() is { Role: MessageRole.Error } m ? m.Id : null;
        Model.Phase = phase;
        if (phase.IsBusy) { ClearVoiceTranscribing(); return; }
        Cancel("activity");
        pendingActivity = null;
        Model.Activity = null;
        // After a double Escape the global monitor saw first, the bar's own second press is still coming and must not hide it.
        if (Model.StopRequested) Model.EscapeArmed = false; else DisarmEscape();
        if (!wasBusy) return;
        if (isError)
        {
            if (IsVisible) return;
            Model.AutoShown = true;
            Show();
            StartCollapseTimer();
            return;
        }
        Model.Outcome = Model.StopRequested ? BarOutcome.Stopped : BarOutcome.Done;
        if (!IsVisible && Model.LatestReply is not null && !Model.StopRequested)
        {
            Model.AutoShown = true; // The final reply comes back by itself, never with the keyboard.
            Show();
        }
        StartCollapseTimer();
    }

    public void AgentActivity(string? text)
    {
        pendingActivity = text;
        double wait = lastActivityAt + BarTiming.HeadlineMinInterval - clock.Now;
        if (wait <= 0) FlushActivity();
        else if (!timers.ContainsKey("activity")) After("activity", wait, FlushActivity);
    }

    private void FlushActivity()
    {
        Cancel("activity");
        lastActivityAt = clock.Now;
        Model.Activity = pendingActivity;
    }

    public void AgentSaying(string? text) => Model.ShowReplyPreview(text, Model.Phase.IsBusy);

    public void AgentSaid(string text)
    {
        Model.Append(MessageRole.Agent, text, joinReply: Model.Phase.IsBusy);
        if (Model.Phase.IsBusy || Model.Outcome is null || IsVisible) return;
        Model.AutoShown = true;
        Show();
        StartCollapseTimer();
    }

    public void AgentError(string text) => Model.Append(MessageRole.Error, text);
    public void AgentMetrics(TurnMetrics metrics) => Model.Metrics = metrics;

    public void AgentTaskStarted(string instruction)
    {
        ClearNewThreadNotice();
        ClearMemoryNote();
        if (!Model.Phase.IsBusy) Model.TaskDragged = false;
        Model.HistoryExpanded = Model.ShowsEffortDial = false;
        // A failed instant command retries through the model while the same task is still active.
        if (!Model.Phase.IsBusy || Model.Messages.LastOrDefault() is not { Role: MessageRole.User } last || last.Text != instruction)
            Model.Append(MessageRole.User, instruction);
        Cancel("activity");
        pendingActivity = null;
        Model.Activity = null;
        Model.Metrics = null;
        Model.Outcome = null;
        Model.StopRequested = false;
        Model.ErrorDismissed = false;
        DisarmEscape();
        ClearVoiceTranscribing();
        Model.TaskStartedAt = clock.Now;
        Model.AutoShown = false; // A bar on screen when a task starts is the user's.
        Cancel("collapse");
        ResignKeyFocus(); // The task acts in the user's app.
    }

    public void AgentNeedsAISetup(string instruction) => PreserveDraftIfEmpty(instruction);

    /// <summary>Words a connection that is gone never got go back into an empty field. Until they are edited, the next change
    /// of connection takes them away again: they are never offered to yet another account.</summary>
    public void AgentInstructionNotSent(string instruction)
    {
        var trimmed = instruction.Trim();
        if (trimmed.Length == 0 || Model.CanSend) return;
        Model.Input = restoredForPreviousConnection = trimmed;
        restoredConnection = CurrentConnection?.Invoke();
    }

    public void AgentConnectionChanged(string? unsent)
    {
        ResolveConfirmation(false, restoreFocus: false);
        if (restoredForPreviousConnection is { } restored)
        {
            restoredForPreviousConnection = null;
            if (Model.Input == restored) Model.Input = "";
        }
        ClearConversation();
        if (unsent is not null) Model.Append(MessageRole.User, unsent);
    }

    // ---- Finished

    /// <summary>Counts only while the bar is neither hovered nor focused. A bar that came back by itself hides again.</summary>
    private void StartCollapseTimer()
    {
        double elapsed = 0;
        void Tick()
        {
            if (Model.IsListening || Model.HistoryExpanded || Model.ShowsEffortDial || HasPendingConfirmation) elapsed = 0;
            else if (!Model.IsHovered && !Model.PanelIsKey) elapsed += BarTiming.CollapseTick;
            var shown = Model.Surface == BarSurface.Error ? Model.NewestError?.Text : Model.LatestReply?.Text;
            if (elapsed < Math.Max(BarTiming.CollapseDelay(BarTiming.WordCount(shown)), Model.MemoryNote is null ? 0 : BarTiming.MemoryNote)) { After("collapse", BarTiming.CollapseTick, Tick); return; }
            Model.Outcome = null;
            if (Model.AutoShown) Hide();
        }
        After("collapse", BarTiming.CollapseTick, Tick);
    }

    // ---- Confirmation

    public Task<bool> AgentConfirmAsync(string question)
    {
        // A newer question declines the pending one and inherits its focus state.
        bool wasKey = confirming is not null ? wasKeyBeforeConfirm : IsVisible && IsFocused;
        ResolveConfirmation(false, restoreFocus: false);
        if (settings.Halted) return Task.FromResult(false);
        Told?.Invoke();
        var token = Guid.NewGuid();
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        confirming = answer;
        confirmToken = token;
        wasKeyBeforeConfirm = wasKey;
        confirmShownAt = clock.Now;
        Window.SetHiddenFromCapture(true); // Before the card is drawn.
        Model.ConfirmationAttemptRefused = false;
        Model.ConfirmationId = token;
        Model.Confirmation = question;
        ApplyCaptureVisibility();
        // Never grabs the keyboard to ask: keys meant for another app would land on the card.
        if (wasKey) FocusInput(); else Show();
        confirmTimeout = ConfirmTimeout;
        After("confirm", ConfirmTimeout, () =>
        {
            if (confirmToken != token) return;
            if (question.Length <= LongQuestion && QuestionMayWait?.Invoke() != true) { ResolveConfirmation(false); return; }
            confirmTimeout = LongConfirmTimeout;
            After("confirm", LongConfirmTimeout - ConfirmTimeout, () => { if (confirmToken == token) ResolveConfirmation(false); });
        });
        return answer.Task;
    }

    /// <summary>The card's buttons. Declining works at once unless the agent's own input did it; approving needs the current
    /// card, inside its reading window, and conscious input.</summary>
    internal void AnswerConfirmation(Guid id, bool approved)
    {
        if (confirming is null || confirmToken != id) return;
        var pressed = Window.CurrentInput;
        if (pressed is { IsSynthetic: true }) { if (approved) Model.ConfirmationAttemptRefused = true; return; }
        if (!approved || ConfirmationInput.IsExpired(confirmShownAt, clock.Now, confirmTimeout)) { ResolveConfirmation(false); return; }
        if (IsVisible && Model.Surface == BarSurface.Confirming && ConfirmationInput.AdmitsButton(pressed, confirmShownAt, clock.Now,
                Window.ScreenReaderRunning, ConfirmDelay, confirmTimeout)) ResolveConfirmation(true);
        else Model.ConfirmationAttemptRefused = true;
    }

    /// <summary>The card says that a spoken answer is being listened for.</summary>
    public void SetHearsAnswer(bool on) => Model.ConfirmationHearsAnswer = on && HasPendingConfirmation;

    /// <summary>A clear spoken yes or no, recognized on this PC. A yes needs the card on show and still valid, like a button.</summary>
    public void AnswerByVoice(bool approved, double minimumAge = 0)
    {
        if (confirming is null) return;
        if (!approved || ConfirmationInput.IsExpired(confirmShownAt, clock.Now, confirmTimeout)) { ResolveConfirmation(false); return; }
        if (IsVisible && Model.Surface == BarSurface.Confirming && clock.Now - confirmShownAt >= Math.Max(ConfirmDelay, minimumAge)) ResolveConfirmation(true);
    }

    private void ResolveConfirmation(bool approved, bool restoreFocus = true)
    {
        Cancel("confirm");
        var answer = confirming;
        confirming = null;
        confirmToken = null;
        Model.ConfirmationId = null;
        Model.ConfirmationHearsAnswer = false;
        Model.ConfirmationAttemptRefused = false;
        Model.Confirmation = null;
        ApplyCaptureVisibility();
        if (answer is null) return;
        // The agent acts in the user's app after a yes; after a no the keyboard goes back if it was only taken to answer.
        if (restoreFocus && (approved || !wasKeyBeforeConfirm)) ResignKeyFocus();
        answer.TrySetResult(approved);
    }

    // ---- Keys

    internal void TextEdited()
    {
        restoredForPreviousConnection = null; // Edited, even back to the same words: the field is the user's now.
        if (Model.Surface == BarSurface.Error && Model.Input.Length > 0) Model.ErrorDismissed = true;
    }

    internal void HandleReturn()
    {
        var text = Model.Input.Trim();
        if (confirming is not null)
        {
            var pressed = Window.CurrentInput;
            if (pressed is { IsSynthetic: true }) { Model.ConfirmationAttemptRefused = true; return; }
            if (text.Length > 0)
            {
                // Typed words answer the card as a steer, never as a yes.
                Model.Input = "";
                ResolveConfirmation(false, restoreFocus: false);
                Submit(text);
                ResignKeyFocus();
                return;
            }
            if (Model.Input.Length > 0) { Model.Input = ""; return; } // Whitespace is only cleared.
            if (ConfirmationInput.IsExpired(confirmShownAt, clock.Now, confirmTimeout)) { ResolveConfirmation(false); return; }
            if (IsVisible && IsFocused && Model.Surface == BarSurface.Confirming
                && ConfirmationInput.AdmitsReturn(pressed, confirmShownAt, clock.Now, ConfirmDelay, confirmTimeout)) ResolveConfirmation(true);
            else Model.ConfirmationAttemptRefused = true;
            return;
        }
        if (IsCheckingModel || text.Length == 0) return;
        if (restoredForPreviousConnection is { } restored && Model.Input == restored
            && !ConnectionIdentity.Continues(restoredConnection, CurrentConnection?.Invoke()))
        {
            restoredForPreviousConnection = null;
            Model.Input = "";
            Model.Append(MessageRole.Error, L10n.Tr("agent.error.connection_changed"));
            return;
        }
        skipNextReturnResign = false;
        restoredForPreviousConnection = null;
        Model.Input = "";
        Model.ErrorDismissed = true;
        Submit(text);
        if (skipNextReturnResign) skipNextReturnResign = false; // AI setup opened: the draft is back in the field.
        else ResignKeyFocus();
    }

    private void Submit(string text)
    {
        if (Model.Phase.IsBusy) Model.Append(MessageRole.User, text, isSteer: true);
        Delegate?.PanelSubmitted(text);
    }

    internal void Retry()
    {
        if (IsCheckingModel || Model.RetryInstruction is not { } instruction) return;
        if (MayRetry?.Invoke() == false) return; // It was said on another connection; the conversation is gone.
        Model.ErrorDismissed = true;
        Delegate?.PanelSubmitted(instruction);
        ResignKeyFocus();
    }

    internal void Stop()
    {
        ResolveConfirmation(false, restoreFocus: false);
        Delegate?.PanelRequestedStop();
    }

    internal void HandleEscape()
    {
        if (Window.CurrentInput is { IsSynthetic: true }) return;
        if (Model.ShowsEffortDial && !HasPendingConfirmation) { Model.ShowsEffortDial = false; RefocusAfterMenu(); return; }
        if (confirming is null && IsCheckingModel) { CancelCheck(); return; }
        if (confirming is null && (Model.IsListening || Model.ClipStatus is not null)) { Delegate?.PanelCancelledVoice(); return; }
        if (Model.UsesHybridCard && Model.HistoryExpanded) { Model.HistoryExpanded = false; return; }
        var r = escapeArming.HandlePress(clock.Now, confirming is not null, Model.Phase.IsBusy, Model.Input.Length > 0, Model.Surface == BarSurface.Error);
        if (r.DeclineConfirmation) { ResolveConfirmation(false); return; }
        if (r.StopTask) { DisarmEscape(); Delegate?.PanelRequestedStop(); return; }
        if (r.ConsumedByStop) { DisarmEscape(); return; }
        if (r.ArmStop)
        {
            Model.EscapeArmed = true;
            After("escape", EscapeArming.Window, DisarmEscape);
        }
        if (r.ClearInput) Model.Input = "";
        else if (r.DismissError) Model.ErrorDismissed = true;
        else if (r.Hide) Hide();
    }

    private void DisarmEscape()
    {
        Cancel("escape");
        escapeArming.Reset();
        Model.EscapeArmed = false;
    }

    /// <summary>The focused bar gets its own Escape key, so that press is already taken. Elsewhere Escape only ends voice or a
    /// clip: it never answers a question the user isn't looking at, and stopping a task takes the monitor's double press.</summary>
    public bool HandleGlobalEscape()
    {
        if (IsFocused) return true;
        if (HasPendingConfirmation || !(Model.IsListening || Model.ClipStatus is not null)) return false;
        Delegate?.PanelCancelledVoice();
        return true;
    }

    // ---- Pointer

    internal bool HoverAllowed => IsVisible && !timers.ContainsKey("clickThrough") && clock.Now >= hoverSuppressedUntil;

    /// <summary>The agent's pointer is heading for point. Screenshots leave the bar out, so a target under it is fair game:
    /// clicks fall through to the app below until shortly after the pointer gets there.</summary>
    internal void AgentPointerWillMove(PointD point, double duration)
    {
        hoverSuppressedUntil = clock.Now + BarTiming.HoverSuppression;
        Model.IsHovered = false;
        if (!IsVisible || !Window.Frame.Inset(-4, -4).Contains(point)) return;
        Window.SetClickThrough(true);
        After("clickThrough", Math.Max(0, duration) + ClickThroughSlack, () => Window.SetClickThrough(false));
    }
}
