using static Hyperglide.Commands.Tests.Dsl;
namespace Hyperglide.Commands.Tests;

public class RecordingGrammarTests
{

    [Fact] public void CanonicalPhrases()
    {
        Equal(RecordingGrammar.Parse("Rozpocznij nagrywanie"), RecordingCommand.Start);
        Equal(RecordingGrammar.Parse("Wstrzymaj nagrywanie"), RecordingCommand.Pause);
        Equal(RecordingGrammar.Parse("Wznów nagrywanie"), RecordingCommand.Resume);
        Equal(RecordingGrammar.Parse("Dodaj marker"), RecordingCommand.Marker);
        Equal(RecordingGrammar.Parse("Zakończ nagrywanie"), RecordingCommand.Finish);
        Equal(RecordingGrammar.Parse("Status nagrywania"), RecordingCommand.Status);
        Equal(RecordingGrammar.Parse("Pokaż panel Screen Studio"), RecordingCommand.OpenControls);
    }

    [Fact] public void SpeechToTextVariants()
    {
        Equal(RecordingGrammar.Parse("rozpocznij nagrywanie."), RecordingCommand.Start);
        Equal(RecordingGrammar.Parse("  ROZPOCZNIJ   NAGRYWANIE!  "), RecordingCommand.Start);
        Equal(RecordingGrammar.Parse("zacznij nagrywanie"), RecordingCommand.Start);
        Equal(RecordingGrammar.Parse("wznow nagrywanie"), RecordingCommand.Resume);
        Equal(RecordingGrammar.Parse("zakoncz nagrywanie"), RecordingCommand.Finish);
        Equal(RecordingGrammar.Parse("Zakończ nagranie."), RecordingCommand.Finish);
        Equal(RecordingGrammar.Parse("Dodaj marker, proszę."), RecordingCommand.Marker);
        Equal(RecordingGrammar.Parse("Proszę wstrzymać"), null);
        Equal(RecordingGrammar.Parse("proszę wstrzymaj nagrywanie"), RecordingCommand.Pause);
        Equal(RecordingGrammar.Parse("Zatrzymaj nagrywanie"), RecordingCommand.Pause);
        Equal(RecordingGrammar.Parse("Rozpocznij nagrywanie w Screen Studio"), RecordingCommand.Start);
        Equal(RecordingGrammar.Parse("Zakończ nagrywanie w skrin studio"), RecordingCommand.Finish);
        Equal(RecordingGrammar.Parse("pokaz panel screenstudio"), RecordingCommand.OpenControls);
        Equal(RecordingGrammar.Parse("Otwórz panel Screen Studia"), RecordingCommand.OpenControls);
        Equal(RecordingGrammar.Parse("Postaw marker tutaj"), RecordingCommand.Marker);
        Equal(RecordingGrammar.Parse("Zakończ nagrywanie teraz"), RecordingCommand.Finish);
        Equal(RecordingGrammar.Parse("Jaki jest status nagrywania?"), RecordingCommand.Status);
    }

    [Fact] public void BareWordsNeverTrigger()
    {
        foreach (var text in new[] { "tak", "Tak.", "stop", "Stop!", "start", "nagrywanie", "zakończ", "pauza", "marker", "wznów",
                     "screen studio", "proszę", "", "   ", "..." })
            Null(RecordingGrammar.Parse(text), text);
    }

    [Fact] public void NegationsDoNotTrigger()
    {
        foreach (var text in new[] { "Nie rozpoczynaj nagrywania", "nie zakończ nagrywanie", "Nie, zakończ nagrywanie",
                     "zakończ nagrywanie nie", "nigdy nie dodaj marker" })
            Null(RecordingGrammar.Parse(text), text);
    }

    [Fact] public void QuotedPhrasesDoNotTrigger()
    {
        foreach (var text in new[] { "„Zakończ nagrywanie”", "\"rozpocznij nagrywanie\"", "'dodaj marker'", "«wstrzymaj nagrywanie»",
                     "napisz zakończ nagrywanie", "cytuję zakończ nagrywanie", "zakończ nagrywanie w cudzysłowie" })
            Null(RecordingGrammar.Parse(text), text);
    }

    [Fact] public void PhraseInsideLongerSentenceDoesNotTrigger()
    {
        foreach (var text in new[] {
            "rozpocznij nagrywanie i wyślij maila do Anny",
            "kiedy skończę to zakończ nagrywanie",
            "wczoraj zapomniałem zakończ nagrywanie",
            "zakończ nagrywanie dźwięku w Audacity",
            "dodaj marker do dokumentu",
            string.Concat(Enumerable.Repeat("zakończ nagrywanie ", 6)),
         })
            Null(RecordingGrammar.Parse(text), text);
    }

    [Fact] public void NormalizationFoldsPolishLetters()
    {
        Assert.Equal([ "wznow", "laka", "zolc" ], RecordingGrammar.NormalizedWords("Wznów, ŁĄKA ŻÓŁĆ"));
        Assert.Equal([ "screen", "studio" ], RecordingGrammar.NormalizedWords("Screen-Studio"));
    }

    [Fact] public void ObsIsAnotherNameOfTheRecorder()
    {
        foreach (var (words, command) in new[]
        {
            ("Rozpocznij nagrywanie w OBS", RecordingCommand.Start), ("OBS, wstrzymaj nagrywanie", RecordingCommand.Pause),
            ("Dodaj marker w OBS Studio", RecordingCommand.Marker), ("Zakończ nagrywanie w OBS-ie", RecordingCommand.Finish),
            ("Pokaż OBS", RecordingCommand.OpenControls), ("Otwórz OBS Studio", RecordingCommand.OpenControls), ("Status OBS", RecordingCommand.Status),
        })
            Equal(RecordingGrammar.Parse(words), command, words);
        foreach (var words in new[] { "OBS", "OBS Studio", "w OBS", "nie pokazuj OBS", "OBS jest super" }) Null(RecordingGrammar.Parse(words), words);
    }

    [Fact] public void EnglishPhrasesMatchOnlyAsTheWholeUtterance()
    {
        foreach (var (words, command) in new (string, LocalCommand)[]
        {
            ("Start recording.", LocalCommand.Of(RecordingCommand.Start)), ("Please add a marker", LocalCommand.Of(RecordingCommand.Marker)),
            ("Stop recording", LocalCommand.Of(RecordingCommand.Finish)), ("Show the shelf", LocalCommand.Of(show)),
            ("Switch to Opus", LocalCommand.Of(selectModel("opus"))), ("Set effort to high", LocalCommand.Of(effort("high"))),
            ("New conversation", LocalCommand.Of(newConversation)), ("Open Hyperglide settings", new LocalCommand.Settings()),
            ("Voice commands", new LocalCommand.Help()), ("Open T3 Code", LocalCommand.Of(openT3)),
        })
            Equal(LocalCommand.Recognize(words), command, words);
        foreach (var words in new[] { "copy", "paste", "save", "new tab", "open settings", "stop", "start recording a podcast with Anna", "don't start recording",
                     "\"start recording\"", "start recording?", "switch to Slack", "open Notepad" })
            Null(LocalCommand.Recognize(words), words);
    }
}
