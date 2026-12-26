namespace Hyperglide.Voice;

/// <summary>Held: records the screen and the system sound; released: asks GPT-6.3 Astra through Codex. The description is for
/// the bar and Speak replies, never for the agent. UI thread.</summary>
public sealed class AstraClips : IAstraClips, IDisposable
{
    private readonly AppSettings settings;
    private readonly AstraClipController controller;
    private readonly ReplySpeaker? speaker;
    private readonly AwayObserver? away;

    public Action<string>? OnStatus { get; set; }
    public Action<string>? OnResult { get; set; }
    public Action<string>? OnError { get; set; }
    /// <summary>For the bar's clip row; OnStatus carries the same as one line ("" when idle).</summary>
    public event Action<AstraClipStatus>? StatusChanged;
    public AstraClipStatus Status => controller.Status;
    /// <summary>When the recording began, for its seconds.</summary>
    public DateTimeOffset? RecordingStartedAt { get; private set; }
    /// <summary>Set by the app: a task runs; the microphone is in use. Each refuses a press.</summary>
    public Func<bool> IsAgentBusy { get; set; } = () => false;
    public Func<bool> IsVoiceActive { get; set; } = () => false;

    /// <summary>The clip takes the screen and sound right now.</summary>
    public bool IsRecording => AstraClipPolicy.IsCapturing(Status);
    /// <summary>From the press until the analysis has come back, also after a cancel: no model may be activated meanwhile.</summary>
    public bool IsBusy => controller.IsConnectionInUse;

    /// <param name="bindAnalysis">See <see cref="CodexClipAnalysis"/>. Throws <see cref="ClipBlockedException"/> when no clip may go out.</param>
    public AstraClips(AppSettings settings, Func<AnalyzeClip> bindAnalysis, ReplySpeaker? speaker = null, AwayObserver? away = null)
        : this(settings, bindAnalysis, new AstraCapture(new WindowsClipBackend()), speaker, away) { }

    internal AstraClips(AppSettings settings, Func<AnalyzeClip> bindAnalysis, IClipCapture capture, ReplySpeaker? speaker = null, AwayObserver? away = null, Func<TimeSpan, Task>? delay = null)
    {
        (this.settings, this.speaker, this.away) = (settings, speaker, away);
        controller = new(capture, () => AstraClipPolicy.Guarded(settings, bindAnalysis()), () => AstraClipPolicy.Prompt(settings.SpeakReplies), Changed,
            text => { if (AstraClipPolicy.PlainText(text).Length == 0) OnError?.Invoke(L10n.Tr("astra.error.empty_description")); else OnResult?.Invoke(AstraClipPolicy.DisplayText(text)); },
            e => OnError?.Invoke(AstraClipPolicy.ErrorText(e)), delay);
        settings.PropertyChanged += SettingsChanged;
        if (away is not null) away.Away += controller.Reset;
    }

    private void SettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (controller.IsEnabled && AstraClipPolicy.SettingsBlocker(settings) is not null) controller.IsEnabled = false;
    }

    private void Changed(AstraClipStatus status)
    {
        RecordingStartedAt = status == AstraClipStatus.Recording ? DateTimeOffset.Now : null;
        var shortcut = settings.HotKey(ShortcutRole.AstraClip)?.DisplayName ?? L10n.Tr("astra.shortcut_fallback");
        StatusChanged?.Invoke(status);
        OnStatus?.Invoke(AstraClipPolicy.PanelStatus(status, shortcut) is var (title, detail) ? $"{title} {detail}" : "");
    }

    public void Begin()
    {
        if (controller.IsKeyDown) return;
        if (AstraClipPolicy.Refusal(AstraClipPolicy.SettingsBlocker(settings), IsAgentBusy(), IsVoiceActive()) is { } refusal)
        {
            OnError?.Invoke(refusal);
            return;
        }
        speaker?.Stop();
        controller.IsEnabled = true;
        controller.Pressed();
    }

    public void End() => controller.Released();
    public void Cancel() => controller.Cancel();

    public void Dispose()
    {
        settings.PropertyChanged -= SettingsChanged;
        if (away is not null) away.Away -= controller.Reset;
        controller.Reset();
    }
}
