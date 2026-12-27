using System.Windows.Threading;
using Hyperglide.Commands;
using Hyperglide.Core;
using Hyperglide.Voice;
namespace Hyperglide.App;

// Push to talk (hold the main shortcut) and the hands-free conversation. One of them owns the microphone at a time.
internal sealed partial class Hyperglide
{
    private readonly PushToTalkStateMachine ptt = new();
    private readonly VoiceStartGate voiceGate = new();
    private DispatcherTimer? holdTimer;
    /// <summary>A conversation is starting: the microphone isn't open yet.</summary>
    private bool manualVoiceStarting;
    /// <summary>The hold brought the bar up, so an empty one hides it again.</summary>
    private bool pttOpenedPanel, hideIfEmpty;

    private bool IsVoiceActive => speech.IsListening || manualVoiceStarting || ptt.IsListeningOrStarting || wake.IsTakingCommand;
    private bool MayHideBar => !agent.Phase.IsBusy && !panel.IsFocused && !panel.HasPendingConfirmation;

    private bool toldVoiceIsMissing;
    /// <summary>Once: without his voice nothing is read aloud, and nobody would know why.</summary>
    private void TellVoiceIsMissing()
    {
        if (disposed || toldVoiceIsMissing || jarvis.State.Phase is VoiceModelPhase.Ready or VoiceModelPhase.Downloading or VoiceModelPhase.Preparing) return;
        toldVoiceIsMissing = true;
        tray.ShowNotification("Jarvis", L10n.Tr("voice.jarvis.missing"));
    }

    private void WireVoice()
    {
        speech.TargetForUtterance = mode => mode == SpeechListeningMode.Continuous ? commands.Targets.Target()
            : ptt.Phase == PushToTalkPhase.Starting ? commands.Targets.TakeHold((long)ptt.SessionId) : null;
        speech.OnPartial = text => panel.SetLiveTranscript(text.Length == 0 ? null : text);
        speech.OnUtterance = text =>
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (SpokenAnswer.IsHalt(text)) { hideIfEmpty = false; panel.SetLiveTranscript(null); Halt(); return; }
            if (settings.ConfirmByVoice && panel.HasPendingConfirmation && SpokenAnswer.Of(text, VoiceLanguages.For(settings) == "pl") is { } answer)
            {
                panel.SetLiveTranscript(null);
                Answered(answer && !speech.DeliveredSureYes ? null : answer, 1.5); // A yes that may be someone else's is asked for once more.
                return;
            }
            hideIfEmpty = false;
            panel.SetLiveTranscript(null);
            Submit(text, InputSource.Voice, speech.DeliveredTarget as CommandTargetReading);
        };
        speech.OnCommitEmpty = () =>
        {
            panel.ClearVoiceTranscribing();
            bool hide = hideIfEmpty;
            hideIfEmpty = false;
            if (hide && MayHideBar) panel.Hide();
        };
        speech.OnLevel = panel.SetVoiceLevel;
        speech.OnDeliveryError = message =>
        {
            hideIfEmpty = false;
            if (!speech.IsCapturing) panel.SetLiveTranscript(null);
            panel.ClearVoiceTranscribing();
            panel.AgentError(message);
        };
        speech.OnError = message =>
        {
            voiceGate.Claim();
            manualVoiceStarting = pttOpenedPanel = hideIfEmpty = false;
            Handle(ptt.Cancel());
            ClearVoice();
            panel.AgentError(message);
        };
    }

    private void ClearVoice()
    {
        panel.SetListening(false);
        panel.SetLiveTranscript(null);
        panel.ClearVoiceTranscribing();
    }

    // ---- Conversation

    private void ToggleVoice()
    {
        if (wake.IsTakingCommand || wake.IsConversing) { wake.CancelCommand(); return; }
        if (clips.IsRecording) { CancelClip(); return; } // The bar shows the clip as listening.
        if (ptt.IsSessionActive) { Handle(ptt.ManualVoiceStoppedOrCommitted()); return; }
        if (manualVoiceStarting) { CancelVoice(); return; }
        if (speech.IsListening)
        {
            // What was heard but not yet sent goes out: the user may click right after speaking.
            var result = speech.StopAndCommit();
            if (result is SpeechCommitResult.Empty) PerfTrace.Shared.DiscardCapture();
            panel.SetListening(false);
            panel.SetLiveTranscript(null);
            if (result is SpeechCommitResult.Transcribing { Preview: var preview }) panel.BeginVoiceTranscribing(preview);
            return;
        }
        if (TellMuted()) return;
        PerfTrace.Shared.BeginCapture(PerfMode.Conversation);
        speaker.Stop();
        manualVoiceStarting = true;
        hideIfEmpty = false;
        panel.ClearVoiceTranscribing();
        panel.SetListening(true);
        _ = StartConversationAsync(voiceGate.Claim());
    }

    private async Task StartConversationAsync(ulong token)
    {
        try
        {
            // A start superseded meanwhile must not stop the microphone: it may already belong to the newer one.
            if (!await voiceGate.RunAsync(token, () => voiceGate.Owns(token) ? speech.StartAsync(SpeechListeningMode.Continuous) : Task.CompletedTask, () => speech.IsListening, speech.Stop)) return;
            if (ptt.IsSessionActive) { speech.Stop(); return; } // A hold is under way: it takes the microphone.
            manualVoiceStarting = false;
            panel.SetListening(true);
            WarmUp();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!voiceGate.Owns(token)) return;
            manualVoiceStarting = false;
            VoiceFailed(e);
        }
    }

    private void WarmUp()
    {
        if (!ModelMayStart) return;
        agent.Prewarm();
        session.WarmUp(); // The session may already run: still open the connection.
    }

    private void VoiceFailed(Exception e)
    {
        PerfTrace.Shared.DiscardCapture();
        panel.SetListening(false);
        panel.SetLiveTranscript(null);
        if (e is OperationCanceledException) return;
        if (e is not SpeechException) AppLog.Error("Voice", e);
        panel.AgentError(e.Message);
        // Without a speech model the way out is Settings; typing works meanwhile.
        if (e is SpeechException { Problem: SpeechProblem.ModelMissing }) { panel.FocusInput(); settingsWindow.Show(SettingsSection.Voice); }
        else if (e is SpeechException { Problem: SpeechProblem.ModelNotReady }) panel.FocusInput();
    }

    /// <summary>Escape, the bar's cross: nothing said so far is sent.</summary>
    private void CancelVoice()
    {
        if (clips.Status != AstraClipStatus.Idle) { CancelClip(); return; }
        if (ptt.IsSessionActive) { Handle(ptt.Cancel()); return; }
        wake.CancelCommand();
        if (!manualVoiceStarting && !speech.IsListening) return;
        PerfTrace.Shared.DiscardCapture();
        voiceGate.Claim();
        manualVoiceStarting = false;
        speech.CancelPendingDeliveries();
        speech.Stop();
        ClearVoice();
    }

    private void CancelVoiceForBlockedAI()
    {
        pttOpenedPanel = hideIfEmpty = false;
        wake.CancelCommand();
        if (IsVoiceActive) CancelVoice(); else speech.CancelPendingDeliveries();
        ClearVoice();
    }

    /// <summary>The PC was locked or went to sleep.</summary>
    private void ResetVoice()
    {
        if (IsOnPhone) return; // The display went off here, but the user is on the phone.
        commands.Cancel();
        cues.Stop();
        Handle(ptt.ResetAll());
        voiceGate.Claim();
        manualVoiceStarting = pttOpenedPanel = hideIfEmpty = false;
        speech.CancelPendingDeliveries();
        speech.Stop();
        ClearVoice();
    }

    private void ConversationPressed()
    {
        // A clip takes the screen and sound, or a hold of the main shortcut has the microphone.
        if (!clips.IsRecording && !ptt.IsSessionActive && !IsOnPhone) panel.ToggleConversation();
    }

    /// <summary>"Włącz rozmowę", "zakończ rozmowę": on the next turn, as the utterance they came in is still being finished.
    /// Voice claimed meanwhile (Escape, a new hold) cancels the command.</summary>
    private void SetConversation(bool on)
    {
        var token = voiceGate.Current;
        ui.BeginInvoke(() =>
        {
            if (disposed || !voiceGate.Owns(token) || clips.IsRecording || ptt.IsSessionActive || (manualVoiceStarting || speech.IsListening || !on && wake.IsConversing) == on) return;
            if (on) { wake.CancelCommand(); panel.Show(); ToggleVoice(); } else CancelVoice(); // The command was the last thing to say.
        });
    }

    // ---- Push to talk

    private void HotKeyPressed()
    {
        if (clips.IsRecording) return; // It would record into the clip.
        if (panel.HasPendingConfirmation) { panel.FocusInput(); return; }
        Handle(ptt.HotkeyPressed(settings.PushToTalk && !IsOnPhone));
    }

    private void Handle(IReadOnlyList<PushToTalkEffect> effects)
    {
        foreach (var effect in effects)
            switch (effect.Kind)
            {
                case PushToTalkEffectKind.ScheduleHoldTimer:
                    PerfTrace.Shared.BeginCapture(PerfMode.Ptt);
                    PerfTrace.Shared.Mark(PerfMark.HotkeyDown);
                    StartHoldTimer(effect.SessionId);
                    // The microphone opens now, so the first word isn't lost; a conversation keeps its own.
                    if (!manualVoiceStarting && !speech.IsListening && !speaker.IsSpeaking) speech.BeginPreRoll();
                    commands.Targets.HoldBegan((long)effect.SessionId);
                    break;
                case PushToTalkEffectKind.CancelHoldTimer:
                    commands.Targets.HoldEnded(effects.Any(e => e.Kind == PushToTalkEffectKind.TogglePanel));
                    PerfTrace.Shared.DiscardCapture(); // A tap.
                    speech.CancelPreRoll();
                    holdTimer?.Stop();
                    holdTimer = null;
                    break;
                case PushToTalkEffectKind.TogglePanel:
                    TogglePanel();
                    commands.Targets.TapEnded();
                    break;
                case PushToTalkEffectKind.BeginListening:
                    PerfTrace.Shared.Mark(PerfMark.HoldElapsed);
                    BeginHold(effect.SessionId);
                    break;
                case PushToTalkEffectKind.CancelListening:
                    commands.Targets.HoldEnded();
                    PerfTrace.Shared.DiscardCapture();
                    CancelHold();
                    break;
                case PushToTalkEffectKind.CommitListening:
                    PerfTrace.Shared.Mark(PerfMark.HotkeyUp);
                    CommitHold();
                    break;
            }
    }

    private void StartHoldTimer(ulong id)
    {
        holdTimer?.Stop();
        var timer = holdTimer = new(DispatcherPriority.Send, ui) { Interval = PushToTalkStateMachine.HoldThreshold };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (holdTimer == timer) holdTimer = null;
            Handle(ptt.HoldThresholdElapsed(id));
        };
        timer.Start();
    }

    private void BeginHold(ulong id)
    {
        if (clips.IsRecording) // It took the screen and sound since the press.
        {
            PerfTrace.Shared.DiscardCapture();
            ptt.ListeningFailed(id);
            commands.Targets.HoldEnded();
            speech.CancelPendingDeliveries();
            speech.Stop();
            return;
        }
        if (TellMuted())
        {
            PerfTrace.Shared.DiscardCapture();
            ptt.ListeningFailed(id);
            commands.Targets.HoldEnded();
            return;
        }
        wake.CancelCommand();
        var token = voiceGate.Claim(); // A hold goes before a conversation.
        manualVoiceStarting = false;
        if (speech.IsListening) speech.Stop();
        hideIfEmpty = false;
        speaker.Stop();
        // A clip being analyzed goes on until the words decide. If it opened the bar, the hold owns that now.
        pttOpenedPanel = !panel.IsVisible || clipOpenedPanel;
        clipOpenedPanel = false;
        panel.ClearVoiceTranscribing();
        panel.SetLiveTranscript(null);
        panel.SetListening(true, pushToTalk: true);
        panel.Show();
        _ = StartHoldAsync(id, token);
        WarmUp();
    }

    private async Task StartHoldAsync(ulong id, ulong token)
    {
        try
        {
            if (!await voiceGate.RunAsync(token, () => voiceGate.Owns(token) ? speech.StartAsync(SpeechListeningMode.PushToTalk) : Task.CompletedTask, () => speech.IsListening, speech.Stop)) return;
            Handle(ptt.ListeningStarted(id));
            if (ptt.Phase == PushToTalkPhase.Recording && ptt.SessionId == id && studio.ShouldPlayCues) cues.Play(VoiceCue.Start);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!voiceGate.Owns(token)) return;
            ptt.ListeningFailed(id);
            commands.Targets.HoldEnded();
            pttOpenedPanel = false;
            VoiceFailed(e);
        }
    }

    private void CancelHold()
    {
        cues.Stop();
        voiceGate.Claim();
        speech.CancelPendingDeliveries();
        speech.Stop();
        bool hide = pttOpenedPanel;
        pttOpenedPanel = hideIfEmpty = false;
        ClearVoice();
        if (hide && MayHideBar) panel.Hide();
    }

    private void CommitHold()
    {
        voiceGate.Claim();
        bool hide = pttOpenedPanel;
        pttOpenedPanel = false;
        var result = speech.StopAndCommit();
        if (studio.ShouldPlayCues) cues.Play(VoiceCue.End);
        panel.SetListening(false);
        panel.SetLiveTranscript(null);
        hideIfEmpty = false;
        switch (result)
        {
            case SpeechCommitResult.Empty:
                PerfTrace.Shared.DiscardCapture();
                panel.ClearVoiceTranscribing();
                if (hide && MayHideBar) panel.Hide();
                break;
            case SpeechCommitResult.Transcribing { Preview: var preview }:
                hideIfEmpty = hide;
                panel.BeginVoiceTranscribing(preview);
                break;
        }
    }
}
