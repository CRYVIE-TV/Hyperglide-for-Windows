using Hyperglide.Core;
namespace Hyperglide.Voice.Tests;

public class WakeWordTests
{
    [Theory]
    [InlineData("Jarvis, otwórz notatnik.", "Otwórz notatnik.")]
    [InlineData("Hej Jarvis, włącz muzykę.", "Włącz muzykę.")]
    [InlineData("Jarvis.", "")]
    [InlineData("Dżarwis!", "")]
    [InlineData("Żarwis.", "")]
    [InlineData("Zarwiesz noc", null)]
    [InlineData("Javis.", "")]
    [InlineData("Jar vice.", "")]
    [InlineData("Jovis, open notepad", "Open notepad")]
    [InlineData("Darwis, otwórz.", "Otwórz.")]
    [InlineData("Jarvis - 5 minut", "5 minut")]
    [InlineData("Hey Jarvis, otwórz notatnik.", "Otwórz notatnik.")]
    [InlineData("Okay, Jarvis!", "")]
    [InlineData("Kej Jarvis, włącz muzykę.", "Włącz muzykę.")]
    [InlineData("Jar of this.", "")]
    [InlineData("Out of this world", null)]
    [InlineData("Wczoraj oglądałem film o Jarvisie", null)]
    [InlineData("Jutro jedziemy na jarmark", null)]
    [InlineData("Ten serwis jest dobry", null)]
    [InlineData("Java is a programming language.", null)]
    [InlineData("Davis is here", null)]
    [InlineData("Jobs, jobs", null)]
    [InlineData("Jowisz to planeta", null)]
    [InlineData("Jakiś film", null)]
    [InlineData("Jarosław przyszedł", null)]
    [InlineData("Jeżeli chcesz", null)]
    [InlineData("", null)]
    public void TheNameOpensASentence(string heard, string? rest) => Assert.Equal(rest, WakeWord.After(heard, WakeSensitivity.Normal));

    [Theory]
    [InlineData("No to do jutra. Jarvis, która godzina?", "Która godzina?")]
    [InlineData("Serio? Jarvis!", "")]
    [InlineData("Mówię ci, że Jarvis śpi. Dobranoc.", null)]
    [InlineData("Oglądałem film i Jarvis był najlepszy", null)]
    [InlineData("No to do jutra.", null)]
    public void InATalkItMayOpenAnyOfTheSentences(string heard, string? rest) => Assert.Equal(rest, WakeWord.Called(heard, WakeSensitivity.Normal));

    [Fact]
    public void SensitivityMovesTheLine()
    {
        Assert.Null(WakeWord.After("Javis.", WakeSensitivity.Low));
        Assert.Equal("", WakeWord.After("Jarvis.", WakeSensitivity.Low));
        Assert.Equal("Jaka pogoda?", WakeWord.After("Słuchaj no Jarvis, jaka pogoda?", WakeSensitivity.High));
        Assert.Null(WakeWord.After("Mówię ci, że Jarvis śpi", WakeSensitivity.Normal));
        Assert.Null(WakeWord.After("Jutro jedziemy na jarmark i do serwisu", WakeSensitivity.High));
    }

    [Theory]
    [InlineData("Tak.", true)]
    [InlineData("Tak, potwierdzam.", true)]
    [InlineData("Jarvis, tak, zrób to.", true)]
    [InlineData("No dobra.", true)]
    [InlineData("Yes, sir.", true)]
    [InlineData("Go ahead, please", true)]
    [InlineData("Zgadzam się", true)]
    [InlineData("Nie.", false)]
    [InlineData("No.", false)]
    [InlineData("Nie zgadzam się", false)]
    [InlineData("Tak, albo nie", false)]
    [InlineData("Don't do it", false)]
    [InlineData("Anuluj", false)]
    [InlineData("Yeah.", false)] // So the model hears a short "nie".
    [InlineData("Ano lui.", false)]
    [InlineData("Allui.", false)]
    [InlineData("Tak samo jak wczoraj", null)]
    [InlineData("Wyślij to do Ani", null)]
    [InlineData("Dobrze, że jesteś", null)]
    [InlineData("Tak sobie myślę że może pójdziemy dzisiaj do kina", null)]
    [InlineData("", null)]
    public void OnlyAClearYesApproves(string said, bool? answer) => Assert.Equal(answer, SpokenAnswer.Of(said));

    [Fact]
    public void YeahNeverApproves() => Assert.Null(SpokenAnswer.Of("Yeah.", false));

    [Fact]
    public void StopIsStopAndNothingMore()
    {
        Assert.True(SpokenAnswer.IsFarewell("Dziękuję, to wszystko.") && SpokenAnswer.IsFarewell("That's all, thanks.") && SpokenAnswer.IsFarewell("That's all, thank you."));
        Assert.False(SpokenAnswer.IsFarewell("Thank you."));
        Assert.False(SpokenAnswer.IsFarewell("Dziękuję") || SpokenAnswer.IsFarewell("Koniec filmu"));
        Assert.True(SpokenAnswer.IsHush("Cicho!") && SpokenAnswer.IsHush("Chijo.") && SpokenAnswer.IsHush("Tijo.") && SpokenAnswer.IsHush("Ticho") && SpokenAnswer.IsHush("Shicho.") && SpokenAnswer.IsHush("Chico.") && SpokenAnswer.IsHush("Jarvis, wystarczy"));
        Assert.False(SpokenAnswer.IsHush("Stop.") || SpokenAnswer.IsHush("Ścisz muzykę"));
        Assert.True(SpokenAnswer.IsStop("Stop.") && SpokenAnswer.IsStop("Przestań") && SpokenAnswer.IsStop("Jarvis, przestań proszę"));
        Assert.True(SpokenAnswer.IsHalt("Zatrzymaj wszystko.") && SpokenAnswer.IsHalt("Dżarwis, stop everything!"));
        Assert.False(SpokenAnswer.IsHalt("Stop.") || SpokenAnswer.IsHalt("Zatrzymaj muzykę"));
        Assert.True(SpokenAnswer.IsStop("Stop, stop.") && SpokenAnswer.IsStop("Żarwis, przestań pisać") && SpokenAnswer.IsStop("Zatrzymaj zadanie."));
        Assert.False(OwnVoice.Is("wznów", "Stopped, sir. Say resume when you need me.")); // The user is heard over it,
        Assert.True(OwnVoice.Is("Resume.", "Stopped, sir. Say resume when you need me.")); // and he doesn't wake himself.
        Assert.False(SpokenAnswer.IsStop("Stop the music") || SpokenAnswer.IsStop("Anuluj spotkanie"));
    }
}

public class WakeListenerTests
{
    private sealed class Bench
    {
        public readonly FakeAway Away = new();
        public readonly FakeSound Sound = new();
        public readonly Rig Rig;
        public readonly WakeListener Wake;
        public readonly ReplySpeaker Speaker;
        public readonly List<string> Log = [];
        public bool Taken;
        public Bench()
        {
            Rig = new();
            Rig.Settings.SpeakReplies = true;
            var away = new AwayObserver(Away);
            Speaker = new(Rig.Settings, Sound, _ => Task.FromResult<byte[]?>([1]), () => Rig.Clock.Now);
            Wake = new(Rig.Settings, Rig.Store, Rig.Environment, Speaker, away)
            {
                IsMicrophoneTaken = () => Taken, OnCalled = () => Log.Add("called"), OnNameAlone = () => Log.Add("alone"), OnCommand = t => Log.Add("> " + t),
                OnGaveUp = () => Log.Add("gave up"), OnHalt = () => Log.Add("halt"), OnAnswer = a => Log.Add("answer " + (a?.ToString() ?? "?")), OnAwaitingAnswer = on => Log.Add(on ? "asks" : "asked"),
            };
            Ui.Own(Speaker); Ui.Own(away); Ui.Own(Wake);
        }
        public async Task Start()
        {
            Rig.Settings.WakeWord = true;
            await Open();
        }
        public async Task Open()
        {
            await Rig.Load();
            Wake.Start();
            await Ui.Until(() => Wake.IsOpen);
            await Rig.Room();
        }
    }
    private static void On(Func<Bench, Rig, Task> body) => Ui.Run(async () => { var b = new Bench(); await body(b, b.Rig); });

    [Fact]
    public void AModelThatDidNotLoadIsTriedAgain() => Ui.Run(async () =>
    {
        var clock = new Clock();
        var settings = new AppSettings(null) { VoiceLocale = "pl-PL", WakeWord = true };
        int tries = 0;
        var store = new VoiceModelStore(settings, new() { IsInstalled = _ => true, Delay = (t, _) => clock.Sleep(t.TotalSeconds),
            Loader = (_, _) => tries++ == 0 ? Task.FromException<IVoiceEngine>(new InvalidOperationException()) : Task.FromResult<IVoiceEngine>(new FakeEngine(_ => Task.FromResult(""))) });
        var wake = new WakeListener(settings, store, new SpeechEnvironment() { OpenMicrophone = (_, sink, _) => new FakeMicrophone(sink), MicrophoneAllowed = () => true, MicrophoneQueue = new FakeQueue(), Now = () => clock.Now, Sleep = clock.Sleep });
        Ui.Own(wake);
        wake.Start();
        await Ui.Until(() => store.State(settings.VoiceAccuracy).Phase == VoiceModelPhase.Failed);
        await Ui.Settle();
        Assert.Equal(1, tries);
        clock.MoveTo(clock.Now + 31);
        await Ui.Until(() => store.IsLoaded(settings.VoiceAccuracy));
        Assert.Equal(2, tries);
    });

    [Fact]
    public void AllowedAgainTheMicrophoneComesBack() => On(async (b, rig) =>
    {
        rig.MicrophoneAllowed = false;
        rig.Settings.WakeWord = true;
        await rig.Load();
        b.Wake.Start();
        await rig.Run(25);
        Assert.False(b.Wake.IsOpen);
        rig.MicrophoneAllowed = true;
        await rig.Run(11);
        await Ui.Until(() => b.Wake.IsOpen);
    });

    [Fact]
    public void MutedTheMicrophoneIsClosedAndNothingSaidIsHeard() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis otwórz");
        await rig.Listen(0.6);
        Assert.True(b.Wake.IsTakingCommand);
        rig.Settings.MicrophoneMuted = true;
        await rig.Run(10);
        Assert.Equal((false, 0, false), (b.Wake.IsOpen, rig.OpenInputs, b.Wake.IsConversing));
        Assert.DoesNotContain(b.Log, l => l.StartsWith('>'));
        Assert.Contains("gave up", b.Log);
        // Nothing opens it: neither a question nor another microphone.
        b.Wake.AwaitAnswer();
        rig.Settings.VoiceInputDeviceId = "other";
        await rig.Run(5);
        Assert.Equal((false, 0, false), (b.Wake.IsOpen, rig.OpenInputs, b.Wake.IsAwaitingAnswer));
        rig.Settings.MicrophoneMuted = false;
        await Ui.Until(() => b.Wake.IsOpen);
        await rig.Room();
        await rig.Say("Jarvis zapisz plik");
        await rig.Listen(3);
        Assert.Equal("> zapisz plik", b.Log.Last(l => l.StartsWith('>')), ignoreCase: true);
    });

    [Fact]
    public void MutedAtTheStartTheMicrophoneStaysClosed() => On(async (b, rig) =>
    {
        (rig.Settings.MicrophoneMuted, rig.Settings.WakeWord) = (true, true);
        await rig.Load();
        b.Wake.Start();
        await rig.Run(60);
        Assert.Empty(rig.Microphones);
    });

    [Fact]
    public void ACallGoesOnWhileTheMicrophoneHereIsMuted() => On(async (b, rig) =>
    {
        await b.Start();
        var call = new CallAudio(_ => Task.FromResult(true), () => { }, 8000, 8000);
        b.Wake.Call = call;
        await Ui.Until(() => b.Wake.IsOpen && b.Wake.IsConversing);
        rig.Settings.MicrophoneMuted = true;
        Assert.Equal((true, true, 0), (b.Wake.IsOpen, b.Wake.IsConversing, rig.OpenInputs));
        b.Wake.Call = null;
        await rig.Run(5);
        Assert.Equal((false, 0), (b.Wake.IsOpen, rig.OpenInputs));
    });

    // ---- On the phone

    [Fact]
    public void HeIsHeardAtTelephoneRateToo() => On(async (b, rig) =>
    {
        await b.Start();
        var call = new CallAudio(_ => Task.FromResult(true), () => { }, 8000, 8000);
        b.Wake.Call = call;
        await Ui.Until(() => b.Wake.IsOpen && b.Wake.IsConversing);
        (rig.Phone, rig.PhoneStep) = (call, 2);
        await rig.Say("otwórz notatnik");
        await rig.Listen(3);
        Assert.Contains("> otwórz notatnik", b.Log);
        await rig.Say("i zapisz plik");
        await rig.Listen(3);
        Assert.Contains("> i zapisz plik", b.Log);
        rig.Phone = null; b.Wake.Call = null;
    });

    [Fact]
    public void ThePhoneTakesThePlaceOfTheMicrophone() => On(async (b, rig) =>
    {
        b.Wake.IsOwner = (_, _) => Task.FromResult(false); // Another microphone: the voice print says nothing about it.
        var conversing = new List<bool>();
        b.Wake.OnConversing = conversing.Add;
        await b.Start();
        int before = rig.Microphones.Count;
        var sent = new List<int>(); bool hushed = false;
        var call = new CallAudio(s => { sent.Add(s.Length); return Task.FromResult(true); }, () => hushed = true);
        b.Wake.Call = call;
        await Ui.Until(() => b.Wake.IsOpen && b.Wake.IsConversing);
        Assert.True(rig.Microphones[^1].IsClosed);
        Assert.Equal(before, rig.Microphones.Count);
        b.Away.Leave(); // The display goes off at home.
        await Ui.Settle();
        Assert.True(b.Wake.IsOpen);
        rig.Phone = call;
        await rig.Say("otwórz notatnik"); // Without his name.
        await rig.Listen(3);
        Assert.Contains("> otwórz notatnik", b.Log);
        await rig.Listen(200);
        Assert.True(b.Wake.IsConversing); // Until they hang up.
        rig.Phone = null;
        b.Wake.Call = null;
        await Ui.Settle();
        Assert.False(b.Wake.IsConversing || b.Wake.IsOpen);
        b.Away.Return();
        await Ui.Until(() => b.Wake.IsOpen);
        Assert.Equal(before + 1, rig.Microphones.Count);
        Assert.Equal([true, false], conversing);

        var wav = WavFile.Encode(new short[12000], 24000); // Half a second.
        await call.PlayAsync(wav, default);
        Assert.Equal((24000, false), (sent.Sum(), hushed));
        using var cancel = new CancellationTokenSource(50);
        await call.PlayAsync(WavFile.Encode(new short[96000], 24000), cancel.Token);
        Assert.True(hushed && sent.Sum() < 24000 + 100000);
    });

    // ---- Whose voice

    [Fact]
    public void AnotherVoiceIsntObeyed() => On(async (b, rig) =>
    {
        bool owner = false;
        var asked = new List<VoiceCheck>();
        b.Wake.IsOwner = (_, check) => { asked.Add(check); return Task.FromResult(owner); };
        b.Wake.OnStranger = () => b.Log.Add("stranger");
        await b.Start();
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(3);
        Assert.Empty(b.Log);
        Assert.True(asked.Count is 1 or 2 && asked.All(c => c == VoiceCheck.Opening)); // Not again and again.
        owner = true;
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(3);
        Assert.Equal(["called", "> Otwórz notatnik"], b.Log);
        owner = false;
        await rig.Say("a co będzie jutro na obiad"); // Someone else, in an open conversation.
        await rig.Listen(3);
        Assert.Equal(2, b.Log.Count);
        Assert.True(b.Wake.IsConversing);
        await rig.Say("przestań"); // Anyone may.
        await rig.Listen(2);
        Assert.Equal("> przestań", b.Log[^1]);
    });

    [Fact]
    public void AVoiceFoundOutToBeAnothersAtTheEndIsTurnedAway() => On(async (b, rig) =>
    {
        b.Wake.IsOwner = (_, check) => Task.FromResult(check == VoiceCheck.Opening);
        b.Wake.OnStranger = () => b.Log.Add("stranger");
        await b.Start();
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(3);
        Assert.Equal(["called", "stranger", "gave up"], b.Log);
        Assert.False(b.Wake.IsTakingCommand || b.Wake.IsConversing);
    });

    [Fact]
    public void OnlyTheUserApprovesAndAnyoneRefuses() => On(async (b, rig) =>
    {
        b.Wake.IsOwner = (_, _) => Task.FromResult(false);
        await b.Start();
        b.Wake.AwaitAnswer();
        await rig.Listen(1);
        await rig.Say("tak potwierdzam");
        await rig.Listen(1.5);
        Assert.Equal(["asks", "answer ?"], b.Log);
        await rig.Say("jutro będzie padać"); // Not meant for him.
        await rig.Listen(1.5);
        Assert.Equal(2, b.Log.Count);
        await rig.Say("nie");
        await rig.Listen(1.5);
        Assert.Equal("answer False", b.Log[^1]);
        await rig.Say("zatrzymaj wszystko"); // Stops everything instead of being asked "yes or no".
        await rig.Listen(1.5);
        Assert.Equal("halt", b.Log[^1]);
    });

    [Fact]
    public void TheNameAndTheInstructionInOneGo() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(0.5);
        Assert.Equal(["called"], b.Log);
        await rig.Listen(2);
        Assert.Equal(["called", "> Otwórz notatnik"], b.Log);
        Assert.False(b.Wake.IsTakingCommand);
        b.Wake.EndConversation();
        await rig.Say("a to już nie do niego");
        await rig.Listen(2);
        Assert.Equal(2, b.Log.Count);
    });

    [Fact]
    public void PausesForThoughtDontEndAnExplanation() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis chcę żebyś otworzył przeglądarkę potem znalazł");
        await rig.Listen(2.6);
        Assert.True(b.Wake.IsTakingCommand);
        await rig.Say("ten film o którym mówiłem i");
        await rig.Listen(3.2); // "And …"
        Assert.True(b.Wake.IsTakingCommand);
        await rig.Say("puścił go");
        await rig.Listen(4);
        Assert.Equal(["called", "> Chcę żebyś otworzył przeglądarkę potem znalazł ten film o którym mówiłem i puścił go"], b.Log);
    });

    [Fact]
    public void AnExplanationMayTakeMinutes() => On(async (b, rig) =>
    {
        await b.Start();
        var said = Enumerable.Range(1, 48).Select(i => "słowo" + i).ToArray();
        await rig.Say("Jarvis");
        foreach (var word in said) { await rig.Say(word); await rig.Listen(word == "słowo1" ? 0.2 : 1.2); }
        Assert.True(b.Wake.IsTakingCommand); // After more than a minute.
        await rig.Listen(4);
        Assert.Equal(["called", "> " + "S" + string.Join(' ', said)[1..]], b.Log);
    });

    [Fact]
    public void AfterTheNameAloneHeWaitsForTheInstruction() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis");
        await rig.Listen(2);
        Assert.Equal(["called", "alone"], b.Log);
        await rig.Say("włącz muzykę");
        await rig.Listen(2);
        Assert.Equal(["called", "alone", "> włącz muzykę"], b.Log);
        await rig.Say("Jarvis");
        await rig.Listen(12);
        Assert.Equal(["called", "alone", "gave up"], b.Log.Skip(3));
    });

    [Fact]
    public void InOtherSpeechHisNameCallsNobody() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("jutro jedziemy razem na jarmark i potem do domu bo Jarvis śpi");
        await rig.Listen(3);
        Assert.Empty(b.Log);
        Assert.InRange(rig.Decoded.Count, 1, 3);
        await rig.Say("Jarvis stop");
        await rig.Listen(2);
        Assert.Equal(["called", "> Stop"], b.Log);
    });

    [Theory, InlineData(0.2), InlineData(0.3), InlineData(0.6), InlineData(2)]
    public void InTheMiddleOfATalkWithOthersHeIsCalled(double pause) => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("no i wczoraj graliśmy do drugiej w nocy");
        await rig.Listen(pause);
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(3);
        Assert.Equal(["called", "> Otwórz notatnik"], b.Log); // And nothing of the talk before.
    });

    [Fact]
    public void ALongTalkWithoutHisNameCallsNobody() => On(async (b, rig) =>
    {
        await b.Start();
        for (int i = 0; i < 6; i++)
        {
            await rig.Say("no i wczoraj graliśmy do drugiej w nocy");
            await rig.Listen(i % 2 == 0 ? 0.25 : 0.7);
            await rig.Say("a potem mówię że Jarvis śpi");
            await rig.Listen(0.25);
        }
        await rig.Listen(3);
        Assert.Empty(b.Log);
        Assert.False(b.Wake.IsTakingCommand || b.Wake.IsConversing);
    });

    [Fact]
    public void WhileOthersAreHeardSoftlyAllTheTimeHeIsCalled() => On(async (b, rig) =>
    {
        await b.Start();
        rig.Noise = 0.03f;
        await rig.Listen(4);
        await rig.Say("Jarvis otwórz notatnik");
        rig.Noise = 0.001f;
        await rig.Listen(3);
        Assert.Equal(["called", "> Otwórz notatnik"], b.Log);
    });

    [Theory, InlineData(""), InlineData("Jared is"), InlineData("która jest go")]
    public void ANameMisheardOnceIsReadAgain(string first) => On(async (b, rig) =>
    {
        await b.Start();
        int reads = 0;
        rig.ModelReply = _ => Task.FromResult(reads++ == 0 ? first : "Jarvis, otwórz notatnik.");
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(3);
        Assert.Equal(["called", "> Otwórz notatnik."], b.Log);
    });

    [Fact]
    public void HisNameInAnotherAlphabetCounts() => On(async (b, rig) =>
    {
        await b.Start();
        int reads = 0;
        rig.ModelReply = _ => Task.FromResult(reads++ % 2 == 0 ? "Джарвис." : ""); // Read again with more room, it is gone.
        await rig.Say("Jarvis");
        await rig.Listen(2);
        Assert.Equal(["called", "alone"], b.Log);
    });

    [Fact]
    public void MutedAgainAndAgainHeStillHearsHisNameAtOnce() => On(async (b, rig) =>
    {
        await b.Start();
        for (int i = 0; i < 12; i++)
        {
            rig.Settings.MicrophoneMuted = true;
            if (i % 3 == 0) await rig.Run(2);
            rig.Settings.MicrophoneMuted = false;
            await Ui.Until(() => b.Wake.IsOpen);
            Assert.Equal(1, rig.OpenInputs);
            b.Log.Clear();
            await rig.Say("Jarvis otwórz notatnik"); // Without a moment of the room before.
            await rig.Listen(3);
            Assert.Equal(["called", "> Otwórz notatnik"], b.Log);
        }
    });

    [Fact]
    public void ASoftMicrophoneIsEnough() => On(async (b, rig) =>
    {
        await b.Start();
        rig.ModelReply = _ => Task.FromResult("Jarvis.");
        await rig.Hear([.. Rig.Tone(0, 0.5).Select(v => v * 0.03f)]); // −44 dBFS: Windows' level at 30 %.
        await rig.Listen(1);
        Assert.Equal("called", b.Log[0]);
    });

    /// <summary>9 to 11 dB: a voice, but no sharp rise.</summary>
    [Theory, InlineData(0.004f), InlineData(0.005f)]
    public void AQuietVoiceInANoisyRoomIsEnough(float noise) => On(async (b, rig) =>
    {
        await b.Start();
        rig.Noise = noise;
        await rig.Listen(15); // Until it is only noise.
        rig.ModelReply = _ => Task.FromResult("Jarvis, otwórz notatnik.");
        await rig.Hear([.. Rig.Tone(1, 1.5).Select(v => v * 0.02f / 0.3f)]);
        await rig.Listen(4);
        Assert.Equal(["called", "> Otwórz notatnik."], b.Log);
    });

    [Fact]
    public void AQuietTalkInANoisyRoomCallsNobody() => On(async (b, rig) =>
    {
        await b.Start();
        rig.Noise = 0.005f;
        await rig.Listen(15);
        rig.DecodedLengths.Clear();
        rig.ModelReply = _ => Task.FromResult("a potem mówię, że Jarvis śpi");
        await rig.Hear([.. Rig.Tone(1, 6).Select(v => v * 0.02f / 0.3f)]);
        await rig.Listen(3);
        Assert.Empty(b.Log);
        Assert.InRange(rig.DecodedLengths.Count, 1, 3);
    });

    [Fact]
    public void APhraseBeginsAfterAPauseOrAboveTheOthers()
    {
        float[] Sound(double seconds, float level) => [.. Enumerable.Range(0, (int)(seconds * 16_000)).Select(i => i % 2 == 0 ? level : -level)];
        double[] At(params float[][] parts) => [.. PhraseStarts.In([.. parts.SelectMany(p => p)]).Select(p => p / 16_000.0)];
        Assert.Equal([0.95], At(Sound(1, 0.001f), Sound(1, 0.1f)), (a, e) => Math.Abs(a - e) < 0.01);
        Assert.Equal([0, 1.15], At(Sound(1, 0.1f), Sound(0.2, 0.001f), Sound(1, 0.1f)), (a, e) => Math.Abs(a - e) < 0.01);
        Assert.Equal([0, 0.95], At(Sound(1, 0.02f), Sound(1, 0.2f)), (a, e) => Math.Abs(a - e) < 0.01); // Over someone softer.
        Assert.Single(At(Sound(1, 0.1f), Sound(0.1, 0.001f), Sound(1, 0.1f))); // A consonant.
        Assert.Single(At(Sound(1, 0.1f), Sound(0.2, 0.04f), Sound(1, 0.1f))); // A softer syllable.
        Assert.Empty(At(Sound(2, 0.001f)));
    }

    [Fact]
    public void ItHearsNeitherHimselfNorWhatAnotherPartListensTo() => On(async (b, rig) =>
    {
        await b.Start();
        b.Speaker.Speak("Jarvis here.");
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Say("Jarvis here");
        await rig.Listen(1);
        Assert.True(b.Speaker.IsAudible);
        b.Speaker.Stop();
        await rig.Listen(2);
        rig.Decoded.Clear();
        b.Taken = true;
        await rig.Say("Jarvis otwórz pocztę");
        await rig.Listen(1);
        b.Taken = false;
        await rig.Listen(1);
        Assert.Empty(b.Log);
        Assert.Empty(rig.Decoded);
    });

    [Fact]
    public void AfterTheFirstInstructionTheyJustTalk() => On(async (b, rig) =>
    {
        bool busy = false;
        b.Wake.IsBusy = () => busy;
        b.Wake.OnConversing = on => b.Log.Add(on ? "open" : "closed");
        await b.Start();
        await rig.Say("Jarvis jaka pogoda");
        await rig.Listen(3);
        busy = true;
        await rig.Listen(60);
        busy = false;
        b.Speaker.Speak("Sunny, sir.");
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Listen(2);
        b.Speaker.Stop();
        await rig.Listen(25);
        await rig.Say("mhm");
        await rig.Listen(1);
        await rig.Say("a jutro w Krakowie");
        await rig.Listen(3);
        await rig.Say("yeah"); // "Nie".
        await rig.Listen(3);
        Assert.Equal(["called", "open", "> Jaka pogoda", "called", "> a jutro w Krakowie", "called", "> Nie."], b.Log);
        await rig.Listen(59);
        Assert.Equal("closed", b.Log[^1]);
        await rig.Say("to już do kogoś innego");
        await rig.Listen(3);
        Assert.Equal("closed", b.Log[^1]);
    });

    [Theory, InlineData("tak"), InlineData("jutro"), InlineData("nie")]
    public void OneWordIsEnoughInAConversation(string word) => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis włącz muzykę");
        await rig.Listen(5);
        await rig.Say(word);
        await rig.Listen(2);
        Assert.Equal("> " + word, b.Log[^1]);
    });

    [Fact]
    public void ANoiseBeforeTheReplyDoesntMakeHisWordsAnInstruction() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis jaka pogoda");
        await rig.Listen(3);
        int said = b.Log.Count;
        await rig.Say("hm");
        b.Speaker.Speak("Sunny and rather warm today, sir.");
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Say("Sunny and rather warm today sir");
        await rig.Listen(3);
        Assert.Equal(said, b.Log.Count);
        Assert.True(b.Speaker.IsAudible);
    });

    [Fact]
    public void SomethingReadAloudLaterOpensNothing() => On(async (b, rig) =>
    {
        bool busy = true;
        b.Wake.IsBusy = () => busy;
        await b.Start();
        await rig.Say("Jarvis posprzątaj pulpit");
        await rig.Listen(190);
        busy = false; // Stopped, without a word.
        await rig.Listen(5);
        b.Speaker.Speak("A reply to something typed.");
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Listen(1);
        Assert.False(b.Wake.IsConversing);
    });

    [Fact]
    public void MurmursDontKeepAConversationOpen() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis włącz muzykę");
        await rig.Listen(3);
        for (int i = 0; i < 4; i++) { await rig.Say("hmm"); await rig.Listen(18); }
        Assert.False(b.Wake.IsConversing);
    });

    [Fact]
    public void AConversationEndsWithItsMicrophone() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis włącz muzykę");
        await rig.Listen(3);
        rig.Microphone.Break(); // Back at once: it goes on.
        await rig.Run(1);
        await Ui.Until(() => b.Wake.IsOpen);
        Assert.True(b.Wake.IsConversing);
        rig.OpenFails = new SpeechException(SpeechProblem.NoInputDevice);
        rig.Microphone.Break();
        await rig.Run(2);
        await Ui.Settle();
        Assert.False(b.Wake.IsConversing);
    });

    [Fact]
    public void AnotherMicrophoneTakesOverInTheMiddleOfAnInstruction() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis otwórz notatnik");
        var before = rig.Microphone;
        rig.Settings.VoiceInputDeviceId = "sonar";
        await Ui.Until(() => b.Wake.IsOpen && rig.Microphone != before);
        Assert.True(before.IsClosed && rig.OpenInputs == 1);
        await rig.Say("i zapisz plik");
        await rig.Listen(4);
        Assert.Equal(["called", "> Otwórz notatnik i zapisz plik"], b.Log);
        Assert.True(b.Wake.IsConversing);
        rig.Settings.VoiceInputDeviceId = ""; // Between two instructions the conversation stays open.
        await Ui.Until(() => b.Wake.IsOpen);
        Assert.True(b.Wake.IsConversing);
        await rig.Room();
        await rig.Say("wyślij go do Ani");
        await rig.Listen(4);
        Assert.Equal("> wyślij go do Ani", b.Log[^1]);
    });

    [Fact]
    public void ALostMicrophoneIsReplacedOrTheInstructionEnds() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis otwórz notatnik");
        rig.OpenFails = new SpeechException(SpeechProblem.NoInputDevice);
        rig.Microphone.Break();
        await rig.Run(1.2);
        rig.OpenFails = null;
        await rig.Run(3);
        await Ui.Until(() => b.Wake.IsOpen);
        await rig.Room();
        await rig.Listen(4);
        Assert.Equal(["called", "> Otwórz notatnik"], b.Log);
        await rig.Say("i zapisz plik");
        rig.OpenFails = new SpeechException(SpeechProblem.NoInputDevice);
        rig.Microphone.Break();
        await rig.Run(30);
        Assert.Equal("gave up", b.Log[^1]); // Said, not just silent.
        Assert.False(b.Wake.IsConversing);
    });

    [Fact]
    public void ALongTaskClosesTheConversationUntilItsReply() => On(async (b, rig) =>
    {
        b.Wake.IsBusy = () => true;
        await b.Start();
        await rig.Say("Jarvis posprzątaj pulpit");
        await rig.Listen(190);
        Assert.False(b.Wake.IsConversing);
        await rig.Say("co na obiad mamo");
        await rig.Listen(2);
        Assert.Equal(2, b.Log.Count);
        b.Speaker.Speak("Done, sir.");
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Listen(1);
        b.Speaker.Stop();
        await rig.Listen(1);
        await rig.Say("a teraz dokumenty");
        await rig.Listen(3);
        Assert.Equal("> a teraz dokumenty", b.Log[^1]);
        b.Wake.CancelCommand();
        await rig.Say("a teraz filmy");
        await rig.Listen(3);
        Assert.Equal("> a teraz dokumenty", b.Log[^1]);
    });

    [Fact]
    public void WhoeverTalksOverAReplyIsListenedTo() => On(async (b, rig) =>
    {
        await b.Start();
        b.Wake.OnCalled = () => { b.Log.Add("called"); b.Speaker.Stop(); };
        b.Speaker.Speak("The weather in Warsaw will be sunny tomorrow, sir.");
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Say("mhm");
        await rig.Listen(1);
        await rig.Say("weather in Warsaw will be sunny"); // From the loudspeakers.
        Assert.True(b.Speaker.IsAudible);
        Assert.Empty(b.Log);
        await rig.Listen(1);
        await rig.Say("czekaj sprawdź jeszcze Kraków");
        Assert.False(b.Speaker.IsSpeaking);
        await rig.Listen(4);
        Assert.Equal(["called", "> czekaj sprawdź jeszcze Kraków"], b.Log);
        b.Wake.EndConversation();
        await rig.Say("a to już do kogoś innego"); // He is silent: only the name counts.
        await rig.Listen(3);
        Assert.Equal(2, b.Log.Count);
    });

    [Fact]
    public void TalkThatBeganBeforeTheReplyDoesntCutItOff() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("słuchaj mamo dzisiaj");
        b.Speaker.Speak("Done, sir.");
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Say("wrócę trochę później do domu");
        await rig.Listen(1);
        Assert.Empty(b.Log);
        Assert.True(b.Speaker.IsAudible);
    });

    [Fact]
    public void HisOwnVoiceNeverApproves() => On(async (b, rig) =>
    {
        await b.Start();
        b.Speaker.Speak("Shall I send it? Yes or no, sir?");
        await Ui.Until(() => b.Speaker.IsAudible);
        b.Wake.AwaitAnswer();
        await rig.Listen(1);
        await rig.Say("yes");
        await rig.Listen(1);
        await rig.Say("Yes or no sir");
        await rig.Listen(1);
        Assert.Equal(["asks"], b.Log);
        await rig.Say("tak");
        await rig.Listen(1);
        Assert.Equal(["asks", "answer True"], b.Log);
        Assert.False(b.Speaker.IsSpeaking);
    });

    [Fact]
    public void AYesThatBeganWithTheQuestionIsAskedForAgain() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Listen(1);
        b.Wake.AwaitAnswer();
        await rig.Say("dobrze"); // To somebody else in the room.
        await rig.Listen(1);
        Assert.Equal(["asks", "answer ?"], b.Log);
        await rig.Say("tak");
        await rig.Listen(1);
        Assert.Equal("answer True", b.Log[^1]);
        b.Wake.AwaitAnswer();
        await rig.Say("nie"); // A no may come at any time.
        await rig.Listen(1);
        Assert.Equal("answer False", b.Log[^1]);
    });

    [Fact]
    public void AYesInAConversationNeedsTheStrictCheckToo() => On(async (b, rig) =>
    {
        bool sure = false;
        var checks = new List<VoiceCheck>();
        b.Wake.IsOwner = (_, check) => { checks.Add(check); return Task.FromResult(check != VoiceCheck.Approval || sure); };
        b.Wake.OnCommand = t => b.Log.Add($"{t}: {b.Wake.IsSureYes}");
        await b.Start();
        await rig.Say("Jarvis tak");
        await rig.Listen(3);
        Assert.EndsWith(": False", b.Log[^1]);
        sure = true;
        await rig.Say("Jarvis tak");
        await rig.Listen(3);
        Assert.EndsWith(": True", b.Log[^1]);
        Assert.False(b.Wake.IsSureYes);
        checks.Clear();
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(3);
        Assert.EndsWith(": False", b.Log[^1]);
        Assert.DoesNotContain(VoiceCheck.Approval, checks);
    });

    [Fact]
    public void AQuestionWaitsUntilTheUserHasFinished() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis dopisz jeszcze mleko");
        await rig.Listen(0.3);
        b.Wake.AwaitAnswer();
        Assert.True(b.Wake.IsTakingCommand);
        await rig.Listen(4);
        Assert.Equal(["called", "> Dopisz jeszcze mleko", "asks"], b.Log);
        await rig.Say("nie");
        await rig.Listen(1);
        Assert.Equal("answer False", b.Log[^1]);
    });

    [Fact]
    public void HisYesSirIsNotAnInstruction() => On(async (b, rig) =>
    {
        await b.Start();
        b.Wake.OnNameAlone = () => { b.Log.Add("alone"); b.Speaker.Speak("Yes, sir?"); };
        await rig.Say("Jarvis");
        await rig.Listen(1);
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Say("Yes sir");
        b.Speaker.Stop();
        await rig.Listen(3);
        Assert.True(b.Wake.IsTakingCommand);
        await rig.Say("włącz muzykę");
        await rig.Listen(3);
        Assert.Equal(["called", "alone", "> włącz muzykę"], b.Log);
    });

    [Fact]
    public void TheMicrophoneIsOpenOnlyWhileItIsWanted() => On(async (b, rig) =>
    {
        await rig.Load();
        b.Wake.Start();
        await Ui.Settle();
        Assert.Empty(rig.Microphones);
        await b.Start();
        Assert.Equal(1, rig.OpenInputs);
        b.Away.Leave();
        await Ui.Settle();
        Assert.Equal(0, rig.OpenInputs);
        b.Away.Return();
        await Ui.Until(() => b.Wake.IsOpen);
        Assert.Equal(1, rig.OpenInputs);
        rig.Microphone.Break();
        await rig.Run(1);
        await Ui.Until(() => b.Wake.IsOpen);
        Assert.Equal(1, rig.OpenInputs);
        rig.Settings.WakeWord = false;
        await Ui.Settle();
        Assert.Equal(0, rig.OpenInputs);
    });

    [Fact]
    public void AMissingMicrophoneIsTriedAgain() => On(async (b, rig) =>
    {
        rig.OpenFails = new SpeechException(SpeechProblem.NoInputDevice);
        rig.Settings.WakeWord = true;
        await rig.Load();
        await rig.Run(5);
        Assert.False(b.Wake.IsOpen);
        rig.OpenFails = null;
        await rig.Run(10);
        await Ui.Until(() => b.Wake.IsOpen);
    });

    [Fact]
    public void AnAnswerIsHeardOnceTheQuestionWasRead() => On(async (b, rig) =>
    {
        b.Wake.AwaitAnswer();
        await b.Open();
        Assert.Equal(["asks"], b.Log);
        b.Speaker.Speak("Shall I send it, sir?");
        await Ui.Until(() => b.Speaker.IsAudible);
        await rig.Say("tak"); // His own voice, or too early.
        await rig.Listen(14);
        Assert.True(b.Wake.IsAwaitingAnswer);
        b.Speaker.Stop();
        await rig.Listen(1);
        await rig.Say("co takiego");
        await rig.Listen(1);
        await rig.Say("tak");
        await rig.Listen(1);
        Assert.Equal(["asks", "answer ?", "answer True"], b.Log);
        b.Wake.EndAnswer();
        await Ui.Settle();
        Assert.Equal(0, rig.OpenInputs);
    });

    [Fact]
    public void NobodyAnswersSoTheMicrophoneCloses() => On(async (b, rig) =>
    {
        b.Wake.AwaitAnswer();
        await b.Open();
        await rig.Listen(11);
        Assert.True(b.Wake.IsAwaitingAnswer);
        await rig.Listen(2);
        Assert.Equal(["asks", "asked"], b.Log);
        Assert.Equal(0, rig.OpenInputs);
    });

    [Fact]
    public void EscapeWhileItIsWorkedOutSendsNothing() => On(async (b, rig) =>
    {
        rig.ModelLatency = 0.4;
        await b.Start();
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(1);
        Assert.True(b.Wake.IsTakingCommand);
        b.Wake.CancelCommand();
        await rig.Listen(3);
        Assert.Equal(["called", "gave up"], b.Log);
    });

    [Fact]
    public void ComingBackTakesEveryReason()
    {
        var state = new AwayState();
        Assert.False(state.Note(AwayReason.Display, false));
        Assert.False(state.Note(AwayReason.Session, true));
        Assert.False(state.Note(AwayReason.Display, true));
        Assert.False(state.Note(AwayReason.Display, false)); // The lock screen lights up.
        Assert.True(state.Note(AwayReason.Session, false));
    }
}

public class ReviewTests
{
    [Fact]
    public void TheRuntimeIsToldNotToSpin()
    {
        var folder = Directory.CreateTempSubdirectory("hyperglide-cpu-").FullName;
        try
        {
            var provider = VoiceEngines.Cpu(folder);
            Assert.StartsWith("cpu:", provider);
            Assert.Contains("intra_op.allow_spinning=0", File.ReadAllText(provider[4..]));
        }
        finally { Directory.Delete(folder, true); }
        Assert.Equal("cpu", VoiceEngines.Cpu(Path.Combine(folder, "gone")));
    }

    [Theory]
    [InlineData("It is 20° and sunny, sir.", "It is 20 degrees and sunny, sir.")]
    [InlineData("It is 20°.", "It is 20 degrees.")]
    [InlineData("It is 21°C outside", "It is 21 degrees outside.")]
    [InlineData("It is 21 °C.", "It is 21 degrees.")]
    [InlineData("It is 70°F now.", "It is 70 degrees F now.")]
    [InlineData("Turn it by 90°", "Turn it by 90 degrees.")]
    public void EveryDegreeSignIsSaid(string text, string said) => Assert.Equal(said, string.Join(' ', SpokenText.Pieces(text)));

    [Theory]
    [InlineData("Uruchomiono T3 Code.", false)]
    [InlineData("Otwarto T3 Code.", false)]
    [InlineData("The microphone is in use.", true)]
    public void ShortPolishMessagesAreNotTakenForEnglish(string text, bool reads) => Assert.Equal(reads, JarvisVoice.CanReadMessage(text));

    [Fact]
    public void APauseForThoughtIsStillTheMiddleOfAnUtterance() => Ui.Run(async () =>
    {
        var rig = new Rig();
        await rig.Start();
        Assert.False(rig.Speech.IsMidUtterance);
        await rig.Say("a potem napisz");
        await rig.Listen(0.4);
        Assert.True(!rig.Speech.IsHearingSpeech && rig.Speech.IsMidUtterance);
        await rig.Listen(3);
        Assert.Single(rig.Sent);
        Assert.False(rig.Speech.IsMidUtterance);
    });
}

public class OwnVoiceSampleTests
{
    /// <summary>A "voice" is a tone here, and its print says which.</summary>
    private static float[]? Print(float[] voice)
    {
        int crossings = 0;
        for (int i = 1; i < voice.Length; i++) if (voice[i - 1] < 0 != voice[i] < 0) crossings++;
        double tone = (double)crossings / voice.Length * Resampler.SpeechRate / 2;
        double angle = Math.Clamp((tone - 200) / 200, 0, 1) * Math.PI / 2;
        return [(float)Math.Cos(angle), (float)Math.Sin(angle)];
    }
    private static float[] Tone(double hertz, double seconds) => [.. Enumerable.Range(0, (int)(seconds * Resampler.SpeechRate)).Select(i => 0.3f * (float)Math.Sin(2 * Math.PI * hertz * i / Resampler.SpeechRate))];

    private static OwnerVoice Make(Rig rig, string file) 
    {
        byte[] Hide(byte[] d) => [.. d.Select(x => (byte)(x ^ 7))];
        var owner = new OwnerVoice(rig.Settings, file, Hide, Hide, rig.Environment, Path.GetTempPath(), Print);
        Ui.Own(owner);
        return owner;
    }

    private static async Task<VoiceSampleResult> Record(Rig rig, OwnerVoice owner, params float[][] spoken)
    {
        int open = rig.Microphones.Count;
        var result = owner.RecordAsync(TimeSpan.FromSeconds(12), _ => { }, default);
        Assert.True(owner.IsRecording);
        await Ui.Until(() => rig.Microphones.Count > open);
        await Ui.Settle();
        foreach (var part in spoken) rig.Microphone.Sink.Consume(part, 1, Resampler.SpeechRate);
        rig.Clock.MoveTo(rig.Clock.Now + 12.1);
        return await result;
    }

    [Fact]
    public void TheSampleTellsTheUserFromOthersAndGoesWhenAsked() => Ui.Run(async () =>
    {
        var rig = new Rig();
        var file = Path.Combine(Path.GetTempPath(), $"hyperglide-voice-{Guid.NewGuid():N}.bin");
        try
        {
            var owner = Make(rig, file);
            Assert.True(await owner.IsOwnerAsync(Tone(400, 2), VoiceCheck.Command)); // Nobody is known yet.
            Assert.Equal(VoiceSampleResult.TooLittle, await Record(rig, owner, Tone(200, 3)));
            Assert.Equal(VoiceSampleResult.SeveralVoices, await Record(rig, owner, Tone(200, 5), Tone(400, 5)));
            Assert.False(owner.HasSample || File.Exists(file));
            Assert.Equal(VoiceSampleResult.Saved, await Record(rig, owner, Tone(200, 10)));
            Assert.False(owner.IsRecording);
            rig.Settings.OnlyMyVoice = true;
            var again = Make(rig, file); // After a restart.
            foreach (var o in new[] { owner, again })
            {
                Assert.True(await o.IsOwnerAsync(Tone(210, 2), VoiceCheck.Command));
                Assert.False(await o.IsOwnerAsync(Tone(400, 2), VoiceCheck.Command));
                Assert.False(await o.IsOwnerAsync(new float[16000], VoiceCheck.Approval)); // Nothing to go by.
            }
            rig.Settings.OnlyMyVoice = false;
            Assert.True(await owner.IsOwnerAsync(Tone(400, 2), VoiceCheck.Command));
            await owner.ForgetAsync();
            Assert.False(owner.HasSample || File.Exists(file));
        }
        finally { File.Delete(file); }
    });

    [Fact]
    public void MutedInTheMiddleTheSampleIsGivenUp() => Ui.Run(async () =>
    {
        var rig = new Rig();
        var file = Path.Combine(Path.GetTempPath(), $"hyperglide-voice-{Guid.NewGuid():N}.bin");
        var owner = Make(rig, file);
        var result = owner.RecordAsync(TimeSpan.FromSeconds(12), _ => { }, default);
        await Ui.Until(() => rig.Microphones.Count > 0);
        await Ui.Settle();
        rig.Microphone.Sink.Consume(Tone(200, 10), 1, Resampler.SpeechRate);
        rig.Settings.MicrophoneMuted = true;
        Assert.Equal(SpeechProblem.MicrophoneMuted, (await Assert.ThrowsAsync<SpeechException>(() => result)).Problem);
        Assert.Equal(0, rig.OpenInputs);
        Assert.False(owner.IsRecording || owner.HasSample || File.Exists(file));
    });

    [Fact]
    public void ShortWordsAreJudgedMoreGently()
    {
        Assert.True(OwnerVoice.Mark(0.1) < OwnerVoice.Mark(0.6) && OwnerVoice.Mark(0.6) < OwnerVoice.Mark(1.2) && OwnerVoice.Mark(1.2) < OwnerVoice.Mark(3));
        Assert.Equal(OwnerVoice.Mark(4), OwnerVoice.Mark(60));
    }
}

public class EchoTests
{
    private const int Step = 480;
    /// <summary>Noise in bursts, like speech, from loudspeakers at 48 kHz, heard 40 ms later and quieter.</summary>
    private static (double Before, double After) Run(double drift = 0, Func<int, bool>? plays = null, float user = 0)
    {
        using var filter = EchoFilter.Create()!;
        Assert.NotNull(filter);
        var random = new Random(1);
        int seconds = 8, total = seconds * 48_000, delay = 40 * 48;
        var played = new float[total];
        for (int i = 0; i < total; i++) played[i] = plays?.Invoke(i / 48_000) == false ? 0 : (float)((random.NextDouble() - 0.5) * 0.5 * Math.Max(0, Math.Sin(i / 5000.0)));
        var output = new List<float>();
        double before = 0;
        for (int at = 0; at + Step <= total; at += Step)
        {
            long time = 50_000_000 + at * 10_000_000L / 48_000;
            var part = played.AsSpan(at, Step);
            filter.Played([], 1, 48_000, 0); // Between packets it reports empty ones.
            if (part.ContainsAnyExcept(0f)) filter.Played(part, 1, 48_000, time); // Windows sends nothing while nothing plays.
            var heard = new float[Step];
            for (int i = 0; i < Step; i++)
            {
                heard[i] = (at + i >= delay ? played[at + i - delay] * 0.4f : 0) + user * (float)Math.Sin(i * 2 * Math.PI * 300 / 48_000);
                if (at >= total / 2) before += heard[i] * heard[i];
            }
            output.AddRange(filter.Heard(heard, 1, 48_000, time + (long)(at * 10_000_000L / 48_000 * drift)));
        }
        output.AddRange(filter.Flush());
        Assert.InRange(output.Count, seconds * 16_000 - 400, seconds * 16_000);
        double after = output.Skip(output.Count / 2).Sum(x => (double)x * x) * 3;
        return (before, after);
    }

    [Theory]
    [InlineData(0)] [InlineData(0.0001)]
    public void WhatTheLoudspeakersPlayIsTakenOut(double drift)
    {
        var (before, after) = Run(drift);
        Assert.True(after < before / 100, $"{before} -> {after}");
    }

    /// <summary>A game on one output of the mixer, a call on another, both heard by the microphone.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void EveryOutputOfAMixerIsTakenOut(bool both)
    {
        using var filter = EchoFilter.Create()!;
        var random = new Random(2);
        int total = 8 * 48_000, delay = 40 * 48;
        float[] Make(double pace) => [.. Enumerable.Range(0, total).Select(i => (float)((random.NextDouble() - 0.5) * 0.5 * Math.Max(0, Math.Sin(i / pace))))];
        var (game, chat) = (Make(5000), Make(3100));
        double before = 0, after = 0;
        for (int at = 0; at + Step <= total; at += Step)
        {
            long time = 50_000_000 + at * 10_000_000L / 48_000;
            filter.Played(game.AsSpan(at, Step), 1, 48_000, time);
            if (both) filter.Played(chat.AsSpan(at, Step), 1, 48_000, time, 1);
            var heard = new float[Step];
            for (int i = 0; i < Step; i++) heard[i] = at + i >= delay ? (game[at + i - delay] + chat[at + i - delay]) * 0.4f : 0;
            if (at >= total / 2) before += heard.Sum(x => (double)x * x);
            var clean = filter.Heard(heard, 1, 48_000, time);
            if (at >= total / 2) after += clean.Sum(x => (double)x * x) * 3;
        }
        if (both) Assert.True(after < before / 100, $"{before} -> {after}"); else Assert.True(after > before / 20, $"{before} -> {after}");
    }

    [Fact]
    public void TheMixersOtherChannelsAreHeardButNeverTheMicrophones()
    {
        const string sonar = "SteelSeries Sonar Virtual Audio Device";
        MixerOutputs.Endpoint E(string id, string name, string device) => new(id, $"{name} ({device})", device);
        MixerOutputs.Endpoint[] all = [E("g", "SteelSeries Sonar - Gaming", sonar), E("c", "SteelSeries Sonar - Chat", sonar), E("m", "SteelSeries Sonar - Media", sonar), E("a", "SteelSeries Sonar - Aux", sonar),
            E("mic", "SteelSeries Sonar - Microphone", sonar), E("s", "SteelSeries Sonar - Stream", sonar), E("n", "Głośniki", "NCX"), E("r", "Głośniki", "Realtek(R) Audio"), E("d", "Realtek Digital Output", "Realtek(R) Audio")];
        string[] inputs = [$"SteelSeries Sonar - Microphone ({sonar})", $"SteelSeries Sonar - Stream ({sonar})", "Mikrofon (NCX)"];
        Assert.Equal(["g", "c", "a"], MixerOutputs.Others("m", all, inputs));
        Assert.Equal(["g", "c", "a"], MixerOutputs.Others("m", all, []));
        Assert.Empty(MixerOutputs.Others("r", all, inputs)); // An ordinary sound card is one output.
        Assert.Empty(MixerOutputs.Others("?", all, inputs));
    }

    [Fact]
    public void WithoutASoundTheVoiceStays()
    {
        var (before, after) = Run(plays: _ => false, user: 0.2f);
        Assert.InRange(after / before, 0.7, 1.3);
    }
}
