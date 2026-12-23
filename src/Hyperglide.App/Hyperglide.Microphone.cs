using System.Windows.Threading;
using Hyperglide.Settings;
using Hyperglide.Settings.UI;
namespace Hyperglide.App;

// Which microphone listens, and a window that can't be drawn.
internal sealed partial class Hyperglide
{
    private static readonly TimeSpan MicrophoneHintShown = TimeSpan.FromMinutes(2);
    private IDisposable? inputs;
    private string defaultInput = "";
    private DispatcherTimer? microphoneHint;
    private (string Text, string Title)? microphoneProblem;

    private void WireMicrophone()
    {
        defaultInput = microphone.Devices().FirstOrDefault(d => d.IsDefault)?.Id ?? "";
        inputs = microphone.Watch(InputsChanged);
    }

    /// <summary>Another microphone was picked in Windows or in a mixer such as Sonar, but one is chosen here: that would look as if he had gone deaf.</summary>
    private void InputsChanged()
    {
        if (disposed) return;
        var all = microphone.Devices();
        var now = all.FirstOrDefault(d => d.IsDefault);
        if (now is null || now.Id == defaultInput) return;
        defaultInput = now.Id;
        ShowMicrophoneHint(VoiceCopy.OtherMicrophone(settings.VoiceInputDeviceId, all));
    }

    private void ShowMicrophoneHint(string? text)
    {
        microphoneHint?.Stop();
        microphoneProblem = text is null ? null : (text, L10n.Tr("settings.voice.mic_follow"));
        if (!showsHint) ShowNoSetupHint(); // Not SetHint: a check of the setup may be under way, and its answer still counts.
        if (text is null) return;
        microphoneHint = new(DispatcherPriority.Background, ui) { Interval = MicrophoneHintShown };
        microphoneHint.Tick += (_, _) => ShowMicrophoneHint(null);
        microphoneHint.Start();
    }

    /// <summary>Whatever is picked in Settings is meant.</summary>
    private void MicrophonePicked() { if (microphoneProblem is not null) ShowMicrophoneHint(null); }

    private void FollowWindowsMicrophone()
    {
        (settings.VoiceInputDeviceName, settings.VoiceInputDeviceId) = ("", "");
        ShowMicrophoneHint(null);
    }

    /// <summary>A window fails again each time it is drawn: it goes, so that everything else goes on. A mistake elsewhere closes nothing.</summary>
    public void KeepsFailing(Exception e)
    {
        if (!LayoutFailure.IsOne(e)) return;
        bool settingsOpen = settingsWindow.Drop(), setupOpen = onboarding.Drop();
        if (settingsOpen || setupOpen) panel.ShowLocalMessage(L10n.Tr("app.window_failed"), true);
        else panel.Hide();
    }
}
