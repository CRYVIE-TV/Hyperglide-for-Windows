namespace Hyperglide.Voice.Tests;

/// <summary>A conversation: an utterance goes out after real quiet (Auto) or the fixed pause, once and whole.</summary>
public class ConversationTests
{
    private static void On(Func<Rig, Task> body, Func<Rig>? make = null) => Ui.Run(async () => { var rig = (make ?? (() => new Rig()))(); await body(rig); });

    [Fact]
    public void SpeechThenSixTenthsOfASecondOfQuietIsSent() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("pokaż moje notatki");
        await rig.Listen(3);
        Assert.Equal(["pokaż moje notatki"], rig.Texts);
        Assert.InRange(rig.Wait, 0.6 - 1e-6, 0.7 + 1e-6);
        Assert.Equal(["pokaż moje notatki"], rig.Decoded); // Once, during the quiet.
        var row = Assert.Single(rig.PerfRows());
        Assert.Equal("silence", row.GetProperty("commitReason").GetString());
        Assert.Equal("ParakeetV3", row.GetProperty("transcript").GetString());
        Assert.InRange(row.GetProperty("commitWaitMs").GetDouble(), rig.Wait * 1000 - 101, rig.Wait * 1000 + 101);
    });

    [Fact]
    public void AShortGapKeepsOneUtterance() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("otwórz pocztę");
        await rig.Listen(0.3);
        await rig.Say("potem napisz");
        await rig.Listen(3);
        Assert.Equal(["otwórz pocztę potem napisz"], rig.Texts);
        Assert.True(rig.Wait <= 0.7 + 1e-6);
    });

    [Fact]
    public void ADanglingConjunctionWaitsTwiceAsLong() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("zapisz to i");
        await rig.Listen(3);
        Assert.Equal(["zapisz to i"], rig.Texts);
        Assert.InRange(rig.Wait, 1.2 - 1e-6, 1.3 + 1e-6);
        Assert.Equal("conjunction", rig.PerfRows()[0].GetProperty("commitReason").GetString());
    });

    [Fact]
    public void ThinkingAfterAConjunctionKeepsTheSentenceWhole() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("zapisz to i");
        await rig.Listen(0.95);
        await rig.Say("pokaż notatki");
        await rig.Listen(3);
        Assert.Equal(["zapisz to i pokaż notatki"], rig.Texts);
    });

    [Fact]
    public void QuietAloneSendsNothing() => On(async rig =>
    {
        await rig.Start();
        await rig.Listen(10);
        Assert.Empty(rig.Texts);
        Assert.Empty(rig.Decoded);
        await rig.Say("już");
        await rig.Listen(10);
        Assert.Equal(["już"], rig.Texts);
        Assert.Single(rig.Decoded);
    });

    [Theory, InlineData("Mhm."), InlineData("Dziękuję za oglądanie!"), InlineData("Napisy stworzone przez społeczność Amara.org"), InlineData("")]
    public void WhatAModelMakesUpForAThudIsNotSentAndIsForgotten(string made) => On(async rig =>
    {
        rig.ModelReply = _ => Task.FromResult(made);
        await rig.Start();
        await rig.Hear([.. Enumerable.Repeat(0.3f, 3200)]);
        await rig.Listen(5);
        Assert.Empty(rig.Texts);
        Assert.Single(rig.Decoded);
        rig.ModelReply = null;
        await rig.Say("pokaż notatki");
        await rig.Listen(2);
        Assert.Equal(["pokaż notatki"], rig.Texts);
        Assert.True(rig.DecodedLengths[^1] < 3.6 * 16_000, "the thud isn't decoded again");
    });

    [Fact]
    public void QuietNeedsNoLiveWords() => On(async rig =>
    {
        rig.LiveLag = 0.95; // On Windows both texts are the same model's: there is nothing to wait for.
        await rig.Start();
        await rig.Say("stop");
        await rig.Listen(3);
        Assert.Equal(["stop"], rig.Texts);
        Assert.InRange(rig.Wait, 0.6 - 1e-6, 0.7 + 1e-6);
        Assert.Equal("", rig.Partials[^1]);
    });

    [Fact]
    public void AnEarlyTranscriptIsDroppedWhenTheVoiceComesBack() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("ustaw effort");
        await rig.Listen(0.45);
        Assert.Equal(["ustaw effort"], rig.Decoded);
        Assert.Empty(rig.Texts);
        await rig.Say("na wysoki");
        await rig.Listen(5);
        Assert.Equal(["ustaw effort na wysoki"], rig.Texts);
        Assert.Equal(["ustaw effort", "ustaw effort na wysoki"], rig.Decoded);
    });

    [Fact]
    public void AVoiceThatReturnsWhileTheModelWorksDropsThatTranscriptToo() => On(async rig =>
    {
        rig.ModelLatency = 0.35;
        await rig.Start();
        await rig.Say("ustaw effort");
        await rig.Listen(0.4);
        await rig.Say("na wysoki");
        await rig.Listen(5);
        Assert.Equal(["ustaw effort na wysoki"], rig.Texts);
    });

    [Fact]
    public void ASlowModelDelaysTheUtteranceButNotTwice() => On(async rig =>
    {
        rig.ModelLatency = 0.6;
        await rig.Start();
        await rig.Say("pokaż notatki");
        await rig.Listen(5);
        Assert.Equal(["pokaż notatki"], rig.Texts);
        Assert.True(rig.Wait <= 1.1);
        Assert.Single(rig.Decoded);
    });

    [Theory, InlineData(0.65), InlineData(0.7), InlineData(0.75), InlineData(0.8)]
    public void TheNextUtteranceRightAfterOneKeepsItsFirstWord(double gap) => On(async rig =>
    {
        await rig.Start();
        await rig.Say("otwórz pocztę");
        await rig.Listen(gap);
        await rig.Say("napisz do sama");
        await rig.Listen(3);
        Assert.Equal(["otwórz pocztę", "napisz do sama"], rig.Texts);
    });

    [Fact]
    public void EveryGapGivesEachWordExactlyOnce()
    {
        foreach (double gap in (double[])[0.05, 0.3, 0.35, 0.45, 0.5, 0.55, 0.6, 0.65, 0.7, 0.8, 1.2, 1.5])
            foreach (double lag in (double[])[0.2, 0.8])
                On(async rig =>
                {
                    rig.LiveLag = lag;
                    await rig.Start();
                    await rig.Say("otwórz pocztę");
                    await rig.Listen(gap);
                    await rig.Say("napisz list");
                    await rig.Listen(4);
                    Assert.Equal("otwórz pocztę napisz list", string.Join(' ', rig.Texts));
                    if (gap <= 0.45) Assert.Single(rig.Sent);
                });
    }

    [Fact]
    public void WhileTheModelStillLoadsTheFixedPauseSendsTheLiveWords() => On(async rig =>
    {
        await rig.Start(load: false);
        await rig.Say("pokaż notatki");
        await rig.Listen(5);
        Assert.Equal(["pokaż notatki"], rig.Texts);
        Assert.InRange(rig.Wait, 2.8, 3.2); // The lag, the whole pause and the deadline.
        Assert.Equal("fixedPause", rig.PerfRows()[0].GetProperty("commitReason").GetString());
    }, () => new(loads: false));

    [Fact]
    public void AModelThatFailsLeavesTheLiveWordsToTheFixedPause() => On(async rig =>
    {
        rig.ModelReply = _ => throw new InvalidOperationException();
        await rig.Start();
        await rig.Say("pokaż notatki");
        await rig.Listen(5);
        Assert.Equal(["pokaż notatki"], rig.Texts);
        Assert.Equal(2.0, rig.Wait, 0.011);
        Assert.Equal("live", rig.PerfRows()[0].GetProperty("transcript").GetString());
    });

    [Fact]
    public void SteadyNoiseEndsAtTheLimit() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("pokaż notatki");
        rig.Noise = 0.1f; // A vacuum cleaner.
        await rig.Listen(5);
        Assert.Single(rig.Sent);
        Assert.True(rig.Wait <= 0.5 + 1.5 + 1.2 + 0.1);
    });

    [Fact]
    public void AShortPauseSettingDoesNotCutAnOpenSentence() => On(async rig =>
    {
        rig.LiveLag = 0.2;
        await rig.Start();
        await rig.Say("zapisz to i");
        await rig.Listen(0.95);
        await rig.Say("pokaż notatki");
        await rig.Listen(3);
        Assert.Equal(["zapisz to i pokaż notatki"], rig.Texts);
    }, () => new(pause: 0.4));

    [Fact]
    public void FixedPauseIgnoresTheQuiet() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("pokaż notatki");
        await rig.Listen(5);
        Assert.Equal(["pokaż notatki"], rig.Texts);
        Assert.Equal(0.5 + 1.5 + rig.ModelLatency, rig.Wait, 0.011);
        Assert.Equal(["pokaż notatki"], rig.Decoded);
        Assert.Equal("fixedPause", rig.PerfRows()[0].GetProperty("commitReason").GetString());
    }, () => new(VoiceCommitMode.Fixed));

    [Fact]
    public void FixedPauseIsHeldByNoiseForExactlyItsLimit() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("pokaż notatki");
        rig.Noise = 0.1f;
        await rig.Listen(5);
        Assert.Equal(["pokaż notatki"], rig.Texts);
        Assert.Equal(0.5 + 1.5 + 1.2 + rig.ModelLatency, rig.Wait, 0.085);
    }, () => new(VoiceCommitMode.Fixed));

    [Fact]
    public void AHeldShortcutIsNotEndedByQuiet() => On(async rig =>
    {
        await rig.Start(SpeechListeningMode.PushToTalk);
        await rig.Say("otwórz pocztę");
        await rig.Listen(3);
        await rig.Say("napisz list");
        await rig.Listen(0.5);
        Assert.Empty(rig.Texts);
        Assert.Empty(rig.Decoded);
        Assert.Equal("otwórz pocztę napisz list", Assert.IsType<SpeechCommitResult.Transcribing>(rig.Speech.StopAndCommit()).Preview);
        await rig.Run(1);
        Assert.Equal(["otwórz pocztę napisz list"], rig.Texts);
        Assert.False(rig.PerfRows()[0].TryGetProperty("commitReason", out _));
    });

    [Theory, InlineData(0.1), InlineData(0.35), InlineData(0.5), InlineData(0.9)]
    public void EndingTheConversationSendsTheOpenUtteranceOnce(double quiet) => On(async rig =>
    {
        await rig.Start();
        await rig.Say("pokaż notatki");
        await rig.Listen(quiet);
        rig.Speech.StopAndCommit();
        await rig.Run(2);
        Assert.Equal(["pokaż notatki"], rig.Texts);
    });

    [Fact]
    public void EscapeDropsTheEarlyTranscript() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("pokaż notatki");
        await rig.Listen(0.4);
        rig.Speech.CancelPendingDeliveries();
        rig.Speech.Stop();
        await rig.Run(3);
        Assert.Empty(rig.Texts);
        Assert.Equal(0, rig.OpenInputs);
    });

    [Fact]
    public void TheTargetIsTheOneFromWhenTheWordsCame() => On(async rig =>
    {
        int asked = 0;
        var delivered = new List<object?>();
        rig.Speech.TargetForUtterance = _ => ++asked;
        var send = rig.Speech.OnUtterance!;
        rig.Speech.OnUtterance = t => { delivered.Add(rig.Speech.DeliveredTarget); send(t); };
        await rig.Start();
        await rig.Say("otwórz pocztę");
        await rig.Listen(1);
        await rig.Say("napisz list");
        await rig.Listen(1);
        Assert.Equal([1, 2], delivered);
        Assert.Null(rig.Speech.DeliveredTarget);
    });

    [Fact]
    public void AYesIsSureOnlyInTheUsersVoice() => On(async rig =>
    {
        bool sure = false;
        rig.Speech.IsOwner = (_, check) => Task.FromResult(check != VoiceCheck.Approval || sure);
        var delivered = new List<(string, bool)>();
        rig.Speech.OnUtterance = t => delivered.Add((t, rig.Speech.DeliveredSureYes));
        await rig.Start();
        await rig.Say("tak");
        await rig.Listen(2);
        sure = true;
        await rig.Say("tak");
        await rig.Listen(2);
        await rig.Say("napisz list");
        await rig.Listen(2);
        Assert.Equal([("tak", false), ("tak", true), ("napisz list", false)], delivered);
        Assert.False(rig.Speech.DeliveredSureYes);
    });

    [Fact]
    public void AnUnpluggedMicrophoneIsReplacedAndNothingSaidIsLost() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("otwórz pocztę");
        rig.Microphone.Break();
        await Ui.Settle();
        Assert.Equal(2, rig.Microphones.Count);
        Assert.True(rig.Microphones[0].IsClosed);
        await rig.Say("napisz list");
        await rig.Listen(2);
        Assert.Equal(["otwórz pocztę napisz list"], rig.Texts);
    });

    [Fact]
    public void AMicrophoneThatStaysGoneEndsTheConversationWithTheReason() => On(async rig =>
    {
        await rig.Start();
        rig.OpenFails = new SpeechException(SpeechProblem.NoInputDevice);
        rig.Microphone.Break();
        await rig.Run(2);
        Assert.False(rig.Speech.IsListening);
        Assert.Equal([L10n.Tr("speech.error.no_input")], rig.Errors);
    });

    [Fact]
    public void MutingEndsTheConversationAndWhatIsBeingSaidIsNotSent() => On(async rig =>
    {
        await rig.Start();
        await rig.Say("napisz list");
        rig.Settings.MicrophoneMuted = true;
        await rig.Run(5);
        Assert.Equal((false, 0), (rig.Speech.IsListening, rig.OpenInputs));
        Assert.Empty(rig.Texts);
        Assert.Empty(rig.Errors);
    });

    [Fact]
    public void AnotherInputInSettingsIsUsedAtOnce() => On(async rig =>
    {
        await rig.Start();
        rig.Settings.VoiceInputDeviceId = "other";
        await Ui.Settle();
        Assert.Equal(2, rig.Microphones.Count);
        Assert.Equal(1, rig.OpenInputs);
        Assert.True(rig.Speech.IsListening);
    });

    [Fact]
    public void LockingTheSessionStopsListeningAndDropsWhatWasSaid()
    {
        Ui.Run(async () =>
        {
            var source = new FakeAway();
            using var away = new AwayObserver(source);
            var rig = new Rig(away: away);
            await rig.Start();
            await rig.Say("pokaż notatki");
            source.Leave();
            Assert.False(rig.Speech.IsListening);
            await rig.Run(3);
            Assert.Empty(rig.Texts);
            Assert.Equal(0, rig.OpenInputs);
        });
    }

    [Fact]
    public void AConversationDoesNotHearAReplyReadAloud()
    {
        Ui.Run(async () =>
        {
            var sound = new FakeSound();
            double now = 0;
            using var speaker = new ReplySpeaker(new AppSettings(null) { SpeakReplies = true }, sound, _ => Task.FromResult<byte[]?>([1]), () => now);
            var rig = new Rig(speaker: speaker, realLive: true);
            await rig.Start();
            speaker.Speak("Done, the notes are open.");
            await Ui.Settle();
            await rig.Say("done the notes are open");
            sound.Finish();
            await Ui.Settle();
            now = 1;
            await rig.Listen(2);
            Assert.Empty(rig.Decoded);
            await rig.Say("dziękuję");
            await rig.Listen(1);
            Assert.Equal(["dziękuję"], rig.Texts);
        });
    }
}

/// <summary>The real live words, re-decoding the utterance with the stand-in model.</summary>
public class LiveWordsTests
{
    [Fact]
    public void WordsAppearWhileTheUserStillSpeaks() => Ui.Run(async () =>
    {
        var rig = new Rig(realLive: true);
        await rig.Start();
        await rig.Say("otwórz pocztę i napisz do sama");
        Assert.Empty(rig.Texts);
        var shown = rig.Partials.ToList();
        Assert.True(shown.Count >= 3, string.Join(" | ", shown));
        for (int i = 1; i < shown.Count; i++) Assert.StartsWith(shown[i - 1], shown[i]);
        await rig.Listen(2);
        Assert.Equal(["otwórz pocztę i napisz do sama"], rig.Texts);
        Assert.Equal("", rig.Partials[^1]);
    });

    [Fact]
    public void NothingIsDecodedInAQuietRoomAndNeverTwoAtOnce() => Ui.Run(async () =>
    {
        var rig = new Rig(VoiceCommitMode.Fixed, realLive: true);
        int running = 0, most = 0;
        await rig.Load();
        rig.ModelReply = async _ => { most = Math.Max(most, ++running); await rig.Clock.Sleep(0.5); running--; return "tekst"; };
        await rig.Start(load: false);
        await rig.Listen(5);
        Assert.Empty(rig.Decoded);
        await rig.Say("jeden dwa trzy cztery pięć sześć");
        await rig.Listen(4);
        Assert.Equal(1, most);
        Assert.Equal(["tekst"], rig.Texts);
        int count = rig.Decoded.Count;
        await rig.Listen(5);
        Assert.Equal(count, rig.Decoded.Count);
    });

    [Fact]
    public void FixedModeWorksWithRealLiveWords() => Ui.Run(async () =>
    {
        var rig = new Rig(VoiceCommitMode.Fixed, 0.7, realLive: true);
        await rig.Start();
        await rig.Say("pokaż notatki");
        await rig.Listen(1.7);
        await rig.Say("otwórz pocztę");
        await rig.Listen(3);
        Assert.Equal(["pokaż notatki", "otwórz pocztę"], rig.Texts);
        Assert.InRange(rig.Sent[^1].At - rig.SpeechEnd, 0.7, 1.5);
    });

    [Fact]
    public void LongSpeechIsFixedPieceByPieceSoDecodesStayShort() => Ui.Run(async () =>
    {
        var rig = new Rig(VoiceCommitMode.Fixed, 3, realLive: true);
        await rig.Start(SpeechListeningMode.PushToTalk);
        for (int i = 0; i < 6; i++) { await rig.Say($"a{i} b{i} c{i} d{i} e{i} f{i} g{i} h{i}"); await rig.Listen(0.6); }
        Assert.Equal("a0 b0 c0", string.Join(' ', rig.Partials[^1].Split(' ').Take(3)));
        Assert.Equal(48, rig.Partials[^1].Split(' ').Length);
        Assert.True(rig.DecodedLengths.Max() < 14 * 16_000, $"{rig.DecodedLengths.Max() / 16_000.0} s");
    });

    [Fact]
    public void AWordTwoDecodesAgreedOnDoesNotFlicker()
    {
        var words = new StableWords();
        Assert.Equal("otwórz", words.Add("otwórz"));
        Assert.Equal("Otwórz pocztę", words.Add("Otwórz pocztę"));
        Assert.Equal("Otwórz pocztę i", words.Add("Otwórz pocztę i"));
        Assert.Equal("Otwórz pocztę ja", words.Add("Odtwórz poczta ja")); // One dissenter changes nothing...
        Assert.Equal("Odtwórz poczta jak", words.Add("Odtwórz poczta jak")); // ...two in a row do.
    }
}
