using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
namespace Hyperglide.Voice;

/// <summary>A microphone that is delivering audio to a sink.</summary>
internal interface IOpenMicrophone
{
    /// <summary>False once it stopped itself: unplugged, or the default input changed.</summary>
    bool IsRunning { get; }
    /// <summary>Raised on any thread when that happens; never after Close.</summary>
    event Action? Interrupted;
    string DeviceName { get; }
    /// <summary>Hands on what was captured but not yet delivered.</summary>
    void Flush();
    void Close();
}

/// <param name="stillWanted">Asked right before the microphone goes live; false throws OperationCanceledException.</param>
internal delegate IOpenMicrophone OpenMicrophone(string deviceId, SpeechAudioSink sink, Func<bool> stillWanted);

/// <summary>WASAPI shared-mode capture in the device's own format. Off the UI thread.</summary>
internal sealed class WasapiMicrophone : IOpenMicrophone
{
    private const int ChunkMilliseconds = 50;
    private readonly WasapiRecorder recorder;
    private readonly SpeechAudioSink sink;
    private readonly DefaultInputWatcher watcher;
    private readonly EchoFilter? echo;
    private readonly PlayedSound? played;
    private readonly string deviceId, openedId;
    private readonly SilentStream silent;
    private readonly Timer looks;
    private bool saidMuted;
    private readonly Lock gate = new();
    /// <summary>What the sink gets: the device's own format, or 16 kHz mono once the echo is taken out.</summary>
    private readonly int channels, rate;
    private readonly float[] chunk;
    private int filled;
    private volatile bool running, closed;

    public bool IsRunning => running;
    public event Action? Interrupted;
    public string DeviceName { get; }

    public WasapiMicrophone(string deviceId, SpeechAudioSink sink, Func<bool> stillWanted)
    {
        (this.sink, this.deviceId) = (sink, deviceId);
        silent = new(() => Environment.TickCount64 / 1000.0, HearsElsewhere, s => Thread.Sleep(TimeSpan.FromSeconds(s)), () =>
        {
            VoiceLog.Note($"Microphone: {DeviceName} went silent here although it hears something; opened again");
            Interrupt();
        });
        try
        {
            using var devices = new MMDeviceEnumerator();
            var device = AudioInputDevices.Resolve(devices, deviceId, out bool isChosen) ?? throw new SpeechException(SpeechProblem.NoInputDevice);
            (DeviceName, openedId) = (device.FriendlyName, device.ID);
            recorder = new WasapiRecorderBuilder().WithDevice(device).WithSharedMode().WithEventSync().WithBufferLength(60).WithMmcssThreadPriority("Audio").Build();
            var format = recorder.WaveFormat;
            echo = sink.CancelsEcho ? EchoFilter.Create() : null;
            (channels, rate) = echo is null ? (format.Channels, format.SampleRate) : (1, Resampler.SpeechRate);
            chunk = new float[Math.Max(1, rate * ChunkMilliseconds / 1000) * channels];
            recorder.DataAvailable += (buffer, flags, _, time) => Received(buffer, flags, format, time);
            recorder.RecordingStopped += (_, _) => Interrupt();
            if (!stillWanted()) { recorder.Dispose(); echo?.Dispose(); throw new OperationCanceledException(); }
            if (echo is not null) played = new(echo);
            running = true;
            recorder.StartRecording();
            watcher = new(deviceId, device.ID, isChosen, Interrupt);
            looks = new(_ => { if (running) silent.Tick(); }, null, 1000, 1000);
            VoiceLog.State("Microphone", $"{DeviceName}, {format.SampleRate} Hz, {format.Channels} ch{(isChosen || deviceId.Trim().Length == 0 ? "" : " (the chosen one isn't connected)")}");
            // Another default between choosing the device and watching it: nobody would tell any more.
            if (IsOutdated()) ThreadPool.QueueUserWorkItem(_ => Interrupt());
        }
        catch (SpeechException e) { VoiceLog.State("Microphone", "couldn't be opened: " + e.Problem); throw; }
        catch (Exception e) when (e is not (SpeechException or OperationCanceledException))
        {
            VoiceLog.State("Microphone", $"{DeviceName ?? "?"} couldn't be opened: {e.GetType().Name} 0x{e.HResult:X8} {e.Message}");
            recorder?.Dispose();
            played?.Dispose();
            echo?.Dispose();
            throw (uint)e.HResult switch
            {
                0x80070005 => new SpeechException(SpeechProblem.MicrophoneDenied),
                0x88890004 or 0x80070490 => new SpeechException(SpeechProblem.NoInputDevice), // Invalidated, not found.
                _ => new SpeechException(SpeechProblem.EngineFailed, e.Message),
            };
        }
    }

    /// <summary>Whether another microphone should be open by now.</summary>
    private bool IsOutdated()
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var device = AudioInputDevices.Resolve(devices, deviceId, out _);
            return device is not null && device.ID != openedId;
        }
        catch (Exception) { return false; } // On a timer: nothing may get out.
    }

    private const int ListensMs = 400;
    private bool HearsElsewhere()
    {
        if (IsOutdated()) return true;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var device = devices.GetDevice(openedId);
            if (device.AudioEndpointVolume.Mute)
            {
                if (!saidMuted) VoiceLog.Note($"Microphone: {DeviceName} is muted in Windows");
                saidMuted = true;
                return false;
            }
            saidMuted = false;
            using var sound = new ManualResetEventSlim();
            using var second = new WasapiRecorderBuilder().WithDevice(device).WithSharedMode().WithEventSync().WithBufferLength(60).Build();
            var format = second.WaveFormat;
            second.DataAvailable += (data, flags, _, _) =>
            {
                if ((flags & AudioClientBufferFlags.Silent) != 0) return;
                var samples = Pcm.ToFloat(data, format);
                if (samples.Any(s => Math.Abs(s) > SilentStream.Nothing)) sound.Set();
                Array.Clear(samples);
            };
            second.StartRecording();
            bool heard = sound.Wait(ListensMs);
            second.StopRecording();
            return heard;
        }
        catch (Exception) { return false; }
    }

    private void Received(ReadOnlySpan<byte> data, AudioClientBufferFlags flags, WaveFormat format, long time)
    {
        lock (gate)
        {
            if (closed) return;
            var samples = Pcm.ToFloat(data, format);
            if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(samples);
            silent.Heard(samples);
            if (echo is null) { Collect(samples); return; }
            var clean = echo.Heard(samples, format.Channels, format.SampleRate, Pcm.TimeOf(time, flags, samples.Length / format.Channels, format.SampleRate));
            Array.Clear(samples);
            Collect(clean);
        }
    }

    private void Collect(float[] samples)
    {
        for (int at = 0; at < samples.Length;)
        {
            int take = Math.Min(chunk.Length - filled, samples.Length - at);
            samples.AsSpan(at, take).CopyTo(chunk.AsSpan(filled));
            at += take;
            if ((filled += take) == chunk.Length) Deliver();
        }
        Array.Clear(samples);
    }

    private void Deliver()
    {
        sink.Consume(chunk.AsSpan(0, filled), channels, rate);
        Array.Clear(chunk);
        filled = 0;
    }

    public void Flush()
    {
        lock (gate)
        {
            if (closed) return;
            if (echo is not null) Collect(echo.Flush());
            if (filled > 0) Deliver();
        }
    }

    private void Interrupt()
    {
        lock (gate)
        {
            if (closed || !running) return;
            running = false;
        }
        Interrupted?.Invoke();
    }

    public void Close()
    {
        lock (gate) { closed = true; running = false; Array.Clear(chunk); }
        looks?.Dispose();
        watcher?.Dispose();
        try { recorder.StopRecording(); } catch (Exception e) when (e is COMException or InvalidOperationException) { }
        recorder.Dispose();
        played?.Dispose();
        echo?.Dispose();
    }
}

/// <summary>What the PC plays on its default output, handed to the echo filter and to nothing else. Without an output, or when it
/// can't be read, the microphone simply isn't filtered. Follows the default output, and with a mixer in front of it (see <see cref="MixerOutputs"/>) hears its other channels too.</summary>
internal sealed class PlayedSound : IDisposable
{
    private readonly EchoFilter echo;
    private readonly MMDeviceEnumerator devices = new();
    private readonly MMDeviceNotificationClient client;
    private readonly Lock gate = new();
    private readonly List<WasapiRecorder> recorders = [];
    private bool closed;
    private const int FirstPause = 2, LongestPause = 60;
    private int pause = FirstPause;
    private long opened;

    public PlayedSound(EchoFilter echo)
    {
        this.echo = echo;
        client = devices.CreateNotificationClient(false);
        // Off the notification thread, which mustn't wait for a device.
        client.DefaultDeviceChanged += (_, e) => { if (e.Flow == DataFlow.Render && e.Role == Role.Multimedia) ThreadPool.QueueUserWorkItem(_ => { pause = FirstPause; Open(); }); };
        Open();
    }

    private void Open()
    {
        lock (gate)
        {
            if (closed) return;
            Stop();
            try
            {
                if (!devices.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var output)) return;
                Listen(output, 0);
                int next = 1;
                foreach (var other in Others(output))
                    // The default output still counts when one of the others can't be read.
                    try { Listen(other, next++); } catch (Exception e) when (IsExpected(e)) { VoiceLog.State("Echo, another output", e.Message); }
            }
            catch (Exception e) when (IsExpected(e)) { VoiceLog.State("Echo", $"what the PC plays can't be read: 0x{e.HResult:X8} {e.Message}"); Stop(); OpenLater(null); }
        }
    }
    /// <summary>The output is used by one program alone, or its format was changed: Windows tells nobody when it can be heard again.</summary>
    private async void OpenLater(WasapiRecorder? stopped)
    {
        int wait;
        lock (gate)
        {
            if (closed || stopped is not null && !recorders.Contains(stopped)) return;
            if (stopped is not null && Environment.TickCount64 - opened > 60_000) pause = FirstPause;
            wait = pause;
            pause = Math.Min(LongestPause, pause * 2);
        }
        await Task.Delay(TimeSpan.FromSeconds(wait)).ConfigureAwait(false);
        lock (gate) if (closed || (stopped is null ? recorders.Count > 0 : !recorders.Contains(stopped))) return;
        Open();
    }
    private static bool IsExpected(Exception e) => e is COMException or InvalidOperationException or ArgumentException or NotSupportedException;

    private void Listen(MMDevice output, int number)
    {
        var made = new WasapiRecorderBuilder().WithDevice(output).WithLoopbackCapture().WithSharedMode().WithEventSync().WithBufferLength(60).WithMmcssThreadPriority("Audio").Build();
        recorders.Add(made);
        var format = made.WaveFormat;
        made.DataAvailable += (data, flags, _, time) =>
        {
            var samples = Pcm.ToFloat(data, format);
            if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(samples);
            echo.Played(samples, format.Channels, format.SampleRate, Pcm.TimeOf(time, flags, samples.Length / format.Channels, format.SampleRate), number);
            Array.Clear(samples);
        };
        // On another thread: closing it waits for the one that tells.
        made.RecordingStopped += (_, _) => ThreadPool.QueueUserWorkItem(_ => OpenLater(made));
        made.StartRecording();
        opened = Environment.TickCount64;
    }

    private List<MMDevice> Others(MMDevice output)
    {
        try
        {
            var all = devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            var ids = MixerOutputs.Others(output.ID, [.. all.Select(d => new MixerOutputs.Endpoint(d.ID, d.FriendlyName, d.DeviceFriendlyName))],
                [.. devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => d.FriendlyName)]);
            return [.. all.Where(d => ids.Contains(d.ID))];
        }
        catch (COMException) { return []; } // One was unplugged meanwhile.
    }

    private void Stop()
    {
        foreach (var old in recorders)
        {
            try { old.StopRecording(); } catch (Exception e) when (e is COMException or InvalidOperationException) { }
            old.Dispose();
        }
        recorders.Clear();
    }

    public void Dispose()
    {
        lock (gate) { closed = true; Stop(); }
        client.Dispose();
        devices.Dispose();
    }
}

/// <summary>SteelSeries Sonar gives games, chat and media an output each and mixes them for the headset or the loudspeakers. Windows' default
/// is only one of them, so the sound of the others would reach the microphone unnoticed.</summary>
internal static class MixerOutputs
{
    internal sealed record Endpoint(string Id, string Name, string Device);
    /// <summary>The mixer's other channels, when the default output is one of them. Never the ones that carry the microphone itself or a
    /// copy of the whole mix: taken for the loudspeakers, they would wipe out the user's own voice. Those have an input of the same name.</summary>
    public static IReadOnlyList<string> Others(string defaultId, IReadOnlyList<Endpoint> outputs, IReadOnlyList<string> inputNames)
    {
        if (outputs.FirstOrDefault(o => o.Id == defaultId) is not { } main || !main.Device.Contains("Sonar", StringComparison.OrdinalIgnoreCase)) return [];
        bool CarriesTheMicrophone(string name) => inputNames.Contains(name, StringComparer.OrdinalIgnoreCase)
            || name.Contains("- Mic", StringComparison.OrdinalIgnoreCase) || name.Contains("- Stream", StringComparison.OrdinalIgnoreCase);
        return [.. outputs.Where(o => o.Id != defaultId && o.Device == main.Device && !CarriesTheMicrophone(o.Name)).Select(o => o.Id)];
    }
}

internal static class Pcm
{
    /// <summary>When the first sample was captured or played, in 100 ns. A driver that doesn't know is helped out by the clock.</summary>
    public static long TimeOf(long reported, AudioClientBufferFlags flags, int frames, int rate) => reported > 0 && (flags & AudioClientBufferFlags.TimestampError) == 0
        ? reported : (long)((Int128)System.Diagnostics.Stopwatch.GetTimestamp() * 10_000_000 / System.Diagnostics.Stopwatch.Frequency) - 10_000_000L * frames / rate;
    private static readonly Guid Float = new("00000003-0000-0010-8000-00aa00389b71");
    /// <summary>Interleaved floats from any shared-mode PCM format.</summary>
    public static float[] ToFloat(ReadOnlySpan<byte> data, WaveFormat format)
    {
        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat || format is WaveFormatExtensible x && x.SubFormat == Float;
        int size = format.BitsPerSample / 8;
        if (size == 0) return [];
        var result = new float[data.Length / size];
        if (isFloat && size == 4) MemoryMarshal.Cast<byte, float>(data)[..result.Length].CopyTo(result);
        else for (int i = 0; i < result.Length; i++)
            {
                var s = data.Slice(i * size, size);
                result[i] = size switch
                {
                    1 => (s[0] - 128) / 128f,
                    2 => (short)(s[0] | s[1] << 8) / 32768f,
                    3 => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608f,
                    4 => (s[0] | s[1] << 8 | s[2] << 16 | s[3] << 24) / 2147483648f,
                    8 when isFloat => (float)BitConverter.ToDouble(s),
                    _ => 0,
                };
            }
        return result;
    }
}

/// <summary>Reads the list of inputs. Never changes the system's default.</summary>
internal static class AudioInputDevices
{
    /// <summary>The default first, then by name.</summary>
    public static IReadOnlyList<AudioInputDevice> All()
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            string? defaultId = DefaultInput(devices)?.ID;
            var list = new List<AudioInputDevice>();
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                try { list.Add(new(device.ID, device.FriendlyName, device.ID == defaultId)); }
                catch (COMException) { } // Unplugged meanwhile.
                finally { device.Dispose(); }
            return [.. list.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (COMException) { return []; }
    }

    private static MMDevice? DefaultInput(MMDeviceEnumerator devices) =>
        devices.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications, out var d) || devices.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out d) ? d : null;

    /// <summary>The chosen device, or the default when none is chosen or it isn't connected.</summary>
    public static MMDevice? Resolve(MMDeviceEnumerator devices, string id, out bool isChosen)
    {
        isChosen = false;
        if (id.Trim() is { Length: > 0 } wanted)
            try
            {
                var device = devices.GetDevice(wanted);
                if (device.State == DeviceState.Active && device.DataFlow == DataFlow.Capture) { isChosen = true; return device; }
                device.Dispose();
            }
            catch (Exception e) when (e is COMException or ArgumentException) { }
        return DefaultInput(devices);
    }
}

/// <summary>Tells when a running microphone should be opened again: another default while following it, or the chosen
/// device back while its stand-in runs.</summary>
internal sealed class DefaultInputWatcher : IDisposable
{
    private readonly MMDeviceEnumerator devices = new();
    private readonly MMDeviceNotificationClient client;

    public DefaultInputWatcher(string chosenId, string openedId, bool isChosen, Action changed)
    {
        client = devices.CreateNotificationClient(false);
        // Off the notification thread: closing the client from its own callback would wait for itself.
        void Report() => ThreadPool.QueueUserWorkItem(_ => changed());
        if (!isChosen)
            client.DefaultDeviceChanged += (_, e) => { if (e.Flow == DataFlow.Capture && e.Role == Role.Communications && e.DeviceId != openedId) Report(); };
        client.DeviceStateChanged += (_, e) =>
        {
            if (e.DeviceId == openedId && e.NewState != DeviceState.Active) Report();
            else if (!isChosen && e.DeviceId == chosenId && e.NewState == DeviceState.Active) Report();
        };
    }

    public void Dispose()
    {
        client.Dispose();
        devices.Dispose();
    }
}

/// <summary>Runs audio work one after another off the UI thread: a microphone is closed before the next one opens.</summary>
internal interface IWorkQueue { void Run(Action work); }

internal sealed class WorkQueue : IWorkQueue
{
    public static readonly WorkQueue Microphone = new();
    private readonly Lock gate = new();
    private Task tail = Task.CompletedTask;
    public void Run(Action work)
    {
        lock (gate) tail = tail.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }
    public Task Idle { get { lock (gate) return tail; } }
}

/// <summary>A microphone that opens in the background as soon as the key goes down, before it is known whether the press
/// is a tap or a hold. Close cuts the audio off at once; the device stops as soon as it can, or never starts.</summary>
internal sealed class HeldMicrophone
{
    private readonly Lock gate = new();
    private readonly IWorkQueue queue;
    private readonly TaskCompletionSource<IOpenMicrophone> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool wanted = true;
    private IOpenMicrophone? microphone;

    public string DeviceId { get; }
    public SpeechAudioSink Sink { get; }
    /// <summary>The running microphone, once it is; the caller closes it from then on. Cancelled after Close.</summary>
    public Task<IOpenMicrophone> Opened => opened.Task;

    public HeldMicrophone(string deviceId, SpeechAudioSink sink, IWorkQueue queue, OpenMicrophone open)
    {
        (DeviceId, Sink, this.queue) = (deviceId, sink, queue);
        _ = opened.Task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); // Nobody may be waiting.
        queue.Run(() => Open(open));
    }

    private bool Wanted { get { lock (gate) return wanted; } }

    private void Open(OpenMicrophone open)
    {
        if (!Wanted) return;
        IOpenMicrophone result;
        try { result = open(DeviceId, Sink, () => Wanted); }
        catch (OperationCanceledException) { opened.TrySetCanceled(); return; }
        catch (Exception e) { opened.TrySetException(e); return; }
        lock (gate)
            if (wanted) { microphone = result; opened.TrySetResult(result); return; }
        result.Close(); // Released while it was starting.
    }

    public void Close()
    {
        Sink.Close();
        IOpenMicrophone? running;
        lock (gate) { wanted = false; running = microphone; microphone = null; }
        opened.TrySetCanceled();
        if (running is not null) queue.Run(running.Close);
    }
}
