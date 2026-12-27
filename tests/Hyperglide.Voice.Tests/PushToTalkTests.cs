namespace Hyperglide.Voice.Tests;

/// <summary>A held shortcut from key press to transcript.</summary>
public class PushToTalkTests
{
    private static void On(Func<Rig, Task> body, bool installed = true, bool loads = true) =>
        Ui.Run(async () => { var rig = new Rig(installed: installed, loads: loads); if (installed && loads) await rig.Load(); await body(rig); });

    /// <summary>Speech with its loudness going up and down.</summary>
    private static float[] Voice(double seconds, bool steady = false) =>
        [.. Enumerable.Range(0, (int)(seconds * 16_000)).Select(i => (float)((steady ? 0.3 : 0.05 + 0.25 * Math.Abs(Math.Sin(i / 2500.0))) * Math.Sin(2 * Math.PI * 220 * i / 16_000)))];

    private static async Task Hold(Rig rig, float[] spoken)
    {
        rig.Speech.BeginPreRoll();
        foreach (var part in spoken.Chunk(1600)) rig.Microphone.Feed(part);
        await rig.Speech.StartAsync(SpeechListeningMode.PushToTalk);
        Assert.True(rig.Speech.IsListening);
    }

    [Fact]
    public void ATapLeavesNoRecordingAndNothingOpen() => On(async rig =>
    {
        rig.Speech.BeginPreRoll();
        rig.Microphone.Feed(Voice(0.1));
        rig.Speech.CancelPreRoll();
        Assert.True(rig.Microphone.IsClosed);
        rig.Microphone.Feed(Voice(0.1)); // A buffer that was still under way.
        await rig.Run(1);
        Assert.Empty(rig.Decoded);
        Assert.Empty(rig.Texts);
        Assert.False(rig.Speech.IsCapturing);
    });

    [Fact]
    public void ATapShorterThanTheMicrophoneStartNeverOpensIt() => On(async rig =>
    {
        rig.Queue.Held = true;
        rig.Speech.BeginPreRoll();
        rig.Speech.CancelPreRoll();
        rig.Queue.Release();
        await Ui.Settle();
        Assert.Empty(rig.Microphones);
    });

    [Fact]
    public void ReleaseWhileTheMicrophoneIsStillStartingCancels() => On(async rig =>
    {
        rig.Queue.Held = true;
        rig.Speech.BeginPreRoll();
        var start = rig.Speech.StartAsync(SpeechListeningMode.PushToTalk);
        rig.Speech.Stop();
        rig.Queue.Release();
        await start;
        Assert.False(rig.Speech.IsListening);
        Assert.Equal(0, rig.OpenInputs);
    });

    [Fact]
    public void SpeechFromTheFirstSampleReachesTheDecoderWhole() => On(async rig =>
    {
        rig.ModelReply = _ => Task.FromResult("gotowe zadanie");
        var spoken = Voice(1.2);
        await Hold(rig, spoken);
        Assert.IsType<SpeechCommitResult.Transcribing>(rig.Speech.StopAndCommit());
        await rig.Run(1);
        Assert.Equal(spoken, rig.LastDecoded);
        Assert.Equal(["gotowe zadanie"], rig.Texts);
        Assert.Equal(0, rig.OpenInputs);
    });

    [Fact]
    public void AShortWordSaidWithThePressStillCountsAsSpeech() => On(async rig =>
    {
        rig.ModelReply = _ => Task.FromResult("tak");
        await Hold(rig, Voice(0.4, steady: true)); // No quiet moment to learn the room's level from.
        rig.Speech.StopAndCommit();
        await rig.Run(1);
        Assert.Equal(["tak"], rig.Texts);
    });

    [Fact]
    public void TheEndOfAWordAfterTheReleaseIsKept() => On(async rig =>
    {
        rig.ModelReply = _ => Task.FromResult("gotowe zadanie");
        var spoken = Voice(1, steady: true);
        await Hold(rig, spoken[..14_400]);
        rig.Speech.StopAndCommit();
        Assert.False(rig.Speech.IsListening);
        Assert.Equal(1, rig.OpenInputs);
        rig.Microphone.Feed(spoken[14_400..]);
        await rig.Run(1);
        Assert.Equal(spoken, rig.LastDecoded);
        Assert.Equal(0, rig.OpenInputs);
    });

    [Fact]
    public void EscapeWhileRecordingSendsNothing() => On(async rig =>
    {
        await Hold(rig, Voice(0.5));
        rig.Speech.CancelPendingDeliveries();
        rig.Speech.Stop();
        await rig.Run(1);
        Assert.Empty(rig.Decoded);
        Assert.Equal(0, rig.OpenInputs);
    });

    [Fact]
    public void EscapeAfterTheReleaseDropsTheTranscriptAndTheTail() => On(async rig =>
    {
        await Hold(rig, Voice(0.5, steady: true));
        rig.Speech.StopAndCommit();
        rig.Speech.CancelPendingDeliveries();
        Assert.Equal(0, rig.OpenInputs);
        await rig.Run(1);
        Assert.Empty(rig.Texts);
        Assert.Empty(rig.Decoded);
        Assert.Empty(rig.Errors);
    });

    [Fact]
    public void AHoldTheModelCannotTranscribeSaysSo() => On(async rig =>
    {
        rig.ModelReply = _ => throw new InvalidOperationException();
        await Hold(rig, Voice(1.2));
        rig.Speech.StopAndCommit();
        await rig.Run(1);
        Assert.Equal([L10n.Tr("speech.error.local_failure")], rig.Errors);
        Assert.Empty(rig.Texts);
    });

    [Fact]
    public void AHoldWithNothingSaidStaysQuiet() => On(async rig =>
    {
        rig.ModelReply = _ => Task.FromResult("");
        await Hold(rig, Voice(1.2));
        rig.Speech.StopAndCommit();
        await rig.Run(1);
        Assert.Empty(rig.Errors);
        Assert.Equal(1, rig.Empty);

        await Hold(rig, new float[16_000]);
        Assert.IsType<SpeechCommitResult.Empty>(rig.Speech.StopAndCommit());
        await rig.Run(1);
        Assert.Single(rig.Decoded);
    });

    [Fact]
    public void AHoldLongerThanTheModelWindowIsSentInFull() => On(async rig =>
    {
        rig.ModelReply = a => Task.FromResult($"część {Math.Round(a.Length / 16_000.0)}");
        await Hold(rig, Voice(26));
        await rig.Run(0.5);
        Assert.Single(rig.Decoded); // During the hold.
        foreach (var part in Voice(12).Chunk(1600)) rig.Microphone.Feed(part);
        rig.Speech.StopAndCommit();
        await rig.Run(1);
        Assert.Equal(["część 26 część 12"], rig.Texts);
    });

    [Fact]
    public void ALongHoldWithAMissingPartSendsNothing() => On(async rig =>
    {
        rig.ModelReply = _ => throw new InvalidOperationException();
        await Hold(rig, Voice(26));
        await rig.Run(0.5);
        rig.ModelReply = _ => Task.FromResult("reszta polecenia");
        foreach (var part in Voice(3).Chunk(1600)) rig.Microphone.Feed(part);
        rig.Speech.StopAndCommit();
        await rig.Run(1);
        Assert.Empty(rig.Texts);
        Assert.Single(rig.Errors);
    });

    [Fact]
    public void UtterancesArriveInTheOrderTheyWereSpoken() => On(async rig =>
    {
        int n = 0;
        rig.ModelReply = async _ => { int i = ++n; await rig.Clock.Sleep(i == 1 ? 2 : 0.1); return $"numer {i}"; };
        await Hold(rig, Voice(0.6));
        rig.Speech.StopAndCommit();
        await Hold(rig, Voice(0.6));
        rig.Speech.StopAndCommit();
        await rig.Run(4);
        Assert.Equal(["numer 1", "numer 2"], rig.Texts);
    });

    [Fact]
    public void WithoutAModelAHoldSaysWhereToGetOneAndOpensNothing() => On(async rig =>
    {
        rig.Speech.BeginPreRoll();
        var e = await Assert.ThrowsAsync<SpeechException>(() => rig.Speech.StartAsync(SpeechListeningMode.PushToTalk));
        Assert.Equal(SpeechProblem.ModelMissing, e.Problem);
        Assert.Equal(L10n.Tr("speech.error.model_missing"), e.Message);
        Assert.Empty(rig.Microphones);
    }, installed: false);

    [Fact]
    public void SpeechWhileTheModelStillLoadsIsNotLost() => Ui.Run(async () =>
    {
        var rig = new Rig { ModelReply = _ => Task.FromResult("gotowe zadanie") };
        await Hold(rig, Voice(0.8));
        rig.Speech.StopAndCommit();
        await rig.Run(1);
        Assert.Equal(["gotowe zadanie"], rig.Texts);
    });

    [Fact]
    public void NoAccessOrALanguageTheModelLacksIsSaid() => On(async rig =>
    {
        rig.Speech.BeginPreRoll();
        rig.Settings.MicrophoneMuted = true;
        rig.Speech.BeginPreRoll();
        Assert.False(rig.Speech.IsCapturing);
        Assert.Equal(SpeechProblem.MicrophoneMuted, (await Assert.ThrowsAsync<SpeechException>(() => rig.Speech.StartAsync(SpeechListeningMode.PushToTalk))).Problem);
        rig.Settings.MicrophoneMuted = false;
        rig.MicrophoneAllowed = false; // Switched off since the key went down.
        Assert.Equal(SpeechProblem.MicrophoneDenied, (await Assert.ThrowsAsync<SpeechException>(() => rig.Speech.StartAsync(SpeechListeningMode.PushToTalk))).Problem);
        Assert.Equal(0, rig.OpenInputs);
        rig.Speech.BeginPreRoll();
        Assert.Single(rig.Microphones);
        rig.MicrophoneAllowed = true;
        rig.Settings.VoiceLocale = "ja-JP";
        Assert.Equal(SpeechProblem.LanguageUnsupported, (await Assert.ThrowsAsync<SpeechException>(() => rig.Speech.StartAsync(SpeechListeningMode.PushToTalk))).Problem);
    });

    [Fact]
    public void APressDuringAConversationOpensNoSecondMicrophone() => On(async rig =>
    {
        await rig.Start(load: false);
        rig.Speech.BeginPreRoll();
        rig.Speech.CancelPreRoll();
        Assert.Single(rig.Microphones);
        Assert.True(rig.Speech.IsListening);
    });
}

public class VoiceStartGateTests
{
    [Fact]
    public async Task ALateCancelledStartLeavesTheNewerSessionAlone()
    {
        var gate = new VoiceStartGate();
        var first = new TaskCompletionSource();
        int stops = 0;
        using var cancel = new CancellationTokenSource();
        var a = gate.RunAsync(gate.Claim(), () => first.Task, () => true, () => stops++, cancel.Token);
        cancel.Cancel();
        gate.Claim();
        Assert.True(await gate.RunAsync(gate.Claim(), () => Task.CompletedTask, () => true, () => stops++));
        first.SetResult();
        Assert.False(await a);
        Assert.Equal(0, stops);
    }

    [Fact]
    public async Task ACancelledStartThatStillOwnsTheListenerStopsIt()
    {
        var gate = new VoiceStartGate();
        int stops = 0;
        Assert.False(await gate.RunAsync(gate.Claim(), () => Task.CompletedTask, () => true, () => stops++, new(true)));
        Assert.Equal(1, stops);
    }

    [Fact]
    public async Task AFailedStartReachesTheCaller()
    {
        var gate = new VoiceStartGate();
        ulong token = gate.Claim();
        await Assert.ThrowsAsync<SpeechException>(() => gate.RunAsync(token, () => throw new SpeechException(SpeechProblem.ModelMissing), () => false, () => Assert.Fail()));
        Assert.True(gate.Owns(token));
    }
}
