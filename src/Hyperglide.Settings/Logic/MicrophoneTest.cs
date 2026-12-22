namespace Hyperglide.Settings;

internal enum MicrophoneTestPhase { Idle, Recording, Decoding }

/// <summary>The six-second input test: a level, then the words recognized. Nothing is sent or run.</summary>
internal sealed class MicrophoneTest(IMicrophoneCheck check, AppSettings settings, IVoiceModelStore models, Func<PermissionState> permission, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public static readonly TimeSpan Length = TimeSpan.FromSeconds(6);
    private const float Audible = 0.03f;
    private readonly Func<TimeSpan, CancellationToken, Task> wait = delay ?? Task.Delay;
    private CancellationTokenSource? running;
    private float peak;

    public MicrophoneTestPhase Phase { get; private set; }
    public float Level { get; private set; }
    public string Message { get; private set; } = "";
    public UI.Tone Tone { get; private set; }
    public event Action? Changed;

    public async Task StartAsync()
    {
        if (Phase != MicrophoneTestPhase.Idle) return;
        if (permission() == PermissionState.Denied) { Finish(L10n.Tr("mic_check.denied"), UI.Tone.Warning); return; }
        var cancel = running = new();
        var ui = SynchronizationContext.Current;
        peak = Level = 0;
        var name = Devices().FirstOrDefault(d => settings.VoiceInputDeviceId.Length == 0 ? d.IsDefault : d.Id == settings.VoiceInputDeviceId)?.Name ?? L10n.Tr("mic_check.fallback_name");
        Set(MicrophoneTestPhase.Recording, L10n.Format("mic_check.prompt", name), UI.Tone.Neutral);
        _ = NoteDecodingAsync(cancel.Token);
        try
        {
            var words = await check.RunAsync(Length, l => { if (ui is null) Hear(l, cancel); else ui.Post(_ => Hear(l, cancel), null); }, cancel.Token);
            if (running != cancel) return;
            running = null; // Before the message: the timer above must not change it.
            cancel.Cancel();
            if (!string.IsNullOrWhiteSpace(words)) Finish(L10n.Format("mic_check.summary", words.Trim(), name), UI.Tone.Positive);
            else if (peak < Audible) Finish(L10n.Tr("mic_check.no_signal"), UI.Tone.Warning);
            else if (models.State(settings.VoiceAccuracy).Phase != VoiceModelPhase.Ready) Finish(L10n.Tr("mic_check.works_no_model"), UI.Tone.Positive);
            else Finish(L10n.Tr("mic_check.unrecognized"), UI.Tone.Warning);
        }
        catch (OperationCanceledException) { if (running == cancel) { running = null; Finish("", UI.Tone.Neutral); } }
        catch (Exception e) { if (running == cancel) { running = null; cancel.Cancel(); Finish(L10n.Format("mic_check.failed", e.Message), UI.Tone.Danger); } }
    }
    private async Task NoteDecodingAsync(CancellationToken cancel)
    {
        try { await wait(Length, cancel); } catch (OperationCanceledException) { return; }
        if (!cancel.IsCancellationRequested && Phase == MicrophoneTestPhase.Recording) { Level = 0; Set(MicrophoneTestPhase.Decoding, L10n.Tr("mic_check.decoding"), UI.Tone.Neutral); }
    }
    private void Hear(float level, CancellationTokenSource from)
    {
        if (running != from || Phase != MicrophoneTestPhase.Recording) return;
        Level = Math.Clamp(level, 0, 1);
        peak = Math.Max(peak, Level);
        Changed?.Invoke();
    }

    /// <summary>Stops the test, if one runs; a late answer is ignored.</summary>
    public void Cancel()
    {
        if (running is not { } c) return;
        running = null;
        c.Cancel();
        Finish("", UI.Tone.Neutral);
    }
    public IReadOnlyList<AudioInputDevice> Devices()
    {
        try { return check.Devices(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { return []; } // The audio service is off.
    }
    private void Finish(string message, UI.Tone tone) { Level = 0; Set(MicrophoneTestPhase.Idle, message, tone); }
    private void Set(MicrophoneTestPhase phase, string message, UI.Tone tone) { (Phase, Message, Tone) = (phase, message, tone); Changed?.Invoke(); }
}
