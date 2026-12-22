using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
namespace Hyperglide.Core;

public enum PerfMode { Ptt, Conversation, Text }
public enum PerfRoute { Local, Instant, Llm }
public enum PerfOutcome { Done, Error, Stopped, Steered, Refused }
/// <summary>Who an interaction belongs to right now.</summary>
public enum PerfSlot { Capture, Submitted, Local, Agent }

/// <summary>A moment. The first one of each kind counts. The last five are set by PerfTrace's own methods.</summary>
public enum PerfMark
{
    HotkeyDown, HoldElapsed, MicRunning, AudioFirstSample, AudioFirstBuffer, HotkeyUp, TranscriptReady, FirstThinking, FirstText, FirstVisibleSay,
    VoiceStart, UtteranceEnd, Submitted, Send, TurnEnd,
}

/// <summary>Work with a beginning and an end; its field is `&lt;name&gt;Ms`. Repeated work in one interaction adds up.</summary>
public enum PerfStage
{
    MicStart, RecognizerSetup, EngineStart, MicStop,
    // The parts of EngineStart, in order. Only EngineRun starts the hardware.
    EngineQueue, EngineCreate, EngineInput, EngineDevice, EngineTap, EnginePrepare, EngineRun,
    AsrDecode, LocalCommandParse, InstantParse, PerceptionAxRead, PerceptionAxWalk, PerceptionScreenshot, JpegEncode, NoteCapture, VoiceModelLoad, VoiceModelSwitch,
}

/// <summary>Identifies one interaction. A class of its own so nobody passes a wrong number.</summary>
public sealed record PerfId(ulong Number);

/// <summary>A stage under way, from Begin to End.</summary>
public sealed record PerfSpan(PerfStage Stage, PerfId? Interaction, long StartedAt);

/// <summary>Times the stages of one interaction (a held shortcut, a conversation utterance, a typed request) and writes them as one JSON
/// line when it ends. Off unless Enabled; the flag is read when an interaction begins. While it is off no interaction exists, so every
/// call returns after one lock and a null check. Only numbers and fixed labels are recorded: there is no parameter that takes the user's
/// words, a prompt, a reply or a window title.
/// Several interactions can be open at once, so each is in one slot at a time: the capture being spoken, the request being routed, the
/// running local command, the running agent task. Marks and stages know their slot; pass an id only where the interaction is between
/// slots (a committed utterance waiting for its transcript). Thread-safe. Marks may come from the audio thread.</summary>
public sealed class PerfTrace
{
    private sealed class Interaction
    {
        public readonly string Uuid = Guid.NewGuid().ToString();
        public required PerfMode Mode;
        public PerfRoute? Route;
        public string? Model, Effort, Transcript, CommitReason;
        public readonly Dictionary<PerfMark, long> Marks = [];
        public readonly Dictionary<PerfStage, long> Stages = [];
        /// <summary>Finished values (milliseconds, characters, tokens).</summary>
        public readonly Dictionary<string, double> Numbers = [];
        public int Turns;
        public long AllTurns;
        public long? TurnSentAt, TurnFirstTextAt;
    }

    public static PerfTrace Shared { get; } = new();
    /// <summary>Whether Shared records. Off by default; HYPERGLIDE_PERF=1 turns it on, and the app may set it from its settings.</summary>
    public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("HYPERGLIDE_PERF") is "1" or "true";
    public const int StandardMaxBytes = 5_000_000;
    public static string StandardFile => Path.Combine(ProductName.DataFolder, "Logs", "perf-metrics.jsonl");

    private readonly Lock gate = new();
    private ulong nextId;
    private readonly Dictionary<PerfId, Interaction> live = [];
    private readonly Dictionary<PerfSlot, PerfId> slots = [];
    private PerfId? delivering; // The utterance whose words are being handed over (Deliver).

    private readonly Func<bool> isEnabled;
    private readonly Func<long> now;
    private readonly string version;
    private readonly string? file;
    private readonly int maxBytes;
    private readonly Lock writerGate = new();
    private Task writer = Task.CompletedTask;

    /// <param name="now">Uptime in nanoseconds.</param>
    public PerfTrace(string? file = null, int maxBytes = StandardMaxBytes, string? version = null, Func<bool>? isEnabled = null, Func<long>? now = null)
    {
        this.file = file;
        this.maxBytes = maxBytes;
        this.version = version ?? typeof(PerfTrace).Assembly.GetName().Version?.ToString(3) ?? "dev";
        this.isEnabled = isEnabled ?? (() => Enabled);
        this.now = now ?? Uptime;
    }

    /// <summary>The default clock: uptime in nanoseconds.</summary>
    public static long Uptime() => (long)(Stopwatch.GetTimestamp() * (1e9 / Stopwatch.Frequency));

    private static PerfSlot? SlotOf(PerfMark mark) => mark switch
    {
        PerfMark.TranscriptReady => null,
        PerfMark.Submitted => PerfSlot.Submitted,
        PerfMark.FirstThinking or PerfMark.FirstText or PerfMark.FirstVisibleSay or PerfMark.Send or PerfMark.TurnEnd => PerfSlot.Agent,
        _ => PerfSlot.Capture,
    };

    private static PerfSlot? SlotOf(PerfStage stage) => stage switch
    {
        PerfStage.LocalCommandParse => PerfSlot.Submitted,
        PerfStage.InstantParse or PerfStage.PerceptionAxRead or PerfStage.PerceptionAxWalk or PerfStage.PerceptionScreenshot or PerfStage.JpegEncode => PerfSlot.Agent,
        PerfStage.NoteCapture => PerfSlot.Local,
        PerfStage.AsrDecode or PerfStage.VoiceModelLoad or PerfStage.VoiceModelSwitch => null,
        _ => PerfSlot.Capture,
    };

    /// <summary>Happens outside any interaction: gets a line of its own ("kind":"event").</summary>
    private static bool IsEvent(PerfStage stage) => stage is PerfStage.VoiceModelLoad or PerfStage.VoiceModelSwitch;
    private static string Name<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private PerfId? InSlot(PerfSlot? slot) => slot is { } s ? slots.GetValueOrDefault(s) : null;
    private Interaction? Live(PerfId? id) => id is null ? null : live.GetValueOrDefault(id);

    // ---- Marks and stages

    /// <summary>The capture under way. Work that may outlive it keeps this and passes it on, so that it doesn't count for the next one.</summary>
    public PerfId? Capture { get { lock (gate) return InSlot(PerfSlot.Capture); } }

    /// <summary>`id` overrides the mark's own slot. Nothing happens when no interaction is there. `at`: when it happened, if before now.</summary>
    public void Mark(PerfMark mark, PerfId? id = null, long? at = null)
    {
        lock (gate) Record(mark, id ?? InSlot(SlotOf(mark)), at);
    }

    /// <summary>Starts timing `stage` for the interaction in its slot (or `slot`, or `id`). Null when there is none.</summary>
    public PerfSpan? Begin(PerfStage stage, PerfSlot? slot = null, PerfId? id = null)
    {
        if (IsEvent(stage)) return isEnabled() ? new(stage, null, now()) : null;
        lock (gate)
        {
            id ??= InSlot(slot ?? SlotOf(stage));
            return Live(id) is null ? null : new(stage, id, now());
        }
    }

    public void End(PerfSpan? span)
    {
        if (span is null) return;
        long elapsed = now() - span.StartedAt;
        if (span.Interaction is null)
        {
            Write(new() { ["kind"] = "event", [Name(span.Stage) + "Ms"] = Rounded(Ms(elapsed)) });
            return;
        }
        lock (gate)
        {
            // Latencies describe the first turn, so looks after the first message don't count.
            if (Live(span.Interaction) is not { } i || (SlotOf(span.Stage) == PerfSlot.Agent && i.Marks.ContainsKey(PerfMark.Send))) return;
            i.Stages[span.Stage] = i.Stages.GetValueOrDefault(span.Stage) + elapsed;
        }
    }

    // ---- Voice, until the words are known

    /// <summary>The user starts speaking (or may be about to). Replaces a capture that came to nothing.</summary>
    public void BeginCapture(PerfMode mode)
    {
        bool enabled = isEnabled();
        lock (gate)
        {
            Drop(InSlot(PerfSlot.Capture));
            if (!enabled) return;
            var id = slots[PerfSlot.Capture] = Create(mode);
            if (mode == PerfMode.Conversation) Record(PerfMark.VoiceStart, id);
        }
    }

    /// <summary>The capture was a tap, was cancelled, or had no speech: no line.</summary>
    public void DiscardCapture() { lock (gate) Drop(InSlot(PerfSlot.Capture)); }

    /// <summary>The utterance is over and its transcript comes next. Takes the capture out of its slot, so the next one can begin; a later
    /// utterance of the same conversation has no capture of its own and starts here.</summary>
    /// <param name="silence">Since the microphone last heard a voice (how long the commit waited).</param>
    /// <param name="reason">What ended it, when the user didn't.</param>
    public PerfId? UtteranceEnded(PerfMode mode, TimeSpan? silence = null, UtteranceEndReason? reason = null)
    {
        bool enabled = isEnabled();
        lock (gate)
        {
            var id = InSlot(PerfSlot.Capture);
            if (Live(id)?.Mode == mode) slots.Remove(PerfSlot.Capture);
            else if (enabled) id = Create(mode);
            else return null;
            Record(PerfMark.UtteranceEnd, id);
            var i = live[id!];
            if (silence is { } s) i.Numbers["commitWaitMs"] = s.TotalMilliseconds;
            i.CommitReason = reason is { } r ? Name(r) : null;
            return id;
        }
    }

    /// <summary>Which recognizer's text is used: a model's name, or "live".</summary>
    public void Transcript(string source, PerfId? id) { lock (gate) if (Live(id) is { } i) i.Transcript = source; }

    /// <summary>Runs `body`, which hands the utterance's words over: Submitted(voice: true) inside it continues this interaction. If nothing
    /// took the words there is no line. UI thread.</summary>
    public void Deliver(PerfId? id, Action body)
    {
        if (id is null) { body(); return; }
        lock (gate) delivering = id;
        try { body(); }
        finally
        {
            lock (gate) if (delivering == id) { delivering = null; Drop(id); }
        }
    }

    public void Discard(PerfId? id) { lock (gate) Drop(id); }

    // ---- Routing

    /// <summary>A request enters the app, before anything decides who runs it.</summary>
    public void Submitted(bool voice, int characters)
    {
        bool enabled = isEnabled();
        lock (gate) Submit(voice, characters, enabled);
    }

    /// <summary>The local router (Local) or the agent takes the submitted request and finishes it with the returned id.</summary>
    public PerfId? TakeSubmitted(PerfRoute route)
    {
        lock (gate)
        {
            if (!slots.Remove(PerfSlot.Submitted, out var id)) return null;
            if (Live(id) is { } i) i.Route = route;
            return id;
        }
    }

    /// <summary>The local command now running, so work inside it finds it.</summary>
    public void RunsLocally(PerfId? id)
    {
        lock (gate) if (id is null) slots.Remove(PerfSlot.Local); else slots[PerfSlot.Local] = id;
    }

    /// <summary>The agent accepted a request. One already running ends as steered.</summary>
    public void AgentAccepted(bool voice, int characters)
    {
        bool enabled = isEnabled();
        Dictionary<string, object>? steered;
        lock (gate)
        {
            steered = Close(InSlot(PerfSlot.Agent), PerfOutcome.Steered);
            var id = InSlot(PerfSlot.Submitted) ?? Submit(voice, characters, enabled);
            slots.Remove(PerfSlot.Submitted);
            slots.Remove(PerfSlot.Agent);
            if (Live(id) is { } i) { slots[PerfSlot.Agent] = id!; i.Route = PerfRoute.Llm; }
        }
        Write(steered);
    }

    /// <summary>The request runs as an instant command (until a message goes to the model after all).</summary>
    public void AgentRunsInstantly() { lock (gate) if (Live(InSlot(PerfSlot.Agent)) is { } i) i.Route = PerfRoute.Instant; }

    // ---- Model turns

    /// <summary>A message went to the model. Labels and perception are those of the first one.</summary>
    public void Sent(string model, string effort, int perceptionMs)
    {
        lock (gate)
        {
            var id = InSlot(PerfSlot.Agent);
            if (Live(id) is not { } i) return;
            if (!i.Marks.ContainsKey(PerfMark.Send))
            {
                (i.Route, i.Model, i.Effort) = (PerfRoute.Llm, model, effort.Length == 0 ? null : effort);
                i.Numbers["perceptionMs"] = perceptionMs;
            }
            Record(PerfMark.Send, id);
        }
    }

    /// <summary>The turn's result arrived. Its numbers are kept for the first turn; later ones only add to the totals.</summary>
    public void TurnEnded(TurnResult result)
    {
        lock (gate)
        {
            var id = InSlot(PerfSlot.Agent);
            if (Live(id) is not { TurnSentAt: not null } i) return;
            if (i.Turns == 0)
                foreach (var (key, value) in new[]
                {
                    ("durationMs", result.DurationMs), ("apiDurationMs", result.ApiDurationMs), ("inputTokens", result.InputTokens), ("outputTokens", result.OutputTokens),
                    ("cacheReadTokens", result.CacheReadTokens), ("cacheCreationTokens", result.CacheCreationTokens),
                }) if (value is { } v) i.Numbers[key] = v;
            Record(PerfMark.TurnEnd, id);
        }
    }

    // ---- The end

    /// <summary>Writes the interaction's line. Does nothing for one already finished.</summary>
    public void Finish(PerfId? id, PerfOutcome outcome)
    {
        Dictionary<string, object>? row;
        lock (gate) row = Close(id, outcome);
        Write(row);
    }

    public void FinishAgent(PerfOutcome outcome)
    {
        Dictionary<string, object>? row;
        lock (gate) row = Close(InSlot(PerfSlot.Agent), outcome);
        Write(row);
    }

    /// <summary>Waits for lines still being written.</summary>
    public void Flush()
    {
        Task pending;
        lock (writerGate) pending = writer;
        pending.Wait();
    }

    // ---- With the gate held

    private PerfId Create(PerfMode mode)
    {
        var id = new PerfId(++nextId);
        live[id] = new() { Mode = mode };
        return id;
    }

    private PerfId? Submit(bool voice, int characters, bool enabled)
    {
        PerfId? id = null;
        if (voice && delivering is not null) (id, delivering) = (delivering, null);
        else if (enabled) id = Create(voice ? PerfMode.Conversation : PerfMode.Text);
        Drop(InSlot(PerfSlot.Submitted));
        if (Live(id) is not { } i) return null;
        slots[PerfSlot.Submitted] = id!;
        i.Numbers["textChars"] = characters;
        Record(PerfMark.Submitted, id);
        return id;
    }

    private void Record(PerfMark mark, PerfId? id, long? at = null)
    {
        if (Live(id) is not { } i) return;
        long time = at ?? now();
        switch (mark)
        {
            case PerfMark.Send:
                (i.TurnSentAt, i.TurnFirstTextAt) = (time, null);
                break;
            case PerfMark.FirstThinking when i.Turns > 0: return;
            case PerfMark.FirstText:
                if (i.TurnFirstTextAt is not null) return;
                i.TurnFirstTextAt = time;
                if (i.Turns > 0) return;
                break;
            case PerfMark.FirstVisibleSay when !i.Marks.ContainsKey(mark):
                if (i.TurnFirstTextAt is { } text) i.Numbers["firstTextToFirstVisibleSayMs"] = Ms(time - text);
                break;
            case PerfMark.TurnEnd:
                i.Turns++;
                if (i.TurnSentAt is { } sent) i.AllTurns += time - sent;
                break;
        }
        i.Marks.TryAdd(mark, time);
    }

    /// <summary>Forgets an interaction without a line.</summary>
    private void Drop(PerfId? id) => Remove(id);

    private Interaction? Remove(PerfId? id)
    {
        if (id is null || !live.Remove(id, out var i)) return null;
        foreach (var slot in slots.Where(s => s.Value == id).Select(s => s.Key).ToList()) slots.Remove(slot);
        return i;
    }

    /// <summary>Forgets an interaction and returns its line.</summary>
    private Dictionary<string, object>? Close(PerfId? id, PerfOutcome outcome)
    {
        if (Remove(id) is not { } i) return null;
        var row = new Dictionary<string, object> { ["kind"] = "interaction", ["id"] = i.Uuid, ["mode"] = Name(i.Mode), ["outcome"] = Name(outcome) };
        foreach (var (key, value) in new[] { ("route", i.Route is { } r ? Name(r) : null), ("model", i.Model), ("effort", i.Effort), ("transcript", i.Transcript), ("commitReason", i.CommitReason) })
            if (value is not null) row[key] = value;

        long? At(params PerfMark[] marks)
        {
            foreach (var m in marks) if (i.Marks.TryGetValue(m, out var t)) return t;
            return null;
        }
        void Put(string key, long? from, long? to) { if (from is { } f && to is { } t && t >= f) i.Numbers[key] = Ms(t - f); }
        foreach (var (stage, elapsed) in i.Stages) i.Numbers[Name(stage) + "Ms"] = Ms(elapsed);
        var down = At(PerfMark.HotkeyDown);
        var began = At(PerfMark.HotkeyDown, PerfMark.VoiceStart);
        var inputEnd = At(PerfMark.HotkeyUp, PerfMark.UtteranceEnd, PerfMark.Submitted);
        var send = At(PerfMark.Send);
        Put("holdElapsedMs", down, At(PerfMark.HoldElapsed));
        Put("micRunningMs", began, At(PerfMark.MicRunning));
        Put("audioFirstSampleMs", began, At(PerfMark.AudioFirstSample));
        Put("audioFirstBufferMs", began, At(PerfMark.AudioFirstBuffer));
        Put("hotkeyUpMs", down, At(PerfMark.HotkeyUp));
        Put("transcriptReadyMs", inputEnd, At(PerfMark.TranscriptReady));
        Put("sendToFirstThinkingMs", send, At(PerfMark.FirstThinking));
        Put("sendToFirstTextMs", send, At(PerfMark.FirstText));
        Put("thinkingMs", At(PerfMark.FirstThinking), At(PerfMark.FirstText));
        Put("turnMs", send, At(PerfMark.TurnEnd));
        Put("inputEndToFirstVisibleSayMs", inputEnd, At(PerfMark.FirstVisibleSay));
        Put("totalMs", inputEnd, now());
        if (i.Turns > 0) { i.Numbers["turns"] = i.Turns; i.Numbers["allTurnsMs"] = Ms(i.AllTurns); }
        foreach (var (key, value) in i.Numbers) row[key] = Rounded(value);
        return row;
    }

    // ---- Writing

    private static double Ms(long nanos) => nanos / 1e6;
    private static double Rounded(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private void Write(Dictionary<string, object>? fields)
    {
        if (fields is null) return;
        var row = new SortedDictionary<string, object>(fields, StringComparer.Ordinal)
        {
            ["v"] = 1, ["version"] = version, ["ts"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        };
        var line = JsonSerializer.Serialize(row) + "\n";
        var path = file ?? StandardFile;
        lock (writerGate) writer = writer.ContinueWith(_ => AppendLine(line, path, maxBytes), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Appends one line. A file that would pass maxBytes becomes `&lt;name&gt;.1.&lt;ext&gt;`, replacing the one before it.</summary>
    private static void AppendLine(string line, string path, int maxBytes)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var info = new FileInfo(path);
            if (info.Exists && info.Length + Encoding.UTF8.GetByteCount(line) > maxBytes) File.Move(path, Path.ChangeExtension(path, ".1" + Path.GetExtension(path)), true);
            File.AppendAllText(path, line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Timing must never disturb the app.
    }
}
