using System.Security.Cryptography;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Hyperglide.Backends;
using Hyperglide.Bar;
using Hyperglide.Commands;
using Hyperglide.Core;
using Hyperglide.Platform;
using Hyperglide.Mail;
using Hyperglide.Phone;
using Hyperglide.Settings;
using Hyperglide.Voice;
namespace Hyperglide.App;

/// <summary>The app: makes every part, connects them, and decides who gets the microphone, the screen and the bar (upstream
/// AppDelegate). Everything here runs on the UI thread. Parts of this class: .Setup (which model may start, hints),
/// .Voice (push to talk and conversation), .Clips (Astra), .Commands (what is typed or said).</summary>
internal sealed partial class Hyperglide : IPanelDelegate, IDisposable
{
    private static readonly TimeSpan SettingsDebounce = TimeSpan.FromMilliseconds(600);

    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private readonly AppSettings settings = new(AppSettings.DefaultPath);
    private readonly CredentialStore secrets = new();
    private readonly APIKeyStore keys;
    private readonly AiModels models;
    private readonly BarPreferences barPreferences = new(BarPreferences.DefaultPath);
    private readonly StudioMode studio;
    private readonly ForegroundTracker tracker = new();
    private readonly PerceptionEngine perception;
    private readonly Overlay overlay;
    private readonly ActionExecutor executor;
    private readonly CommandPanel panel;
    private readonly TrayIcon tray;
    private readonly AgentUIFanout fanout;
    private readonly ModelSessionRouter session;
    private readonly LimitFallback fallback;
    private readonly AgentController agent;
    private readonly ConversationMemory memory;
    private readonly InterfaceMemory interfaces;
    private readonly PhoneCenter phone;
    private readonly PhoneCalls calls;
    private readonly Mailbox mailbox;
    private readonly GoogleCalendar calendar;
    private readonly ClaudeStartupCoordinator claudeStartup;
    private readonly HttpClient http = new();
    private readonly ClaudeShelfInterpreter shelfClaude;
    private readonly LocalCommands commands;
    private readonly VoiceModelStore voiceModels;
    private readonly AwayObserver away = new();
    private readonly JarvisVoice jarvis;
    private readonly ReplySpeaker speaker;
    private readonly SpeechListener speech;
    private readonly WakeListener wake;
    private readonly MicrophoneCheck microphone;
    private readonly OwnerVoice owner;
    private readonly VoiceCues cues = new();
    private readonly AstraClips clips;
    private readonly UserActivityMonitor activity = new();
    private readonly GlobalHotKeys hotKeys = new();
    private readonly ShortcutCenter shortcuts;
    private readonly SettingsWindow settingsWindow;
    private readonly OnboardingWindow onboarding;
    private readonly DispatcherTimer settingsTimer;
    private bool disposed;

    public Hyperglide()
    {
        keys = new APIKeyStore(new DelegateKeyVault(secrets.Read, secrets.Write, secrets.Delete));
        // Before anything can edit an address.
        keys.RecordStartupAddresses(ModelPreset.All.Where(p => p.UsesSavedKey).Select(p => (p.Id, Address: settings.KeyAddress(p)))
            .Where(p => p.Address is not null).Select(p => KeyValuePair.Create(p.Id, p.Address!)));
        CodexAppServer.ConfiguredPath = () => settings.CodexPath;
        models = new AiModels(settings, keys);
        studio = new StudioMode(settings, barPreferences);

        perception = new PerceptionEngine(settings, tracker);
        overlay = new Overlay(settings, studio);
        MakeControl();
        executor = new ActionExecutor(perception, overlay, settings, tracker) { Log = AppLog.Write };
        panel = new CommandPanel(settings, models, studio, barPreferences) { Delegate = this };

        voiceModels = new VoiceModelStore(settings);
        jarvis = new JarvisVoice(settings);
        speaker = new ReplySpeaker(settings, jarvis);
        speaker.Unvoiced += () => ui.BeginInvoke(TellVoiceIsMissing);
        speech = new SpeechListener(settings, voiceModels, speaker, away);
        wake = new WakeListener(settings, voiceModels, speaker, away);
        microphone = new MicrophoneCheck(settings, voiceModels, speech);
        owner = new OwnerVoice(settings, Path.Combine(ProductName.DataFolder, "Memory", "voice.bin"),
            data => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser), data => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser));
        owner.Attach(speaker, speech, wake);
        clips = new AstraClips(settings, CodexClipAnalysis.For(settings, () => settings.ReasoningEffort(AppSettings.AstraClipModelId)), speaker, away);
        // Don't speak into the microphone, nor into the system sound of a clip or a recording. A conversation doesn't hear Jarvis, so
        // he answers in it, once the user has finished.
        fanout = new AgentUIFanout(panel, speaker, () => clips.IsRecording || studio.IsActive
            || (settings.JarvisMode && speech.IsListening && !manualVoiceStarting && !ptt.IsListeningOrStarting ? speech.IsMidUtterance : IsVoiceActive), () => settings.JarvisMode)
        {
            OnAsked = text => { actions.Write(LogKind.Asked, text); memory!.Heard(features?.IsAgreed(text) == true ? $"(said yes to this, which the assistant had proposed) {text}" : text); NoteTask(text); features?.TaskBegan(text); }, OnReplied = text => { features?.Told(); memory!.Said(text); promise.Said(text); desk.Say("jarvis", text); },
            OnTaskStarted = TaskStarted, OnNeedsAISetup = AISetupRequired,
            OnConnectionChanged = () => { interrupted = false; KeepOwed(); promise.Drop(); overlay.ClearAnnotations(); overlay.HideAgentCursor(); },
        };

        // Readable only by this Windows account.
        memory = new ConversationMemory(Path.Combine(ProductName.DataFolder, "Memory", "conversations.bin"),
            data => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser), data => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser),
            () => settings.RememberConversations, () => models.AgentSettings().Connection is { } c ? c.Provider + "|" + c.Destination : "");

        interfaces = new InterfaceMemory(Path.Combine(ProductName.DataFolder, "Memory", "interfaces.bin"),
            data => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser), data => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser), () => settings.LearnInterfaces);

        var efforts = new ReasoningEffortStore(() => settings.LearnedReasoningEfforts, learned => ui.BeginInvoke(() => settings.LearnedReasoningEfforts = learned));
        session = new ModelSessionRouter(() => settings.ApiPreset() is not null,
            () => new ClaudeSession(ClaudeLaunchConfig),
            () => new HTTPModelSession(SessionConfig, null, efforts) { OnDataRetentionRefusal = settings.HandleDataRetentionRefusal },
            () => settings.ApiPreset()?.Backend == ModelBackend.OpenCode,
            () => new OpenCodeSession(() => { try { return SessionConfig(); } catch (Exception e) when (e is APIKeyAccessException or HTTPModelSessionException) { return null; } }));
        agent = new AgentController(new MeteredSession(session, turn => NoteAiUse(Assistant.AiPurpose.Task, turn)), perception, executor, fanout, models.AgentSettings, LaunchConfig)
        {
            FrontmostAppId = () => ForegroundTracker.FrontApp is { } front && front.Pid != Environment.ProcessId ? front.AppId : null,
            FrontmostIsSelf = () => tracker.OwnWindowInFront,
            EffectiveEffort = () => settings.ReasoningEffort(settings.Model),
            MayStartAI = current => startGate.Check(current, this) is null,
            LocateCli = s => Task.Run(() => ClaudeCLI.Locate(s.ClaudePath) is not null),
            ClassifyError = e => e switch
            {
                ClaudeSessionException { Kind: ClaudeSessionErrorKind.CliNotFound } => ModelSessionErrorKind.CliNotFound,
                ClaudeSessionException { Kind: ClaudeSessionErrorKind.AccountChanged } => ModelSessionErrorKind.AccountChanged,
                ModelSessionException m => m.Kind,
                _ => ModelSessionErrorKind.Other,
            },
            OnPhaseChange = PhaseChanged,
            Recall = text => memory!.Recall(text), Facts = facts.ForModel, Context = text => features?.ForTask(text), OnRemember = r => TellNote(notes.Take(r.Fact, r.Quote, r.Replaces)), OnLog = actions.Write, Interfaces = interfaces,
        };
        fallback = new(settings, models)
        {
            OnSwitched = name =>
            {
                var text = L10n.Format("settings.fallback.switched", name);
                fanout.AgentActivity(text);
                desk.Say("jarvis", text);
                if (settings.JarvisMode) fanout.Say(L10n.Format("voice.jarvis.switched", name));
            },
        };
        agent.OnUsageLimit = fallback.SwitchAsync;
        // The connection a task, a pause or a clip uses stays as it is until that ends, and no model is activated meanwhile.
        bool IsInUse(string id) => ModelStartGate.IsInUse(id, agent.Phase.IsBusy, agent.ConnectionInUse?.Provider,
            settings.IsAIActivated ? settings.ProviderId() : null, clips.IsBusy);
        keys.IsInUse = IsInUse;
        models.IsConnectionInUse = IsInUse;
        models.IsActivationBusy = () => agent.Phase.IsBusy || clips.IsBusy;
        models.ModelActivated += ModelActivated;
        lastSeenConnection = models.AgentSettings().Connection;
        claudeStartup = new ClaudeStartupCoordinator(PrewarmAgent, _ => { });

        shelfClaude = new ClaudeShelfInterpreter(() => settings.UsesClaudeCode() && settings.ModelInterpretsCommands
            && settings.Model.Trim() is { Length: > 0 } model && ClaudeCLI.Locate(settings.ClaudePath) is { } cli ? new ClaudeShelfLaunch(cli, model) : null);
        commands = new LocalCommands(this, new LocalCommandServices
        {
            Secrets = secrets,
            CaptureScreen = () => perception.CaptureStillAsync(false, false),
            BarHasKeyboard = () => panel.IsFocused,
            Models = new ShelfModels(settings, settings.UsesClaudeCode, () => settings.ApiPreset()?.Backend, SelectedConfig,
                () => !agent.Phase.IsBusy && !panel.HasPendingConfirmation && ModelMayStart, http, shelfClaude, settings.HandleDataRetentionRefusal),
            ModelName = models.DisplayName,
            EffortOptions = models.EffortOptions,
        })
        {
            OnRecording = on => studio.IsRecording = on,
            OnProgress = text => panel.ShowLocalMessage(text),
            OnKeepText = panel.PreserveDraftIfEmpty,
            KeepsBarInRecording = () => studio.ShowBarInCapture,
        };

        phone = new PhoneCenter(settings, secrets);
        calls = new PhoneCalls(settings, secrets, text => TelephoneSpeech.MakeAsync(jarvis, text));
        mailbox = new Mailbox(settings, secrets, address => ProgramStart.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true })?.Dispose());
        calendar = new GoogleCalendar(secrets, address => ProgramStart.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true })?.Dispose());
        executor.Mail = mailbox;
        MakeFeatures();
        shortcuts = new ShortcutCenter(settings, hotKeys);
        var loginItem = new LoginItem();
        interfaces.OnForgotten = () => copies.Erase(Path.Combine("Memory", "interfaces.bin"));
        var services = new SettingsServices(settings, secrets, models, shortcuts, voiceModels, microphone, new ElevatingPermissions(Quit), loginItem)
        {
            ShowOnboarding = () => onboarding!.Show(),
            Owner = owner, Jarvis = jarvis, TestJarvis = () => speaker.Preview(L10n.Tr("voice.jarvis.greeting")),
            ForgetConversations = () => { memory.Forget(); copies.Erase(Path.Combine("Memory", "conversations.bin")); }, Control = Control, Features = features, Interfaces = interfaces, Phone = phone, Calls = calls, Mail = mailbox, Notices = noticeReader,
            Bar = new(() => barPreferences.HybridBar, on => barPreferences.HybridBar = on, () => studio.ShowBarInCapture, on => studio.ShowBarInCapture = on,
                () => commands.Shelf.ShownInCapture, on => commands.Shelf.ShownInCapture = on, () => barPreferences.Animations, on => barPreferences.Animations = on),
        };
        settingsWindow = new SettingsWindow(services);
        onboarding = new OnboardingWindow(services);
        onboarding.Finished += () => { _ = RefreshStatusAsync(); ShowPanel(); };

        tray = new TrayIcon(new TrayActions(TogglePanel, StopTask, ConversationPressed, NewConversation, commands.ShowShelf,
                () => settingsWindow.Show(), onboarding.Show, Quit, () => agent.Phase.IsBusy || commands.IsBusy, () => manualVoiceStarting || speech.IsListening || wake.IsConversing),
            settings, studio, barPreferences, new TrayExtras(overlay.ClearAnnotations, () => loginItem.IsEnabled, on =>
            {
                try { loginItem.IsEnabled = on; }
                catch (InvalidOperationException e) { panel.Show(); panel.AgentError(e.Message); }
            }, () => settingsWindow.Show(SettingsSection.About), () => settings.Halted, on => { if (on) Halt(); else Resume(); }));

        settingsTimer = new(DispatcherPriority.Normal, ui) { Interval = SettingsDebounce };
        settingsTimer.Tick += (_, _) => { settingsTimer.Stop(); ConnectionSettingsChanged(); };
    }

    // ---- Launch and quit

    public void Launch(bool atLogin)
    {
        panel.SetModel(settings.BarModelId);
        panel.CancelModelCheck = models.CancelSelection;
        panel.CurrentConnection = () => models.AgentSettings().Connection;
        panel.MayRetry = () => !settings.Halted && agent.MayRepeatWhatIsShown();
        panel.OnWillTakeKeyboard = commands.Targets.BarWillTakeKeyboard;
        panel.OnLostKeyboard = commands.Targets.BarLostKeyboard;
        panel.SetVoicePause(settings.VoiceCommitPause);
        WireVoice();
        WirePhone();
        WireNotices();
        WireWake();
        WireMicrophone();
        WireClips();
        WireActivity();
        WireSphere();
        WireShortcuts();
        WireFeatures();
        settings.PropertyChanged += SettingChanged;
        keys.Changed += KeysChanged;
        CodexAccountTracker.Shared.Changed += CodexChanged;
        L10n.Changed += LanguageChanged;
        studio.Changed += StudioChanged;
        away.Away += ResetVoice;
        phone.Launch();

        if (VoiceLanguages.For(settings) is not null) voiceModels.Prepare(); // Only a model already on the disk; never downloads.
        jarvis.Prepare();
        if (!settings.HasCompletedOnboarding) onboarding.Show();
        else if (!atLogin) ShowPanel();

        // Claude Code starts now, so the first instruction doesn't pay for it.
        _ = claudeStartup.LaunchAsync(settings.UsesClaudeCode(), settings.ClaudePath);
        _ = RefreshStatusAsync();
    }

    private void Quit() => Application.Current.Shutdown();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        settings.PropertyChanged -= SettingChanged;
        keys.Changed -= KeysChanged;
        CodexAccountTracker.Shared.Changed -= CodexChanged;
        L10n.Changed -= LanguageChanged;
        studio.Changed -= StudioChanged;
        settingsTimer.Stop();
        // One part that fails to close must not keep the others open: above all the microphone, the hooks and the CLIs.
        Action[] steps =
        [
            settings.Flush, () => alertTimer?.Stop(), () => features?.Dispose(), () => noticeTimer?.Stop(), CloseSphere, () => inputs?.Dispose(), () => microphoneHint?.Stop(), () => alerts?.Dispose(), phone.Dispose, calls.Dispose, mailbox.Dispose, calendar.Dispose, cues.Stop, () => Handle(ptt.ResetAll()), () => voiceGate.Claim(), speech.CancelPendingDeliveries, speech.Stop,
            clips.Dispose, speaker.Dispose, jarvis.Dispose, hotKeys.Dispose, activity.Dispose, executor.CancelAll, agent.Stop, commands.Dispose, session.Shutdown,
            shelfClaude.Dispose, perception.Dispose, speech.Dispose, wake.Dispose, owner.Dispose, voiceModels.Dispose, away.Dispose, tracker.Dispose,
            tray.Dispose, overlay.Dispose, panel.Dispose, http.Dispose, settings.Flush,
        ];
        foreach (var step in steps)
            try { step(); }
            catch (Exception e) { AppLog.Error("Quit", e); }
    }

    // ---- The bar

    public void ShowPanel()
    {
        panel.FocusInput();
        CheckRestoredCodex();
        PrewarmAgent();
        if (ModelMayStart) session.WarmUp();
        RefreshHintIfStale();
    }

    /// <summary>The main shortcut and the tray. Hides the bar only when it already has the keyboard; a waiting question is never
    /// hidden this way (hiding declines it).</summary>
    private void TogglePanel()
    {
        if (panel.IsVisible && panel.IsFocused && !panel.HasPendingConfirmation) panel.Hide(); else ShowPanel();
    }

    /// <summary>Every stop: the bar's button, Escape twice anywhere, the tray. The task and a local command end together.</summary>
    private void StopTask() => StopTask(true);
    private void StopTask(bool tells)
    {
        bool busy = agent.Phase.IsBusy;
        tells &= busy || commands.IsBusy;
        commands.Cancel();
        if (settings.JarvisMode) fanout.Hush();
        if (busy)
        {
            taskStopped = interrupted = true;
            panel.NoteStopRequested();
            agent.Stop();
        }
        else promise.Drop();
        if (tells) TellAloud("Stopped, sir.");
    }

    private void NewConversation()
    {
        if (agent.Phase.IsBusy) { panel.ShowLocalMessage(L10n.Tr("local_cmd.msg.busy_new_conversation"), true); return; }
        if (panel.HasPendingConfirmation) return;
        commands.SupersedeInterpretation();
        speaker.Stop();
        if (!clips.IsRecording) SupersedeClip();
        agent.NewConversation();
        interrupted = false;
        panel.ClearConversation();
        overlay.ClearAnnotations();
        overlay.HideAgentCursor();
        panel.SetLiveTranscript(null);
    }

    public void PanelSubmitted(string text) => Submit(text, InputSource.Typed, commands.Targets.Target());
    public void PanelRequestedStop() => StopTask();
    public void PanelToggledVoice() => ToggleVoice();
    public void PanelCancelledVoice() => CancelVoice();
    public void PanelRequestedNewConversation() => NewConversation();
    public void PanelRequestedSettings() => settingsWindow.Show(settings.IsAIActivated ? null : SettingsSection.Ai);
    public void PanelRequestedAISetup(SettingsAITarget target) => OpenAISetup(target);
    public void PanelRequestedShelf() => commands.ShowShelf();
    public void PanelSelectedModel(string modelId) => _ = PickModelAsync(modelId);
    public void PanelSelectedEffort(string level) { if (models.SelectEffort(level) is { } problem) panel.ShowLocalMessage(problem, true); }

    // ---- Agent state

    private void PhaseChanged(AgentPhase phase)
    {
        // A task acts on the screen and takes the bar: a clip still recorded or analyzed ends without a word.
        if (phase.IsBusy)
        {
            SupersedeClip();
            commands.SupersedeInterpretation(); // A task repeated from the bar never goes through Submit.
        }
        activity.AgentActive = phase.IsBusy;
        tray.SetBusy(phase.IsBusy);
        desk.SetBusy(phase.IsBusy);
        overlay.SetWorking(phase.IsBusy && phase.Kind != AgentPhaseKind.Paused);
        if (phase.IsBusy) return;
        NoteSphereEnd(phase.Kind == AgentPhaseKind.Error);
        TaskOver(phase.Kind == AgentPhaseKind.Error);
        perception.StopCapture();
        overlay.HideAgentCursor();
        overlay.TaskEnded();
        if (phase.Kind == AgentPhaseKind.Error) _ = RefreshStatusAsync(); else RefreshHintIfStale();
    }

    private void TaskStarted()
    {
        perception.NoteTaskStarted();
        overlay.ClearAnnotations();
        lastSeenConnection = models.AgentSettings().Connection; // What the bar shows is said on it.
    }

    // ---- What the user does

    private void WireActivity()
    {
        activity.OnUserTakeover = () => { if (settings.PauseOnUserInput) agent.UserTookOver(); };
        activity.OnUserIdle = () => { if (agent.Phase.Kind == AgentPhaseKind.Paused) agent.UserResumed(); };
        activity.OnPointerMoved = overlay.UserPointerMoved;
        AgentPointer.WillMove += (point, _) => overlay.AgentPointerMoved(point);
        activity.OnEscape = () =>
        {
            if (commands.IsBusy && panel.HasPendingConfirmation) { commands.Cancel(); return; }
            if (clips.Status != AstraClipStatus.Idle) { CancelClip(); return; }
            // The focused bar handles its own Escape, a question included.
            if (ptt.IsSessionActive || !panel.IsFocused && !panel.HasPendingConfirmation && (manualVoiceStarting || speech.IsListening || wake.IsTakingCommand || wake.IsConversing)) CancelVoice();
        };
        activity.OnDoubleEscape = () => { if (agent.Phase.IsBusy || commands.IsBusy) StopTask(); else speaker.Stop(); };
        activity.Start();
    }

    private void WireShortcuts()
    {
        shortcuts.SetHandlers(ShortcutRole.Glide, HotKeyPressed, () => Handle(ptt.HotkeyReleased()));
        shortcuts.SetHandlers(ShortcutRole.Conversation, ConversationPressed, () => { });
        shortcuts.SetHandlers(ShortcutRole.Halt, Halt, () => { });
        shortcuts.SetHandlers(ShortcutRole.Mute, () => settings.MicrophoneMuted = !settings.MicrophoneMuted, () => { });
        shortcuts.SetHandlers(ShortcutRole.AstraClip, ClipPressed, clips.End);
        shortcuts.AstraClipWanted = settings.HoldsAstraClipShortcut;
        // A press in progress on a released or replaced shortcut can't be released any more: end it.
        shortcuts.RegistrationChanged += role =>
        {
            if (role == ShortcutRole.Glide) Handle(ptt.ResetAll());
            else if (role == ShortcutRole.AstraClip) CancelClip();
        };
        var failed = shortcuts.Start();
        // Until setup is done nobody has chosen a shortcut: where the default is taken (Claude's desktop app uses it), another
        // suggestion stands in, and setup shows it.
        if (!settings.HasCompletedOnboarding)
            failed = [.. failed.Where(role => HotKeyCombo.Suggestions(role).Where(c => c != settings.HotKey(role)).All(combo => shortcuts.Change(role, combo) is not null))];
        ReportShortcuts(failed);
    }

    private void ReportShortcuts(IReadOnlyList<ShortcutRole> failed)
    {
        foreach (var role in failed)
            panel.AgentError(shortcuts.Problems.GetValueOrDefault(role) ?? L10n.Format("app.shortcut.register_failed", settings.HotKey(role)?.DisplayName ?? role.ToString()));
    }

    // ---- Settings

    private void SettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // Whatever changes how the model is launched restarts it, between tasks.
            case nameof(AppSettings.AiActivationState):
                panel.SetModel(settings.BarModelId);
                if (!settings.IsAIActivated && !agent.Phase.IsBusy) session.Shutdown();
                goto case nameof(AppSettings.Effort);
            case nameof(AppSettings.Model): case nameof(AppSettings.ClaudePath): case nameof(AppSettings.CodexPath): case nameof(AppSettings.Effort):
            case nameof(AppSettings.CodexEfforts): case nameof(AppSettings.CustomInstructions): case nameof(AppSettings.JarvisMode): case nameof(AppSettings.SpeakReplies): case nameof(AppSettings.ProviderBaseUrls): case nameof(AppSettings.ProviderImageModes):
                settingsTimer.Stop();
                settingsTimer.Start();
                shelfClaude.SyncConfiguration();
                break;
            case nameof(AppSettings.ReceiveCalls): case nameof(AppSettings.TalkInCalls): case nameof(AppSettings.JarvisSipName): case nameof(AppSettings.UserSipName): calls.Listen(); break;
            case nameof(AppSettings.ModelInterpretsCommands): shelfClaude.SyncConfiguration(); break;
            case nameof(AppSettings.VoiceAccuracy): case nameof(AppSettings.VoiceLocale):
                if (IsVoiceActive) CancelVoice();
                speech.CancelPendingDeliveries();
                panel.ClearVoiceTranscribing();
                if (VoiceLanguages.For(settings) is not null) voiceModels.Prepare();
                break;
            case nameof(AppSettings.ShowSphere): case nameof(AppSettings.Interface): SphereSwitched(); break;
            case nameof(AppSettings.SphereSide): case nameof(AppSettings.SphereOpacity): case nameof(AppSettings.SphereStays): case nameof(AppSettings.AvatarStays):
            case nameof(AppSettings.SphereX): case nameof(AppSettings.SphereY): case nameof(AppSettings.SphereScreen): if (!sphereMoves) SpherePlaced(); break;
            case nameof(AppSettings.VoiceInputDeviceId): MicrophonePicked(); break;
            case nameof(AppSettings.MicrophoneMuted): MuteSwitched(); break;
            case nameof(AppSettings.VoiceCommitPause): panel.SetVoicePause(settings.VoiceCommitPause); break;
            case nameof(AppSettings.PushToTalk): if (!settings.PushToTalk && ptt.IsSessionActive) Handle(ptt.Cancel()); break;
        }
        // The clip shortcut is held only while a clip can be made; other changes of shortcuts come from Settings, which registers them itself.
        if (e.PropertyName is nameof(AppSettings.AstraClipConsent) or nameof(AppSettings.Model) or nameof(AppSettings.ScreenshotPolicy) or nameof(AppSettings.ProviderImageModes) or nameof(AppSettings.AiActivationState))
            ui.BeginInvoke(() =>
            {
                if (disposed) return;
                if (settings.AstraClipBlocker() is not null) CancelClip();
                ReportShortcuts(shortcuts.Refresh());
            });
    }

    private void ConnectionSettingsChanged()
    {
        ConnectionMayHaveChanged();
        panel.SetModel(settings.BarModelId);
        agent.SettingsChanged();
        if (!settings.IsAIActivated && !agent.Phase.IsBusy) session.Shutdown();
        _ = RefreshStatusAsync();
    }

    private void KeysChanged() => ui.BeginInvoke(() => { if (!disposed) { ConnectionMayHaveChanged(); _ = RefreshStatusAsync(); } });
    private void CodexChanged() => ui.BeginInvoke(() => { if (!disposed) CodexAccountChanged(); });
    private void LanguageChanged() => ui.BeginInvoke(() => { if (!disposed) _ = RefreshStatusAsync(); });
    private void StudioChanged()
    {
        if (!studio.IsActive) return;
        speaker.Stop();
        cues.Stop();
    }

    /// <summary>"Restart as administrator" ends this instance once Windows has started the other one.</summary>
    private sealed class ElevatingPermissions(Action quit) : IPermissionsProviding
    {
        private readonly Permissions inner = new();
        public PermissionState State(PermissionKind kind) => inner.State(kind);
        public void OpenSystemSettings(PermissionKind kind) => inner.OpenSystemSettings(kind);
        public bool RestartElevated()
        {
            if (Elevation.OperatesAdministratorWindows) return true;
            if (!inner.RestartElevated()) return false;
            quit();
            return true;
        }
    }
}
