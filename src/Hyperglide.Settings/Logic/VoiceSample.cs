namespace Hyperglide.Settings;

internal enum VoiceSamplePhase { Idle, Loading, Ready, Recording, Checking }

/// <summary>Recording the sample of the user's voice: the model first, then a moment to get ready, then the text read aloud. UI thread.</summary>
internal sealed class VoiceSample(IOwnerVoice owner, AppSettings settings, Func<PermissionState> permission, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public const int ReadySeconds = 3, ReadingSeconds = 18;
    private readonly Func<TimeSpan, CancellationToken, Task> wait = delay ?? Task.Delay;
    private CancellationTokenSource? running;

    public VoiceSamplePhase Phase { get; private set; }
    public float Level { get; private set; }
    public int SecondsLeft { get; private set; }
    public string Message { get; private set; } = "";
    public UI.Tone Tone { get; private set; }
    public event Action? Changed;

    /// <summary>Without a sample, switching on records one first.</summary>
    public void Turn(bool on)
    {
        if (!on) { settings.OnlyMyVoice = false; return; }
        if (owner.HasSample && owner.State.Phase == VoiceModelPhase.Ready) settings.OnlyMyVoice = true;
        else { Changed?.Invoke(); _ = StartAsync(); }
    }

    public async Task StartAsync()
    {
        if (running is not null) return;
        if (permission() == PermissionState.Denied) { Finish(L10n.Tr("mic_check.denied"), UI.Tone.Warning); return; }
        var cancel = running = new();
        try
        {
            if (owner.State.Phase != VoiceModelPhase.Ready)
            {
                Set(VoiceSamplePhase.Loading);
                await owner.DownloadAsync();
                if (running != cancel) return;
                if (owner.State.Phase != VoiceModelPhase.Ready) { running = null; Finish("", UI.Tone.Neutral); return; } // The state says why.
            }
            await Count(VoiceSamplePhase.Ready, ReadySeconds, cancel.Token);
            var record = owner.RecordAsync(TimeSpan.FromSeconds(ReadingSeconds), level => Hear(level, cancel), cancel.Token);
            var count = Count(VoiceSamplePhase.Recording, ReadingSeconds, cancel.Token);
            if (await Task.WhenAny(record, count) == count && running == cancel) Set(VoiceSamplePhase.Checking);
            var result = await record;
            if (running != cancel) return;
            running = null; // Before the message: the countdown must not change it.
            cancel.Cancel();
            if (result == VoiceSampleResult.Saved) settings.OnlyMyVoice = true;
            Finish(L10n.Tr("settings.owner.result." + result switch
            {
                VoiceSampleResult.Saved => "saved", VoiceSampleResult.TooLittle => "too_little", VoiceSampleResult.SeveralVoices => "several", _ => "failed",
            }), result == VoiceSampleResult.Saved ? UI.Tone.Positive : UI.Tone.Warning);
        }
        catch (OperationCanceledException) { if (running == cancel) { running = null; Finish("", UI.Tone.Neutral); } }
        catch (Exception e) { if (running == cancel) { running = null; cancel.Cancel(); Finish(L10n.Format("mic_check.failed", e.Message), UI.Tone.Danger); } }
    }

    private async Task Count(VoiceSamplePhase phase, int seconds, CancellationToken cancel)
    {
        Message = "";
        for (int left = seconds; left > 0; left--)
        {
            if (cancel.IsCancellationRequested) return;
            SecondsLeft = left;
            Set(phase);
            try { await wait(TimeSpan.FromSeconds(1), cancel); }
            catch (OperationCanceledException) when (phase == VoiceSamplePhase.Recording) { return; } // The recording tells.
        }
    }

    private void Hear(float level, CancellationTokenSource from)
    {
        if (running != from || Phase != VoiceSamplePhase.Recording) return;
        Level = Math.Clamp(level, 0, 1);
        Changed?.Invoke();
    }

    /// <summary>Nothing of it is kept.</summary>
    public void Cancel()
    {
        if (running is not { } c) return;
        running = null;
        c.Cancel();
        owner.CancelDownload();
        Finish("", UI.Tone.Neutral);
    }

    private void Finish(string message, UI.Tone tone) { (Message, Tone, Level) = (message, tone, 0); Set(VoiceSamplePhase.Idle); }
    private void Set(VoiceSamplePhase phase) { Phase = phase; Changed?.Invoke(); }
}
