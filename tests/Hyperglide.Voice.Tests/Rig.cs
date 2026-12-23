using System.Collections.Concurrent;
using Hyperglide.Core;
namespace Hyperglide.Voice.Tests;

/// <summary>A UI thread of its own for a test: everything posted runs in order on the test's thread.</summary>
internal sealed class Ui : SynchronizationContext
{
    private readonly BlockingCollection<Action> queue = [];
    private readonly List<IDisposable> owned = [];
    /// <summary>Disposed when the test ends, passed or not.</summary>
    public static void Own(IDisposable thing) => ((Ui)Current!).owned.Add(thing);
    public override void Post(SendOrPostCallback d, object? state) => queue.Add(() => d(state));

    public static void Run(Func<Task> body)
    {
        var (before, ui) = (Current, new Ui());
        SetSynchronizationContext(ui);
        try
        {
            var task = body();
            var limit = DateTime.UtcNow.AddSeconds(20);
            while (!task.IsCompleted)
            {
                if (ui.queue.TryTake(out var action, 100)) action();
                if (DateTime.UtcNow > limit) throw new TimeoutException("the test never ended");
            }
            task.GetAwaiter().GetResult();
        }
        finally
        {
            foreach (var thing in ui.owned) thing.Dispose();
            SetSynchronizationContext(before);
        }
    }

    /// <summary>Everything the last event led to has happened.</summary>
    public static async Task Settle()
    {
        var ui = (Ui)Current!;
        do await Task.Yield(); while (ui.queue.Count > 0);
    }

    public static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 2000 && !condition(); i++) await Task.Delay(5);
        Assert.True(condition(), "never happened");
    }
}

/// <summary>Time that moves only when a test says so.</summary>
internal sealed class Clock
{
    private readonly List<(double Due, TaskCompletionSource Wake)> sleepers = [];
    public double Now { get; private set; } = 1000;
    public double? Next => sleepers.Count == 0 ? null : sleepers.Min(s => s.Due);
    public Task Sleep(double seconds)
    {
        var wake = new TaskCompletionSource();
        sleepers.Add((Now + seconds, wake));
        return wake.Task;
    }
    public void MoveTo(double time)
    {
        Now = Math.Max(Now, time);
        var due = sleepers.Where(s => s.Due <= Now + 1e-9).ToList();
        sleepers.RemoveAll(s => s.Due <= Now + 1e-9);
        foreach (var s in due) s.Wake.SetResult();
    }
}

internal sealed class FakeMicrophone(SpeechAudioSink sink) : IOpenMicrophone
{
    public SpeechAudioSink Sink => sink;
    public bool IsRunning { get; private set; } = true;
    public bool IsClosed { get; private set; }
    public event Action? Interrupted;
    public string DeviceName => "fake";
    public Action? OnFlush;
    public void Flush() => OnFlush?.Invoke();
    public void Close() => IsClosed = true;
    public void Feed(float[] samples, int rate = 16_000) => sink.Consume(samples, 1, rate);
    public void Break() { IsRunning = false; Interrupted?.Invoke(); }
}

/// <summary>Runs the microphone's work at once, or when the test lets it.</summary>
internal sealed class FakeQueue : IWorkQueue
{
    private readonly Queue<Action> waiting = [];
    public bool Held;
    public void Run(Action work) { if (Held) waiting.Enqueue(work); else work(); }
    public void Release() { Held = false; while (waiting.TryDequeue(out var w)) w(); }
}

internal sealed class FakeEngine(Func<float[], Task<string>> decode) : IVoiceEngine
{
    public bool IsDisposed { get; private set; }
    public string Device => "fake";
    public Task<string> DecodeAsync(float[] samples, string language, CancellationToken cancel) =>
        samples.Length == 16_000 && Array.TrueForAll(samples, s => s == 0) ? Task.FromResult("") : decode(samples); // The warm-up.
    public void Dispose() => IsDisposed = true;
}

/// <summary>A real listener and store: a microphone fed from buffers, live words that trail the audio, and a stand-in for the
/// model that hears only what is in the audio it was given. Times are virtual. No device is touched.</summary>
internal sealed class Rig : IDisposable
{
    public const double WordSeconds = 0.3;
    public readonly Clock Clock = new();
    public readonly AppSettings Settings = new(null) { VoiceLocale = "pl-PL", VoiceAccuracy = VoiceAccuracy.ParakeetV3 };
    public readonly VoiceModelStore Store;
    public readonly SpeechListener Speech;
    public readonly SpeechEnvironment Environment;
    public readonly PerfTrace Perf;
    public readonly FakeQueue Queue = new();
    public readonly List<(string Text, double At)> Sent = [];
    public readonly List<string> Errors = [], Partials = [], Decoded = [], Events = [];
    public readonly List<int> DecodedLengths = [];
    public float[]? LastDecoded;
    public int Empty;
    public readonly List<FakeMicrophone> Microphones = [];
    public bool MicrophoneAllowed = true;
    public Exception? OpenFails;
    public double SpeechEnd;
    /// <summary>What is said is said into this instead.</summary>
    public CallAudio? Phone;
    /// <summary>2: the phone sends only every second sample.</summary>
    public int PhoneStep = 1;
    /// <summary>How far the live words trail the audio.</summary>
    public double LiveLag = 0.5;
    public double ModelLatency = 0.09;
    public Func<float[], Task<string>>? ModelReply;
    /// <summary>What the microphone hears between words.</summary>
    public float Noise = 0.001f;
    private readonly List<string> vocabulary = [];
    private LaggingWords live = new();
    private readonly List<float> pending = [];
    private double audioTime;
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"hyperglide-voice-{Guid.NewGuid():N}");
    private string PerfFile => Path.Combine(folder, "perf.jsonl");

    public void Dispose()
    {
        Perf.Flush(); // Its lines are written in the background.
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }

    public IEnumerable<string> Texts => Sent.Select(s => s.Text);
    public double Wait => Sent[0].At - SpeechEnd;
    public FakeMicrophone Microphone => Microphones[^1];
    public int OpenInputs => Microphones.Count(m => !m.IsClosed);

    public Rig(VoiceCommitMode mode = VoiceCommitMode.Auto, double pause = 1.5, bool installed = true, bool loads = true, bool realLive = false, ReplySpeaker? speaker = null, AwayObserver? away = null)
    {
        Ui.Own(this);
        (Settings.VoiceCommitMode, Settings.VoiceCommitPause) = (mode, pause);
        live.Now = () => Clock.Now;
        audioTime = Clock.Now;
        var never = new TaskCompletionSource<IVoiceEngine>();
        Store = new(Settings, new()
        {
            Root = Path.Combine(folder, "models"), IsInstalled = _ => installed, Delay = (t, _) => Clock.Sleep(t.TotalSeconds),
            Loader = (_, _) => loads ? Task.FromResult<IVoiceEngine>(new FakeEngine(Decode)) : never.Task,
        });
        Perf = new(PerfFile, isEnabled: () => true, now: () => (long)(Clock.Now * 1e9));
        Environment = new SpeechEnvironment
        {
            OpenMicrophone = (_, sink, wanted) =>
            {
                if (OpenFails is { } e) throw e;
                if (!wanted()) throw new OperationCanceledException();
                var m = new FakeMicrophone(sink);
                Microphones.Add(m);
                return m;
            },
            MicrophoneAllowed = () => MicrophoneAllowed, MicrophoneQueue = Queue, Now = () => Clock.Now, Sleep = Clock.Sleep, Perf = Perf,
            MakeLiveWords = realLive ? null : (_, _) => live = new() { Now = () => Clock.Now },
        };
        Speech = new(Settings, Store, Environment, speaker, away);
        Speech.OnUtterance = t =>
        {
            Sent.Add((t, Clock.Now));
            Perf.Submitted(true, t.Length);
            Perf.Finish(Perf.TakeSubmitted(PerfRoute.Local), PerfOutcome.Done);
        };
        Speech.OnError = Errors.Add;
        Speech.OnPartial = Partials.Add;
        Speech.OnCommitEmpty = () => Empty++;
    }

    private async Task<string> Decode(float[] samples)
    {
        LastDecoded = [.. samples];
        var text = WordsIn(samples);
        Decoded.Add(text);
        DecodedLengths.Add(samples.Length);
        if (ModelReply is { } reply) return await reply(samples);
        await Clock.Sleep(ModelLatency);
        return text;
    }

    /// <summary>The model in memory, as after the app has run for a moment.</summary>
    public async Task Load() { Assert.True(await Store.LoadAsync(Settings.VoiceAccuracy)); }

    public async Task Start(SpeechListeningMode mode = SpeechListeningMode.Continuous, bool load = true)
    {
        if (load) await Load();
        await Speech.StartAsync(mode);
        Assert.True(Speech.IsListening);
        await Room();
    }
    public async Task Room()
    {
        audioTime = Clock.Now;
        await Listen(0.3); // The room, before anyone speaks.
    }

    public async Task Say(string text)
    {
        foreach (var word in text.Split(' '))
        {
            int index = vocabulary.Count;
            vocabulary.Add(word);
            double end = audioTime + pending.Count / 16_000.0 + WordSeconds;
            SpeechEnd = end;
            live.Coming.Add((word, end, end + LiveLag));
            await Hear(Tone(index, WordSeconds));
            await Listen(0.05);
        }
    }

    public Task Listen(double seconds) => Hear([.. Enumerable.Range(0, (int)Math.Round(seconds * 16_000)).Select(i => i % 2 == 0 ? Noise : -Noise)]);

    /// <summary>100 ms buffers, each delivered when its last sample has been recorded; whatever was due meanwhile happens first.</summary>
    public async Task Hear(float[] samples)
    {
        pending.AddRange(samples);
        while (pending.Count >= 1600)
        {
            var buffer = pending.Take(1600).ToArray();
            pending.RemoveRange(0, 1600);
            audioTime += 0.1;
            await Advance(audioTime);
            if (Phone is { } phone) phone.Hear(System.Runtime.InteropServices.MemoryMarshal.AsBytes<short>(Array.ConvertAll([.. buffer.Where((_, i) => i % PhoneStep == 0)], v => (short)(v * 32767))).ToArray()); else Microphone.Feed(buffer);
            await Ui.Settle();
        }
    }

    /// <summary>Time passes with the microphone off.</summary>
    public async Task Run(double seconds) { await Ui.Settle(); await Advance(Clock.Now + seconds); }

    private async Task Advance(double time)
    {
        while (true)
        {
            double? next = live.Coming.Count == 0 ? Clock.Next : Math.Min(live.Coming.Min(w => w.Due), Clock.Next ?? double.MaxValue);
            if (next is not { } n || n > time) break;
            Clock.MoveTo(n);
            await Ui.Settle();
            live.DeliverDue();
            await Ui.Settle();
        }
        Clock.MoveTo(time);
        await Ui.Settle();
    }

    public List<System.Text.Json.JsonElement> PerfRows()
    {
        Perf.Flush();
        if (!File.Exists(PerfFile)) return [];
        return [.. File.ReadAllLines(PerfFile).Where(l => l.Length > 0).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement)];
    }

    /// <summary>Word number `index`, as a pitch of its own.</summary>
    public static float[] Tone(int index, double seconds) =>
        [.. Enumerable.Range(0, (int)(seconds * 16_000)).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * (300 + 120 * index) * i / 16_000)))];

    /// <summary>Reads the words back from the pitch of every 50 ms.</summary>
    private string WordsIn(float[] samples)
    {
        var found = new List<int>();
        for (int start = 0; start + 800 <= samples.Length; start += 400)
        {
            var w = samples.AsSpan(start, 800);
            float power = 0;
            int crossings = 0;
            for (int i = 0; i < 800; i++) { power += w[i] * w[i]; if (i > 0 && w[i] < 0 != w[i - 1] < 0) crossings++; }
            if (power / 800 <= 0.04) continue;
            int index = (int)Math.Round((crossings / 0.1 - 300) / 120);
            if (index >= 0 && index < vocabulary.Count && (found.Count == 0 || found[^1] != index)) found.Add(index);
        }
        return string.Join(' ', found.Select(i => vocabulary[i]));
    }
}

/// <summary>The words since the current utterance began, each late.</summary>
internal sealed class LaggingWords : ILiveWords
{
    public Func<double> Now = () => 0;
    public readonly List<(string Text, double Spoken, double Due)> Coming = [];
    private readonly List<string> text = [];
    public Action<string>? OnText { get; set; }
    public void DeliverDue()
    {
        var due = Coming.Where(w => w.Due <= Now() + 1e-9).OrderBy(w => w.Due).ToList();
        if (due.Count == 0) return;
        Coming.RemoveAll(w => w.Due <= Now() + 1e-9);
        text.AddRange(due.Select(w => w.Text));
        OnText?.Invoke(string.Join(' ', text));
    }
    public void Attach(SpeechAudioSink sink) { }
    public void StartNextUtterance() { text.Clear(); Coming.RemoveAll(w => w.Spoken <= Now()); }
    public void KeepWords() { }
    public void End() { }
}
