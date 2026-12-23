using Hyperglide.Core;
namespace Hyperglide.Voice.Tests;

public class WakeWordTests
{
    [Theory]
    [InlineData("Jarvis, otwórz notatnik.", "Otwórz notatnik.")]
    [InlineData("Hej Jarvis, włącz muzykę.", "Włącz muzykę.")]
    [InlineData("Jarvis.", "")]
    [InlineData("Dżarwis!", "")]
    [InlineData("Javis.", "")]
    [InlineData("Jar vice.", "")]
    [InlineData("Jovis, open notepad", "Open notepad")]
    [InlineData("Darwis, otwórz.", "Otwórz.")]
    [InlineData("Jarvis - 5 minut", "5 minut")]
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
        Assert.True(SpokenAnswer.IsHush("Cicho!") && SpokenAnswer.IsHush("Chijo.") && SpokenAnswer.IsHush("Tijo.") && SpokenAnswer.IsHush("Jarvis, wystarczy"));
        Assert.False(SpokenAnswer.IsHush("Stop.") || SpokenAnswer.IsHush("Ścisz muzykę"));
        Assert.True(SpokenAnswer.IsStop("Stop.") && SpokenAnswer.IsStop("Przestań") && SpokenAnswer.IsStop("Jarvis, przestań proszę"));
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
            Speaker = new(Rig.Settings, Sound, (_, _) => Task.FromResult<byte[]?>([1]), () => Rig.Clock.Now);
            Wake = new(Rig.Settings, Rig.Store, Rig.Environment, Speaker, away)
            {
                IsMicrophoneTaken = () => Taken, OnCalled = () => Log.Add("called"), OnNameAlone = () => Log.Add("alone"), OnCommand = t => Log.Add("> " + t),
                OnGaveUp = () => Log.Add("gave up"), OnAnswer = a => Log.Add("answer " + (a?.ToString() ?? "?")), OnAwaitingAnswer = on => Log.Add(on ? "asks" : "asked"),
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
    public void TheNameAndTheInstructionInOneGo() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("Jarvis otwórz notatnik");
        await rig.Listen(0.5);
        Assert.Equal(["called"], b.Log);
        await rig.Listen(2);
        Assert.Equal(["called", "> Otwórz notatnik"], b.Log);
        Assert.False(b.Wake.IsTakingCommand);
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
    public void OfOtherSpeechOnlyTheOpeningIsRead() => On(async (b, rig) =>
    {
        await b.Start();
        await rig.Say("jutro jedziemy razem na jarmark i potem do domu bo Jarvis śpi");
        await rig.Listen(3);
        Assert.Empty(b.Log);
        Assert.Single(rig.Decoded);
        Assert.DoesNotContain("domu", rig.Decoded[0]);
        await rig.Say("Jarvis stop");
        await rig.Listen(2);
        Assert.Equal(["called", "> Stop"], b.Log);
    });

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
    [InlineData("It is 20° and sunny, sir.", "en-GB", "It is 20 degrees and sunny, sir.")]
    [InlineData("It is 20°.", "en-GB", "It is 20 degrees.")]
    [InlineData("It is 21°C outside", "en-GB", "It is 21 degrees outside.")]
    [InlineData("It is 21 °C.", "en-GB", "It is 21 degrees.")]
    [InlineData("It is 70°F now.", "en-GB", "It is 70 degrees F now.")]
    [InlineData("Jest 20° w Warszawie", "pl-PL", "Jest 20 stopni w Warszawie.")]
    [InlineData("Turn it by 90°", "en-GB", "Turn it by 90 degrees.")]
    public void EveryDegreeSignIsSaid(string text, string language, string said) => Assert.Equal(said, string.Join(' ', SpokenText.Pieces(text, language)));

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
