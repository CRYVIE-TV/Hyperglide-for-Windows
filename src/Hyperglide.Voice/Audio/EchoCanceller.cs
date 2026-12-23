using System.Runtime.InteropServices;
namespace Hyperglide.Voice;

/// <summary>Takes what the loudspeakers play out of what the microphone hears: WebRTC's echo canceller on 10 ms of 16 kHz mono at a time.
/// Not thread-safe.</summary>
internal sealed unsafe class EchoCanceller : IDisposable
{
    public const int Frame = Resampler.SpeechRate / 100;
    private nint module, format;

    /// <summary>Null when the library can't be used: then the microphone is heard as it is.</summary>
    public static EchoCanceller? Create()
    {
        try { return new(); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidOperationException) { return null; }
    }

    private EchoCanceller()
    {
        module = Apm.Create();
        format = Apm.CreateFormat(Resampler.SpeechRate, 1);
        nint config = Apm.CreateConfig();
        try
        {
            if (module == 0 || format == 0 || config == 0) throw new InvalidOperationException();
            Apm.SetEchoCanceller(config, 1, 0);
            Apm.SetHighPassFilter(config, 1);
            if (Apm.ApplyConfig(module, config) != 0 || Apm.Initialize(module) != 0) throw new InvalidOperationException();
        }
        catch (InvalidOperationException) { Dispose(); throw; }
        finally { if (config != 0) Apm.DestroyConfig(config); }
    }

    /// <summary>Both of the same moment, one frame long. The echo comes a little later; how much, the canceller finds out itself.</summary>
    /// <returns>False: left as it was.</returns>
    public bool Process(Span<float> microphone, ReadOnlySpan<float> speakers)
    {
        if (microphone.Length != Frame || speakers.Length != Frame) throw new ArgumentException(null, nameof(microphone));
        float* unused = stackalloc float[Frame];
        float* clean = stackalloc float[Frame];
        fixed (float* heard = microphone, played = speakers)
        {
            float* from = played, to = unused;
            if (Apm.ProcessReverse(module, &from, format, format, &to) != 0) return false;
            Apm.SetDelay(module, 0);
            from = heard;
            to = clean;
            if (Apm.Process(module, &from, format, format, &to) != 0) return false;
        }
        new ReadOnlySpan<float>(clean, Frame).CopyTo(microphone);
        return true;
    }

    public void Dispose()
    {
        if (module != 0) Apm.Destroy(module);
        if (format != 0) Apm.DestroyFormat(format);
        module = format = 0;
    }

    private static class Apm
    {
        private const string Library = "webrtc-apm";
        [DllImport(Library, EntryPoint = "webrtc_apm_create")] public static extern nint Create();
        [DllImport(Library, EntryPoint = "webrtc_apm_destroy")] public static extern void Destroy(nint module);
        [DllImport(Library, EntryPoint = "webrtc_apm_initialize")] public static extern int Initialize(nint module);
        [DllImport(Library, EntryPoint = "webrtc_apm_config_create")] public static extern nint CreateConfig();
        [DllImport(Library, EntryPoint = "webrtc_apm_config_destroy")] public static extern void DestroyConfig(nint config);
        [DllImport(Library, EntryPoint = "webrtc_apm_config_set_echo_canceller")] public static extern void SetEchoCanceller(nint config, int on, int mobile);
        [DllImport(Library, EntryPoint = "webrtc_apm_config_set_high_pass_filter")] public static extern void SetHighPassFilter(nint config, int on);
        [DllImport(Library, EntryPoint = "webrtc_apm_apply_config")] public static extern int ApplyConfig(nint module, nint config);
        [DllImport(Library, EntryPoint = "webrtc_apm_stream_config_create")] public static extern nint CreateFormat(int rate, nuint channels);
        [DllImport(Library, EntryPoint = "webrtc_apm_stream_config_destroy")] public static extern void DestroyFormat(nint format);
        [DllImport(Library, EntryPoint = "webrtc_apm_set_stream_delay_ms")] public static extern void SetDelay(nint module, int milliseconds);
        [DllImport(Library, EntryPoint = "webrtc_apm_process_stream")] public static extern int Process(nint module, float** from, nint input, nint output, float** to);
        [DllImport(Library, EntryPoint = "webrtc_apm_process_reverse_stream")] public static extern int ProcessReverse(nint module, float** from, nint input, nint output, float** to);
    }
}

/// <summary>Brings the microphone and the loudspeakers, two devices with clocks of their own, together on one time line and cancels the echo.
/// Any thread.</summary>
internal sealed class EchoFilter : IDisposable
{
    /// <summary>Without a sound nothing comes from the loudspeakers' side: this long it is waited for.</summary>
    private const int Patience = Resampler.SpeechRate * 40 / 1000;
    /// <summary>Clocks drift apart by a sample now and then, which is made up for one by one; more than 5 ms is a gap.</summary>
    private const int Drift = Resampler.SpeechRate / 1000, Gap = Resampler.SpeechRate / 200, Silent = Resampler.SpeechRate / 5;
    private readonly EchoCanceller canceller;
    private readonly Lock gate = new();
    private readonly Resampler microphone = new();
    /// <summary>One for each output that is listened to: a mixer such as Sonar has an output for games, one for chat, one for media.</summary>
    private readonly List<Output> outputs = [];
    private readonly float[] heard = new float[EchoCanceller.Frame], reference = new float[EchoCanceller.Frame];
    private readonly List<float> waiting = [];
    /// <summary>In 16 kHz samples of the common clock: the beginning of what is waiting.</summary>
    private long waitingFrom = long.MinValue;
    private bool disposed;

    private EchoFilter(EchoCanceller canceller) => this.canceller = canceller;
    public static EchoFilter? Create() => EchoCanceller.Create() is { } c ? new(c) : null;

    /// <summary>What the loudspeakers are given.</summary>
    /// <param name="time">Of the first sample, in 100 ns.</param>
    /// <param name="output">Which of several outputs, from 0; what they play is added up.</param>
    public void Played(ReadOnlySpan<float> interleaved, int channels, int rate, long time, int output = 0)
    {
        lock (gate)
        {
            if (disposed || interleaved.Length < channels) return; // Windows also reports packets with nothing in them, and no time.
            while (outputs.Count <= output) outputs.Add(new());
            outputs[output].Add(interleaved, channels, rate, Position(time));
        }
    }

    private sealed class Output
    {
        private readonly Resampler resampler = new();
        private readonly float[] played = new float[Resampler.SpeechRate * 2];
        /// <summary>The end of what was played, on the common clock.</summary>
        public long To { get; private set; } = long.MinValue;

        public void Add(ReadOnlySpan<float> interleaved, int channels, int rate, long at)
        {
            var sound = resampler.Convert(interleaved, channels, rate);
            // Mostly only two of many channels carry something: the average of all would be too quiet for a reference.
            if (channels > 2) System.Numerics.Tensors.TensorPrimitives.Multiply(sound, channels / 2f, sound);
            long off = To == long.MinValue ? long.MaxValue : at - To;
            if (off is > Gap or < -Gap)
            {
                if (off > Gap && off <= played.Length) for (long i = To; i < at; i++) played[Index(i)] = 0;
                else if (off > played.Length) Array.Clear(played);
                To = at;
            }
            else if (off > Drift && sound.Length > 0) Put(sound[0]);
            else if (off < -Drift && sound.Length > 0) sound = sound[1..];
            foreach (var s in sound) Put(s);
            Array.Clear(sound);
        }
        private void Put(float sample) { played[Index(To)] = sample; To++; }
        private int Index(long at) => (int)(at % played.Length);
        public float At(long at) => at < To && at >= To - played.Length ? played[Index(at)] : 0;
        public void Clear() => Array.Clear(played);
    }

    /// <summary>Everything that plays now has come in up to there. An output that has been silent for a while isn't waited for.</summary>
    private bool IsPlayedTo(long end)
    {
        bool any = false;
        foreach (var o in outputs)
        {
            if (o.To < waitingFrom - Silent) continue;
            if (o.To < end) return false;
            any = true;
        }
        return any;
    }
    private static long Position(long time) => Math.Max(0, time) * (Resampler.SpeechRate / 1000) / 10_000;

    /// <summary>What the microphone heard; returned is 16 kHz mono without the echo, up to 50 ms later.</summary>
    public float[] Heard(ReadOnlySpan<float> interleaved, int channels, int rate, long time)
    {
        lock (gate)
        {
            if (disposed || interleaved.Length < channels) return [];
            var sound = microphone.Convert(interleaved, channels, rate);
            long at = Position(time);
            if (waitingFrom == long.MinValue) waitingFrom = at;
            long off = at - (waitingFrom + waiting.Count);
            waitingFrom += off is > Gap or < -Gap ? off : off > Drift ? 1 : off < -Drift ? -1 : 0;
            waiting.AddRange(sound);
            Array.Clear(sound);
            return Clean(Patience);
        }
    }

    /// <summary>What is still waiting.</summary>
    public float[] Flush() { lock (gate) return disposed ? [] : Clean(0); }

    private float[] Clean(int patience)
    {
        int frames = 0;
        while (waiting.Count >= (frames + 1) * EchoCanceller.Frame
            && (IsPlayedTo(waitingFrom + (frames + 1) * EchoCanceller.Frame) || waiting.Count >= (frames + 1) * EchoCanceller.Frame + patience)) frames++;
        var result = new float[frames * EchoCanceller.Frame];
        for (int f = 0; f < frames; f++)
        {
            waiting.CopyTo(f * EchoCanceller.Frame, heard, 0, EchoCanceller.Frame);
            for (int i = 0; i < reference.Length; i++)
            {
                float sum = 0;
                foreach (var o in outputs) sum += o.At(waitingFrom + i);
                reference[i] = sum;
            }
            canceller.Process(heard, reference);
            heard.CopyTo(result, f * EchoCanceller.Frame);
            waitingFrom += EchoCanceller.Frame;
        }
        waiting.RemoveRange(0, result.Length);
        Array.Clear(heard);
        return result;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            canceller.Dispose();
            foreach (var o in outputs) o.Clear();
            waiting.Clear();
        }
    }
}
