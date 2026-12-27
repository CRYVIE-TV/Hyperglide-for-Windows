using NAudio.Wave;
namespace Hyperglide.Voice.Tests;

internal sealed class FakeAway : IAwaySource { public event Action? Left, Returned; public void Leave() => Left?.Invoke(); public void Return() => Returned?.Invoke(); public void Dispose() { } }
internal sealed class FakeSound : ISoundOutput
{
    public readonly List<byte[]> Played = [];
    public int Cancelled;
    private TaskCompletionSource? current;
    public Task PlayAsync(byte[] wav, CancellationToken cancel)
    {
        Played.Add(wav);
        var mine = current = new();
        cancel.Register(() => { Cancelled++; mine.TrySetResult(); });
        return mine.Task;
    }
    public void Finish() => current?.TrySetResult();
}

public class AudioTests
{
    private static readonly Random Random = new(7);
    private static float[] Noise(float level, int count) => [.. Enumerable.Range(0, count).Select(_ => level * 1.732f * (Random.NextSingle() * 2 - 1))];
    private static float[] Sine(double hz, int rate, double seconds, float amplitude = 0.5f) => [.. Enumerable.Range(0, (int)(rate * seconds)).Select(i => amplitude * (float)Math.Sin(2 * Math.PI * hz * i / rate))];
    private static double Rms(ReadOnlySpan<float> s) { double sum = 0; foreach (float v in s) sum += v * v; return Math.Sqrt(sum / Math.Max(1, s.Length)); }
    private static SpeechAudioSink Sink(UtteranceRecorder? recorder = null, Action<float>? level = null, Func<bool>? muted = null) => new(recorder, a => a(), () => 5, level, muted: muted);

    [Theory, InlineData(48_000), InlineData(44_100), InlineData(96_000), InlineData(8_000)]
    public void ResamplingKeepsPitchLoudnessAndStart(int rate)
    {
        var input = Sine(440, rate, 1);
        var resampler = new Resampler();
        var output = input.Chunk(rate / 37).SelectMany(c => resampler.Convert(c, 1, rate)).ToArray();
        Assert.InRange(output.Length, 15_900, 16_000);
        var expected = Sine(440, 16_000, 1);
        for (int i = 200; i < output.Length - 200; i++) Assert.Equal(expected[i], output[i], 0.01f);
        // In one piece or in many: the same samples.
        Assert.Equal(new Resampler().Convert(input, 1, rate)[..15_000], output[..15_000]);
    }

    [Fact]
    public void ResamplingRemovesWhatWouldFoldAndAveragesChannels()
    {
        Assert.True(Rms(new Resampler().Convert(Sine(12_000, 48_000, 0.5), 1, 48_000).AsSpan(200)) < 0.01);
        var stereo = Sine(440, 48_000, 0.5).SelectMany(s => (float[])[s, 0]).ToArray();
        Assert.Equal(0.25 / Math.Sqrt(2), Rms(new Resampler().Convert(stereo, 2, 48_000).AsSpan(200)), 0.01);
    }

    [Fact]
    public void EveryPcmFormatReadsTheSame()
    {
        Assert.Equal([0.5f, -1], Pcm.ToFloat([0, 0x40, 0, 0x80], new WaveFormat(48_000, 16, 1)));
        Assert.Equal([0.5f, -1], Pcm.ToFloat([0, 0, 0x40, 0, 0, 0x80], new WaveFormat(48_000, 24, 1)));
        Assert.Equal([0.5f, -1], Pcm.ToFloat([0, 0, 0, 0x40, 0, 0, 0, 0x80], new WaveFormat(48_000, 32, 1)));
        Assert.Equal([0.25f], Pcm.ToFloat(BitConverter.GetBytes(0.25f), WaveFormat.CreateIeeeFloatWaveFormat(48_000, 1)));
        Assert.Equal([0.25f], Pcm.ToFloat(BitConverter.GetBytes(0.25f), new WaveFormatExtensible(48_000, 32, 1)));
    }

    [Theory, InlineData(2205, 22_050), InlineData(4800, 48_000), InlineData(4410, 44_100), InlineData(4801, 48_000), InlineData(1024, 48_000)]
    public void SteadyNoiseIsNoVoiceAndSilenceIsCountedInAudio(int frames, int rate)
    {
        var sink = Sink(); // Its clock stands still.
        for (int i = 0; i < 60; i++) sink.Consume(Noise(0.02f, frames), 1, rate);
        Assert.Equal(0, sink.Activity.VoicedWindows);
        Assert.Equal(double.PositiveInfinity, sink.Activity.Silence);
        for (int i = 0; i < 6; i++) sink.Consume(Noise(0.3f, frames), 1, rate);
        Assert.Equal(0, sink.Activity.Silence);
        for (int i = 0; i < 60; i++) sink.Consume(Noise(0.02f, frames), 1, rate);
        Assert.Equal(60.0 * frames / rate, sink.Activity.Silence, 0.004);
    }

    [Fact]
    public void AClickIsNoSpeechAndAVoiceIs()
    {
        var sink = Sink();
        sink.Consume(Noise(0.001f, 4800), 1, 16_000);
        sink.Consume(Noise(0.3f, 800), 1, 16_000);
        sink.Consume(Noise(0.001f, 1600), 1, 16_000);
        Assert.False(sink.HasMeaningfulSpeech);
        sink.Consume(Noise(0.3f, 1600), 1, 16_000);
        Assert.True(sink.HasMeaningfulSpeech);
    }

    [Fact]
    public void AVoiceOnTheSecondChannelIsHeard()
    {
        var sink = Sink();
        sink.Consume(new float[9600], 2, 48_000);
        sink.Consume([.. Noise(0.3f, 9600).SelectMany(s => (float[])[0, s])], 2, 48_000);
        Assert.True(sink.HasMeaningfulSpeech);
    }

    [Fact]
    public void ClosingWaitsForTheBufferInProgressAndNothingFollows()
    {
        using var entered = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        var recorder = new UtteranceRecorder();
        var sink = new SpeechAudioSink(recorder, a => a(), () => { entered.Set(); gate.Wait(5000); return 0; });
        var consume = Task.Run(() => { sink.Consume(new float[1600], 1, 16_000); sink.Consume(Noise(0.3f, 1600), 1, 16_000); });
        Assert.True(entered.Wait(5000));
        var close = Task.Run(sink.Close);
        Assert.False(close.Wait(100));
        gate.Set();
        Assert.True(Task.WaitAll([close, consume], 5000));
        double recorded = recorder.UtteranceSeconds;
        sink.Consume(new float[1600], 1, 16_000);
        Assert.Equal(recorded, recorder.UtteranceSeconds);
    }

    [Fact]
    public void AMutedSinkRecordsSilence()
    {
        var recorder = new UtteranceRecorder();
        float level = 0;
        Sink(recorder, l => level = l, () => true).Consume(Noise(0.5f, 16_000), 1, 16_000);
        Assert.Equal(0, level);
        Assert.All(recorder.TakeUtterance()!, s => Assert.Equal(0, s));
    }

    private static void Feed(UtteranceRecorder r, double seconds, bool voiced)
    {
        for (int i = 0; i < Math.Round(seconds * 10); i++) r.Record(voiced ? Sine(440, 48_000, 0.1) : new float[4800], 1, 48_000, voiced ? 0 : null);
    }

    [Fact]
    public void AnUtteranceStartsTwoSecondsBeforeTheFirstVoice()
    {
        var r = new UtteranceRecorder();
        Feed(r, 3, false); Feed(r, 1, true); Feed(r, 0.5, false);
        var audio = r.TakeUtterance()!;
        Assert.InRange(audio.Length, 3.5 * 16_000 - 300, 3.5 * 16_000 + 300);
        Assert.True(Rms(audio.AsSpan(0, 31_000)) < 0.001);
        Assert.True(Rms(audio.AsSpan(33_000, 14_000)) > 0.2);
    }

    [Fact]
    public void TheNextUtteranceStartsAtTheCommit()
    {
        var r = new UtteranceRecorder();
        Feed(r, 1, true);
        Assert.NotNull(r.TakeUtterance());
        Feed(r, 0.5, true);
        Assert.InRange(r.TakeUtterance()!.Length, 7700, 8300);
        Feed(r, 36, true);
        Assert.Null(r.TakeUtterance()); // Longer than the model's window.
        Feed(r, 1, true);
        Assert.NotNull(r.TakeUtterance());
    }

    [Fact]
    public void AVoiceAfterTheEarlyReadingBelongsToTheNextUtterance()
    {
        var r = new UtteranceRecorder();
        void Record(double seconds, bool voiced) { for (int i = 0; i < Math.Round(seconds * 10); i++) r.Record(voiced ? Noise(0.3f, 1600) : new float[1600], 1, 16_000, voiced ? 0 : null); }
        Record(1, true); Record(0.3, false);
        Assert.Equal(20_800, r.PeekUtterance()!.Length);
        Assert.Equal(20_800, r.PeekUtterance()!.Length);
        Record(0.3, false); Record(0.2, true);
        r.EndUtteranceAtPeek();
        Record(0.5, true);
        var next = r.TakeUtterance()!;
        Assert.Equal(16_000, next.Length);
        Assert.All(next[..4800], s => Assert.Equal(0, s));
    }

    [Fact]
    public void ErasingForgetsEverythingAndLateBuffersOfTheOldRecording()
    {
        var r = new UtteranceRecorder();
        int old = r.Recording;
        Feed(r, 1, true);
        r.Erase();
        Assert.True(r.IsErased);
        r.Record(Noise(0.3f, 1600), 1, 16_000, 0, old);
        Assert.True(r.IsErased);
    }

    [Theory, InlineData(VoiceCue.Start), InlineData(VoiceCue.End)]
    public void CuesAreShortQuietAndWithoutClicks(VoiceCue cue)
    {
        var s = VoiceCues.Samples(cue);
        Assert.InRange(s.Length / 48.0, 80, 140);
        Assert.True(Math.Abs(s[0]) < 0.0005 && Math.Abs(s[^1]) < 0.0005);
        double middle = Rms(s.AsSpan(s.Length / 4, s.Length / 2));
        Assert.True(middle > 0.02 && Rms(s.AsSpan(0, 192)) < middle * 0.35 && Rms(s.AsSpan(s.Length - 384)) < middle * 0.35);
        Assert.True(s.Zip(s.Skip(1), (a, b) => Math.Abs(a - b)).Max() < 0.03);
        Assert.True(s.Max(Math.Abs) <= 0.25);
        double Hz(double from, double to)
        {
            var part = s[(int)(s.Length * from)..(int)(s.Length * to)];
            return Enumerable.Range(1, part.Length - 1).Count(i => part[i - 1] <= 0 && part[i] > 0) / (part.Length / 48_000.0);
        }
        double change = Hz(0.5, 0.85) - Hz(0.08, 0.38);
        Assert.True(cue == VoiceCue.Start ? change > 150 : change < -120);
    }

    [Fact]
    public void CuesPlayThroughTheOutputAndANewOneCutsTheLast()
    {
        var sound = new FakeSound();
        var cues = new VoiceCues(sound);
        cues.Play(VoiceCue.Start);
        cues.Play(VoiceCue.End);
        cues.Stop();
        cues.Stop();
        Assert.Equal([VoiceCues.Wav(VoiceCue.Start), VoiceCues.Wav(VoiceCue.End)], sound.Played);
        Assert.Equal(2, sound.Cancelled);
    }

    [Fact]
    public void WavHeaderAndLimits()
    {
        var wav = WavFile.Encode((ReadOnlySpan<float>)[-2, -1, 0, 1, 2, float.NaN, float.PositiveInfinity], 48_000);
        Assert.Equal(44 + 14, wav.Length);
        Assert.Equal("RIFF"u8.ToArray(), wav[..4]);
        Assert.Equal("WAVEfmt "u8.ToArray(), wav[8..16]);
        using var reader = new WaveFileReader(new MemoryStream(wav));
        Assert.Equal((48_000, 16, 1), (reader.WaveFormat.SampleRate, reader.WaveFormat.BitsPerSample, reader.WaveFormat.Channels));
        Assert.Equal([-32767, -32767, 0, 32767, 32767, 0, 0], Enumerable.Range(0, 7).Select(i => (int)BitConverter.ToInt16(wav, 44 + i * 2)));
    }

    [Fact]
    public void LeavingIsReportedAndNothingAfterItWasDisposed()
    {
        var source = new FakeAway();
        var away = new AwayObserver(source);
        int count = 0;
        away.Away += () => count++;
        source.Leave();
        source.Leave();
        Assert.Equal(2, count);
        away.Dispose();
        source.Leave();
        Assert.Equal(2, count);
        Assert.True(WindowsAwaySource.Leaves(Microsoft.Win32.SessionSwitchReason.SessionLock));
        Assert.True(WindowsAwaySource.Leaves(Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect));
        Assert.False(WindowsAwaySource.Leaves(Microsoft.Win32.SessionSwitchReason.SessionUnlock));
        Assert.True(WindowsAwaySource.IsDisplayOff(4, 0));
        Assert.False(WindowsAwaySource.IsDisplayOff(4, 2));
    }

    [Fact]
    public async Task RepliesAreReadOnlyWhenTurnedOnAndTurningOffSilences()
    {
        var settings = new AppSettings(null) { SpeakReplies = false, VoiceLocale = "pl-PL" };
        var sound = new FakeSound();
        var asked = new List<string>();
        double now = 10;
        using var speaker = new ReplySpeaker(settings, sound, t => { asked.Add(t); return Task.FromResult<byte[]?>([1]); }, () => now);
        speaker.Speak("Gotowe");
        Assert.Empty(asked);
        settings.SpeakReplies = true;
        speaker.Speak(" The file is open. ");
        speaker.Speak("Otwarto plik i zapisano.");
        Assert.Equal(["The file is open.", "The answer is on your screen, sir."], asked); // Polish is never read, only that it is there.
        Assert.Equal(1, sound.Cancelled);
        Assert.True(speaker.IsSpeaking);
        settings.SpeakReplies = false;
        Assert.Equal(2, sound.Cancelled);
        Assert.True(speaker.IsSpeaking); // The room's echo.
        now = 10.5;
        Assert.False(speaker.IsSpeaking);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task JarvisFinishesOneReplyBeforeTheNextAndStopDropsTheRest()
    {
        var settings = new AppSettings(null) { SpeakReplies = true, JarvisMode = true, VoiceLocale = "pl-PL" };
        var sound = new FakeSound();
        var asked = new List<string>();
        double now = 10;
        using var speaker = new ReplySpeaker(settings, sound, t => { asked.Add(t); return Task.FromResult<byte[]?>([(byte)asked.Count]); }, () => now);
        async Task Heard(int count) { for (int i = 0; i < 200 && sound.Played.Count < count; i++) await Task.Delay(5); Assert.Equal(count, sound.Played.Count); }
        speaker.Speak("I have opened Notepad, as you asked. Is there anything else you wish, sir?");
        Assert.Equal(2, asked.Count); // The second sentence is made while the first is heard.
        speaker.Speak("The meeting starts at three, sir.");
        Assert.Equal(0, sound.Cancelled);
        await Heard(1); sound.Finish();
        await Heard(2); sound.Finish();
        await Heard(3);
        Assert.Equal("The meeting starts at three, sir.", asked[2]);
        speaker.Speak("Nobody is going to hear this, sir.");
        speaker.Stop();
        now = 11;
        Assert.False(speaker.IsSpeaking);
        await Task.Delay(30);
        Assert.Equal(3, sound.Played.Count);
        Assert.True(sound.Cancelled > 0);
        speaker.Speak("But this one is heard, sir.");
        await Heard(4); sound.Finish();
        for (int i = 0; i < 200 && speaker.IsSpeaking; i++) { now++; await Task.Delay(5); }
        Assert.False(speaker.IsSpeaking);
    }

    [Fact]
    public async Task APieceWithoutAVoiceDoesNotSilenceTheOthers()
    {
        var sound = new FakeSound();
        using var speaker = new ReplySpeaker(new AppSettings(null) { SpeakReplies = true, JarvisMode = true }, sound,
            t => t.StartsWith("The first") ? throw new InvalidOperationException() : Task.FromResult<byte[]?>([1]), () => 0);
        speaker.Speak("The first sentence has no voice. The second one has it.");
        for (int i = 0; i < 200 && sound.Played.Count == 0; i++) await Task.Delay(5);
        Assert.Single(sound.Played);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task WithoutHisVoiceNothingIsHeardAndTheAppIsTold(bool jarvis)
    {
        var sound = new FakeSound();
        using var speaker = new ReplySpeaker(new AppSettings(null) { SpeakReplies = true, JarvisMode = jarvis }, sound, _ => Task.FromResult<byte[]?>(null), () => 0);
        int told = 0;
        speaker.Unvoiced += () => told++;
        speaker.Speak("The file is open, sir.");
        for (int i = 0; i < 200 && told == 0; i++) await Task.Delay(5);
        Assert.Equal((1, 0), (told, sound.Played.Count));
    }

    [Fact]
    public void NoOtherVoiceIsPartOfTheProgram() =>
        Assert.DoesNotContain(typeof(ReplySpeaker).Assembly.GetReferencedAssemblies(), a => a.Name == "System.Speech");

    [Theory]
    [InlineData("**Gotowe**, proszę pana! 🎉 Plik `raport.pdf` jest otwarty.", "Gotowe , proszę pana! Plik raport.pdf jest otwarty.")]
    [InlineData("Dobrze, proszę pana. Spotkanie jest o 15:30, np. w sali 4.", "Dobrze, proszę pana. Spotkanie jest o 15:30, np. w sali 4.")]
    [InlineData("Otworzyłem stronę https://www.example.com/a/b?c=1 dla pana.", "Otworzyłem stronę example.com dla pana.")]
    [InlineData("Pierwszy krok to menu Plik\nDrugi krok to polecenie Zapisz", "Pierwszy krok to menu Plik.|Drugi krok to polecenie Zapisz.")]
    [InlineData("Outside it is 21°C today, sir. I suggest you take sunglasses.", "Outside it is 21 degrees today, sir.|I suggest you take sunglasses.")]
    [InlineData("Proszę otworzyć menu Plik i wybrać Zapisz, proszę pana, albo po prostu nacisnąć Control i S, ponieważ plik nie ma jeszcze tytułu, więc Notatnik poprosi o nazwę.",
        "Proszę otworzyć menu Plik i wybrać Zapisz, proszę pana, albo po prostu nacisnąć Control i S, ponieważ plik nie ma jeszcze tytułu,|więc Notatnik poprosi o nazwę.")]
    [InlineData(" 🎉 ** ", "")]
    public void ARepliesTextIsMadeForTheEar(string text, string expected) => Assert.Equal(expected, string.Join('|', SpokenText.Pieces(text)));

    [Theory]
    [InlineData("Canberra, sir.", true), InlineData("I have opened Ania Wiśniewska's mail, sir.", true), InlineData("Gotowe, proszę pana.", false), InlineData("Gotowe.", false), InlineData("Otwarto plik.", false), InlineData("Ania Wiśniewska, sir.", true), InlineData("Nie udało się otworzyć pliku.", false)]
    public void JarvisReadsEnglishAlsoWithPolishNames(string text, bool reads) => Assert.Equal(reads, JarvisVoice.CanRead(text));

    [Theory]
    [InlineData("The meeting is at 15:30, or 3:00, or 9:05.", "The meeting is at fifteen thirty, or three o'clock, or nine oh five.")]
    [InlineData("In 2026 it cost £1,250 or 45% of 3.14.", "In twenty twenty-six it cost one thousand two hundred and fifty pounds or forty five percent of three point one four .")]
    [InlineData("report.pdf is the 21st of 305 files", "report dot pdf is the twenty first of three hundred and five files")]
    public void NumbersAreSpelled(string text, string expected) => Assert.Equal(expected.Replace("twenty-six", "twenty six"), System.Text.RegularExpressions.Regex.Replace(EnglishNumbers.Spell(text), " +", " ").Trim());

    [Theory]
    [InlineData("systems", "sˈɪstɪmz"), InlineData("opened", "ˈQpᵊnd"), InlineData("boxes", "bˈɒksɪz"), InlineData("moving", "mˈuːvɪŋ"), InlineData("tried", "tɹˈId"), InlineData("stopped", "stˈɒpt")]
    [InlineData("the edge", "ði ˈɛʤ"), InlineData("the system, sir.", "ðə sˈɪstɪm, sˌɜː."), InlineData("PDF", "pˈiːdˈiːˈɛf"), InlineData("Kowalski", "kɒvˈalskiː"), InlineData("openEdge", "ˈQpᵊnˈɛʤ"), InlineData("sir's", "sˌɜːz")]
    public void WordsMissingFromTheListAreStillPronounced(string text, string expected) =>
        Assert.Equal(expected, new EnglishPhonemes(["system s ˈ ɪ s t ɪ m", "open ˈ Q p ᵊ n", "box b ˈ ɒ k s", "move m ˈ u ː v", "try t ɹ ˈ I", "stop s t ˈ ɒ p", "the ð ə", "edge ˈ ɛ ʤ", "sir s ˌ ɜ ː"]).Of(text));

    [Fact]
    public void TheEffectKeepsTheVoiceWithinRangeAndSilenceSilent()
    {
        var voice = Enumerable.Range(0, 24000).Select(i => MathF.Sin(i * 0.05f)).ToArray();
        var heard = JarvisSound.Apply(voice, 24000);
        Assert.True(heard.Length > voice.Length);
        Assert.All(heard, v => Assert.InRange(v, -0.95f, 0.95f));
        Assert.All(JarvisSound.Apply(new float[2400], 24000), v => Assert.Equal(0, v));
    }

    [Fact]
    public async Task WithoutItsFilesTheJarvisVoiceIsSilent()
    {
        var root = Path.Combine(Path.GetTempPath(), "hyperglide-jarvis-" + Guid.NewGuid().ToString("N"));
        using var jarvis = new JarvisVoice(new AppSettings(null) { JarvisMode = true }, root);
        Assert.Equal(VoiceModelPhase.NotInstalled, jarvis.State.Phase);
        Assert.Null(await jarvis.SynthesizeAsync("Good evening."));
    }

    [Fact]
    public void MutedInTheMiddleTheMicrophoneCheckEndsAtOnce() => Ui.Run(async () =>
    {
        var clock = new Clock();
        var settings = new AppSettings(null) { VoiceLocale = "pl-PL" };
        int read = 0;
        var store = new VoiceModelStore(settings, new() { IsInstalled = _ => true, Loader = (_, _) => Task.FromResult<IVoiceEngine>(new FakeEngine(_ => { read++; return Task.FromResult("words"); })) });
        FakeMicrophone? microphone = null;
        var check = new MicrophoneCheck(settings, store, () => false, new() { OpenMicrophone = (_, sink, _) => microphone = new(sink), MicrophoneAllowed = () => true, MicrophoneQueue = new FakeQueue(), Now = () => clock.Now, Sleep = clock.Sleep });
        var run = check.RunAsync(TimeSpan.FromSeconds(6), _ => { }, default);
        await Ui.Settle();
        microphone!.Feed(Sine(300, 16_000, 1, 0.4f));
        settings.MicrophoneMuted = true; // No time goes by.
        Assert.Equal(SpeechProblem.MicrophoneMuted, (await Assert.ThrowsAsync<SpeechException>(() => run)).Problem);
        Assert.True(microphone.IsClosed);
        Assert.False(check.IsRunning);
        Assert.Equal(0, read);
    });

    [Fact]
    public void TheMicrophoneCheckReturnsTheWordsAndClosesTheInput() => Ui.Run(async () =>
    {
        var clock = new Clock();
        var settings = new AppSettings(null) { VoiceLocale = "pl-PL" };
        var store = new VoiceModelStore(settings, new() { IsInstalled = _ => true, Loader = (_, _) => Task.FromResult<IVoiceEngine>(new FakeEngine(_ => Task.FromResult(" ustaw poziom "))) });
        FakeMicrophone? microphone = null;
        bool busy = false;
        var check = new MicrophoneCheck(settings, store, () => busy, new() { OpenMicrophone = (_, sink, _) => microphone = new(sink), MicrophoneAllowed = () => true, MicrophoneQueue = new FakeQueue(), Now = () => clock.Now, Sleep = clock.Sleep });
        var levels = new List<float>();
        async Task<string?> Run(float amplitude)
        {
            var run = check.RunAsync(TimeSpan.FromSeconds(6), levels.Add, default);
            await Ui.Settle();
            Assert.True(check.IsRunning); // What is said now is no instruction.
            microphone!.Feed(new float[4800]);
            microphone.Feed(Sine(300, 16_000, 1, amplitude));
            await Ui.Settle();
            clock.MoveTo(clock.Now + 6);
            var text = await run;
            Assert.False(check.IsRunning);
            return text;
        }
        Assert.Equal("ustaw poziom", await Run(0.4f));
        Assert.True(levels.Max() > 0.5f);
        Assert.True(microphone!.IsClosed);
        Assert.Null(await Run(0));

        using var cancel = new CancellationTokenSource();
        var cancelled = check.RunAsync(TimeSpan.FromSeconds(6), _ => { }, cancel.Token);
        await Ui.Settle();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.True(microphone.IsClosed);
        busy = true;
        await Assert.ThrowsAsync<SpeechException>(() => check.RunAsync(TimeSpan.FromSeconds(6), _ => { }, default));
    });
}
