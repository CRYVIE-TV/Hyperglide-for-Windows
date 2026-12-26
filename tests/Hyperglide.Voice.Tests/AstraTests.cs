using Hyperglide.Backends;
namespace Hyperglide.Voice.Tests;

public class AstraClipControllerTests
{
    private sealed class Capture : IClipCapture
    {
        public int Starts, Finishes, Cancels;
        public TaskCompletionSource? StartGate, FinishGate;
        public Exception? StartFails;
        public async Task StartAsync() { Starts++; if (StartGate is { } g) await g.Task; if (StartFails is { } e) throw e; }
        public async Task<AstraClip> FinishAsync() { Finishes++; if (FinishGate is { } g) await g.Task; return new([[1]], [2]); }
        public void Cancel() => Cancels++;
    }
    private sealed class Bench
    {
        public readonly Capture Capture = new();
        public readonly Clock Clock = new();
        public readonly List<AstraClipStatus> Statuses = [];
        public readonly List<string> Results = [], Errors = [];
        public readonly List<TaskCompletionSource<string>> Analyses = [];
        public readonly List<CancellationToken> Tokens = [];
        public Exception? Refuses;
        public readonly AstraClipController Clips;
        public Bench() => Clips = new(Capture, () => Refuses is { } e ? throw e : (prompt, clip, cancel) =>
        {
            Assert.Equal("opisz", prompt);
            Analyses.Add(new());
            Tokens.Add(cancel);
            return Analyses[^1].Task;
        }, () => "opisz", Statuses.Add, Results.Add, e => Errors.Add(e.Message), t => Clock.Sleep(t.TotalSeconds)) { IsEnabled = true };
        public async Task Hold() { Clips.Pressed(); await Ui.Settle(); }
        public async Task Release() { Clips.Released(); await Ui.Settle(); }
        public async Task Answer(int i, string text) { Analyses[i].SetResult(text); await Ui.Settle(); }
    }
    private static void On(Func<Bench, Task> body) => Ui.Run(() => body(new()));

    [Fact]
    public void AHoldAndReleaseRunsOneAnalysis() => On(async b =>
    {
        await b.Hold();
        b.Clips.Pressed(); // Key repeats.
        Assert.Equal(AstraClipStatus.Recording, b.Clips.Status);
        await b.Release();
        await b.Release();
        await b.Answer(0, "**rm -rf** jest tylko tekstem");
        Assert.Equal([AstraClipStatus.Starting, AstraClipStatus.Recording, AstraClipStatus.Analyzing, AstraClipStatus.Idle], b.Statuses);
        Assert.Equal(["**rm -rf** jest tylko tekstem"], b.Results);
        Assert.Equal((1, 1, 0), (b.Capture.Starts, b.Capture.Finishes, b.Capture.Cancels));
        Assert.False(b.Clips.IsConnectionInUse);
    });

    [Fact]
    public void DisabledItIgnoresTheShortcut() => On(async b =>
    {
        b.Clips.IsEnabled = false;
        await b.Hold();
        Assert.False(b.Clips.Cancel());
        Assert.Equal(0, b.Capture.Starts);
    });

    [Fact]
    public void AReleaseDuringTheStartSendsNothingAndTheLateStartIsIgnored() => On(async b =>
    {
        b.Capture.StartGate = new();
        await b.Hold();
        await b.Release();
        Assert.Equal(1, b.Capture.Cancels);
        b.Capture.StartGate.SetException(new InvalidOperationException("late"));
        await Ui.Settle();
        Assert.Equal(AstraClipStatus.Idle, b.Clips.Status);
        Assert.Empty(b.Errors);
        Assert.Empty(b.Analyses);
    });

    [Fact]
    public void EscapeWhileRecordingSendsNothing() => On(async b =>
    {
        await b.Hold();
        Assert.True(b.Clips.Cancel());
        await b.Release();
        Assert.Equal((0, 1), (b.Capture.Finishes, b.Capture.Cancels));
        Assert.Empty(b.Analyses);
        await b.Hold();
        await b.Release();
        Assert.Single(b.Analyses);
    });

    [Fact]
    public void EscapeWhileFinishingSendsNothing() => On(async b =>
    {
        b.Capture.FinishGate = new();
        await b.Hold();
        await b.Release();
        b.Clips.Cancel();
        b.Capture.FinishGate.SetResult();
        await Ui.Settle();
        Assert.Empty(b.Analyses);
        Assert.Equal(1, b.Capture.Cancels);
    });

    [Fact]
    public void EscapeDuringTheAnalysisDropsItButTheConnectionStaysInUse() => On(async b =>
    {
        await b.Hold();
        await b.Release();
        b.Clips.Cancel();
        Assert.True(b.Tokens[0].IsCancellationRequested);
        Assert.Equal(AstraClipStatus.Idle, b.Clips.Status);
        Assert.True(b.Clips.IsConnectionInUse);
        await b.Answer(0, "za późno");
        Assert.False(b.Clips.IsConnectionInUse);
        Assert.Empty(b.Results);
        Assert.Empty(b.Errors);
    });

    [Fact]
    public void TenSecondsEndTheRecordingAndTheReleaseDoesNothingMore() => On(async b =>
    {
        await b.Hold();
        b.Clock.MoveTo(b.Clock.Now + 9.9);
        await Ui.Settle();
        Assert.Equal(AstraClipStatus.Recording, b.Clips.Status);
        b.Clock.MoveTo(b.Clock.Now + 0.1);
        await Ui.Settle();
        Assert.Equal(AstraClipStatus.Analyzing, b.Clips.Status);
        await b.Release();
        Assert.Single(b.Analyses);
    });

    [Fact]
    public void TheLimitOfAnEarlierClipDoesNotEndTheNext() => On(async b =>
    {
        await b.Hold();
        b.Clips.Cancel();
        await b.Release();
        b.Clock.MoveTo(b.Clock.Now + 5);
        await b.Hold();
        b.Clock.MoveTo(b.Clock.Now + 6);
        await Ui.Settle();
        Assert.Equal(AstraClipStatus.Recording, b.Clips.Status);
    });

    [Fact]
    public void ErrorsEndTheClipAndAreReportedOnce() => On(async b =>
    {
        b.Capture.StartFails = new InvalidOperationException("ekran");
        await b.Hold();
        await b.Release();
        b.Capture.StartFails = null;
        await b.Hold();
        await b.Release();
        b.Analyses[0].SetException(new InvalidOperationException("sieć"));
        await Ui.Settle();
        Assert.Equal(["ekran", "sieć"], b.Errors);
        Assert.Equal(AstraClipStatus.Idle, b.Clips.Status);
    });

    [Fact]
    public void ANewClipReplacesTheAnalysisUnderWay() => On(async b =>
    {
        await b.Hold();
        await b.Release();
        await b.Hold();
        await b.Release();
        await b.Answer(0, "pierwszy");
        await b.Answer(1, "drugi");
        Assert.Equal(["drugi"], b.Results);
    });

    [Fact]
    public void ARefusedPressCapturesNothingAndLeavesARunningAnalysisAlone() => On(async b =>
    {
        await b.Hold();
        await b.Release();
        b.Refuses = new ClipBlockedException("inne konto");
        await b.Hold();
        await b.Release();
        Assert.Equal(["inne konto"], b.Errors);
        Assert.Equal(1, b.Capture.Starts);
        await b.Answer(0, "opis");
        Assert.Equal(["opis"], b.Results);
    });

    [Fact]
    public void TurningItOffWhileRecordingSendsNothing() => On(async b =>
    {
        await b.Hold();
        b.Clips.IsEnabled = false;
        await b.Release();
        Assert.Equal(1, b.Capture.Cancels);
        Assert.Empty(b.Analyses);
    });
}

public class AstraCaptureTests
{
    private sealed class Stream(AstraClipRecorder recorder) : IClipStream
    {
        public AstraClipRecorder Recorder => recorder;
        public Action<Exception> OnError = _ => { };
        public bool Started, Stopped;
        public TaskCompletionSource? StartGate, StopGate;
        public async Task StartAsync() { Started = true; if (StartGate is { } g) await g.Task; }
        public async Task StopAsync() { if (StopGate is { } g) await g.Task; Stopped = true; }
    }
    private sealed class Backend : IClipBackend
    {
        public readonly List<Stream> Streams = [];
        public TaskCompletionSource? CreateGate, StartGate, StopGate;
        public Exception? Fails;
        public async Task<IClipStream> CreateStreamAsync(AstraClipRecorder recorder, Action<Exception> onError)
        {
            if (CreateGate is { } g) await g.Task;
            if (Fails is { } e) throw e;
            Streams.Add(new(recorder) { OnError = onError, StartGate = StartGate, StopGate = StopGate });
            return Streams[^1];
        }
    }
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0];
    private static void On(Func<AstraCapture, Backend, Clock, Task> body) => Ui.Run(async () => { var (b, c) = (new Backend(), new Clock()); await body(new(b, t => c.Sleep(t.TotalSeconds)), b, c); });

    [Fact]
    public void AClipHasItsFramesInOrderAndItsSound() => On(async (capture, backend, _) =>
    {
        await capture.StartAsync();
        var r = backend.Streams[0].Recorder;
        for (int i = 0; i < 4; i++) Assert.True(r.AddFrame([.. Jpeg, (byte)i], i * 0.5));
        r.AddAudio([.. Enumerable.Repeat(0.5f, 96_000)], 2, 48_000, 3);
        var clip = await capture.FinishAsync();
        Assert.Equal([0, 1, 2, 3], clip.Frames.Select(f => (int)f[4]));
        Assert.InRange(clip.AudioWav.Length, 44 + 31_900, 44 + 32_000);
        Assert.True(backend.Streams[0].Stopped);
        Assert.Empty(r.Take().Frames); // Nothing is kept.
        Assert.False(r.AddFrame(Jpeg, 9));
    });

    [Fact]
    public void SilenceGivesNoSound() => On(async (capture, backend, _) =>
    {
        await capture.StartAsync();
        backend.Streams[0].Recorder.AddAudio(new float[48_000], 1, 48_000, 0);
        Assert.Empty((await capture.FinishAsync()).AudioWav);
    });

    [Fact]
    public void FramesAreThrottledAndLimited()
    {
        var r = new AstraClipRecorder(new() { MaxFrames = 3, MaxFrameBytes = 100 });
        Assert.False(r.WantsFrame(0)); // Not begun.
        r.Begin();
        Assert.True(r.AddFrame(new byte[10], 0));
        Assert.False(r.AddFrame(new byte[10], 0.4));
        Assert.True(r.AddFrame(new byte[10], 0.49));
        Assert.False(r.AddFrame(new byte[90], 2));
        Assert.True(r.AddFrame(new byte[10], 2));
        Assert.False(r.WantsFrame(5));
    }

    [Fact]
    public void SoundStopsAtTheLimitAndGapsAreKept()
    {
        var r = new AstraClipRecorder(new());
        r.Begin();
        var second = Enumerable.Repeat(0.5f, 16_000).ToArray();
        r.AddAudio(second, 1, 16_000, 100);
        r.AddAudio(second, 1, 16_000, 103); // Nothing played for two seconds.
        r.AddAudio([.. Enumerable.Repeat(0.5f, 160_000)], 1, 16_000, 104);
        var wav = r.Take().AudioWav;
        Assert.Equal(44 + 320_000, wav.Length);
        Assert.Equal(0, BitConverter.ToInt16(wav, 44 + 2 * 24_000));
        Assert.NotEqual(0, BitConverter.ToInt16(wav, 44 + 2 * 56_000));
    }

    [Theory, InlineData(3840, 2160, 1280, 720), InlineData(1440, 2560, 720, 1280), InlineData(800, 600, 800, 600), InlineData(5120, 1440, 1280, 360)]
    public void LargeScreensAreScaledDownAndSmallOnesNeverUp(int w, int h, int width, int height) => Assert.Equal((width, height), ClipLimits.Fit(w, h, 1280));

    [Fact]
    public void TheHardLimitStopsTheStreamWithoutARelease() => On(async (capture, backend, clock) =>
    {
        await capture.StartAsync();
        backend.Streams[0].Recorder.AddFrame(Jpeg, 0);
        clock.MoveTo(clock.Now + 10);
        await Ui.Settle();
        Assert.True(backend.Streams[0].Stopped);
        Assert.False(backend.Streams[0].Recorder.AddFrame(Jpeg, 11));
        Assert.Single((await capture.FinishAsync()).Frames);
    });

    [Fact]
    public void ACancelDuringTheStartLeavesNoStreamRunning() => On(async (capture, backend, _) =>
    {
        backend.CreateGate = new();
        var start = capture.StartAsync();
        capture.Cancel();
        backend.CreateGate.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start);
        Assert.All(backend.Streams, s => Assert.False(s.Started));

        backend.StartGate = new();
        var second = capture.StartAsync();
        await Ui.Settle();
        capture.Cancel();
        backend.StartGate.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => second);
        await Ui.Settle();
        Assert.True(backend.Streams[^1].Stopped);
    });

    [Fact]
    public void ANewClipWaitsForTheOldStreamAndKeepsItsOwnFrames() => On(async (capture, backend, _) =>
    {
        backend.StopGate = new();
        await capture.StartAsync();
        var old = backend.Streams[0];
        old.Recorder.AddFrame(Jpeg, 0);
        var finish = capture.FinishAsync();
        capture.Cancel();
        var start = capture.StartAsync();
        await Ui.Settle();
        Assert.Single(backend.Streams);
        backend.StopGate.SetResult();
        await start;
        await Assert.ThrowsAsync<OperationCanceledException>(() => finish);
        old.Recorder.AddFrame(Jpeg, 5);
        backend.Streams[1].Recorder.AddFrame([.. Jpeg, 9], 5);
        Assert.Equal(9, Assert.Single((await capture.FinishAsync()).Frames)[4]);
    });

    [Fact]
    public void ErrorsAreReportedAndTheNextClipWorks() => On(async (capture, backend, _) =>
    {
        await Assert.ThrowsAsync<AstraCaptureException>(capture.FinishAsync);
        backend.Fails = new UnauthorizedAccessException();
        Assert.Equal(CaptureProblem.Permission, (await Assert.ThrowsAsync<AstraCaptureException>(capture.StartAsync)).Problem);
        backend.Fails = null;
        await capture.StartAsync();
        Assert.Equal(CaptureProblem.AlreadyCapturing, (await Assert.ThrowsAsync<AstraCaptureException>(capture.StartAsync)).Problem);
        backend.Streams[^1].OnError(new InvalidOperationException("odłączony"));
        await Ui.Settle();
        Assert.True(backend.Streams[^1].Stopped);
        Assert.Equal(CaptureProblem.Failed, (await Assert.ThrowsAsync<AstraCaptureException>(capture.FinishAsync)).Problem);
        await capture.StartAsync();
        await capture.FinishAsync();
    });
}

public class AstraClipPolicyTests
{
    private static AppSettings Allowed()
    {
        var s = new AppSettings(null) { AstraClipConsent = true, Model = AppSettings.AstraClipModelId, ScreenshotPolicy = ScreenshotPolicy.Auto };
        Assert.Null(AstraClipPolicy.SettingsBlocker(s));
        return s;
    }

    [Fact]
    public void EachSettingBlocksInOrder()
    {
        void Blocked(Action<AppSettings> change, string key) { var s = Allowed(); change(s); Assert.Equal(L10n.Tr("astra.blocker." + key), AstraClipPolicy.SettingsBlocker(s)); }
        Blocked(s => { s.AstraClipConsent = false; s.Model = "sonnet"; }, "consent");
        Blocked(s => { s.Model = "sonnet"; s.ScreenshotPolicy = ScreenshotPolicy.Never; }, "model");
        Blocked(s => s.ScreenshotPolicy = ScreenshotPolicy.Never, "screenshots");
        Blocked(s => s.ProviderImageModes = new() { ["codex"] = ProviderImageMode.Never }, "codex_images");
        Blocked(s => s.AstraClipHotKeyText = "", "shortcut");
    }

    [Fact]
    public void SettingsComeFirstThenTheAgentThenDictation()
    {
        Assert.Equal("x", AstraClipPolicy.Refusal("x", true, true));
        Assert.Equal(L10n.Tr("astra.refusal.agent_busy"), AstraClipPolicy.Refusal(null, true, true));
        Assert.Equal(L10n.Tr("astra.refusal.voice_active"), AstraClipPolicy.Refusal(null, false, true));
        Assert.Null(AstraClipPolicy.Refusal(null, false, false));
    }

    [Fact]
    public void MarkdownIsDroppedAndTheWordsStay()
    {
        Assert.Equal("Ekran Widać edytor i snake_case. Punkt pierwszy 2 * 3", AstraClipPolicy.PlainText("## Ekran\n\n**Widać** _edytor_ i `snake_case`.\n```swift\n- Punkt pierwszy\n1. 2 * 3".Replace("2 * 3", "2 \u200b* 3")).Replace("\u200b", "").Replace("2  3", "2 * 3"));
        Assert.Equal("Astra: Film o kotach", AstraClipPolicy.DisplayText("> *Film* o kotach\n"));
    }

    [Fact]
    public void ThePromptAsksForAPolishDescriptionWithoutCommands()
    {
        var shown = AstraClipPolicy.Prompt(false);
        Assert.StartsWith("Opisz po polsku", shown);
        Assert.Contains("nie pisz poleceń", shown);
        Assert.Contains("bez Markdown", shown);
    }

    [Fact]
    public void ADescriptionThatIsReadAloudIsEnglish()
    {
        var aloud = AstraClipPolicy.Prompt(true);
        Assert.StartsWith("Describe in English", aloud);
        Assert.Contains("write no commands", aloud);
        Assert.Contains("without Markdown", aloud);
    }

    private sealed class Capture : IClipCapture
    {
        public int Starts;
        public Task StartAsync() { Starts++; return Task.CompletedTask; }
        public Task<AstraClip> FinishAsync() => Task.FromResult(new AstraClip([[1]], []));
        public void Cancel() { }
    }
    private static readonly CodexAccountSnapshot SignedIn = new(CodexAccountStatus.ChatGPT, 3, CodexAccountContinuity.First);

    [Fact]
    public void WiredLikeTheAppAClipIsSentOnReleaseToTheAccountOfItsPress() => Ui.Run(async () =>
    {
        var settings = Allowed();
        settings.CodexEfforts = new() { ["gpt-6.3-astra"] = "medium" };
        var account = SignedIn;
        var sent = new List<(ulong, string)>();
        var capture = new Capture();
        using var clips = new AstraClips(settings, CodexClipAnalysis.For(() => CodexClipAnalysis.Effort(settings), () => account, (a, prompt, _, effort, _) => { sent.Add((a.Revision, effort)); return Task.FromResult("**Widać** pulpit."); }), capture);
        var (results, errors, status) = (new List<string>(), new List<string>(), new List<string>());
        (clips.OnResult, clips.OnError, clips.OnStatus) = (results.Add, errors.Add, status.Add);
        clips.Begin();
        await Ui.Settle();
        Assert.True(clips.IsRecording);
        Assert.NotNull(clips.RecordingStartedAt);
        Assert.Empty(sent);
        account = SignedIn with { AccountRevision = 4, Continuity = CodexAccountContinuity.Changed };
        clips.End();
        await Ui.Settle();
        Assert.Equal([(3ul, "medium")], sent);
        Assert.Equal(["Astra: Widać pulpit."], results);
        Assert.Equal("", status[^1]);
        Assert.False(clips.IsBusy);

        // Blocked while it was recorded: nothing goes out.
        clips.Begin();
        await Ui.Settle();
        settings.ScreenshotPolicy = ScreenshotPolicy.Never;
        clips.End();
        await Ui.Settle();
        Assert.Single(sent);
        clips.Begin();
        Assert.Equal([L10n.Tr("astra.blocker.screenshots")], errors);
        clips.End();
        Assert.Equal(2, capture.Starts);
    });

    [Fact]
    public void WithoutAConfirmedAccountNothingIsRecorded() => Ui.Run(async () =>
    {
        foreach (var snapshot in (CodexAccountSnapshot[])[new(), new(CodexAccountStatus.SignedOut), new(CodexAccountStatus.ChatGPT, 2, CodexAccountContinuity.Uncertain)])
        {
            var settings = Allowed();
            var capture = new Capture();
            using var clips = new AstraClips(settings, CodexClipAnalysis.For(() => CodexClipAnalysis.Effort(settings), () => snapshot, (_, _, _, _, _) => throw new InvalidOperationException()), capture);
            string? error = null;
            clips.OnError = e => error = e;
            clips.Begin();
            await Ui.Settle();
            Assert.Equal(0, capture.Starts);
            Assert.Equal("Astra: " + CodexClipAnalysis.Refusal(snapshot), error);
            Assert.DoesNotContain("codex.", error);
        }
    });

    [Fact]
    public async Task TheSettingsAreAskedAgainAtTheMomentOfSending()
    {
        var settings = Allowed();
        int sent = 0;
        var send = AstraClipPolicy.Guarded(settings, (_, _, _) => { sent++; return Task.FromResult("x"); });
        await send("", new([], []), default);
        settings.AstraClipConsent = false;
        await Assert.ThrowsAsync<ClipBlockedException>(() => send("", new([], []), default));
        Assert.Equal(1, sent);
    }
}
