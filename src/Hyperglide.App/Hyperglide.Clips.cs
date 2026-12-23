using Hyperglide.Backends;
using Hyperglide.Bar;
using Hyperglide.Settings;
using Hyperglide.Voice;
namespace Hyperglide.App;

// Astra clips: recorded only while the shortcut is held, sent on release. The description goes to the bar and Speak replies,
// never to the agent, so nothing in it is ever run.
internal sealed partial class Hyperglide
{
    private bool clipOpenedPanel, pressingClip;

    private void WireClips()
    {
        clips.IsAgentBusy = () => agent.Phase.IsBusy;
        clips.IsVoiceActive = () => IsVoiceActive || ptt.IsSessionActive;
        clips.StatusChanged += ClipStatusChanged;
        clips.OnResult = text =>
        {
            bool opened = clipOpenedPanel;
            clipOpenedPanel = false;
            if (ClipSuperseded) return;
            panel.ShowClipResult(text, opened);
            if (!studio.IsActive) speaker.Speak(AstraClipPolicy.PlainText(text));
        };
        clips.OnError = message =>
        {
            clipOpenedPanel = false;
            if (ClipSuperseded && !pressingClip) return; // A refused press is always answered.
            panel.Show();
            panel.AgentError(message);
            // The account changed before or while the clip was sent: the way to it stays in the bar.
            if (settings.AstraClipBlocker() is null && CodexMedia.CurrentAccountBinding() is null) ShowCodexHint(CodexMedia.AccountRefusal(CodexAccountTracker.Shared.Snapshot));
        };
    }

    /// <summary>A task or dictation owns the bar now (they end the clip first; this is the backstop).</summary>
    private bool ClipSuperseded => agent.Phase.IsBusy || IsVoiceActive || ptt.IsSessionActive;

    private void ClipPressed()
    {
        if (models.CheckingModelId is not null) { panel.Show(); return; } // The bar shows the check and how to cancel it.
        wake.CancelCommand();
        pressingClip = true;
        try { clips.Begin(); } finally { pressingClip = false; }
    }

    private void ClipStatusChanged(AstraClipStatus status)
    {
        var shortcut = settings.HotKey(ShortcutRole.AstraClip)?.DisplayName ?? L10n.Tr("astra.shortcut_fallback");
        panel.SetClipStatus(AstraClipPolicy.PanelStatus(status, shortcut) is var (title, detail)
            ? new BarClipStatus(status switch { AstraClipStatus.Starting => ClipStage.Preparing, AstraClipStatus.Recording => ClipStage.Recording, _ => ClipStage.Analyzing },
                title, detail, status == AstraClipStatus.Recording ? Environment.TickCount64 / 1000.0 : null)
            : null);
        if (AstraClipPolicy.IsCapturing(status))
        {
            if (panel.IsVisible) return;
            clipOpenedPanel = true;
            panel.Show();
        }
        // A description or an error follows at once and keeps the bar; a quick tap or a cancel hides it again.
        else if (status == AstraClipStatus.Idle) ui.BeginInvoke(() =>
        {
            if (disposed || !clipOpenedPanel || clips.Status != AstraClipStatus.Idle) return;
            clipOpenedPanel = false;
            if (MayHideBar && !IsVoiceActive && !ptt.IsSessionActive) panel.Hide();
        });
    }

    /// <summary>A task or dictation takes the bar: the clip ends without hiding or clearing anything on it.</summary>
    private void SupersedeClip()
    {
        if (clips.Status == AstraClipStatus.Idle) return;
        clipOpenedPanel = false;
        clips.Cancel();
    }

    /// <summary>Escape, the microphone button, a changed model or consent: nothing is sent, a late description is dropped.</summary>
    private void CancelClip()
    {
        if (clips.Status != AstraClipStatus.Idle) clips.Cancel();
    }
}
