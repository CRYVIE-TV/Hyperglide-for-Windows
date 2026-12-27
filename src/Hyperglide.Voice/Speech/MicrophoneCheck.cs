using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>The input test in Settings: a level and a transcript, nothing leaves this class. It has no reference to the agent.
/// UI thread.</summary>
public sealed class MicrophoneCheck : IMicrophoneCheck
{
    private readonly AppSettings settings;
    private readonly VoiceModelStore store;
    private readonly SpeechEnvironment environment;
    private readonly Func<bool> isCapturing;
    private readonly SynchronizationContext? context = SynchronizationContext.Current;

    /// <param name="listener">While it has the microphone, there is no test.</param>
    public MicrophoneCheck(AppSettings settings, VoiceModelStore store, SpeechListener listener) : this(settings, store, () => listener.IsCapturing, new()) { }
    internal MicrophoneCheck(AppSettings settings, VoiceModelStore store, Func<bool> isCapturing, SpeechEnvironment environment) =>
        (this.settings, this.store, this.isCapturing, this.environment) = (settings, store, isCapturing, environment);

    /// <summary>The microphone belongs to the test now: what is said is no instruction.</summary>
    public bool IsRunning { get; private set; }

    public IReadOnlyList<AudioInputDevice> Devices() => AudioInputDevices.All();
    public IDisposable? Watch(Action changed)
    {
        void Post() { if (context is null) changed(); else context.Post(_ => changed(), null); }
        try { return new InputsWatcher(Post); } catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>The words heard; null when there were none or no model is ready. Throws <see cref="SpeechException"/>.</summary>
    public async Task<string?> RunAsync(TimeSpan duration, Action<float> onLevel, CancellationToken cancel)
    {
        if (isCapturing()) throw new SpeechException(SpeechProblem.EngineFailed, L10n.Tr("mic_check.busy"));
        using var unmuted = new WhileUnmuted(settings, cancel);
        if (!environment.MicrophoneAllowed()) throw new SpeechException(SpeechProblem.MicrophoneDenied);
        store.Prepare();
        IsRunning = true;
        var recorder = new UtteranceRecorder();
        bool running = true;
        void Post(Action action) { if (context is null) action(); else context.Post(_ => action(), null); }
        var sink = new SpeechAudioSink(recorder, Post, environment.Now, level => { if (running) onLevel(level); }, maxInitialNoiseFloor: 0.2f);
        var held = new HeldMicrophone(settings.VoiceInputDeviceId, sink, environment.MicrophoneQueue, environment.OpenMicrophone);
        IOpenMicrophone? microphone = null;
        float[]? audio;
        try
        {
            microphone = await held.Opened.WaitAsync(unmuted.Token);
            await environment.Sleep(duration.TotalSeconds).WaitAsync(unmuted.Token);
            microphone.Flush();
            audio = sink.HasMeaningfulSpeech ? recorder.TakeUtterance() : null;
        }
        catch (OperationCanceledException) when (unmuted.WasMuted) { throw new SpeechException(SpeechProblem.MicrophoneMuted); }
        finally
        {
            running = IsRunning = false;
            sink.Close();
            held.Close();
            recorder.Erase();
        }
        if (audio is null || !store.IsInstalled(settings.VoiceAccuracy)) return null;
        var outcome = await store.TranscribeAsync(audio, VoiceLanguages.Locale(settings), TimeSpan.FromSeconds(15));
        cancel.ThrowIfCancellationRequested();
        return outcome is ModelTranscript.Text t && t.Value.Trim() is { Length: > 0 } text ? text : null;
    }
}
