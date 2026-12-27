using System.Numerics.Tensors;
using SherpaOnnx;
namespace Hyperglide.Voice;

/// <summary>What hangs on whose voice it is. The opening of a sentence is short, so only a clearly different voice is turned away there: the
/// whole is checked again. Of words spoken over a reply the echo canceller leaves less, so they are judged the most gently. An approval
/// asks for more.</summary>
public enum VoiceCheck { Overlapping, Opening, Command, Approval }

/// <summary>Knows the user by voice. Of the sample only a row of numbers is kept, encrypted, on this PC. It tells a TV or a guest from
/// the user; a good imitation or a recording of the user can pass, so it is no lock. UI thread, except <see cref="IsOwnerAsync"/>.</summary>
public sealed class OwnerVoice : IOwnerVoice, IDisposable
{
    private const double LeastSpeech = 7;
    private const int Pieces = 3;
    /// <summary>The pieces of one sample are at least this alike when one person speaks.</summary>
    private const float SameVoice = 0.4f;
    /// <summary>Measured on 28 people in two simulated rooms: at these marks 2–6 % of the user's sentences and 1–8 % of other people's fall on
    /// the wrong side, short words more often. Seconds of voice, least likeness.</summary>
    private static readonly (double Seconds, float Likeness)[] Marks = [(0.4, 0.13f), (0.7, 0.26f), (1, 0.33f), (1.5, 0.40f), (2.5, 0.43f), (4, 0.45f)];

    private readonly AppSettings settings;
    private readonly string file;
    private readonly Func<byte[], byte[]> protect, unprotect;
    private readonly ModelInstaller installer;
    private readonly SpeechEnvironment environment;
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Func<float[], float[]?>? fakePrint;
    private SpeakerEmbeddingExtractor? engine;
    private CancellationTokenSource? download;
    private volatile float[]? owner;
    /// <summary>The voices replies are read in, noted as they are heard.</summary>
    private volatile float[][] replies = [];
    private volatile bool disposed;

    public event Action? Changed;
    public VoiceModelState State { get; private set; }
    public string SizeText => L10n.Format("voice.model.size", Math.Round(VoiceModelSpec.Voices.Download.Size / 1e6));
    public bool HasSample => owner is not null;
    /// <summary>The sample is being spoken: it isn't an instruction. Any thread.</summary>
    public bool IsRecording { get; private set; }

    public OwnerVoice(AppSettings settings, string file, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect) : this(settings, file, protect, unprotect, new()) { }
    internal OwnerVoice(AppSettings settings, string file, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect, SpeechEnvironment environment,
        string? modelRoot = null, Func<float[], float[]?>? print = null, HttpMessageHandler? http = null)
    {
        (this.settings, this.file, this.protect, this.unprotect, this.environment, fakePrint) = (settings, file, protect, unprotect, environment, print);
        installer = new(modelRoot ?? Path.Combine(ProductName.DataFolder, "Models"), http);
        State = OnDisk();
        owner = Load();
        settings.PropertyChanged += SettingsChanged;
    }

    private void SettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSettings.OnlyMyVoice)) return;
        if (settings.OnlyMyVoice) Prepare(); else _ = UnloadAsync();
    }

    /// <summary>From now on they ask whose voice it is.</summary>
    public void Attach(ReplySpeaker speaker, SpeechListener speech, WakeListener wake)
    {
        speaker.Playing += NoteReply;
        speech.IsOwner = wake.IsOwner = IsOwnerAsync;
        Prepare();
    }

    /// <summary>Loads the model ahead, so the first instruction doesn't wait for it.</summary>
    public void Prepare() { if (IsOn) _ = PrintAsync(new float[Resampler.SpeechRate]); }

    private bool IsOn => settings.OnlyMyVoice && owner is not null && State.Phase == VoiceModelPhase.Ready;
    private VoiceModelState OnDisk() => new(fakePrint is not null || installer.IsInstalled(VoiceModelSpec.Voices) ? VoiceModelPhase.Ready : VoiceModelPhase.NotInstalled);
    private void Set(VoiceModelState state)
    {
        if (State == state) return;
        State = state;
        Changed?.Invoke();
    }

    // ---- The model

    public async Task DownloadAsync()
    {
        if (download is not null || State.Phase == VoiceModelPhase.Ready) return;
        using var cancel = download = new();
        Set(new(VoiceModelPhase.Downloading));
        void Post(VoiceModelState state)
        {
            void Show() { if (download == cancel) Set(state); }
            if (context is null) Show(); else context.Post(_ => Show(), null);
        }
        int shown = 0;
        VoiceModelState end;
        try
        {
            await installer.InstallAsync(VoiceModelSpec.Voices, fraction =>
            {
                int percent = (int)(fraction * 100);
                if (Interlocked.Exchange(ref shown, percent) != percent) Post(new(VoiceModelPhase.Downloading, fraction));
            }, () => Post(new(VoiceModelPhase.Preparing)), cancel.Token);
            end = new(VoiceModelPhase.Ready);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { end = OnDisk(); }
        catch (Exception e) { end = new(VoiceModelPhase.Failed, 0, e is VoiceModelException ? e.Message : L10n.Tr("voice.model.failed.generic")); }
        download = null;
        if (!disposed) Set(end);
    }
    public void CancelDownload() => download?.Cancel();

    private async Task UnloadAsync()
    {
        await gate.WaitAsync();
        engine?.Dispose();
        engine = null;
        gate.Release();
    }

    /// <summary>What tells the voice apart, as a vector of length one; null when it can't be worked out.</summary>
    private async Task<float[]?> PrintAsync(float[] voice)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return null;
            return await Task.Run(() =>
            {
                var print = fakePrint is not null ? fakePrint(voice) : Compute(voice);
                float length = print is null ? 0 : TensorPrimitives.Norm<float>(print);
                if (print is null || !(length > 0)) return null;
                TensorPrimitives.Divide(print, length, print);
                return print;
            }).ConfigureAwait(false);
        }
        catch (Exception) { return null; }
        finally { gate.Release(); }
    }

    private float[]? Compute(float[] voice)
    {
        if (engine is null)
        {
            // The library reports a missing file by ending the process, so look first.
            var folder = installer.FolderOf(VoiceModelSpec.Voices);
            if (!installer.IsInstalled(VoiceModelSpec.Voices)) return null;
            engine = new(new SpeakerEmbeddingExtractorConfig { Model = ParakeetEngine.Ansi(folder, VoiceModelSpec.Voices.Files[0].Name), NumThreads = 1, Provider = VoiceEngines.Cpu(folder) });
        }
        using var stream = engine.CreateStream();
        stream.AcceptWaveform(Resampler.SpeechRate, voice);
        stream.InputFinished();
        return engine.IsReady(stream) ? engine.Compute(stream) : null;
    }

    // ---- The sample

    public async Task<VoiceSampleResult> RecordAsync(TimeSpan duration, Action<float> onLevel, CancellationToken cancel)
    {
        if (IsRecording || State.Phase != VoiceModelPhase.Ready) return VoiceSampleResult.Failed;
        using var unmuted = new WhileUnmuted(settings, cancel);
        if (!environment.MicrophoneAllowed()) throw new SpeechException(SpeechProblem.MicrophoneDenied);
        IsRecording = true;
        var recorder = new UtteranceRecorder();
        bool running = true;
        void Post(Action action) { if (context is null) action(); else context.Post(_ => action(), null); }
        // Heard the same way as the instructions will be.
        var sink = new SpeechAudioSink(recorder, Post, environment.Now, level => { if (running) onLevel(level); }, maxInitialNoiseFloor: 0.2f) { CancelsEcho = settings.CancelEcho };
        var held = new HeldMicrophone(settings.VoiceInputDeviceId, sink, environment.MicrophoneQueue, environment.OpenMicrophone);
        float[]? audio = null, voice = null;
        IOpenMicrophone? microphone = null;
        try
        {
            microphone = await held.Opened.WaitAsync(unmuted.Token);
            await environment.Sleep(duration.TotalSeconds).WaitAsync(unmuted.Token);
            microphone.Flush();
            audio = recorder.TakeUtterance();
            held.Close(); // The rest needs no microphone.
            voice = Voiced(audio ?? []);
            if (voice.Length < LeastSpeech * Resampler.SpeechRate) return VoiceSampleResult.TooLittle;
            var prints = new List<float[]>();
            int size = voice.Length / Pieces;
            for (int i = 0; i < Pieces; i++)
            {
                var piece = voice[(i * size)..((i + 1) * size)];
                var print = await PrintAsync(piece);
                Array.Clear(piece);
                if (print is null) return VoiceSampleResult.Failed;
                prints.Add(print);
            }
            cancel.ThrowIfCancellationRequested();
            for (int i = 0; i < Pieces; i++) if (Likeness(prints[i], prints[(i + 1) % Pieces]) < SameVoice) return VoiceSampleResult.SeveralVoices;
            var whole = new float[prints[0].Length];
            foreach (var p in prints) TensorPrimitives.Add(whole, p, whole);
            TensorPrimitives.Divide(whole, TensorPrimitives.Norm<float>(whole), whole);
            if (!Save(whole)) return VoiceSampleResult.Failed;
            owner = whole;
            return VoiceSampleResult.Saved;
        }
        catch (OperationCanceledException) when (unmuted.WasMuted) { throw new SpeechException(SpeechProblem.MicrophoneMuted); }
        finally
        {
            running = IsRecording = false;
            sink.Close();
            held.Close();
            recorder.Erase();
            if (audio is not null) Array.Clear(audio);
            if (voice is not null) Array.Clear(voice);
            Changed?.Invoke();
        }
    }

    public void Forget() => _ = ForgetAsync();
    internal async Task ForgetAsync()
    {
        settings.OnlyMyVoice = false;
        owner = null;
        try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Save([]); } // Then nothing of it is left inside.
        await UnloadAsync(); // A file in use can't be deleted.
        try { await Task.Run(() => installer.Delete(VoiceModelSpec.Voices)); } catch (VoiceModelException) { }
        State = OnDisk();
        Changed?.Invoke();
    }

    private bool Save(float[] print)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file + ".new", protect([.. System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(print)]));
            File.Move(file + ".new", file, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return false; }
    }
    private float[]? Load()
    {
        try
        {
            if (!File.Exists(file)) return null;
            var print = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(unprotect(File.ReadAllBytes(file))).ToArray();
            return print.Length > 0 && Math.Abs(TensorPrimitives.Norm<float>(print) - 1) < 0.01f ? print : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    // ---- Telling voices apart

    /// <summary>True also when it can't be told: without a sample, a model or enough of a voice. Any thread. The sound may be erased once this returns.</summary>
    public Task<bool> IsOwnerAsync(float[] audio, VoiceCheck check)
    {
        if (!IsOn || owner is not { } mine) return Task.FromResult(true);
        var voice = Voiced(audio);
        return voice.Length < Resampler.SpeechRate / 5 ? Task.FromResult(check != VoiceCheck.Approval) : Compare();
        async Task<bool> Compare()
        {
            var print = await PrintAsync(voice).ConfigureAwait(false);
            double seconds = (double)voice.Length / Resampler.SpeechRate;
            Array.Clear(voice);
            if (print is null || print.Length != mine.Length) return check != VoiceCheck.Approval;
            float likeness = Likeness(print, mine);
            float needed = Mark(seconds) + check switch { VoiceCheck.Overlapping => -0.15f, VoiceCheck.Opening => -0.08f, VoiceCheck.Approval => 0.08f, _ => 0 };
            if (likeness < needed)
            {
                if (check != VoiceCheck.Overlapping) VoiceLog.Note(FormattableString.Invariant($"voice check ({check}): not the user's, {likeness:0.00} of {needed:0.00} in {seconds:0.0} s"));
                return false;
            }
            // A few syllables are a little like anyone.
            return replies.All(r => Likeness(print, r) is var his && (his < 0.3f || his <= likeness));
        }
    }

    internal static float Mark(double seconds)
    {
        if (seconds <= Marks[0].Seconds) return Marks[0].Likeness;
        for (int i = 1; i < Marks.Length; i++)
            if (seconds < Marks[i].Seconds)
                return (float)(Marks[i - 1].Likeness + (Marks[i].Likeness - Marks[i - 1].Likeness) * (seconds - Marks[i - 1].Seconds) / (Marks[i].Seconds - Marks[i - 1].Seconds));
        return Marks[^1].Likeness;
    }

    private static float Likeness(float[] a, float[] b) => a.Length == b.Length ? TensorPrimitives.Dot<float>(a, b) : 0;

    /// <summary>A piece of a reply is about to be heard: that voice is never the user's.</summary>
    internal void NoteReply(byte[] wav)
    {
        if (!IsOn || replies.Length >= 6) return;
        _ = Task.Run(async () =>
        {
            float[] voice;
            try
            {
                using var reader = new NAudio.Wave.WaveFileReader(new MemoryStream(wav));
                var data = new byte[reader.Length];
                int n = reader.ReadAtLeast(data, data.Length, false);
                voice = Voiced(new Resampler().Convert(Pcm.ToFloat(data.AsSpan(0, n), reader.WaveFormat), reader.WaveFormat.Channels, reader.WaveFormat.SampleRate));
            }
            catch (Exception e) when (e is FormatException or InvalidDataException or EndOfStreamException or ArgumentException) { return; }
            if (voice.Length < Resampler.SpeechRate * 3 / 2 || await PrintAsync(voice) is not { } print) return;
            if (replies.All(r => Likeness(r, print) < 0.7f)) replies = [.. replies, print];
        });
    }

    /// <summary>Without the pauses: windows more than 25 dB below the loudest.</summary>
    internal static float[] Voiced(float[] audio)
    {
        const int window = Resampler.SpeechRate / 20;
        float most = 0;
        for (int i = 0; i + window <= audio.Length; i += window) most = Math.Max(most, TensorPrimitives.SumOfSquares<float>(audio.AsSpan(i, window)));
        var voice = new List<float>(audio.Length);
        for (int i = 0; i + window <= audio.Length; i += window)
            if (most > 0 && TensorPrimitives.SumOfSquares<float>(audio.AsSpan(i, window)) > most * 0.003f) voice.AddRange(audio.AsSpan(i, window));
        return [.. voice];
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        settings.PropertyChanged -= SettingsChanged;
        download?.Cancel();
        _ = UnloadAsync();
    }
}
