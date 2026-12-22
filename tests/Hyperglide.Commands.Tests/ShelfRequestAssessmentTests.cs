using static Hyperglide.Commands.Tests.Dsl;
using static Hyperglide.Commands.ShelfHardReasons;
namespace Hyperglide.Commands.Tests;

/// <summary>The two tables that decide whether the model may interpret a sentence, row by row.</summary>
public class ShelfRequestAssessmentTests
{
    private static ShelfRequestAssessment Assess(string words, bool isFromAssistantShortcut = false) => VoiceGrammar.AssessShelfRequest(words, isFromAssistantShortcut);

    /// <summary>Exactly these hard reasons, so none of them follows from a neighbouring row.</summary>
    private static void Reasons(params (string, ShelfHardReasons)[] cases)
    {
        foreach (var (words, reasons) in cases)
        {
            Equal(Assess(words).HardReasons, reasons, words);
            No(Assess(words).AllowsInterpretation, words);
        }
    }
    private static void Unqualified(params string[] all) { foreach (var words in all) Equal(Assess(words), new(false, None), words); }
    private static void Allowed(params string[] all)
    {
        foreach (var words in all)
        {
            Equal(Assess(words), new(true, None), words);
            Yes(Assess(words).AllowsInterpretation, words);
        }
    }

    // ---- Qualified request

    [Fact] public void QualifiedRequestsOfTheThreeOperations()
    {
        foreach (var text in new[] {
            "Weź, proszę, wklej screen jeden z półki",
            "Dobra, słuchaj, wklej mi drugi zrzut ekranu z mojej półki",
            "Czy możesz mi wkleić tekst 2 z półki do T3 Code?",
            "Chciałbym skopiować ostatni wpis z półki",
            "Możesz wyświetlić obraz numer trzy z pułki",
            "No to weź pokaż zdjęcie z półki",
            "Hej Hyperglide, chcę zaznaczyć notatkę z półki",
            "Półka, wklej screen 2",
            "Drugi screen z półki wklej do te trzy kod",
            "Weź w klej screen 2 z opisem z półki do nowego wątku w T3",
            "Weź, proszę, przenieś wpis 3 z półką",
         }) {
            Equal(Assess(text), new(true, None), text);
            Yes(Assess(text).AllowsInterpretation, text);
        }
    }

    [Fact] public void EveryListedVerbFormQualifiesAfterAnIntroduction()
    {
        string[] verbs = ["wklej", "wkleic", "wklei", "wklejaj", "wstaw", "wstawic", "wrzuc", "wrzucic", "przenies", "przeniesc", "zalacz", "zalaczyc",
            "dolacz", "dolaczyc", "skopiuj", "skopiowac", "kopiuj", "kopiowac", "pobierz", "pobrac", "pokaz", "pokazac", "pokazuj", "wyswietl",
            "wyswietlic", "wyswietlaj", "otworz", "otworzyc", "otwieraj", "wybierz", "wybrac", "zaznacz", "zaznaczyc"];
        string[] introductions = ["no to", "no", "okej", "ok", "dobra", "czy mozesz", "mozesz", "wez", "prosze", "sluchaj", "chce", "chcialbym",
            "chcialabym", "hej", "hyperglide"];
        foreach (var verb in verbs) Yes(Assess($"Weź, proszę, {verb} screen 2 z półki").AllowsInterpretation, verb);
        foreach (var introduction in introductions) Yes(Assess($"{introduction} wklej screen 2 z półki").AllowsInterpretation, introduction);
        foreach (var verb in new[] { "wez", "zapisz", "napisz", "wkleje", "przygotuj" }) No(Assess($"Weź, proszę, {verb} screen 2 z półki").IsQualified, verb);
    }

    [Fact] public void OnlyAClosedNamingOfTheShelfIsASource()
    {
        Allowed("Wklej screen 2 z półki", "Wklej screen 2 z mojej półki", "Wklej screen z wykresem z tej półki",
                       "Półka, wklej screen 2", "Okej, półka, weź wklej screen 2", "Przenieś wpis 3 z półką");
        Unqualified("Pokaż obraz zatytułowany Półka", "Wklej tekst o mojej półce, Półka",
                           "Pokaż zdjęcie z półką", "Pokaż zdjęcie z półką sklepową", "Pokaż zdjęcie 2 z półką sklepową",
                           "Pokaż zdjęcie z półki sklepowej", "Wklej screen 2 z półki, zapisz plik");
    }

    [Fact] public void TheClipboardAsAnotherSourceDoesNotQualify()
    {
        Unqualified("Skopiuj tekst ze schowka, Półka", "Półka, wklej tekst ze schowka",
                           "Wklej tekst z półki, ten ze schowka");
    }

    [Fact] public void RequestWithoutTheShelfDoesNotQualify()
    {
        Unqualified("Weź, proszę, wklej screen jeden", "Weź, proszę, wklej screen 4 do Safari");
    }

    [Fact] public void RequestWithoutAnEntryNounDoesNotQualify()
    {
        Unqualified("Weź, proszę, wklej to z półki", "Weź, proszę, pokaż półkę");
    }

    [Fact] public void RequestWhoseFirstVerbIsNoOperationDoesNotQualify()
    {
        Unqualified("Weź screen 2 z półki", "Zapisz screen 2 z półki", "- wklej screen 2 z półki");
        // Since ticket 38 the grammar has a hint for this future form; the request still does not qualify.
        No(Assess("Wkleję screen 2 z półki").IsQualified);
        No(Assess("Wkleję screen 2 z półki").AllowsInterpretation);
    }

    [Fact] public void TextFromAnAssistantShortcutNeverQualifies()
    {
        var text = "Weź, proszę, wklej screen jeden z półki";
        Yes(Assess(text).IsQualified);
        Equal(Assess(text, isFromAssistantShortcut: true), new(false, None));
    }

    // ---- Hard reasons

    [Fact] public void NegationIsAHardReason()
    {
        Reasons(("Nie wklejaj screena 4 z półki", Negation),
                       ("Weź, proszę, nie wklejaj screena 4 z półki", Negation),
                       ("Nie wklejaj screena 4 z półki bez wysyłania", Negation),
                       ("Weź, proszę, wklej screen 1 z półki bez opisu", Negation));
    }

    [Fact] public void ClosingWithoutSendingIsNoNegation()
    {
        Allowed("Weź, proszę, wklej screen 1 z półki bez wysyłania", "Wklej screen 4 z półki do T3 bez wysyłania",
                       "Weź, proszę, wklej screen 1 z półki, ale nie wysyłaj tego",
                       "Weź, proszę, wklej screen 1 z półki i nic nie wysyłaj");
    }

    [Fact] public void SendingIsAHardReason()
    {
        Reasons(("Weź, proszę, wklej screen 4 z półki do T3 i wyślij", Sending | SecondAction),
                       ("Wklej screen 4 z półki i naciśnij Enter", Sending | SecondAction));
    }

    [Fact] public void UnusableNumberIsAHardReason()
    {
        Reasons(
            ("Weź, proszę, wklej screen -4 z półki", UnusableNumber),
            ("Weź, proszę, wklej screen minus cztery z półki", UnusableNumber),
            ("Weź, proszę, wklej screen 0 z półki", UnusableNumber),
            ("Weź, proszę, wklej zerowy screen z półki", UnusableNumber),
            ("Weź, proszę, wklej screen 2,5 z półki", UnusableNumber),
            ("Weź, proszę, wklej drugi screen 3 z półki", UnusableNumber));
    }

    [Fact] public void FractionInWordsIsAnUnusableNumber()
    {
        Reasons(
            ("Weź, proszę, wklej pół screena z półki", UnusableNumber),
            ("Weź, proszę, wklej półtora screena z półki", UnusableNumber),
            ("Weź, proszę, wklej półtorej strony, tekst z półki", UnusableNumber),
            ("Weź, proszę, wklej ćwierć tekstu z półki", UnusableNumber),
            ("Weź, proszę, wklej połowę tekstu z półki", UnusableNumber),
            ("Weź, proszę, wklej jedną drugą screena z półki", UnusableNumber));
        Allowed("Weź, proszę, wklej jedną notatkę z półki", "Weź, proszę, wklej drugą notatkę z półki");
    }

    [Fact] public void QuoteOrColonIsAHardReason()
    {
        Reasons(("Zapisz na półce: kup mikrofon", QuoteOrColon | OntoShelf),
                       ("Weź, proszę, wklej „screen 2” z półki", QuoteOrColon),
                       ("Weź, proszę, wklej screen: 2 z półki", QuoteOrColon));
    }

    [Fact] public void SeveralEntriesAreAHardReason()
    {
        Reasons(("Weź, proszę, wklej screen 1 i tekst 2 z półki", SeveralEntries | UnusableNumber),
                       ("Weź, proszę, wklej tekst i obraz z półki", SeveralEntries),
                       ("Weź, proszę, wklej te trzy screeny z półki", SeveralEntries),
                       ("Weź, proszę, wklej screen 1 oraz 2 z półki", UnusableNumber));
    }

    /// On purpose: “zdjęcia” and “notatki” may be the genitive of one entry, but the word alone can't tell.
    [Fact] public void AmbiguousPluralCountsAsSeveralEntries()
    {
        Reasons(("Weź, proszę, wklej zdjęcia z półki", SeveralEntries),
                       ("Weź, proszę, wklej notatki z półki", SeveralEntries),
                       ("Weź, proszę, pokaż tekst notatki 2 z półki", SeveralEntries));
        Allowed("Weź, proszę, wklej zdjęcie z półki", "Weź, proszę, wklej notatkę 2 z półki");
    }

    [Fact] public void HintsOfTheGrammarAreAHardReason()
    {
        Equal(Parse("Wklej tekst do T3"), clarifyPasteSource);
        Equal(Parse("Zapisz notatkę"), clarifyNote);
        Equal(Parse("Wklej pierwszy"), clarifyShelfPaste(scope: null, position: 1));
        Reasons(("Wklej tekst do T3", GrammarHint), ("Zapisz notatkę", GrammarHint),
                       ("Wklej pierwszy", GrammarHint));
    }

    [Fact] public void MisheardShelfIsAHardReason()
    {
        Reasons(("Wklej screen spółki", MisheardShelf), ("Weź, proszę, wklej screen spółki", MisheardShelf));
    }

    [Fact] public void OtherDestinationIsAHardReason()
    {
        Reasons(("Weź ostatni wpis z półki i wklej do Safari", OtherDestination),
                       ("Weź, proszę, wklej screen 2 z półki w Notatkach", OtherDestination),
                       ("Półka, wklej screen 2 do Safari", OtherDestination),
                       ("Weź, proszę, wklej screen 2 z półki pod wiadomością Ani", OtherDestination),
                       ("Weź, proszę, wklej screen 2 z półki we Firefoxie", OtherDestination),
                       ("Weź, proszę, wklej screen 2 z półki w to okno", OtherDestination),
                       ("Weź, proszę, wklej screen 2 z półki tutaj w Safari", OtherDestination));
    }

    [Fact] public void TheCurrentPlaceAndT3AreNoOtherDestination()
    {
        Allowed("Weź, proszę, wklej screen 2 z półki w to pole", "Półka, wklej screen 2 w tym polu",
                       "Weź, proszę, wklej screen 2 z półki tutaj", "Weź, proszę, wklej tu screen 2 z półki",
                       "Półka, wklej screen 2 do T3 Code", "Weź, wklej po prostu screen 2 z półki");
    }

    [Fact] public void DirectionOntoTheShelfIsAHardReason()
    {
        Reasons(("Wrzuć ten screen na półkę", OntoShelf),
                       ("Weź, proszę, pokaż drugi wpis na półce", OntoShelf),
                       ("Weź, proszę, przenieś ten tekst do półki", OntoShelf));
    }

    [Fact] public void QuestionIsAHardReason()
    {
        Reasons(new[] { "Jak", "Gdzie", "Dlaczego", "Czemu", "Kiedy", "Czy mogę", "Czy da się", "No to jak" }.Select(x => ($"{x} wkleić tekst z półki?", QuestionOrClause)).ToArray());
    }

    [Fact] public void QuestionMarkAloneIsAHardReasonExceptInAPoliteRequest()
    {
        Reasons(("Wkleić screen 2 z półki?", QuestionOrClause),
                       ("Słuchaj, skopiować tekst z półki?", QuestionOrClause),
                       ("Wklej screen? 2 z półki", QuestionOrClause),
                       ("Możesz wkleić screen 2 z półki? Teraz", QuestionOrClause));
        Allowed("Czy możesz wkleić screen 2 z półki?", "Możesz wkleić screen 2 z półki?",
                       "Słuchaj, czy możesz skopiować tekst z półki?!");
    }

    [Fact] public void SubordinateClauseIsAHardReason()
    {
        Reasons(("Pokaż mi, jak wkleić tekst 2 z półki", QuestionOrClause),
                       ("Pokaż mi, gdzie wkleić tekst 2 z półki", QuestionOrClause),
                       ("Napisz Ani, że ma wkleić screen 2 z półki", QuestionOrClause),
                       ("Chcę, żeby wkleić screen 2 z półki", QuestionOrClause));
    }

    [Fact] public void NewThreadWithoutT3IsAHardReason()
    {
        Reasons(("Wklej screen 2 z półki do nowego wątku", NewThreadWithoutT3));
        Yes(Assess("Weź, proszę, wklej screen 2 z półki do nowego wątku w T3").AllowsInterpretation);
    }

    [Fact] public void SecondActionIsAHardReasonExceptTakeAndPaste()
    {
        Reasons(("Napisz podsumowanie i wklej screen 2 z półki", SecondAction),
                       ("Weź, proszę, wklej screen 2 z półki i zapisz plik", SecondAction),
                       ("Weź, proszę, wklej screen 2 z półki, potem zapisz plik", SecondAction),
                       ("Weź, proszę, wklej screen 2 z półki, następnie zapisz plik", SecondAction),
                       ("Weź, proszę, pokaż screen 2 z półki i wklej", SecondAction));
        foreach (var text in new[] { "Weź screen 2 z półki i wklej", "Skopiuj 2. wpis z półki i wklej go do T3 Code",
                     "Weź screen 2 i opis z półki i wklej" })
            Yes(Assess(text).AllowsInterpretation, text);
    }

    [Fact] public void OnlyTheCaptionOfTheSameEntryMayFollowAConnector()
    {
        Reasons(("Wklej screen 2 z półki i opis zapisz osobno", SecondAction),
                       ("Wklej screen 2 i opis z półki zapisz osobno", SecondAction),
                       ("Wklej screen 2 z półki i jego opis przetłumacz", SecondAction),
                       ("Wklej screen 2 z półki plus opis przetłumacz", SecondAction),
                       ("Wklej screen 2 z półki i z niego przygotuj raport", SecondAction),
                       ("Wklej screen 2 z półki oraz zapisz plik", SecondAction),
                       ("Wklej screen 2 z półki po czym zapisz plik", SecondAction),
                       ("Weź screen 2 z półki i wklej raport", SecondAction),
                       ("Skopiuj screen 2 z półki i wklej go tutaj, potem zapisz plik", SecondAction),
                       ("Wklej screen 2 z półki i", SecondAction));
        Allowed("Wklej screen 2 z półki i opis", "Wklej screen 2 z półki oraz jego opis do T3",
                       "Wklej screen 2 plus opis z półki", "Weź screen 2 z półki oraz wklej go tutaj",
                       "Weź i wklej screen 2 z półki");
    }

    // ---- What follows the recognized command

    [Fact] public void AnActionWithoutAConnectorIsASecondAction()
    {
        Reasons(("Wklej screen 2 z półki tutaj, zapisz plik", SecondAction),
                       ("Wklej screen 2 z półki tutaj, skopiuj go", SecondAction),
                       ("Weź i wklej screen 2 z półki tutaj, zapisz plik", SecondAction),
                       ("Wklej screen 2 z półki tutaj. Zapisz plik", SecondAction),
                       ("Wklej screen 2 z półki tutaj; raport gotowy", SecondAction),
                       ("Wklej z półki screen 2. Zapisz plik", SecondAction),
                       ("Wklej screen 2 z półki tutaj zapisz plik", SecondAction),
                       ("Wklej screen 2 z półki tutaj skopiuj go", SecondAction),
                       ("Wklej screen 2 zapisz plik z półki", SecondAction),
                       ("Skopiuj i wklej screen 2 z półki tutaj, pokaż go", SecondAction),
                       ("Weź screen 2 z półki i wklej go tutaj, zapisz plik", SecondAction));
    }

    [Fact] public void KnownContinuationAfterAPauseIsTheSameCommand()
    {
        Allowed("Wklej screen 2 z półki, tutaj", "Wklej screen 2 z półki tutaj, z opisem",
                       "Wklej screen 2 z półki, do T3 Code", "Wklej screen 2 z półki tutaj, proszę",
                       "Wklej screen 2 z półki tutaj, bez wysyłania", "Wklej, proszę, 2. screen z półki",
                       "Półka, wklej screen 2, tutaj", "Weź screen 2 z półki, wklej go tutaj",
                       "Skopiuj i wklej screen 2 z półki", "Wklej z półki screen 2.");
    }

    [Fact] public void FreeDescriptionOfTheEntryStillQualifies()
    {
        Allowed("Wklej screen z wykresem z półki", "Wklej screen o sprzedaży z półki",
                       "Wklej z półki screen z mapą Krakowa", "Pokaż tekst z ładnym cytatem z mojej półki",
                       "Wklej screen z wykresem za marzec z półki");
    }

    [Fact] public void AnotherSourceDoesNotQualifyAlsoAfterTheVocative()
    {
        Unqualified("Półka, wklej tekst z pliku", "Półka, wklej tekst z maila", "Półka, skopiuj screen z pulpitu",
                           "Wklej tekst z pliku z półki");
    }

    [Fact] public void CurrentPlaceMustEndTheDestination()
    {
        Reasons(("Wklej screen 2 z półki w to pole Safari", OtherDestination),
                       ("Wklej screen 2 z półki tutaj Safari", OtherDestination),
                       ("Półka, wklej w to pole Safari screen 2", OtherDestination),
                       ("Wklej screen 2 z półki w Hyperglide", OtherDestination),
                       ("Wklej screen 2 z półki za tydzień", OtherDestination));
        Allowed("Wklej screen 2 z półki w to pole z opisem", "Półka, wklej w to pole screen 2",
                       "Wklej screen 2 z półki Hyperglide");
    }

    [Fact] public void FinalAuditCasesStopTheInterpretation()
    {
        // A second sentence before the entry is named never reaches the interpretation (it does not qualify).
        No(Assess("Wklej z półki. Obróć screen 2.").AllowsInterpretation);
        (string, ShelfHardReasons)[] cases = [("Wklej screen 2 obróć raport z półki", SecondAction), ("Wklej screen 2 skróć raport z półki", SecondAction),
            ("Wklej screen 2 oceń raport z półki", SecondAction), ("Wklej screen 2 porównaj raport z półki", SecondAction),
            ("Wklej screen 2 z półki w to pole Hyperglide", OtherDestination), ("Wklej screen 2 z półki tutaj z wysyłką", Sending),
            ("Wklej screen 2 z półki tutaj z wysłaniem", Sending), ("Wklej screen 2 z półki tutaj z automatyczną wysyłką", Sending),
            ("Wklej screen 2 z półki tutaj. Z wysyłką.", Sending)];
        foreach (var (words, reason) in cases)
        {
            Yes(Assess(words).HardReasons.HasFlag(reason), words);
            No(Assess(words).AllowsInterpretation, words);
        }
        Allowed("Wklej screen 2 z półki Hyperglide");
    }

    [Fact] public void OtherWaysOfSendingAreAHardReason()
    {
        Reasons(new[] { "nadaj wiadomość", "wciśnij Return", "naciśnij klawisz return", "prześlij", "wyślij", "send",
                       "zatwierdź" }.Select(x => ($"Wklej screen 2 z półki tutaj, {x}", Sending | SecondAction)).ToArray());
        Reasons(("Wklej screen 2 z półki ⏎", Sending));
    }

    [Fact] public void ChoiceAfterAPoliteRequestIsAQuestion()
    {
        Reasons(("Czy możesz wkleić screen 2 z półki tutaj, czy lepiej poczekać?", QuestionOrClause | SecondAction),
                       ("Czy możesz wkleić screen 2 z półki czy lepiej nie?", QuestionOrClause | Negation));
        Allowed("Czy możesz wkleić screen 2 z półki tutaj?");
    }

    [Fact] public void FractionWithAnyDenominatorIsAnUnusableNumber()
    {
        Reasons(new[] { "jedną setną", "jedną dziesiątą", "dwie trzecie", "trzy czwarte", "pięć setnych", "jedną trzydziestą",
                       "setną część" }.Select(x => ($"Wklej {x} tekstu z półki", UnusableNumber)).ToArray());
    }

    [Fact] public void OtherVerbIsAHardReason()
    {
        Reasons(new[] { "Usuń", "Skasuj", "Wyczyść", "Edytuj", "Przeczytaj", "Zamknij", "Cofnij", "Możesz skasować" }.Select(x => ($"{x} wpis 2 z półki", OtherVerb)).ToArray());
    }
}
