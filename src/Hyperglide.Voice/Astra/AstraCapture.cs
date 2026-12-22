namespace Hyperglide.Voice;

public enum CaptureProblem { Permission, NoDisplay, AlreadyCapturing, NotStarted, Failed }
public sealed class AstraCaptureException(CaptureProblem problem, string detail = "") : Exception(problem == CaptureProblem.Failed
    ? L10n.Format("astra.capture.error.failed", detail)
    : L10n.Tr("astra.capture.error." + problem switch { CaptureProblem.Permission => "permission", CaptureProblem.NoDisplay => "no_display", CaptureProblem.AlreadyCapturing => "already_capturing", _ => "not_started" }))
{
    public CaptureProblem Problem => problem;
}

internal interface IClipStream
{
    Task StartAsync();
    /// <summary>Nothing reaches the recorder once this has ended.</summary>
    Task StopAsync();
}
/// <summary>The screen and the system sound; a fake in tests. onError: the stream broke, on any thread.</summary>
internal interface IClipBackend
{
    Task<IClipStream> CreateStreamAsync(AstraClipRecorder recorder, Action<Exception> onError);
}

/// <summary>Clips in memory: at most 10 s and 20 frames of the monitor under the pointer, one every half second, up to 1280 px,
/// without Hyperglide's own windows, and the system sound without its own. Never the microphone. The limit holds even if the
/// release of the key is lost. UI thread.</summary>
internal sealed class AstraCapture(IClipBackend backend, Func<TimeSpan, Task>? delay = null, ClipLimits? limits = null) : IClipCapture
{
    private enum State { Idle, Starting, Recording, LimitReached, Finishing, Failed }
    private readonly Func<TimeSpan, Task> delay = delay ?? Task.Delay;
    private readonly ClipLimits limits = limits ?? new();
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private State state;
    private int generation;
    private AstraClipRecorder? recorder;
    private IClipStream? stream;
    private Exception? failure;
    /// <summary>A stream is torn down before the next one starts.</summary>
    private Task stopping = Task.CompletedTask;

    public async Task StartAsync()
    {
        if (state is not (State.Idle or State.Failed)) throw new AstraCaptureException(CaptureProblem.AlreadyCapturing);
        int mine = ++generation;
        var rec = recorder = new(limits);
        state = State.Starting;
        IClipStream? made = null;
        try
        {
            await stopping;
            Check();
            made = await backend.CreateStreamAsync(rec, e =>
            {
                if (context is null) Broke(e, mine); else context.Post(_ => Broke(e, mine), null);
            });
            Check();
            rec.Begin();
            await made.StartAsync();
            Check();
        }
        catch (Exception e)
        {
            rec.Discard();
            if (made is not null) Stop(made);
            if (mine != generation) throw new OperationCanceledException();
            state = State.Idle;
            throw Map(e);
        }
        (stream, state) = (made, State.Recording);
        _ = Limit(mine);

        void Check() { if (mine != generation || state != State.Starting) throw new OperationCanceledException(); }
    }

    private async Task Limit(int mine)
    {
        await delay(limits.Duration);
        if (mine != generation || state != State.Recording) return;
        recorder!.StopAccepting();
        state = State.LimitReached;
        Stop(stream!);
    }

    private void Broke(Exception e, int mine)
    {
        if (mine != generation || state != State.Recording) return;
        recorder!.Discard();
        (failure, state) = (Map(e), State.Failed);
        Stop(stream!);
    }

    public async Task<AstraClip> FinishAsync()
    {
        switch (state)
        {
            case State.Failed: state = State.Idle; throw failure!;
            case State.Recording: recorder!.StopAccepting(); Stop(stream!); break;
            case State.LimitReached: break;
            case State.Starting: Cancel(); goto default;
            default: throw new AstraCaptureException(CaptureProblem.NotStarted);
        }
        int mine = generation;
        var rec = recorder!;
        state = State.Finishing;
        await stopping;
        if (mine != generation) { rec.Discard(); throw new OperationCanceledException(); }
        state = State.Idle;
        return rec.Take();
    }

    public void Cancel()
    {
        generation++;
        recorder?.Discard();
        if (state == State.Recording) Stop(stream!);
        state = State.Idle;
    }

    private void Stop(IClipStream ended)
    {
        stream = null;
        stopping = After(stopping);
        async Task After(Task previous)
        {
            await previous;
            try { await ended.StopAsync(); } catch (Exception) { } // It is gone either way.
        }
    }

    private static Exception Map(Exception e) => e is AstraCaptureException or OperationCanceledException ? e
        : e is UnauthorizedAccessException ? new AstraCaptureException(CaptureProblem.Permission) : new AstraCaptureException(CaptureProblem.Failed, e.Message);
}

internal sealed record ClipLimits
{
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(10);
    public double FrameInterval { get; init; } = 0.5;
    public double Jitter { get; init; } = 0.02;
    public int MaxDimension { get; init; } = 1280;
    public int MaxFrames { get; init; } = 20;
    public int MaxFrameBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>Scaled down to fit the longest edge; never up.</summary>
    public static (int Width, int Height) Fit(int width, int height, int maxDimension)
    {
        int longest = Math.Max(width, height);
        if (longest <= maxDimension || longest <= 0) return (Math.Max(1, width), Math.Max(1, height));
        double scale = (double)maxDimension / longest;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }
}

/// <summary>Collects one clip. Any thread.</summary>
internal sealed class AstraClipRecorder(ClipLimits limits)
{
    private const int Rate = Resampler.SpeechRate;
    private readonly Lock gate = new();
    private readonly List<byte[]> frames = [];
    private readonly List<short> audio = [];
    private readonly Resampler resampler = new();
    private readonly int maxSamples = (int)(limits.Duration.TotalSeconds * Rate);
    private double lastFrame = double.NegativeInfinity;
    private long bytes;
    private bool accepting;
    private double? audioStart;

    public ClipLimits Limits => limits;
    public void Begin() { lock (gate) accepting = true; }
    public void StopAccepting() { lock (gate) accepting = false; }
    public void Discard() { lock (gate) { accepting = false; Clear(); } }

    /// <summary>Asked before the work of encoding: accepting, within the limits, and time for the next one.</summary>
    public bool WantsFrame(double time)
    {
        lock (gate) return accepting && frames.Count < limits.MaxFrames && bytes < limits.MaxFrameBytes && time - lastFrame >= limits.FrameInterval - limits.Jitter;
    }

    public bool AddFrame(byte[] jpeg, double time)
    {
        lock (gate)
        {
            if (jpeg.Length == 0 || !WantsFrame(time) || bytes + jpeg.Length > limits.MaxFrameBytes) return false;
            frames.Add(jpeg);
            (bytes, lastFrame) = (bytes + jpeg.Length, time);
            return true;
        }
    }

    /// <param name="time">When its first sample was heard, in seconds of any clock. While nothing plays Windows may deliver
    /// nothing: the gap is filled, so sound and frames stay together.</param>
    public void AddAudio(ReadOnlySpan<float> interleaved, int channels, int rate, double time)
    {
        lock (gate)
        {
            if (!accepting || audio.Count >= maxSamples) return;
            audioStart ??= time;
            long missing = (long)((time - audioStart.Value) * Rate) - audio.Count;
            if (missing > Rate / 10) audio.AddRange(new short[Math.Min(missing, maxSamples - audio.Count)]);
            foreach (float s in resampler.Convert(interleaved, channels, rate))
            {
                if (audio.Count >= maxSamples) break;
                audio.Add(WavFile.ToPcm(s));
            }
        }
    }

    /// <summary>Everything collected; nothing is kept. Digital silence gives no audio.</summary>
    public AstraClip Take()
    {
        lock (gate)
        {
            var clip = new AstraClip([.. frames], audio.Exists(s => s != 0) ? WavFile.Encode(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(audio), Rate) : []);
            Clear();
            return clip;
        }
    }

    private void Clear()
    {
        frames.Clear();
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(audio).Clear();
        audio.Clear();
        resampler.Reset();
        (bytes, lastFrame, audioStart) = (0, double.NegativeInfinity, null);
    }
}
