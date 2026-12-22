using System.Text.Json;
using static Hyperglide.Core.Tests.UiThread;
namespace Hyperglide.Core.Tests;

public sealed class PerfTraceTests : IDisposable
{
    /// <summary>Nothing the user, the model or the screen says may reach the file.</summary>
    private const string Marker = "TAJNYMARKER7391";
    private readonly string folder = Path.Combine(Path.GetTempPath(), "hyperglide-perf-" + Guid.NewGuid());
    private long nanos = 1_000_000_000;

    private string FilePath => Path.Combine(folder, "perf-metrics.jsonl");
    private void Advance(double ms) => Interlocked.Add(ref nanos, (long)(ms * 1_000_000));
    private PerfTrace Trace(bool enabled = true, int maxBytes = 5_000_000) => new(FilePath, maxBytes, "9.9.9", () => enabled, () => Interlocked.Read(ref nanos));
    public void Dispose() { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

    private string Text(PerfTrace perf) { perf.Flush(); return File.Exists(FilePath) ? File.ReadAllText(FilePath) : ""; }
    private List<JsonElement> Rows(PerfTrace perf) => [.. Text(perf).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement)];
    private static double? Num(JsonElement row, string key) => row.TryGetProperty(key, out var v) ? v.GetDouble() : null;
    private static string? Str(JsonElement row, string key) => row.TryGetProperty(key, out var v) ? v.GetString() : null;
    private static void Nums(JsonElement row, params (string Key, double? Value)[] expected) { foreach (var (key, value) in expected) Assert.True(Num(row, key) == value, $"{key}: {Num(row, key)}, not {value}"); }

    private void Run(PerfTrace perf, Func<AgentLoop, Task> test) => AgentLoop.Run(l => { l.Agent.Perf = perf; return test(l); });

    private static void Local(PerfTrace perf, PerfId? id, int chars = 4) => perf.Deliver(id, () =>
    {
        perf.Submitted(true, chars);
        perf.Finish(perf.TakeSubmitted(PerfRoute.Local), PerfOutcome.Done);
    });

    /// <summary>A held shortcut up to the words being handed over, in the order the app reports it.</summary>
    private void Speak(PerfTrace perf, string words, Action<string> submit)
    {
        perf.BeginCapture(PerfMode.Ptt);
        perf.Mark(PerfMark.HotkeyDown);
        Advance(200);
        perf.Mark(PerfMark.HoldElapsed);
        var start = perf.Begin(PerfStage.MicStart);
        Advance(120);
        perf.End(start);
        Advance(30);
        perf.Mark(PerfMark.AudioFirstBuffer);
        perf.Mark(PerfMark.AudioFirstBuffer); // Only the first one counts.
        Advance(1650);
        perf.Mark(PerfMark.HotkeyUp);
        var stop = perf.Begin(PerfStage.MicStop);
        Advance(15);
        perf.End(stop);
        var utterance = perf.UtteranceEnded(PerfMode.Ptt);
        var decode = perf.Begin(PerfStage.AsrDecode, id: utterance);
        Advance(45);
        perf.End(decode);
        perf.Mark(PerfMark.TranscriptReady, utterance);
        perf.Deliver(utterance, () => { perf.Submitted(true, words.Length); submit(words); });
    }

    [Fact]
    public void AHeldShortcutAnsweredByTheModelWritesOneRow()
    {
        var perf = Trace();
        Run(perf, async l =>
        {
            l.Look.Title = "Okno " + Marker;
            Speak(perf, "opowiedz o " + Marker, w => l.Agent.Submit(w, InputSource.Voice));
            await l.UntilSent(1);
            Assert.Contains(Marker, l.Session[0]);
            Advance(700);
            l.Session.Push(new ModelEvent.MessageStart(), new ModelEvent.BlockStart("thinking"), new ModelEvent.ThinkingDelta());
            Advance(900);
            l.Session.Push(new ModelEvent.ThinkingDelta(), new ModelEvent.TextDelta("say \"odpowiedź "));
            Advance(400);
            l.Session.Text(Marker + "\"\n");
            l.Session.Stop();
            await l.Exec.DrainAsync(); // The say runs while the turn is still open.
            Advance(100);
            l.Session.End(MockSession.Ok with { Text = Marker, DurationMs = 2090, ApiDurationMs = 1980, InputTokens = 12, OutputTokens = 80, CacheReadTokens = 1800, CacheCreationTokens = 250 });
            await l.UntilIdle();
        });
        var row = Assert.Single(Rows(perf));
        foreach (var (key, value) in new[] { ("kind", "interaction"), ("mode", "ptt"), ("route", "llm"), ("outcome", "done"), ("model", "haiku"), ("effort", "low"), ("version", "9.9.9") }) Assert.Equal(value, Str(row, key));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", Str(row, "ts"));
        Nums(row, ("textChars", 26), ("holdElapsedMs", 200), ("micStartMs", 120), ("audioFirstBufferMs", 350), ("hotkeyUpMs", 2000), ("micStopMs", 15), ("asrDecodeMs", 45), ("transcriptReadyMs", 60),
            ("sendToFirstThinkingMs", 700), ("sendToFirstTextMs", 1600), ("thinkingMs", 900), ("firstTextToFirstVisibleSayMs", 0), ("turnMs", 2100), ("turns", 1), ("inputEndToFirstVisibleSayMs", 1660), ("totalMs", 2160),
            ("durationMs", 2090), ("apiDurationMs", 1980), ("inputTokens", 12), ("outputTokens", 80), ("cacheReadTokens", 1800), ("cacheCreationTokens", 250));
        Assert.NotNull(Num(row, "perceptionMs"));
        Assert.DoesNotContain(Marker, Text(perf));
    }

    [Fact]
    public void OpeningTheMicrophoneIsSplitIntoItsParts()
    {
        var perf = Trace();
        perf.BeginCapture(PerfMode.Ptt);
        perf.Mark(PerfMark.HotkeyDown);
        Advance(1);
        (PerfStage Stage, string Key, double Ms)[] parts = [(PerfStage.EngineQueue, "engineQueueMs", 2), (PerfStage.EngineCreate, "engineCreateMs", 3), (PerfStage.EngineRun, "engineRunMs", 70)];
        var whole = perf.Begin(PerfStage.EngineStart);
        foreach (var part in parts) { var span = perf.Begin(part.Stage); Advance(part.Ms); perf.End(span); }
        perf.Mark(PerfMark.MicRunning);
        perf.End(whole);
        long firstSample = nanos;
        Advance(100);
        perf.Mark(PerfMark.AudioFirstSample, at: firstSample); // Known only once its buffer is there.
        perf.Mark(PerfMark.AudioFirstBuffer);
        Local(perf, perf.UtteranceEnded(PerfMode.Ptt));
        var row = Assert.Single(Rows(perf));
        Nums(row, [.. parts.Select(p => (p.Key, (double?)p.Ms)), ("engineStartMs", 75), ("micRunningMs", 76), ("audioFirstSampleMs", 76), ("audioFirstBufferMs", 176)]);
    }

    [Fact]
    public void WorkOfAnAbandonedCaptureIsNotCountedInTheNext()
    {
        var perf = Trace();
        perf.BeginCapture(PerfMode.Ptt);
        var tapped = perf.Capture;
        Assert.NotNull(tapped);
        perf.DiscardCapture();
        Assert.Null(perf.Capture);
        perf.BeginCapture(PerfMode.Ptt);
        var late = perf.Begin(PerfStage.EnginePrepare, id: tapped);
        Advance(50);
        perf.End(late);
        perf.Mark(PerfMark.MicRunning, tapped);
        Local(perf, perf.UtteranceEnded(PerfMode.Ptt));
        Nums(Assert.Single(Rows(perf)), ("enginePrepareMs", null), ("micRunningMs", null));
    }

    [Fact]
    public void ALocalCommandWritesOneRow()
    {
        var perf = Trace();
        Speak(perf, "ukryj pasek " + Marker, _ =>
        {
            var parse = perf.Begin(PerfStage.LocalCommandParse);
            Advance(0.25);
            perf.End(parse);
            var id = perf.TakeSubmitted(PerfRoute.Local);
            Advance(5);
            perf.Finish(id, PerfOutcome.Done);
            perf.Finish(id, PerfOutcome.Error); // Already written.
        });
        var row = Assert.Single(Rows(perf));
        Assert.Equal(("ptt", "local", "done"), (Str(row, "mode"), Str(row, "route"), Str(row, "outcome")));
        Nums(row, ("localCommandParseMs", 0.25), ("asrDecodeMs", 45), ("totalMs", 65.25));
        foreach (var key in new[] { "model", "effort", "turnMs", "perceptionMs", "sendToFirstTextMs" }) Assert.False(row.TryGetProperty(key, out _), key);
        Assert.DoesNotContain(Marker, Text(perf));
    }

    [Fact]
    public void InstantCommandsAreTheirOwnRouteUnlessTheyFail()
    {
        var perf = Trace();
        Run(perf, async l =>
        {
            l.Settings = l.Settings with { InstantCommands = true };
            l.Agent.Submit("open Edge", InputSource.Typed);
            await Until(() => l.Idle && l.Exec.Performed.Count == 1);
            l.Exec.FailNext = "no such app";
            await l.Task("open Egde");
            await l.Finish();
        });
        var rows = Rows(perf);
        Assert.Equal(["instant", "llm"], rows.Select(r => Str(r, "route")));
        Assert.Equal("text", Str(rows[0], "mode"));
        Assert.NotNull(Num(rows[0], "instantParseMs"));
        Assert.Null(Num(rows[0], "hotkeyUpMs"));
    }

    [Fact]
    public void AStreamedReplyIsVisibleRightAfterItsFirstText()
    {
        var perf = Trace();
        Run(perf, async l =>
        {
            await l.Task("pytanie");
            l.Session.Push(new ModelEvent.MessageStart());
            foreach (var c in "say \"Otwórz Ustawienia, wybierz zakładkę Głos i włącz lokalny model mowy.\"\n") { l.Session.Text(c.ToString()); Advance(5); }
            await l.Exec.DrainAsync();
            l.Session.Text("done");
            l.Session.Stop();
            l.Session.End();
            await l.UntilIdle();
        });
        Assert.True(Num(Assert.Single(Rows(perf)), "firstTextToFirstVisibleSayMs") < 50);
    }

    [Fact]
    public void LatencyIsTheFirstTurnsAndTurnsAreCounted()
    {
        var perf = Trace();
        Run(perf, async l =>
        {
            await l.Task("zrób to");
            Advance(500);
            await l.Step("click #3\n", MockSession.Ok with { OutputTokens = 7 });
            Advance(300);
            l.Session.Begin("say");
            Advance(50);
            l.Session.Text(" \"gotowe\"\n");
            await l.Exec.DrainAsync();
            l.Session.Text("done");
            l.Session.Stop();
            l.Session.End(MockSession.Ok with { OutputTokens = 9 });
            await l.UntilIdle();
        });
        Nums(Assert.Single(Rows(perf)), ("turns", 2), ("sendToFirstTextMs", 500), ("turnMs", 500), ("allTurnsMs", 850), ("outputTokens", 7), ("firstTextToFirstVisibleSayMs", 50), ("sendToFirstThinkingMs", null));
    }

    [Fact]
    public void SteeringStoppingAndErrorsEachCloseTheirRow()
    {
        var perf = Trace();
        Run(perf, async l =>
        {
            await l.Task("pierwsze");
            l.Agent.Submit("drugie", InputSource.Typed);
            l.Session.End(MockSession.Interrupted);
            await l.UntilSent(2);
            l.Agent.Stop();
            l.Agent.Stop(); // Nothing is running: no second row.
            l.Session.End(MockSession.Interrupted);
            await l.Task("trzecie");
            l.Session.End(MockSession.Error(Marker));
        });
        Assert.Equal(["steered", "stopped", "error"], Rows(perf).Select(r => Str(r, "outcome")));
        Assert.DoesNotContain(Marker, Text(perf));
    }

    [Fact]
    public void ATapOrACancelledHoldWritesNothing()
    {
        var perf = Trace();
        perf.BeginCapture(PerfMode.Ptt);
        perf.DiscardCapture();
        perf.BeginCapture(PerfMode.Ptt);
        perf.Deliver(perf.UtteranceEnded(PerfMode.Ptt), () => { }); // Nothing took the words.
        Assert.Empty(Rows(perf));
    }

    [Fact]
    public void ANewPressDoesNotTouchTheUtteranceStillDecoding()
    {
        var perf = Trace();
        perf.BeginCapture(PerfMode.Conversation);
        var first = perf.UtteranceEnded(PerfMode.Conversation);
        var decode = perf.Begin(PerfStage.AsrDecode, id: first);
        Advance(10);
        perf.BeginCapture(PerfMode.Ptt);
        perf.Mark(PerfMark.HotkeyDown);
        var second = perf.UtteranceEnded(PerfMode.Conversation); // Must not take the press that just began.
        Advance(30);
        perf.End(decode);
        Local(perf, first);
        Local(perf, second);
        Advance(160);
        perf.Mark(PerfMark.HoldElapsed);
        Local(perf, perf.UtteranceEnded(PerfMode.Ptt));
        var rows = Rows(perf);
        Assert.Equal(["conversation", "conversation", "ptt"], rows.Select(r => Str(r, "mode")));
        Assert.Equal([40, null, null], rows.Select(r => Num(r, "asrDecodeMs")));
        Assert.Equal(190, Num(rows[2], "holdElapsedMs"));
    }

    [Fact]
    public void TheCommitWait()
    {
        var perf = Trace();
        Advance(5000);
        Local(perf, perf.UtteranceEnded(PerfMode.Conversation, Ms(1500), UtteranceEndReason.Conjunction));
        var row = Assert.Single(Rows(perf));
        Assert.Equal(1500, Num(row, "commitWaitMs"));
        Assert.Equal("conjunction", Str(row, "commitReason"));
    }

    [Fact]
    public void NothingIsWrittenWhenTurnedOff()
    {
        var perf = Trace(enabled: false);
        Run(perf, async l =>
        {
            Speak(perf, "cokolwiek", w => l.Agent.Submit(w, InputSource.Voice));
            await l.UntilSent(1);
            await l.Finish("say \"hej\"\ndone");
            Assert.Equal(["hej"], l.UI.Said);
        });
        Assert.Null(perf.Begin(PerfStage.VoiceModelLoad));
        perf.Flush();
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void TheFileIsAppendedToAndRotated()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, "{\"old\":1}\n");
        var perf = Trace(maxBytes: 300);
        var load = perf.Begin(PerfStage.VoiceModelLoad);
        Advance(218);
        perf.End(load);
        var row = Rows(perf)[^1];
        Assert.Equal(("event", 218), (Str(row, "kind"), Num(row, "voiceModelLoadMs")));
        Assert.StartsWith("{\"old\":1}\n", Text(perf));
        for (int i = 0; i < 20; i++) perf.End(perf.Begin(PerfStage.VoiceModelLoad));
        perf.Flush();
        Assert.True(new FileInfo(FilePath).Length <= 300);
        Assert.Equal(["perf-metrics.1.jsonl", "perf-metrics.jsonl"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.NotEmpty(Rows(perf)); // Every line is whole.
        Assert.Equal(5_000_000, PerfTrace.StandardMaxBytes);
        Assert.StartsWith(ProductName.DataFolder, PerfTrace.StandardFile);
    }
}
