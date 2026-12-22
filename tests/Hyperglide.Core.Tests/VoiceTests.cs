using static Hyperglide.Core.PushToTalkEffectKind;
namespace Hyperglide.Core.Tests;

public class UtteranceEndTests
{
    [Fact]
    public void OpenEndingsAskForMoreSilence()
    {
        foreach (var word in UtteranceEnd.OpenEndings)
        {
            Assert.True(UtteranceEnd.LooksUnfinished("Zapisz to " + word));
            Assert.True(UtteranceEnd.LooksUnfinished($"zapisz to {word.ToUpperInvariant()}."));
        }
        foreach (var text in new[] { "", "  ", "Zapisz to.", "i potem zapisz", "Pokaż ekrani", "Otwórz na dole okno" }) Assert.False(UtteranceEnd.LooksUnfinished(text), text);
    }

    [Theory]
    [InlineData("zapisz", "Zapisz to.", false), InlineData("zapisz to i", "Zapisz to i pokaż.", false), InlineData("zapisz to", "Zapisz to i", true), InlineData("zapisz to i", "Zapisz to.", true)]
    [InlineData("zapisz to i", null, true), InlineData("zapisz to", null, false)]
    public void TheModelsWordsDecideOverALaggingLiveText(string live, string? decoded, bool waits) =>
        Assert.Equal(waits ? (Ms(1200), UtteranceEndReason.Conjunction) : (Ms(600), UtteranceEndReason.Silence), UtteranceEnd.Required(live, decoded));
}

public class PushToTalkTests
{
    private readonly PushToTalkStateMachine sm = new();
    private static PushToTalkEffect Fx(PushToTalkEffectKind kind, ulong id = 0) => new(kind, id);
    private void Hold(bool started = true)
    {
        sm.HotkeyPressed(true);
        sm.HoldThresholdElapsed(1);
        if (started) sm.ListeningStarted(1);
    }

    [Fact]
    public void AShortTapTogglesThePanel()
    {
        Assert.Equal([Fx(ScheduleHoldTimer, 1)], sm.HotkeyPressed(true));
        Assert.Equal((PushToTalkPhase.PendingHold, 1ul, true), (sm.Phase, sm.SessionId, sm.IsKeyDown));
        Assert.Equal([Fx(CancelHoldTimer), Fx(TogglePanel)], sm.HotkeyReleased());
        Assert.Equal((PushToTalkPhase.Idle, 0ul, false), (sm.Phase, sm.SessionId, sm.IsKeyDown));
        Assert.Empty(sm.HoldThresholdElapsed(1)); // A late timer.
    }

    [Fact]
    public void HoldingListensAndReleasingCommitsOnce()
    {
        foreach (ulong id in new ulong[] { 1, 2 })
        {
            Assert.Equal([Fx(ScheduleHoldTimer, id)], sm.HotkeyPressed(true));
            Assert.Empty(sm.HotkeyPressed(true)); // Key repeat.
            Assert.Equal([Fx(BeginListening, id)], sm.HoldThresholdElapsed(id));
            Assert.Empty(sm.HotkeyPressed(true));
            Assert.True(sm.IsListeningOrStarting);
            Assert.Empty(sm.ListeningStarted(id));
            Assert.Equal(PushToTalkPhase.Recording, sm.Phase);
            Assert.Equal([Fx(CommitListening, id)], sm.HotkeyReleased());
            Assert.Empty(sm.HotkeyReleased());
        }
    }

    [Fact]
    public void ReleasingWhileTheMicrophoneOpensCancels()
    {
        Hold(started: false);
        Assert.Equal([Fx(CancelListening, 1)], sm.HotkeyReleased());
        Assert.Equal([Fx(CancelListening, 1)], sm.ListeningStarted(1)); // Finished late.
        Assert.Equal(PushToTalkPhase.Idle, sm.Phase);
    }

    [Fact]
    public void AFailedStartDoesNothingOnRelease()
    {
        Hold(started: false);
        Assert.Empty(sm.ListeningFailed(1));
        Assert.True(sm.IsKeyDown);
        Assert.Empty(sm.HotkeyReleased());
        Assert.False(sm.IsKeyDown);
    }

    [Fact]
    public void CancellingWhileHeld()
    {
        Hold();
        Assert.Equal([Fx(CancelListening, 1)], sm.Cancel());
        Assert.True(sm.IsKeyDown);
        Assert.Empty(sm.HotkeyReleased());
        Assert.Equal([Fx(ScheduleHoldTimer, 2)], sm.HotkeyPressed(true));
        Assert.Equal([Fx(CancelHoldTimer)], sm.Cancel());
        Assert.Empty(sm.HoldThresholdElapsed(2));
        Assert.Empty(sm.HotkeyReleased());
    }

    [Fact]
    public void ManualCommitDisabledAndReset()
    {
        Hold();
        Assert.Equal([Fx(CommitListening, 1)], sm.ManualVoiceStoppedOrCommitted());
        Assert.Empty(sm.HotkeyReleased());
        Assert.Equal([Fx(TogglePanel)], sm.HotkeyPressed(false));
        Assert.Empty(sm.HotkeyPressed(false));
        Assert.Empty(sm.HotkeyReleased());
        sm.HotkeyPressed(true);
        sm.HoldThresholdElapsed(2);
        Assert.Equal([Fx(CancelListening, 2)], sm.ResetAll());
        Assert.False(sm.IsKeyDown);
    }
}

public class VoiceTranscriptionTests
{
    private static FinalTranscriptChoice Choose(string live, string model, double seconds) => FinalTranscriptDecision.Choose(live, new ModelTranscript.Text(model), seconds);
    private static string Numbered(int count) => string.Join(' ', Enumerable.Range(1, count).Select(i => $"word{i}"));

    [Theory]
    [InlineData("en-US", "en"), InlineData("en_IN@rg=inzzzz", "en"), InlineData("pl-PL", "pl"), InlineData("pt-BR", "pt"), InlineData(" DE ", "de"), InlineData("yue-HK", null), InlineData("", null)]
    public void ModelLanguages(string locale, string? language) => Assert.Equal(language, VoiceModelLanguages.Language(locale));

    [Fact]
    public void EachModelHasItsLanguagesAndName()
    {
        Assert.Null(VoiceModelLanguages.Language("ja-JP"));
        Assert.Equal("ja", VoiceModelLanguages.Language("ja-JP", VoiceAccuracy.WhisperTurbo));
        Assert.Equal("zh", VoiceModelLanguages.Language("zh-Hans-CN", VoiceAccuracy.WhisperTurbo));
        Assert.Equal("Parakeet TDT v3", VoiceAccuracy.ParakeetV3.DisplayName());
        Assert.NotEqual(VoiceAccuracy.ParakeetV3.DisplayName(), VoiceAccuracy.WhisperTurbo.DisplayName());
    }

    [Fact]
    public void WhichTextWins()
    {
        Assert.Equal(new("Open Edge and search for flights to Mumbai.", FinalTranscriptSource.Model, null), Choose("open edge and search for flights to mumbai", " Open Edge and search for flights to Mumbai. ", 3.2));
        foreach (var outcome in new ModelTranscript[] { new ModelTranscript.NotReady(), new ModelTranscript.TimedOut(), new ModelTranscript.AudioUnavailable(), new ModelTranscript.Failed("boom"), new ModelTranscript.Text("  ") })
        {
            var choice = FinalTranscriptDecision.Choose(" reply to Priya ", outcome, 2);
            Assert.Equal(("reply to Priya", FinalTranscriptSource.Live), (choice.Text, choice.Source));
            Assert.NotNull(choice.FallbackReason);
        }
        Assert.Equal(Ms(800), FinalTranscriptDecision.Deadline);
    }

    [Theory]
    [InlineData("close the window", "I'm sorry. I'm sorry. I'm sorry. I'm sorry.", 2, "repeated phrase"), InlineData("go go", "go go go go go", 2, "repeated words"), InlineData("scroll down", "... !!! ...", 1, "empty")]
    [InlineData("open the downloads folder in explorer please now", "open", 4, "much shorter than the live text"), InlineData("um open the uh downloads folder in explorer", "Open the Downloads folder in Explorer.", 4, null)]
    [InlineData("scroll down down down to the bottom", "Scroll down, down, down to the bottom.", 3, null), InlineData("very very good", "Very very good", 2, null)]
    public void ImplausibleTexts(string live, string model, double seconds, string? reason) => Assert.Equal(reason, Choose(live, model, seconds).FallbackReason);

    [Fact]
    public void TextsTooLongForTheAudio()
    {
        Assert.Equal("too many words for the audio", FinalTranscriptDecision.Implausibility(Numbered(30), "", 2));
        Assert.Null(FinalTranscriptDecision.Implausibility(Numbered(30), "", 6));
        Assert.Equal("much longer than the live text", FinalTranscriptDecision.Implausibility(Numbered(24), "one two three four", 20));
    }

    [Fact]
    public void WordsAndErrorRate()
    {
        Assert.Equal(["reply", "to", "priya", "i'll", "be", "late", "at", "5", "pm"], TranscriptWords.Split("Reply to Priya: \"I'll be late\" at 5 p.m."));
        Assert.Equal(["follow", "up", "notes"], TranscriptWords.Split("follow-up / notes’ —"));
        Assert.Empty(TranscriptWords.Split(""));
        Assert.Equal(0, WordErrorRate.Rate("Open Safari.", "open safari"));
        Assert.Equal(0, WordErrorRate.Rate("set a timer for five minutes", "Set a timer for 5 minutes."));
        Assert.Equal(0.25, WordErrorRate.Rate("reply to priya now", "reply to maria now"));
        Assert.Equal(2, WordErrorRate.Counts("a b c", "a c d").Errors);
        Assert.Equal(2, WordErrorRate.EditDistance([], ["x", "y"]));
        Assert.Equal(1, WordErrorRate.EditDistance(["x"], []));
        Assert.Equal(0, WordErrorRate.Rate("", ""));
    }

    [Fact]
    public void TheRingKeepsTheMostRecentSamples()
    {
        var ring = new AudioRing(5);
        ring.Append([1, 2, 3]);
        Assert.Equal([1f, 2, 3], ring.Samples(0, 3)!);
        ring.Append([4, 5, 6, 7]);
        Assert.Equal((7L, 2L), (ring.TotalWritten, ring.OldestAvailable));
        Assert.Equal([3f, 4, 5, 6, 7], ring.Samples(2, 7)!);
        Assert.Equal([5f, 6], ring.Samples(4, 6)!);
        Assert.Null(ring.Samples(1, 4)); // Overwritten.
        Assert.Null(ring.Samples(5, 8)); // Not written yet.
        Assert.Empty(ring.Samples(7, 7)!);
        ring.Append([.. Enumerable.Range(8, 13).Select(i => (float)i)]);
        Assert.Equal([16f, 17, 18, 19, 20], ring.Samples(15, 20)!);
        ring.Clear();
        Assert.All(ring.Storage.ToArray(), s => Assert.Equal(0, s)); // Nothing recorded stays in memory.
        Assert.Null(ring.Samples(0, 1));
        ring.Append([7, 8]);
        Assert.Equal([7f, 8], ring.Samples(0, 2)!);
    }

    [Theory]
    [InlineData(0, 160_000, 200_000, 0, 128_000, 200_000), InlineData(150_000, 160_000, 200_000, 0, 150_000, 200_000)] // 2 s before the speech, but never into the previous utterance.
    [InlineData(0, 0, 576_000, 0, -1, -1), InlineData(0, 1_000, 600_000, 40_000, -1, -1), InlineData(500, null, 500, 0, -1, -1)] // Longer than the model takes, dropped, empty.
    [InlineData(0, 256_000, 800_000, 240_000, 240_000, 800_000)] // The speech fits, its pre-roll doesn't.
    [InlineData(0, null, 1_000_000, 440_000, 440_000, 1_000_000), InlineData(100, null, 50_000, 0, 100, 50_000)]
    public void UtteranceWindows(int start, int? voice, int end, int oldest, int from, int to) =>
        Assert.Equal(from < 0 ? null : ((long, long)?)(from, to), UtteranceAudioWindow.Select(start, voice, end, oldest, 16_000));

    [Fact]
    public async Task ADeadlineGivesUpOnASlowOperation()
    {
        Assert.Equal(42, await Timeouts.FirstResultAsync(Ms(2000), _ => Task.FromResult<int?>(42)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await Timeouts.FirstResultAsync<int?>(Ms(50), _ => Task.Run(() => { Thread.Sleep(600); return (int?)1; }, CancellationToken.None)));
        Assert.True(clock.ElapsedMilliseconds < 500);
    }
}
