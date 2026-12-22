using static Hyperglide.Commands.Tests.Dsl;
namespace Hyperglide.Commands.Tests;

public class VoiceGrammarTests
{

    private static bool Conflicts(string[] words, params CommandFamily[] disabled) => VoiceGrammar.ConflictsWithDictationPrefix([.. words], disabled.ToHashSet());

    // ---- Model Selection

    [Fact] public void Astra63CommandsAndPurposeSuffixes()
    {
        var astraCommands = new[] {
            "zmień model na Astrę",
            "Zmień model na Astrę.",
            "przełącz model na Astrę",
            "ustaw model na Astrę",
            "włącz Astrę",
            "wlacz astre",
            "przełącz na Astrę",
            "przełącz model na Astrę do analizy wideo",
            "ustaw model na Astrę do analizy dźwięku",
            "zmień model na Astrę do analizy wideo/dźwięku",
            "ustaw model na Astrę pod analizę wideo i dźwięku",
            "przełącz na Astrę pod analizę audio i wideo",
            "zmień model na GPT-6.3-Astra",
            "przełącz na GPT 6,3 Astrę",
            "ustaw model na Codex GPT 6.3 Astra",
         };
        foreach (var input in astraCommands) {
            Equal(Parse(input), selectModel("codex/gpt-6.3-astra"), $"Failed for: {input}");
        }
    }

    [Fact] public void ClaudeModelsAndPolishDeclensions()
    {
        Equal(Parse("wróć do Sonneta"), selectModel("sonnet"));
        Equal(Parse("wroc do soneta."), selectModel("sonnet"));
        Equal(Parse("przełącz na Sonnet"), selectModel("sonnet"));
        Equal(Parse("włącz Claude Sonneta"), selectModel("sonnet"));

        Equal(Parse("przełącz na Opusa"), selectModel("opus"));
        Equal(Parse("zmień model na Opus"), selectModel("opus"));
        Equal(Parse("wróć do Opusa"), selectModel("opus"));

        Equal(Parse("przełącz na Haiku"), selectModel("haiku"));
        Equal(Parse("przełącz na hajku"), selectModel("haiku"));
        Equal(Parse("ustaw model na Claude Haiku"), selectModel("haiku"));
    }

    [Fact] public void ExactGPT62SolAndAstra()
    {
        Equal(Parse("zmień model na GPT-6.2 Sol"), selectModel("codex/gpt-6.2-sol"));
        Equal(Parse("przełącz na GPT 6,2 Sola"), selectModel("codex/gpt-6.2-sol"));
        Equal(Parse("ustaw model na GPT-6.2 Astra"), selectModel("codex/gpt-6.2-astra"));
        Equal(Parse("przełącz na GPT 6.2 Astrę"), selectModel("codex/gpt-6.2-astra"));

        // Ambiguous or non-exact 6.2 requests fall back to the normal model.
        Null(Parse("zmień model na Sol"));
        Null(Parse("przełącz na Sola"));
        Null(Parse("zmień model na GPT-6.2"));
        Null(Parse("zmień model na GPT-4"));
    }

    // ---- Effort

    [Fact] public void EffortCommands()
    {
        Equal(Parse("Ustaw effort na ultra"), effort("ultra"));
        Equal(Parse("Ustaw effort na persistent"), effort("persistent"));
        Equal(Parse("ustaw effort na high"), effort("high"));
        Equal(Parse("ustaw effort na wysoki"), effort("high"));
        Equal(Parse("ustaw wysoki effort"), effort("high"));
        Equal(Parse("ustaw effort na średni"), effort("medium"));
        Equal(Parse("ustaw efort na sredni."), effort("medium"));
        Equal(Parse("zmień effort na medium"), effort("medium"));
        Equal(Parse("ustaw effort na niski"), effort("low"));
        Equal(Parse("ustaw effort na low"), effort("low"));
        Equal(Parse("ustaw poziom effortu na bardzo wysoki"), effort("xhigh"));
        Equal(Parse("ustaw effort na xhigh"), effort("xhigh"));
        Equal(Parse("ustaw effort na maksymalny"), effort("max"));
        Equal(Parse("effort max"), effort("max"));
    }

    // ---- Open T3 Code

    [Fact] public void OpenT3CommandsAndSTTVariants()
    {
        var inputs = new[] {
            "otwórz T3 Code",
            "Otwórz T3 Code (Beta).",
            "odpal T3 Code",
            "odpal T3 Code Beta",
            "uruchom T3 Code (Beta)",
            "otwórz te trzy kod",
            "odpal T trzy Code",
            "uruchom te trzy code",
            "włącz T3 kod",
            "przełącz na T3 Code",
            "otwórz t3",
         };
        foreach (var input in inputs) {
            Equal(Parse(input), openT3, $"Failed for: {input}");
        }

        // Bare "te trzy" without kod/code must not match ("otwórz te trzy okna" / "otwórz te trzy").
        Null(Parse("otwórz te trzy"));
        Null(Parse("otwórz te trzy okna"));
        Null(Parse("T3 Code"));
    }

    // ---- Draft T3 Code

    [Fact] public void DraftT3CommandsPreserveDictatedText()
    {
        Equal(Parse("przygotuj w T3 Code prompt: Sprawdź dlaczego testy nie przechodzą."), draftT3("Sprawdź dlaczego testy nie przechodzą."));
        Equal(Parse("Wpisz w T3 Code Napraw kompilację w AppDelegate"), draftT3("Napraw kompilację w AppDelegate"));
        Equal(Parse("otwórz T3 Code i wpisz: Cześć, nie usuwaj starych komentarzy!"), draftT3("Cześć, nie usuwaj starych komentarzy!"));
        Equal(Parse("Odpal te trzy kod i wpisz tam Zażółć gęślą jaźń — 100%"), draftT3("Zażółć gęślą jaźń — 100%"));
        Equal(Parse("Przygotuj w T trzy Code (Beta) prompt:   Zrób review diffa"), draftT3("Zrób review diffa"));
        Equal(Parse("Otwórz T3 Code, wpisz: podsumuj zmiany"), draftT3("podsumuj zmiany"));
    }

    [Fact] public void DraftT3RejectsEmptyPayloadAndUnsafeSendVerbs()
    {
        Null(Parse("przygotuj w T3 Code prompt"));
        Null(Parse("przygotuj w T3 Code prompt:   "));
        Null(Parse("wpisz w T3 Code"));
        Null(Parse("otwórz T3 Code i wpisz:"));
        Null(Parse("otwórz T3 Code i wyślij prompt: zrób commit"));
    }

    // ---- Bar & Drawings

    [Fact] public void EffortInPolishAndSpokenEnglish()
    {
        foreach (var (utterance, level) in new[] {
            ("Zmień mi poziom myślenia na średni.", "medium"), ("Ustaw rozumowanie na wysokie", "high"),
            ("Włącz wysoki efort", "high"), ("Ustaw Eford na Hikach", "high"),
            ("Zmień poziom rozumowania na wysoki", "high"), ("Zmienię fort na wysoki.", "high"),
            ("Przyłącz efort na Medium", "medium"), ("Zmień mnie efort na niski", "low"),
            ("Ustaw efort na ekstra haj", "xhigh"), ("Effort iks high", "xhigh"),
            ("Zwiększ effort na wysoki", "high"), ("Rozumowanie na minimum", "low"),
            ("Ustaw poziom rozumowania na wysoki, proszę", "high"),
            ("Włącz wysoki poziom rozumowania.", "high"), ("Zmienię fortna medium.", "medium"),
            ("Przyłącz efort na hitch.", "high")
         })
            Equal(Parse(utterance), effort(level), utterance);
        foreach (var spoken in new[] { "Ustaw efekt na wysoki", "Zmienię Fortnite High", "Ustaw fort na wysoki",
                       "Efekt wysoki", "Nie ustawiaj myślenia na średnie", "Włącz efekt na nagraniu",
                       "Pokaż, jak zmienić wysiłek na duży", "Zmień effort na wysoki i otwórz T3" })
            Null(Parse(spoken), spoken);
    }

    [Fact] public void EffortNeedsExplicitEvidenceWithoutOverridingDictationOrNegation()
    {
        var apple = "Ustaw effort na high";
        Equal(VoiceGrammar.ReconciledTranscript(live: apple, final: "Ustaw efekt na wysoki"), apple);
        foreach (var text in new[] { "Ustaw efekt na niski", "Nie ustawiaj efektu na wysoki", "Zapisz notatkę. Ustaw efekt na wysoki", "" })
            Equal(VoiceGrammar.ReconciledTranscript(live: apple, final: text), text);
        Equal(VoiceGrammar.ReconciledTranscript(live: "Ustaw efekt na wysoki",
                                                              final: "Ustaw efekt na wysoki"), "Ustaw efekt na wysoki");
    }

    [Fact] public void HideBarAndClearDrawings()
    {
        Equal(Parse("ukryj pasek"), hideBar);
        Equal(Parse("Ukryj pasek."), hideBar);
        Equal(Parse("schowaj pasek Glide"), hideBar);

        Equal(Parse("wyczyść adnotacje"), clearDrawings);
        Equal(Parse("wyczysc adnotacje"), clearDrawings);
        Equal(Parse("usuń adnotacje Glide"), clearDrawings);
    }

    [Fact] public void NewConversationCommandsAndSTTVariants()
    {
        var matches = new[] {
            "nowy wątek",
            "Nowy wątek.",
            "nowy watek",
            "nowy wontek",
            "otwórz nowy wątek",
            "nowy wątek Glide",
            "nowy wątek, proszę",
            "nowa rozmowa",
            "Nowa rozmowa.",
            "rozpocznij nową rozmowę",
            "nowa rozmowa z Glide",
            "wyczyść historię",
            "wyczysc historie",
            "wyczysc historje",
            "wyczyść historię rozmowy",
            "zacznij od nowa",
            "Zacznij od nowa.",
            "zacznijmy od nowa",
            "zacznij rozmowę od nowa",
         };
        foreach (var input in matches) {
            Equal(Parse(input), newConversation, $"Failed for: {input}");
        }

        var controlSentences = new[] {
            "wyczyść historię przeglądarki",
            "zacznij od nowa ten dokument",
            "otwórz nowy wątek na Slacku",
            "nowa rozmowa z klientem o 15",
            "nie zaczynaj od nowa",
            "nie czyść historii",
            "powiedz jak wyczyścić historię w Safari",
            "zacznij od nowa od trzeciego akapitu",
         };
        foreach (var input in controlSentences) {
            Null(Parse(input), $"Control sentence must go to model: {input}");
        }
    }

    [Fact] public void RetiredModePhrasesDoNotToggleAnything()
    {
        foreach (var input in new[] { "Przełącz na Pokaż mi", "przełącz na tryb pokaż mi.", "Włącz tryb Pokaż mi", "Tryb pokaż mi",
                      "przełącz się na tryb Pokaż mi", "zmień tryb na pokaż mi", "Switch to Show Me",
                      "Show Me mode.", "turn on show me mode", "przełącz na Show Me", "Tryb pokaż mi, proszę" })
            Null(Parse(input), input);
        foreach (var input in new[] { "Przełącz na Zrób za mnie", "włącz tryb zrób za mnie", "Tryb Zrób za mnie.",
                      "Switch to Do It For Me", "Do It For Me mode", "enable do it for me mode",
                      "przylacz na zrob za mnie" })
            Null(Parse(input), input);
    }

    [Fact] public void InstructionsNegationsAndDictationRemainLiteral()
    {
        foreach (var input in new[] { "pokaż mi", "Pokaż mi, gdzie kliknąć", "zrób za mnie", "zrób to za mnie",
                      "Show me", "do it for me", "show me the settings",
                      "nie przełączaj na zrób za mnie", "nie włączaj trybu pokaż mi", "don't switch to do it for me",
                      "przełącz na zrób za mnie i otwórz Safari", "powiedz, jak przełączyć na tryb pokaż mi",
                      "switch to do it for me later" }) {
            Null(Parse(input), $"Must stay with the model or be ignored: {input}");
        }
        Equal(Parse("zrób za mnie notatkę"), clarifyNote);
        Equal(Parse("Wpisz w T3 Code: przełącz na tryb pokaż mi"),
                       draftT3("przełącz na tryb pokaż mi"), "dictated text stays a draft");
        Equal(Parse("Zapisz na półce: tryb zrób za mnie"),
                       note(save(text, "tryb zrób za mnie")), "a note stays a note");
    }

    // ---- Negation, Mid-Sentence & Free-Form Negative Cases

    [Fact] public void NegationsReturnNil()
    {
        var negated = new[] {
            "nie zmieniaj modelu na Astrę",
            "nie przełączaj na Opusa",
            "nie wracaj do Sonneta",
            "nie ustawiaj effort na high",
            "nie otwieraj T3 Code",
            "nie odpalaj te trzy kod",
            "nie ukrywaj paska",
            "nie czyść adnotacji",
            "anuluj, otwórz T3 Code",
            "bez zmiany modelu na Astrę",
            "nie wpisuj w T3 Code napraw testy",
            "nie przygotowuj w T3 Code promptu: test",
            "nie otwieraj T3 Code i wpisz test",
            "otwórz T3 Code i nie wpisuj nic",
         };
        foreach (var input in negated) {
            Null(Parse(input), $"Negation should return nil for: {input}");
        }
    }

    [Fact] public void MidSentenceAndFreeFormUtterancesReturnNil()
    {
        var freeForm = new[] {
            "",
            "   ",
            "...",
            "może później otwórz T3 Code",
            "powiedz mi jak ukryć pasek",
            "zmień model na Astrę i otwórz Safari",
            "otwórz T3 Code i zamknij bieżący wątek",
            "wyczyść adnotacje w tym pliku PDF",
            "ustaw effort na wysoki i sprawdź logi",
            "Astra to ciekawy model do analizy wideo",
            "napisz w Slacku że przełączam na Opusa",
            "zrób zrzut ekranu i prześlij dalej",
         };
        foreach (var input in freeForm) {
            Null(Parse(input), $"Expected nil for: {input}");
        }
    }

    // ---- Shelf Audit Regressions

    [Fact] public void ShelfTransferVerbsAndExplicitColonDictation()
    {
        Equal(Parse("Wstaw do T3 ostatni wpis z półki"), note(draftT3(newThread: false, position: 1, content: entry)));
        Equal(Parse("Wrzuć do T3 screen z półki"), note(draftT3(newThread: false, position: null, content: image)));
        Equal(Parse("Wklej w T3 Code. Ostatni wpis z półki"), note(draftT3(newThread: false, position: 1, content: entry)));
        // Explicit colon preserves literal payload after T3.
        Equal(Parse("Wklej w T3 Code: ostatni wpis z półki"), draftT3("ostatni wpis z półki"));
        Equal(Parse("Wstaw do T3: screen z półki"), draftT3("screen z półki"));
        Equal(Parse("Wrzuć do T3: screen z półki"), draftT3("screen z półki"));
        Equal(Parse("Wpisz w T3 Code: popraw testy"), draftT3("popraw testy"));
        Equal(Parse("Wpisz w T3 Code: wklej screen z półki"), draftT3("wklej screen z półki"));
        Equal(Parse("Wpisz w T3 Code bez wysyłania: popraw testy"), draftT3("popraw testy"));
        Equal(Parse("Wpisz w T3 Code: bez wysyłania: popraw testy"), draftT3("bez wysyłania: popraw testy"));
        Equal(Parse("Wpisz w T3 Code: prompt: popraw testy"), draftT3("prompt: popraw testy"));
        Equal(Parse("Wrzuć na półkę: nie pomiń testów"), note(save(text, "nie pomiń testów")));
        Equal(Parse("Otwórz T3 Code i wpisz ostatni wpis z półki"), draftT3("ostatni wpis z półki"));
    }

    [Fact] public void QuotedCommandsNeverTrigger()
    {
        foreach (var quoted in new[] {
            "„Otwórz T3 Code”",
            "„„Otwórz T3 Code””",
            "\"Otwórz T3 Code\"",
            "«Otwórz T3 Code»",
            "„Wpisz w T3 Code: popraw testy”",
            "„Przełącz na Astrę”",
            "„Ustaw effort na wysoki”",
            "„Ukryj pasek”",
            "„Nowy wątek”",
            "„Pokaż półkę”",
            "„Zapisz to”",
         }) {
            Null(Parse(quoted), $"Quoted command must not run: {quoted}");
        }
    }

    [Fact] public void ShelfSaveVariantsAndNegatedSaveClarification()
    {
        foreach (var (input, expected) in new[] {
            ("Zapisz ekran na pułce", note(save(screen, ""))),
            ("Zapisz ekran do półki", note(save(screen, ""))),
            ("Zapisz ekran na półkę", note(save(screen, ""))),
            ("Zapisz zaznaczenie na pułce", note(save(selection, ""))),
            ("Zapisz zaznaczenie do półki", note(save(selection, ""))),
            ("Zapisz zaznaczenie na półkę", note(save(selection, ""))),
            ("Zapisz schowek na pułce", note(save(clipboard, ""))),
            ("Zapisz schowek do półki", note(save(clipboard, ""))),
            ("Zapisz schowek na półkę", note(save(clipboard, ""))),
            ("Zapisz screen na półce z opisem: dobry kadr", note(save(screen, "dobry kadr"))),
            ("Zapisz zrzut ekranu na półce z opisem: błąd układu", note(save(screen, "błąd układu"))),
            ("Zapisz ten ekran na półce z opisem: intro", note(save(screen, "intro"))),
            ("Zapisz screen na pułce", note(save(screen, ""))),
            ("Zapisz screen do półki: bez opisu", note(save(screen, "bez opisu"))),
         })
            Equal(Parse(input), expected, input);
        foreach (var negated in new[] {
            "Nie zapisuj na pułce",
            "Nie zapisuj tego na półce",
            "Nie zapisuj tego na pułce",
            "Nie zapisuj tego do półki",
            "Nie zapisuj tego na półkę",
         })
            Equal(Parse(negated), clarifyNote, negated);
    }

    [Fact] public void ShelfOrdinalDeclensionsAndTypedCopySelect()
    {
        Equal(Parse("Skopiuj drugą notatkę z półki"), note(copyEntry(2, content: entry)));
        Equal(Parse("Skopiuj drugie zdjęcie z półki"), note(copyEntry(2, content: image, scope: images)));
        Equal(Parse("Skopiuj drugiego screena z półki"), note(copyEntry(2, content: image, scope: images)));
        Equal(Parse("Skopiuj drugi screen z półki"), note(copyEntry(2, content: image, scope: images)));
        Equal(Parse("Skopiuj ostatnie zdjęcie z półki"), note(copyEntry(1, content: image, scope: images)));
        Equal(Parse("Skopiuj mi drugi wpis z półki Hyperglide"), note(copyEntry(2, content: entry, scope: all)));
        Equal(Parse("Skopiuj drugi tekst z półki"), note(copyEntry(2, content: text, scope: texts)));
        Equal(Parse("Wybierz drugą notatkę z półki"), note(select(2, content: entry, scope: all)));
        Equal(Parse("Pokaż drugie zdjęcie na półce"), note(select(2, content: image, scope: images)));
        Equal(Parse("Wybierz drugiego screena z półki Hyperglide"), note(select(2, content: image, scope: images)));
        Equal(Parse("Wklej ostatnie zdjęcie z półki do T3"), note(draftT3(newThread: false, position: 1, content: image, scope: images)));
        Equal(Parse("Wklej drugą notatkę z półki do T3"), note(draftT3(newThread: false, position: 2, content: entry, scope: all)));
        // Preserve copyLatest for the canonical latest-entry phrase.
        Equal(Parse("Skopiuj ostatni wpis z półki"), note(copyLatest));
    }

    [Fact] public void ImageWithCaptionNaturalVariantsAndAmbiguity()
    {
        Equal(Parse("Wklej screen plus opis z półki do T3"), note(draftT3(newThread: false, position: null, content: imageWithCaption)));
        Equal(Parse("Wklej screen + opis z półki do T3"), note(draftT3(newThread: false, position: null, content: imageWithCaption)));
        Equal(Parse("Wklej screen+opis z półki do T3"), note(draftT3(newThread: false, position: null, content: imageWithCaption)));
        Equal(Parse("Wklej screen z półki razem z opisem do nowego wątku w T3 Code"), note(draftT3(newThread: true, position: null, content: imageWithCaption)));
        Equal(Parse("Wklej drugi screen + opis z półki do T3"), note(draftT3(newThread: false, position: 2, content: imageWithCaption, scope: images)));
        // Existing contract preserved.
        Equal(Parse("Wklej screen z opisem z półki do nowego wątku w T3 Code"), note(draftT3(newThread: true, position: null, content: imageWithCaption, scope: all)));
        Equal(Parse("Wklej screen z półki do T3"), note(draftT3(newThread: false, position: null, content: image, scope: all)));
        // Ambiguous phrases never execute.
        foreach (var ambiguous in new[] {
            "Wklej screen opis z półki do T3",
            "Wklej screen / opis z półki do T3",
            "Wklej screen + opis z półki do T3 i wyślij",
            "Wklej screen plus opis i wyślij z półki do T3",
            "Wklej z półki razem z opisem do T3",
         })
            Equal(Parse(ambiguous), clarifyShelfTransfer, ambiguous);
    }

    // ---- Preview 5: Typed Scopes & Shortened Active-T3 Commands

    [Fact] public void ScopedFullCommandsAndUnifiedShowSelectCopy()
    {
        foreach (var phrase in new[] { "Wklej drugi screen z półki do obecnego wątku w T3 Code",
                       "Wklej drugi screen z półki w bieżącym wątku w T3" }) {
            Equal(Parse(phrase),
                           note(draftT3(newThread: false, position: 2, content: image, scope: images, activeT3Only: true)));
        }
        Equal(Parse("Wklej drugi wpis z opisem z półki do T3"), note(draftT3(newThread: false, position: 2, content: imageWithCaption, scope: all)));
        Equal(Parse("Wklej drugi wpis + opis z półki do nowego wątku w T3 Code"), note(draftT3(newThread: true, position: 2, content: imageWithCaption, scope: all)));
        Equal(Parse("Wklej wpis nr 2 + opis z półki do T3"), note(draftT3(newThread: false, position: 2, content: imageWithCaption, scope: all)));
        Equal(Parse("Wklej drugi screen z opisem z półki do T3"), note(draftT3(newThread: false, position: 2, content: imageWithCaption, scope: images)));
        Equal(Parse("Wklej screen numer 2 z opisem z pułki do te trzy"), note(draftT3(newThread: false, position: 2, content: imageWithCaption, scope: images)));
        Equal(Parse("Wklej pierwszy tekst z półki do T3"), note(draftT3(newThread: false, position: 1, content: text, scope: texts)));
        Equal(Parse("Wklej tekst nr 1 z półki do nowego wątku w T3 Code"), note(draftT3(newThread: true, position: 1, content: text, scope: texts)));
        Equal(Parse("Pokaż drugi wpis z opisem z półki"), note(select(2, content: imageWithCaption, scope: all)));
        Equal(Parse("Wybierz drugi screen z opisem na półce"), note(select(2, content: imageWithCaption, scope: images)));
        Equal(Parse("Wybierz pierwszy tekst z półki"), note(select(1, content: text, scope: texts)));
        Equal(Parse("Pokaż drugi screen na półce"), note(select(2, content: image, scope: images)));
        Equal(Parse("Skopiuj pierwszy tekst z półki"), note(copyEntry(1, content: text, scope: texts)));
        // Copying imageWithCaption must clarify instead of silently dropping the caption.
        foreach (var ambiguous in new[] {
            "Skopiuj drugi wpis z opisem z półki",
            "Skopiuj drugi screen z opisem z półki",
            "Wklej pierwszy tekst z opisem z półki do T3",
            "Wklej drugi wpis z opisem z półki do T3 i wyślij",
            "Wklej pierwszy tekst z półki do T3 i wyślij",
         })
            Equal(Parse(ambiguous), clarifyShelfTransfer, ambiguous);
        // Unnumbered defaults stay in .all scope so open=selected, closed=latest without searching.
        Equal(Parse("Wklej screen z półki do nowego wątku w T3 Code"), note(draftT3(newThread: true, position: null, content: image, scope: all)));
    }

    [Fact] public void ShortenedActiveT3ShelfCommandsAndNumberVariants()
    {
        (string, NoteCommand)[] cases = [
            ("Wklej drugi wpis z opisem", paste(2, content: imageWithCaption, scope: all)),
            ("Wklej wpis nr 2 z opisem", paste(2, content: imageWithCaption, scope: all)),
            ("Wklej wpis numer 2 + opis", paste(2, content: imageWithCaption, scope: all)),
            ("Wklej drugi screen z opisem", paste(2, content: imageWithCaption, scope: images)),
            ("Wklej drugi screen + opis", paste(2, content: imageWithCaption, scope: images)),
            ("Wklej 2. screen z opisem", paste(2, content: imageWithCaption, scope: images)),
            ("Wklej screen numer 2 razem z opisem", paste(2, content: imageWithCaption, scope: images)),
            ("Wklej drugi screen", paste(2, content: image, scope: images)),
            ("Wklej drugiego screena", paste(2, content: image, scope: images)),
            ("Wklej 2. screen", paste(2, content: image, scope: images)),
            ("Wklej screen nr 2", paste(2, content: image, scope: images)),
            ("Wklej drugi zrzut ekranu", paste(2, content: image, scope: images)),
            ("Wklej drugi wpis", paste(2, content: entry, scope: all)),
            ("Wklej 2. wpis", paste(2, content: entry, scope: all)),
            ("Wklej wpis numer 2", paste(2, content: entry, scope: all)),
            ("Wklej pierwszy tekst", paste(1, content: text, scope: texts)),
            ("Wklej 1. tekst", paste(1, content: text, scope: texts)),
            ("Wklej tekst nr 1", paste(1, content: text, scope: texts)),
            ("Proszę, wklej drugi screen bez wysyłania", paste(2, content: image, scope: images)),
            ("Wklej pierwszy tekst, ale nie wysyłaj", paste(1, content: text, scope: texts)),
            ("Hej Hyperglide, wklej ostatni screen", paste(1, content: image, scope: images)),
            ("Wklej drugi wpis z opisem, nic nie wysyłaj.", paste(2, content: imageWithCaption, scope: all)),
        ];
        foreach (var (input, expected) in cases)
            Equal(Parse(input), note(expected), input);
    }

    [Fact] public void ShelfNumberRejectsQuotedArgumentsAndUnicodeMinusBeforeRouting()
    {
        foreach (var phrase in new[] { "Wklej wpis nr ‑2", "Wklej wpis nr ‑2 z półki do T3", "Wklej −2. screen",
                       "Wklej „drugi screen” z półki do T3", "Wklej `drugi wpis` z półki do T3",
                       "Wklej drugi screen z opisem i prześlij go Annie", "Wklej drugi wpis i przesyłaj dalej" })
            Equal(Parse(phrase), clarifyShelfTransfer, phrase);
        Null(Parse("Wklej `drugi screen`"));
        foreach (var quoted in new[] { "＂drugi screen z opisem＂", "「drugi screen」", "『drugi screen』" }) {
            Null(Parse($"Wklej {quoted}"));
            Equal(Parse($"Wklej {quoted} z półki do T3"), clarifyShelfTransfer);
        }
        Equal(Parse("Zapisz na półce: „drugi screen”"), note(save(text, "„drugi screen”")));
    }

    [Fact] public void ShortenedCommandsRejectSendPlainPasteDictationNegationAndForeignTargets()
    {
        foreach (var sendVariant in new[] {
            "Wklej drugi wpis i wyślij",
            "Wklej drugi screen i wyślij",
            "Wklej pierwszy tekst i wyślij",
            "Wklej drugi wpis z opisem i wyślij",
            "Wklej drugi screen z opisem i wyślij",
            "Wklej drugi screen i wyślij go",
            "Wklej drugi screen i wyślij teraz",
            "Wklej drugi screen z opisem i od razu wyślij do Anny",
            "Wklej zerowy screen",
            "Wklej 0 wpis",
            "Wklej wpis numer -2",
         })
            Equal(Parse(sendVariant), clarifyShelfTransfer, sendVariant);

        foreach (var untouched in new[] {
            "Wklej",
            "Wklej to",
            "Wklej tutaj",
            "Wklej screen",
            "Wklej wpis",
            "Wklej tekst",
            "Wklej notatkę",
            "Wklej drugi element",
            "Wklej drugi ekran",
            "Wklej drugi akapit",
            "Wklej: drugi screen",
            "Wklej „drugi screen”",
            "Wklej «drugi wpis z opisem»",
            "Wklej drugi wpis: bez wysyłania",
            "Nie wklejaj drugiego screena",
            "Nie wklejaj drugiego wpisu",
            "Nie wklejaj pierwszego tekstu",
            "Bez wklejania drugiego screena",
            "Wklej nie drugi screen",
            "Wklej drugi wpis do Safari",
            "Wklej pierwszy tekst do maila",
            "Wklej drugi screen ze schowka",
            "Wklej drugi screen opis",
            "Wklej pierwszy tekst z opisem",
            "Wklej drugi wpis i drugi screen",
            "„Wklej drugi screen”",
            "Pokaż drugi screen",
            "Wybierz drugi wpis",
            "Skopiuj pierwszy tekst",
            "Hyper Glide, wklej: drugi screen",
         }) {
            Null(Parse(untouched), $"Must not intercept: {untouched}");
        }
        // A numbered note is refused with a hint instead of reaching the model.
        Equal(Parse("Wklej drugą notatkę"), clarifyShelfPaste(scope: all, position: 2));

        // Colon dictation and saving to shelf stay literal payloads.
        Equal(Parse("Wpisz w T3 Code: wklej drugi screen"), draftT3("wklej drugi screen"));
        Equal(Parse("Zapisz na półce: wklej drugi screen"), note(save(text, "wklej drugi screen")));
    }

    [Fact] public void PostNounNumbersCardinalsAndOptionalT3Destinations()
    {
        (string, NoteCommand)[] cases = [
            // Exact reproduced RED utterance:
            ("wklej screen 4 do t3 code", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4", paste(4, content: image, scope: images)),
            ("Wklej screen 4 do T3", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4 w T3 Code", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4 do te trzy", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4 do te trzy kod", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4 do T3 Code (Beta)", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4 do obecnego wątku w T3 Code", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4 do nowego wątku w T3", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej screen 4 do nowego wątku w T3 Code", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej screen 4 do nowego wątku w te trzy kod", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej screen 4 w nowym wątku w T3", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej screen 4 do T3 w nowym wątku", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Otwórz nowy wątek w T3 i wklej screen 4", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej do T3 Code screen 4", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej do nowego wątku w T3 screen 4", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej screen cztery", paste(4, content: image, scope: images)),
            ("Wklej screen cztery do t3 code", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen numer cztery", paste(4, content: image, scope: images)),
            ("Wklej screen numer cztery do te trzy kod", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen trzy do te trzy", draftT3(newThread: false, position: 3, content: image, scope: images, activeT3Only: true)),
            ("Wklej czwarty screen do t3 code", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej 4. screen do t3 code", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen czwarty do t3 code", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4 z opisem", paste(4, content: imageWithCaption, scope: images)),
            ("Wklej screen 4 + opis", paste(4, content: imageWithCaption, scope: images)),
            ("Wklej screen cztery + opis do t3 code", draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true)),
            ("Wklej screen 4 z opisem do T3 Code", draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true)),
            ("Wklej screen 4 do T3 z opisem", draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true)),
            ("Wklej screen 4 z opisem do nowego wątku w T3 Code", draftT3(newThread: true, position: 4, content: imageWithCaption, scope: images, activeT3Only: false)),
            ("Wklej screen 4 bez wysyłania", paste(4, content: image, scope: images)),
            ("Wklej screen 4 do T3 Code, bez wysyłania", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej screen 4 do T3 i nie wysyłaj", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wklej zdjęcie 2 do te trzy", draftT3(newThread: false, position: 2, content: image, scope: images, activeT3Only: true)),
            ("Wklej zrzut 3 do t3", draftT3(newThread: false, position: 3, content: image, scope: images, activeT3Only: true)),
            ("Wklej zrzut ekranu 3 + opis do t3 code", draftT3(newThread: false, position: 3, content: imageWithCaption, scope: images, activeT3Only: true)),
            ("Wklej wpis 2", paste(2, content: entry, scope: all)),
            ("Wklej wpis 2 do T3 Code", draftT3(newThread: false, position: 2, content: entry, scope: all, activeT3Only: true)),
            ("Wklej wpis 2 z opisem do T3 Code", draftT3(newThread: false, position: 2, content: imageWithCaption, scope: all, activeT3Only: true)),
            ("Wklej wpis 2 + opis do nowego wątku w T3", draftT3(newThread: true, position: 2, content: imageWithCaption, scope: all, activeT3Only: false)),
            ("Wklej tekst 1", paste(1, content: text, scope: texts)),
            ("Wklej tekst 1 do t3 code", draftT3(newThread: false, position: 1, content: text, scope: texts, activeT3Only: true)),
            ("Wklej tekst jeden do nowego wątku w te trzy kod", draftT3(newThread: true, position: 1, content: text, scope: texts, activeT3Only: false)),
            ("Wstaw screen 4 do T3", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Wrzuć screen 4 do T3 Code", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("Załącz screen 4 do nowego wątku w T3", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            // Full contracts with explicit Shelf source keep activeT3Only: false unless current thread is named:
            ("Wklej screen 4 z półki do T3", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej screen cztery z półki do T3", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej screen 4 + opis z półki do T3", draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: false)),
            ("Wklej screen numer cztery z półki do nowego wątku w T3 Code", draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)),
            ("Wklej wpis 2 z półki do obecnego wątku w T3", draftT3(newThread: false, position: 2, content: entry, scope: all, activeT3Only: true)),
            ("Skopiuj screen 4 z półki", copyEntry(4, content: image, scope: images)),
            ("Pokaż wpis 2 z półki", select(2, content: entry, scope: all)),
        ];
        foreach (var (input, expected) in cases)
            Equal(Parse(input), note(expected), input);
    }

    /// No destination, T3 named in the short form and the full form are three different results.
    [Fact] public void ResultTellsTheThreeWaysToNameTheDestinationApart()
    {
        static VoiceCommand named(bool active) => note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: active));
        foreach (var tolerant in new[] { true, false }) {
            Equal(Parse("Wklej screen 4", tolerant: tolerant),
                           note(paste(4, content: image, scope: images)));
            Equal(Parse("Wklej screen 4 do T3 Code", tolerant: tolerant), named(true));
            Equal(Parse("Wklej screen 4 z półki do T3 Code", tolerant: tolerant), named(false));
        }
        // Naming the Shelf without a destination is the same as the short form.
        Equal(Parse("Wklej screen 4 z półki"), note(paste(4, content: image, scope: images)));
    }

    [Fact] public void NamingTheShelfWithoutADestinationIsAPasteWhereTheUserWorks()
    {
        foreach (var (input, expected) in new[] {
            ("Wklej tekst 1 z półki", paste(1, content: text, scope: texts)),
            ("Wklej pierwszy tekst z półki", paste(1, content: text, scope: texts)),
            ("Wstaw proszę tekst 2 z mojej półki", paste(2, content: text, scope: texts)),
            ("W klej pierwszy text z pułki", paste(1, content: text, scope: texts)),
            ("Wklej wpis 3 z półki Hyperglide, bez wysyłania", paste(3)),
            ("Wklej screen 4 z opisem z półki", paste(4, content: imageWithCaption, scope: images)),
         })
            Equal(Parse(input), note(expected), input);
        foreach (var refused in new[] { "Wklej tekst z półki", "Wklej z półki", "Wklej tekst 0 z półki", "Wklej tekst 1 z półki i wyślij",
                        "Nie wklejaj tekstu 1 z półki", "Wklej tekst 1 z półki do Safari", "Wklej tekst 1 z półki do nowego wątku",
                        "Wrzuć tekst 1 z półki", "Wklej tekst 1 i screen 2 z półki" })
            Equal(Parse(refused), clarifyShelfTransfer, refused);
    }

    /// Where T3 is the one in front, a paste without a destination is the short form for it.
    [Fact] public void PasteWithoutADestinationStillMeansTheActiveT3()
    {
        Equal(paste(2, content: text, scope: texts).WithDestination(),
                       draftT3(newThread: false, position: 2, content: text, scope: texts, activeT3Only: true));
        foreach (var other in new[] { show, copyEntry(2), draftT3(newThread: true, position: 2), draftT3(newThread: false) })
            Equal(other.WithDestination(), other);
        Equal(LocalCommand.Of(paste(2)).Family(), CommandFamily.ShelfT3);
    }

    [Fact] public void PostNounNumberedT3NegativesClarifyAndNonInterception()
    {
        foreach (var clarify in new[] {
            "Wklej screen 4 do t3 code i wyślij",
            "Wklej screen 4 do nowego wątku w T3 i wyślij",
            "Wklej screen 4 do T3 i prześlij",
            "Wklej screen 4 do T3 i opublikuj",
            "Wklej do T3 Code screen 4 i wyślij",
            "Nie wklejaj screen 4 do T3 Code",
            "Nie wklejaj drugiego screena do T3",
            "Nie wklejaj drugiego zdjęcia do T3",
            "Nie wklejaj drugiego wpisu do T3",
            "Nie wklejaj pierwszego tekstu do T3",
            "Bez wklejania screen 4 do T3",
            "Wklej nie screen 4 do T3",
            "Wklej screen 0 do T3 Code",
            "Wklej screen zero",
            "Wklej screen zero do T3 Code",
            "Wklej screen numer zero do T3 Code",
            "Wklej screen -4 do T3 Code",
            "Wklej screen nr −4 do T3 Code",
            "Wklej screen 2.5",
            "Wklej screen 2.5 do T3 Code",
            "Wklej screen 2,5 do T3 Code",
            "Wklej screen 99999999999999999999 do T3 Code",
            "Wklej screen nr",
            "Wklej screen nr do T3 Code",
            "Wklej screen numer do T3 Code",
            "Wklej 2. screen numer 3",
            "Wklej tekst 1 z opisem do T3 Code",
            "Wklej tekst 1 + opis do T3 Code",
            "Wklej screen 4 opis do T3 Code",
            "Wklej screen 4 / opis do T3 Code",
            "Wklej screen 4 i 5 do T3 Code",
            "Wklej drugi wpis i drugi screen do T3",
            "Wklej screen 4 do obecnego albo nowego wątku w T3",
            "Wklej „screen 4” do T3 Code",
            "Wklej `screen 4` do T3",
            "Wklej screen 4 do te trzy i wyślij",
         })
            Equal(Parse(clarify), clarifyShelfTransfer, clarify);

        foreach (var untouched in new[] {
            "Wklej screen 4.png",
            "Wklej screen 4.png do T3 Code",
            "Wklej screen_4.png",
            "Wklej screen-4.png",
            "Wklej zrzut ekranu 4.png do T3 Code",
            "Wklej screen 4 do te trzy pola",
            "Wklej screen 4 do maila",
            "Wklej screen 4 do Safari",
            "Wklej dwa screeny",
            "Wklej dwie notatki",
            "Wklej screen 4: sprawdź błąd",
            "„wklej screen 4 do t3 code”",
         }) {
            Null(Parse(untouched), $"Must not intercept: {untouched}");
        }

        // Unnumbered image with explicit T3 destination but no source must clarify locally.
        Equal(Parse("Wklej screen do T3"), clarifyShelfTransfer);

        // Dictation payloads with colon or freeform prose without colon stay draftT3.
        Equal(Parse("Wklej do T3: screen 4"), draftT3("screen 4"));
        Equal(Parse("Wklej w T3 Code: wklej screen 4 do t3 code"), draftT3("wklej screen 4 do t3 code"));
        Equal(Parse("Wklej w T3 Code popraw screen 4"), draftT3("popraw screen 4"));
        Equal(Parse("Wklej do T3 Code napisz opis dla screen 4"), draftT3("napisz opis dla screen 4"));
        Equal(Parse("Zapisz na półce: wklej screen 4 do t3 code"), note(save(text, "wklej screen 4 do t3 code")));
    }

    [Fact] public void NeonAuditShelfRefusalsSavePrefixesAndNaturalVariants()
    {
        // 1. Unsupported shelf operations and spoken "spółki" mishearings stay local without executing.
        foreach (var clarify in new[] {
            "Usuń ostatni wpis z półki",
            "Skasuj screen 2 z półki",
            "Wyczyść półkę",
            "Zamknij półkę",
            "Ukryj półkę",
            "Przeczytaj pierwszy tekst z półki",
            "Edytuj opis screena 2 na półce",
            "Cofnij wklejenie z półki",
            "Wklej screen spółki do T3",
            "Wklej drugi wpis spółki do T3",
            "Skopiuj ostatni wpis spółki",
         })
            Equal(Parse(clarify), clarifyShelfTransfer, clarify);
        Equal(Parse("Nie zapisuj tego ekranu na półce"), clarifyNote);

        // Ordinary conversations, Apple Notes, and colon dictation remain untouched.
        foreach (var untouched in new[] {
            "Jak zbudować półkę na książki?",
            "Otwórz Notatki Apple",
            "Skopiuj NIP spółki",
            "Wklej screen ze schowka do T3",
            "Wklej screen.png do T3 Code",
            "Wklej 1-szy tekst.txt",
            "Wklej tekst",
            "Wklej",
         })
            Null(Parse(untouched), untouched);

        // 2. Wake prefixes, product-name destinations, feminine note adjective, literal tails & incomplete saves.
        Equal(Parse("Hej Hyperglide, zapisz na półce: kup mikrofon"), note(save(text, "kup mikrofon")));
        Equal(Parse("Hyperglide, zapisz ekran na półce"), note(save(screen, "")));
        Equal(Parse("Zapisz na Półce Hyperglide: dobry kadr"), note(save(text, "dobry kadr")));
        Equal(Parse("Dodaj nową notatkę na półkę: kup mikrofon"), note(save(text, "kup mikrofon")));
        Equal(Parse("Zapisz na półce: Hyperglide: nie usuwaj tego!"), note(save(text, "Hyperglide: nie usuwaj tego!")));
        Equal(Parse("Hej Hyperglide, zapisz na półce: wklej screen 4 do T3"), note(save(text, "wklej screen 4 do T3")));
        foreach (var incomplete in new[] {
            "Dodaj nową notatkę na półkę: …",
            "Dodaj nową notatkę na półkę",
            "Zapisz na Półce Hyperglide:",
            "Zapisz na Półce Hyperglide",
            "Hej Hyperglide, zapisz na półce",
         })
            Equal(Parse(incomplete), clarifyNote, incomplete);

        // 3. Natural phrasing, genitive noun, hyphenated ordinal, wstaw, destination-first & caption ("z podpisem").
        foreach (var (input, expected) in new[] {
            ("wklej proszę pierwszy tekst", paste(1, content: text, scope: texts)),
            ("wklej pierwszego tekstu", paste(1, content: text, scope: texts)),
            ("wklej 1-szy tekst", paste(1, content: text, scope: texts)),
            ("wstaw pierwszy tekst", paste(1, content: text, scope: texts)),
            ("wklej do T3 czwarty screen", draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)),
            ("wklej screena numer cztery z podpisem do T3", draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true)),
         })
            Equal(Parse(input), note(expected), input);

        // Unnumbered image without source but with T3 destination clarifies locally instead of hitting the model.
        foreach (var ambiguous in new[] {
            "Wklej screen z opisem do T3",
            "Wklej screen z podpisem do T3",
            "Wklej screen + opis do T3",
            "Wklej screen do T3 Code",
            "Wklej do T3 screen",
            "Wklej screen do nowego wątku w T3",
            "Wklej screen do T3 i wyślij",
         })
            Equal(Parse(ambiguous), clarifyShelfTransfer, ambiguous);
        Equal(Parse("Wklej w T3 Code: wklej screen z opisem do T3"), draftT3("wklej screen z opisem do T3"));
        Equal(Parse("Wklej w T3 Code screen nie działa"), draftT3("screen nie działa"));
    }

    /// Guard for the tolerant “Wklej pierwszy tekst”: other nouns, other destinations and negation stay with the model.
    [Fact] public void FirstTextToleranceLeavesOtherRequestsAndDictationAlone()
    {
        foreach (var untouched in new[] { "Przenieś pierwszy akapit", "Wklej pierwszy tekst do maila",
                          "Nie wklejaj pierwszego tekstu", "Wklej pierwszy test" }) {
            Null(LocalCommand.Recognize(untouched), $"Must not intercept: {untouched}");
        }
        Equal(LocalCommand.Recognize("Wklej w T3 Code text do poprawy"), LocalCommand.Of(draftT3("text do poprawy")));
    }

    [Fact] public void MisheardShelfPasteRunsAsTheCanonicalCommand()
    {
        var first = paste(1, content: text, scope: texts);
        var firstToT3 = draftT3(newThread: false, position: 1, content: text, scope: texts, activeT3Only: true);
        var fullFirst = draftT3(newThread: false, position: 1, content: text, scope: texts);
        var fourth = paste(4, content: image, scope: images);
        var fourthToT3 = draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true);
        (string, NoteCommand)[] cases = [
            ("W klej pierwszy tekst", first), ("Wklei pierwszy tekst", first), ("Wkleić pierwszy tekst", first),
            ("Wklejaj pierwszy tekst", first), ("Hej Hyperglide, wklei pierwszy tekst", first),
            ("Wklej pierwszy text", first), ("Wklej pierwszego textu", first), ("Wklej text 1 do T3 Code", firstToT3),
            ("Okej, wklej pierwszy tekst", first), ("Ok wklej pierwszy tekst", first), ("Dobra, wklej pierwszy tekst", first),
            ("No wklej pierwszy tekst", first), ("No to w klej pierwszy text", first),
            ("Okej, Hyperglide, proszę wklej pierwszy tekst", first),
            ("Wklej pierwszy tekst tutaj", first), ("Wklej tekst nr 1 teraz, ale nie wysyłaj", first),
            ("Wklej screen 4 tu", fourth), ("Wklei screen 4 tutaj do T3 Code", fourthToT3),
            ("Wklej drugi wpis teraz", paste(2, content: entry, scope: all)),
            // The full command that names the Shelf.
            ("Wkleić pierwszy tekst z półki do T3", fullFirst), ("W klej pierwszy tekst z półki do T3", fullFirst),
            ("Wklejaj pierwszy text z pułki do T3 Code", fullFirst), ("Okej, wklej pierwszy tekst z półki do T3", fullFirst),
            ("Wklei pierwszy tekst z półki do nowego wątku w T3 Code",
             draftT3(newThread: true, position: 1, content: text, scope: texts)),
        ];
        foreach (var (input, expected) in cases)
            Equal(Parse(input), note(expected), input);
        // The safeguards of the canonical form hold for the misheard one.
        foreach (var refused in new[] { "Wklei pierwszy tekst i wyślij", "Okej, wklej pierwszy text i wyślij", "Wklej drugi screen tutaj i wyślij",
                        "Wkleić pierwszy tekst z półki do T3 i wyślij" })
            Equal(Parse(refused), clarifyShelfTransfer, refused);
    }

    [Fact] public void IncompleteShelfPasteIsRefusedWithItsKindAndNumber()
    {
        (string, NoteScope?, int?)[] cases = [
            ("Wklej pierwszy", null, 1), ("Wklej drugi", null, 2), ("Okej, wklei pierwszy", null, 1), ("Wklej pierwszy do T3", null, 1),
            ("Wklej pierwszy teks", texts, 1), ("Wklej teks 3", texts, 3), ("Wklej pierwsze teksty", texts, 1),
            ("Wklej jeden tekst", texts, 1), ("Wklej jeden text", texts, 1),
            ("Wklej pierwszą notatkę", all, 1), ("Wklej notatkę nr 2 do T3 Code", all, 2),
            ("Wkleję pierwszy tekst", texts, 1), ("Wkleję drugi screen", images, 2), ("Wkleję drugi wpis", all, 2),
            ("Wkleję pierwszy tekst z półki do T3", texts, 1), ("Wkleję pierwszy teks", texts, 1),
            // An unusable number is not repeated.
            ("Wklej zerową notatkę", all, null), ("Wklej notatkę nr -2", all, null),
        ];
        foreach (var (input, scope, position) in cases)
            Equal(Parse(input), clarifyShelfPaste(scope: scope, position: position), input);
    }

    [Fact] public void ShelfPasteToleranceKeepsDictationQuotesNegationAndForeignTargets()
    {
        foreach (var untouched in new[] {
            "Przenieś pierwszy akapit", "Wklej pierwszy tekst do maila", "Wklei pierwszy tekst do maila",
            "Wklej pierwszy text do maila", "Wkleję pierwszy tekst do maila", "Wklej pierwszą notatkę do maila",
            "Wklej jeden tekst do Safari", "Nie wklejaj pierwszego tekstu", "Okej, nie wklejaj pierwszego tekstu",
            "Nie wkleję pierwszego tekstu", "Wklej pierwszy test", "Wklej mój tekst", "Wklej text", "Wklej dwa teksty",
            "Wklej „pierwszy teks”", "„Wklej pierwszy”", "Wklej: pierwszy", "Wklei: pierwszy tekst",
            "Okej, pierwszy tekst", "Wklej pierwszy text.txt", "Okej, wklej w T3: ostatni wpis z półki",
         }) {
            Null(Parse(untouched), $"Must not intercept: {untouched}");
        }
        foreach (var (input, draft) in new[] {
            ("Wklej w T3 Code text do poprawy", "text do poprawy"), ("Wklej w T3 Code text 1", "text 1"),
            ("Wklej w T3 Code: pierwszy text", "pierwszy text"), ("Wklej do T3 pierwszy", "pierwszy"),
            ("Wpisz w T3 Code: wklei pierwszy text", "wklei pierwszy text"),
         })
            Equal(Parse(input), draftT3(draft), input);
        Equal(Parse("Zapisz na półce: okej, wklej pierwszy text"),
                       note(save(text, "okej, wklej pierwszy text")));
        // Saving with an unknown noun was refused locally and still is.
        Equal(Parse("Wrzuć text na półkę"), clarifyShelfTransfer);
    }

    [Fact] public void TextToT3WithoutASourceAsksForTheSource()
    {
        foreach (var phrase in new[] {
            "Wklej tekst do T3", "wklej tekst do t3 code", "wklej tekst do t3code", "Wklej tekst do T3 Code (Beta).",
            "Wklej wpis do T3 Code", "Wklej tekst w T3", "Wstaw tekst do T3", "Wklej text do T3", "Wklej teks do T3",
            "Okej, wklei tekst do te trzy", "Hej Hyperglide, wklej tekst do T3, proszę", "Wkleję tekst do T3",
            "Wklej tekst do nowego wątku w T3", "Wklej tekst do T3, bez wysyłania", "Wklej tekst do T3 i nie wysyłaj",
            "Wklej tekst do T3 i wyślij", "Wklej tekst do T3 i od razu wyślij", "Wklej wpis do T3 Code, a potem wyślij to",
         })
            Equal(Parse(phrase), clarifyPasteSource, phrase);
        foreach (var untouched in new[] {
            "Wklej tekst", "Wklej wpis", "Wklej tekst i wyślij", "Wklej tekst ze schowka do T3", "Wklej tekst.txt do T3",
            "Wklej mój tekst do T3", "Wklej tekst do T3 i popraw testy", "Wklej tekst do maila", "Wklej tekst do maila i wyślij",
            "Nie wklejaj tekstu do T3", "Wklej „tekst” do T3", "Wklej tekst do T3: popraw testy",
         }) {
            Null(LocalCommand.Recognize(untouched), $"Must not intercept: {untouched}");
        }
        foreach (var (input, draft) in new[] {
            ("Wklej do T3: tekst", "tekst"), ("Wklej do T3: tekst i wyślij", "tekst i wyślij"),
            ("Wklej w T3 tekst popraw testy", "popraw testy"), ("Wklej w T3 tekst wyślij raport", "wyślij raport"),
            ("Wpisz w T3 Code: wklej tekst do T3", "wklej tekst do T3"),
         })
            Equal(Parse(input), draftT3(draft), input);
        Equal(Parse("Wklej tekst z półki do T3"),
                       note(draftT3(newThread: false, content: text)));
        Equal(Parse("Zapisz na półce: wklej tekst do T3"),
                       note(save(text, "wklej tekst do T3")));
    }

    [Fact] public void IncompleteShelfPasteWithASendRequestIsRefusedWithTheSameHint()
    {
        (string, NoteScope?, int?)[] cases = [
            ("Wklej pierwszy teks i wyślij", texts, 1), ("Wklej pierwszy i wyślij", null, 1),
            ("Wklej pierwszy do T3 i wyślij", null, 1), ("Wklej drugi, a potem wyślij to", null, 2),
            ("Wklej pierwsze teksty i prześlij", texts, 1), ("Wklej jeden tekst i wyślij", texts, 1),
            ("Wklej pierwszą notatkę i od razu wyślij", all, 1), ("Okej, wklei pierwszy i wyślij wiadomość", null, 1),
            ("Wkleję pierwszy tekst i wyślij", texts, 1), ("Wkleję drugi screen i wyślij", images, 2),
        ];
        foreach (var (input, scope, position) in cases)
            Equal(Parse(input), clarifyShelfPaste(scope: scope, position: position), input);
        foreach (var untouched in new[] { "Wklej pierwszy akapit i wyślij", "Wklej pierwszy i wyślij do Ani",
                          "Wklej pierwszy teks do maila i wyślij", "Wklej i wyślij", "„Wklej pierwszy” i wyślij" }) {
            Null(LocalCommand.Recognize(untouched), $"Must not intercept: {untouched}");
        }
        // A complete command with a send request keeps its own refusal.
        Equal(Parse("Wklej pierwszy tekst i wyślij"), clarifyShelfTransfer);
    }

    /// A question orders nothing: neither a corrected mishearing nor a new refusal answers it.
    [Fact] public void QuestionAboutAPasteStaysWithTheModel()
    {
        foreach (var question in new[] {
            "Okej, wkleić pierwszy tekst?", "Wkleić pierwszy tekst?", "Wklei pierwszy tekst?", "W klej pierwszy tekst ?",
            "Okej, wklej pierwszy tekst?", "Wklej pierwszy text?", "Wklej pierwszy tekst tutaj?", "Wkleję pierwszy tekst?!",
            "Wklej pierwszy?", "Wklej pierwszy teks?", "Wklej pierwszą notatkę?", "Wklej tekst do T3?",
            "Wklej pierwszy teks i wyślij go do T3?",
         }) {
            Null(LocalCommand.Recognize(question), $"Must not intercept: {question}");
        }
        // The canonical form worked with a question mark before the tolerance and still does.
        var first = paste(1, content: text, scope: texts);
        Equal(Parse("Wklej pierwszy tekst?"), note(first));
        Equal(Parse("Wklej pierwszy tekst i wyślij?"), clarifyShelfTransfer);
        // Only the end counts.
        Equal(Parse("Okej? Wklei pierwszy tekst."), note(first));
    }

    /// The grammar the user's own shortcuts are checked against: no correction, no hint, the rest unchanged.
    [Fact] public void StrictGrammarLeavesOutCorrectionsAndHintsOnly()
    {
        foreach (var tolerated in new[] {
            "W klej pierwszy tekst", "Wklei pierwszy tekst", "Okej, wklej screen do T3", "Wklej pierwszy text",
            "Wklej pierwszy tekst tutaj", "Wklej pierwszy", "Wklej tekst do T3", "Wkleję pierwszy tekst", "Wklej drugą notatkę",
         }) {
            Null(Parse(tolerated, tolerant: false), tolerated);
            NotNull(Parse(tolerated), tolerated);
        }
        foreach (var canonical in new[] {
            "Wklej pierwszy tekst", "Wklej screen 4 do T3 Code", "Wklej drugi screen z opisem", "Wklej screen do T3",
            "Wklej pierwszy tekst i wyślij", "Wklej drugi tekst z półki do nowego wątku w T3 Code", "Pokaż półkę",
            "Zapisz na półce: okej, wklej pierwszy text", "Wpisz w T3 Code: wklei tekst", "Otwórz T3 Code",
         }) {
            NotNull(Parse(canonical, tolerant: false), canonical);
            Equal(Parse(canonical, tolerant: false), Parse(canonical), canonical);
        }
    }

    [Fact] public void IncompleteShelfPasteSentToT3IsRefusedWithTheSameHint()
    {
        (string, NoteScope?, int?)[] cases = [
            ("Wklej pierwszy teks i wyślij go do T3", texts, 1), ("Wklej pierwszy teks i wyślij to do T3 Code", texts, 1),
            ("Wklej pierwszy teks, wyślij w T3", texts, 1), ("Wklej drugi teks, a potem od razu wyślij go do te trzy", texts, 2),
            ("Wklej pierwszy i wyślij wiadomość do T3 Code (Beta).", null, 1), ("Wklej pierwszy teks i wyślij go teraz do T3", texts, 1),
            ("Wklej pierwszy teks i wyślij do T3 od razu, proszę", texts, 1),
            ("Wklej pierwszą notatkę do T3 i wyślij to w T3", all, 1), ("Wkleję pierwszy tekst i wyślij go do T3", texts, 1),
        ];
        foreach (var (input, scope, position) in cases)
            Equal(Parse(input), clarifyShelfPaste(scope: scope, position: position), input);
        Equal(Parse("Wklej tekst i wyślij go do T3"), clarifyPasteSource);
        foreach (var untouched in new[] {
            "Wklej pierwszy teks i wyślij go do maila", "Wklej pierwszy teks i wyślij go do Ani w T3",
            "Wklej pierwszy teks i wyślij go do T3 i popraw testy", "Wklej pierwszy akapit i wyślij go do T3",
            "Wklej i wyślij do T3", "Wklej tekst i wyślij",
         }) {
            Null(LocalCommand.Recognize(untouched), $"Must not intercept: {untouched}");
        }
        // A complete command with a send request keeps its own refusal.
        Equal(Parse("Wklej pierwszy tekst i wyślij go do T3"), clarifyShelfTransfer);
    }

    [Fact] public void IncompleteShelfPasteSentLaterIsRefusedWithTheSameHint()
    {
        foreach (var conjunction in new[] { "a następnie", "następnie", "i następnie", "a później", "później", "po czym" }) {
            foreach (var (ending, input) in new[] {
                ("bare", $"Wklej pierwszy teks, {conjunction} wyślij"),
                ("object and T3", $"Wklej pierwszy teks, {conjunction} wyślij go do T3"),
                ("at once", $"Wklej pierwszy teks do T3 Code, {conjunction} od razu to wyślij"),
             }) {
                Equal(Parse(input), clarifyShelfPaste(scope: texts, position: 1),
                               $"{ending}: {input}");
            }
            Equal(Parse($"Wklej tekst do T3, {conjunction} wyślij"), clarifyPasteSource, conjunction);
            foreach (var untouched in new[] { $"Wklej pierwszy teks do maila, {conjunction} wyślij",
                              $"Wklej pierwszy teks, {conjunction} wyślij go do maila",
                              $"Wklej pierwszy teks, {conjunction} popraw testy" }) {
                Null(LocalCommand.Recognize(untouched), $"Must not intercept: {untouched}");
            }
        }
    }

    [Fact] public void IncompleteShelfPasteRemembersTheNewThread()
    {
        (string, NoteScope?, int?, bool)[] cases = [
            ("Wklej drugi teks do nowego wątku w T3", texts, 2, true), ("Wklej drugi w nowym wątku w T3 Code", null, 2, true),
            ("Wklej drugą notatkę do T3 w nowym wątku", all, 2, true), ("Wkleję drugi screen do nowego wątku w T3", images, 2, true),
            ("Wklej drugi teks i wyślij go do nowego wątku w T3", texts, 2, true),
            ("Wklej drugi teks do bieżącego wątku w T3", texts, 2, false), ("Wklej drugi teks do T3", texts, 2, false),
        ];
        foreach (var (input, scope, position, newThread) in cases) {
            Equal(Parse(input),
                           clarifyShelfPaste(scope: scope, position: position, newThread: newThread), input);
        }
    }

    /// Guard for the refusal of “wklej tekst do T3”: dictated words and a numbered text keep their meaning.
    [Fact] public void TextToT3RefusalLeavesDictationAndNumberedTextAlone()
    {
        Equal(LocalCommand.Recognize("Wklej do T3: tekst"), LocalCommand.Of(draftT3("tekst")));
        Equal(LocalCommand.Recognize("Wklej w T3 tekst popraw testy"), LocalCommand.Of(draftT3("popraw testy")));
        Equal(LocalCommand.Recognize("Wklej tekst 1 do T3"), LocalCommand.Of(note(draftT3(newThread: false, position: 1, content: text, scope: texts, activeT3Only: true))));
    }

    // ---- Families turned off together

    /// Every phrasing, corrected mishearing and hint of a command belongs to the one that Settings turns off.
    [Fact] public void EveryPhrasingBelongsToTheFamilyOfItsCommand()
    {
        (CommandFamily, string[])[] cases = [
            (CommandFamily.Model, new[] { "Przełącz na Astrę", "wlacz astre", "Zmień model na GPT 6.2 Sol", "Przełącz na haiku", "Wróć do Sonneta." }),
            (CommandFamily.Effort, new[] { "Ustaw poziom rozumowania na niski", "Ustaw effort na wysoki", "effort na max" }),
            (CommandFamily.SaveScreen, new[] { "Zapisz ekran na półce", "Zapisz ekran na półce z opisem: dobry kadr" }),
            (CommandFamily.Note, new[] { "Zapisz na półce: plan", "Dodaj do półki: plan" }),
            (CommandFamily.Quote, new[] { "Zapisz zaznaczenie na półce" }),
            (CommandFamily.Paste, new[] { "Zapisz schowek na półce" }),
            (CommandFamily.Recall, new[] { "Skopiuj ostatni wpis z półki", "Skopiuj drugi wpis z półki" }),
            (CommandFamily.Show, new[] { "Pokaż półkę", "Pokaż drugi wpis z półki" }),
            (CommandFamily.ShelfT3, new[] { "Wklej trzeci screen", "Wklej z półki do T3", "Wklei pierwszy tekst", "Wklej pierwszy", "Wklej tekst do T3" }),
            (CommandFamily.DraftT3, new[] { "Wpisz w T3 Code: popraw testy", "Wklej do T3: tekst" }),
            (CommandFamily.Marker, new[] { "Dodaj marker", "postaw znacznik", "Dodaj marker tutaj" }),
            (CommandFamily.Pause, new[] { "Wstrzymaj nagrywanie", "Zatrzymaj nagrywanie" }),
            (CommandFamily.Finish, new[] { "Zakończ nagrywanie", "Stop nagrywania" }),
            (CommandFamily.EndConversation, new[] { "Zakończ rozmowę", "Wyłącz rozmowę" }),
        ];
        foreach (var (family, phrases) in cases) {
            foreach (var phrase in phrases) Equal(CommandFamilyRules.OwnerOf(phrase), family, phrase);
        }
        foreach (var free in new[] { "co jest na ekranie", "Nie przełącz na Astrę", "Nie dodaj marker", "Dodaj marker i zapisz ekran",
                     "„Dodaj marker”", "Stop", "Anuluj", "Nie zapisuj na półce", "Zapisz notatkę" })
            Null(CommandFamilyRules.OwnerOf(free), free);
    }

    /// The parser alone refuses “Zapisz na półce” and leaves “Wpisz w T3 Code” to the model: they still have an owner.
    [Fact] public void CommandWithoutItsDictationStillHasAFamily()
    {
        Equal(LocalCommand.Recognize("Zapisz na półce"), LocalCommand.Of(clarifyNote));
        Null(LocalCommand.Recognize("Wpisz w T3 Code"));
        foreach (var strict in new[] { false, true }) {
            Equal(CommandFamilyRules.OwnerOf("Zapisz na półce", strict: strict), CommandFamily.Note);
            Equal(CommandFamilyRules.OwnerOf("Wpisz w T3 Code", strict: strict), CommandFamily.DraftT3);
        }
    }

    /// A closing colon hides a short paste from the parser, not from its switch. A distorted phrase stays free.
    [Fact] public void ShortPasteWithAClosingColonStillHasAFamily()
    {
        Null(LocalCommand.Recognize("Wklej pierwszy tekst:"));
        foreach (var phrase in new[] { "Wklej pierwszy tekst:", "Wklej drugi screen : ", "Wklej screen 4 do T3 Code:" })
            Equal(CommandFamilyRules.OwnerOf(phrase), CommandFamily.ShelfT3, phrase);
        foreach (var free in new[] { "Okej, wklej pierwszy tekst:", "Wklei pierwszy tekst:", "Wklej pierwszy tekst: plan", ":", "" })
            Null(CommandFamilyRules.OwnerOf(free), free);
    }

    [Fact] public void DisabledCommandGivesAwayOnlyItsOwnPrefixes()
    {
        foreach (var words in new[] { new[] { "wpisz", "w", "t3" }, new[] { "wklej", "pierwszy" } }) {
            Yes(Conflicts(words), $"{words}");
        }
        No(Conflicts(new[] { "wpisz", "w", "t3" }, disabled: CommandFamily.DraftT3));
        Yes(Conflicts(new[] { "wpisz", "w", "t3" }, disabled: CommandFamily.ShelfT3));
        No(Conflicts(new[] { "wklej", "pierwszy" }, disabled: CommandFamily.ShelfT3));
        Yes(Conflicts(new[] { "wklej", "pierwszy" }, disabled: CommandFamily.DraftT3));
    }

    // ---- Misheard T3 Code Destinations

    [Fact] public void MisheardT3CodeDestinationMatchesCanonicalShelfCommands()
    {
        var shortScreen4 = note(
            draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)
        );
        var shortScreen3 = note(
            draftT3(newThread: false, position: 3, content: image, scope: images, activeT3Only: true)
        );
        var shortScreen4WithCaption = note(
            draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true)
        );
        var fullScreen4 = note(
            draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: false)
        );
        var newThreadScreen4 = note(
            draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)
        );

        // Exact reported STT phrase and parity with canonical forms.
        Equal(Parse("Wklej screen 4 dote trzy kołd"),
                       Parse("Wklej screen 4 do T3 Code"));
        Equal(Parse("Wklej screen 4 z półki dote trzy kołd"),
                       Parse("Wklej screen 4 z półki do T3 Code"));

        // Closed list of accepted "Code" forms (existing code/kod + non-word mishearings) with both "dote" and "do te".
        var codeForms = new[] { "kod", "kołd", "kold", "kołt", "kolt", "koud", "code" };
        foreach (var form in codeForms) {
            foreach (var phrase in new[] {
                $"Wklej screen 4 dote trzy {form}",
                $"Wklej screen 4 do te trzy {form}",
                $"Wklej screen 4 dote 3 {form}",
                $"Wklej screen 4 do t3 {form}",
                $"Wklej screen 4 do t 3 {form}",
                $"Wklej screen 4 dot3 {form}",
                $"Wklej screen 4 dote3 {form}",
                $"Wklej screen cztery dote trzy {form}",
             })
            Equal(Parse(phrase, tolerant: true), shortScreen4, phrase);
            Equal(Parse($"Wklej screen 4 z półki dote trzy {form}", tolerant: true),
                           fullScreen4, form);
            Equal(Parse($"Wklej screen 4 do nowego wątku w te trzy {form}", tolerant: true),
                           newThreadScreen4, form);
        }

        (string, VoiceCommand)[] cases = [
            ("Wklej screen 4 dote trzy", shortScreen4),
            ("Wklej screen 4 dot3", shortScreen4),
            ("Wklej screen 4 dote3", shortScreen4),
            ("Wklej screen 4 dote 3", shortScreen4),
            ("Wklej screen 4 dote trzy kołd beta", shortScreen4),
            ("Wklej screen 4 dote trzy beta", shortScreen4),
            ("Wklej screen 4 dot3 beta", shortScreen4),
            ("Wklej screen 4 dote3 beta", shortScreen4),
            ("Wklej screen cztery do te trzy kołd", shortScreen4),
            ("Wklej screen 3 dote trzy kołd", shortScreen3),
            ("Wklej screen 4 z opisem dote trzy kołd", shortScreen4WithCaption),
            ("Wklej screen 4 z opisem do te trzy kołd", shortScreen4WithCaption),
            ("Wklej screen 4 dote trzy kołd, bez wysyłania", shortScreen4),
            ("Wstaw screen 4 dote trzy kołd", shortScreen4),
            ("Wklej screen 4 z półki dot3", fullScreen4),
            ("Wklej screen 4 z półki dote3", fullScreen4),
            ("Wklej screen 4 z półki dote 3 kołd", fullScreen4),
            ("Wklej screen 4 z półki dote trzy", fullScreen4),
            ("Wklej screen 4 z półki do te trzy kołd", fullScreen4),
            ("Wklej screen 4 z półki do nowego wątku w te trzy kołd", newThreadScreen4),
            ("Wklej tekst 1 dote trzy kołd", note(draftT3(newThread: false, position: 1, content: text, scope: texts, activeT3Only: true))),
            ("Wklej wpis 2 do t3 kołd", note(draftT3(newThread: false, position: 2, content: entry, scope: all, activeT3Only: true))),
        ];
        foreach (var (input, expected) in cases)
            Equal(Parse(input, tolerant: true), expected, input);

        // Strict grammar (`tolerant: false`, used by CommandAlias collision checks) stays unchanged.
        foreach (var toleratedOnly in new[] {
            "Wklej screen 4 dote trzy kołd",
            "Wklej screen 4 do te trzy kołd",
            "Wklej screen 4 dot3",
            "Wklej screen 4 dote3",
            "Wklej screen 4 dote 3 kołd",
            "Wklej screen 4 do nowego wątku w te trzy kołd",
         })
            Null(Parse(toleratedOnly, tolerant: false), toleratedOnly);
        Equal(Parse("Wklej screen 4 do t3 kołd", tolerant: false),
                       clarifyShelfTransfer);
        Equal(Parse("Wklej screen 4 z półki dote trzy kołd", tolerant: false),
                       clarifyShelfTransfer);
        Equal(Parse("Wklej screen 4 do T3 Code", tolerant: false), shortScreen4);
        Equal(Parse("Wklej screen 4 z półki do T3 Code", tolerant: false), fullScreen4);
    }

    [Fact] public void MisheardT3CodeDestinationRespectsSafetyBoundaries()
    {
        // Without an entry number, the whitelist does not match and the base result stands.
        Equal(Parse("Wklej screen do T3 Code"), clarifyShelfTransfer);
        foreach (var clarify in new[] {
            "Wklej tekst 1 do t3 kot",
            "Wklej wpis 2 w te 3 kody",
            "Wklej screen 4 do t3 cold",
            "Wklej screen 4 do t3 coat",
            "Wklej screen 4 do t3 coda",
            "Wklej screen 4 do t3 kodu",
            "Wklej screen 4 do t3 kołd QR",
            "Wklej screen 4 z półki w te trzy kold QR",
            "Wklej do T3 kołd screen 4 z półki",
         })
            Equal(Parse(clarify, tolerant: true), clarifyShelfTransfer, clarify);

        // Existing T3 dictation keeps precedence over misheard destination words.
        foreach (var (input, payload) in new[] {
            ("Wklej do T3 kot screen 4", "kot screen 4"),
            ("Wklej do T3 kołd screen 4", "kołd screen 4"),
            ("Wklej do T3 kołt screen 4", "kołt screen 4"),
            ("Wklej do T3 koud screen 4", "koud screen 4"),
            ("Wklej do T3 cold screen 4", "cold screen 4"),
            ("Wklej do T3 kody screen 4", "kody screen 4"),
            ("Wklej do T3 kodu screen 4", "kodu screen 4"),
            ("Wklej do T3 coat screen 4", "coat screen 4"),
            ("Wklej do T3 coda screen 4", "coda screen 4"),
         }) {
            Equal(Parse(input, tolerant: true), draftT3(payload), input);
            Equal(Parse(input, tolerant: false), draftT3(payload), input);
        }

        // A send request is outside the whitelist; the unchanged base grammar asks instead of acting.
        Equal(Parse("Wklej screen 4 dote trzy kołd i wyślij", tolerant: true), clarifyShelfTransfer);
        Equal(Parse("Wklej screen 4 dote trzy kołd i wyślij", tolerant: false), clarifyShelfTransfer);

        // Dictation, foreign destinations, removed real words, unnumbered/quoted/send phrases outside whitelist stay untouched (base: nil).
        foreach (var untouched in new[] {
            "napisz, że dote trzy koty śpią",
            "wklej to do trzech kodów",
            "te trzy kody są złe",
            "Wklej tekst 1 w te trzy kody",
            "Wklej tekst 1 w te trzy kody QR",
            "Wklej tekst 1 w te trzy kold QR",
            "Wklej screen 4 do te trzy kody",
            "Wklej screen 4 do te trzy kodu",
            "Wklej screen 4 do te trzy kot",
            "Wklej screen 4 do te trzy cold",
            "Wklej screen 4 do te trzy coat",
            "Wklej screen 4 do te trzy coda",
            "Wklej screen 4 dote trzy kołd QR",
            "Wklej screen 4 dot3 kołd QR",
            "Wklej screen 4 dote3 kołd QR",
            "Wklej screen 4 dote 3 kołd QR",
            "Wklej screen dote trzy kołd",
            "Wklej screen dote 3 kołd",
            "Wklej screen dot3",
            "Wklej screen dote3",
            "Wklej screen do te trzy kołd",
            "Wklej „screen 4” dote trzy kołd",
            "Wklej screen 4 do Safari",
            "Wklej screen 4 do kodu",
            "Wklej screen 4 do trzech plików",
            "Wklej screen 4 dote trzy koty",
            "Wklej screen 4 do te trzy koty",
            "Wklej screen 4 dote trzy pola",
            "Wklej screen 4 dote3kold",
            "Wklej screen 4 dot3kold",
            "Wklej screen 4 do dote trzy kołd",
            "Wklej screen 4 dote trzy kołd?",
            "Wklej screen 4: dote trzy kołd",
            "Wklej screen 4.png dote trzy kołd",
         }) {
            Null(Parse(untouched, tolerant: true), untouched);
            Null(Parse(untouched, tolerant: false), untouched);
        }
    }

    [Fact] public void MisheardT3CodeDestinationOutsideCanonicalSlotKeepsBaseResult()
    {
        (string, VoiceCommand?)[] baseCases = [
            // Round 3 audit cases: destination before entry, trailing entry noun, future tense verb.
            ("Wklej mi dote trzy kołd screen 4", null),
            ("Wklej do nowego wątku w te trzy kołd screen 4", null),
            ("Wklej mi dote trzy kołd screen 4 z półki", clarifyShelfTransfer),
            ("Wklej screen 4 dote trzy kołd tekst", null),
            ("Wkleję screen 4 dote trzy kołd", null),
            // Every other base grammar alternative where destination precedes entry or an entry noun/thread follows destination.
            ("Otwórz nowy wątek w dote trzy kołd i wklej screen 4", null),
            ("Wklej do obecnego wątku w te trzy kołd screen 4", null),
            // Final audit: a question mark inside the utterance and a current-thread phrase stay outside the whitelist.
            ("Wklej screen 4 dote trzy kołd? Bez wysyłania.", null),
            ("Wklej screen 4 do obecnego wątku w te trzy kołd", null),
            ("Skopiuj screen 4 z półki i wklej dote trzy kołd", clarifyShelfTransfer),
            ("Weź screen 4 z półki i wklej dote trzy kołd", clarifyShelfTransfer),
            ("Wklej screen 4 dote trzy kołd z opisem", null),
            ("Wklej screen 4 dote trzy kołd do nowego wątku", null),
            ("Wklej screen 4 dote trzy kołd w nowym wątku", null),
            ("Wklej tekst 1 z opisem dote trzy kołd", null),
            // An unusable number is outside the whitelist; the base grammar asks which entry is meant.
            ("Wklej screen 0 dote trzy kołd", clarifyShelfTransfer),
            ("Wklej zerowy screen dote trzy kołd", clarifyShelfTransfer),
            ("Wklej screen 2.5 dote trzy kołd", clarifyShelfTransfer),
            ("Wklej screen -4 dote trzy kołd", clarifyShelfTransfer),
            // Unnumbered Shelf requests stay .clarifyShelfTransfer (never a transfer with position: nil).
            ("Wklej z półki dote trzy kołd", clarifyShelfTransfer),
            ("Półka dote trzy kołd", clarifyShelfTransfer),
            ("Wklej screen z półki dote trzy kołd", clarifyShelfTransfer),
            ("Wklej z półki dot3", clarifyShelfTransfer),
            ("Wklej z półki dote3", clarifyShelfTransfer),
            ("Wklej z półki dote 3 kołd", clarifyShelfTransfer),
            ("Półka dot3", clarifyShelfTransfer),
            ("Półka dote3", clarifyShelfTransfer),
            ("Wklej tekst dote trzy kołd", null),
            ("Wklej pierwszy dote trzy kołd", null),
            // Double "Code" token (real + misheard or doubled misheard) never cascades.
            ("Wklej screen 4 do T3 Code kołd", clarifyShelfTransfer),
            ("Wklej screen 4 do T3 kod kołd", clarifyShelfTransfer),
            ("Wklej screen 4 do T3 Code beta kołd", clarifyShelfTransfer),
            ("Wklej screen 4 do te trzy kołd kod", null),
            ("Wklej screen 4 dote trzy kołd kołd", null),
            ("Wklej screen 4 do te trzy kołt kod", null),
            ("Wklej screen 4 dote trzy koud koud", null),
            ("Wklej screen 4 z półki do T3 Code kołd", clarifyShelfTransfer),
            ("Wklej screen 4 z półki dote trzy kołd kołd", clarifyShelfTransfer),
            // Word-bounded tolerant suffix: "opis" must not match "opisane".
            ("Wklej tekst 1 w te trzy kołd opisane", null),
            ("Wklej tekst 1 w te trzy kołt opisane", null),
            ("Wklej tekst 1 w te trzy koud opisane", null),
            ("Wklej screen 4 dote trzy kołd opisane", null),
            ("Wklej screen 4 dote trzy kołd screeny", null),
            // Destination before the entry number, in the middle, doubled, with non-paste verb, or extra text after suffix.
            ("Wklej dote trzy kołd screen 4", null),
            ("Wklej dot3 screen 4", null),
            ("Wklej dote3 screen 4", null),
            ("Wklej dote 3 kołd screen 4", null),
            ("Wklej w te trzy kołd screen 4", null),
            ("Wklej do te trzy kołt screen 4", null),
            ("Wklej do te trzy koud screen 4", null),
            ("Wklej dote trzy kołd screen 4 z półki", clarifyShelfTransfer),
            ("Wklej screen 4 dote trzy kołd z półki", clarifyShelfTransfer),
            ("Wklej screen 4 dote trzy kołd dote trzy kołd", null),
            ("Wklej screen 4 dot3 dot3", null),
            ("Wklej screen 4 dote3 dote3", null),
            ("Wklej screen 4 dote trzy kołd z opisem extra", null),
            ("Wklej screen 4 dote trzy kołd opis", null),
            ("Wrzuć screen 4 dote trzy kołd", null),
            ("Wrzuć screen 4 z półki dote trzy kołd", clarifyShelfTransfer),
        ];
        foreach (var (input, expected) in baseCases) {
            Equal(Parse(input, tolerant: true), expected, input);
            Equal(Parse(input, tolerant: false), expected, input);
        }
    }

    [Fact] public void PhrasesWithoutTolerantDestinationMatchBaseResults()
    {
        (string, VoiceCommand?, VoiceCommand?)[] cases = [
            // (input, tolerant: true, tolerant: false) — all values directly from base 45f2059
            ("Wklej screen 4", note(paste(4, content: image, scope: images)), note(paste(4, content: image, scope: images))),
            ("Wklej screen 4 do T3 Code", note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)), note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true))),
            ("Wklej screen 4 z półki do T3 Code", note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: false)), note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: false))),
            ("Wklej screen 4 do te trzy kod", note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)), note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true))),
            ("Wklej screen 4 do nowego wątku w T3 Code", note(draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false)), note(draftT3(newThread: true, position: 4, content: image, scope: images, activeT3Only: false))),
            ("Wklej screen 4 z opisem do T3 Code", note(draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true)), note(draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true))),
            ("Wklej screen 4 do T3 z opisem", note(draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true)), note(draftT3(newThread: false, position: 4, content: imageWithCaption, scope: images, activeT3Only: true))),
            ("Wklej do T3 Code screen 4", note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true)), note(draftT3(newThread: false, position: 4, content: image, scope: images, activeT3Only: true))),
            ("Wklej pierwszy tekst", note(paste(1, content: text, scope: texts)), note(paste(1, content: text, scope: texts))),
            ("Wklej pierwszy text", note(paste(1, content: text, scope: texts)), null),
            ("Wklei pierwszy tekst", note(paste(1, content: text, scope: texts)), null),
            ("W klej pierwszy tekst", note(paste(1, content: text, scope: texts)), null),
            ("Okej, wklej pierwszy tekst", note(paste(1, content: text, scope: texts)), null),
            ("Wklej pierwszy tekst tutaj", note(paste(1, content: text, scope: texts)), null),
            ("Wklej pierwszy", clarifyShelfPaste(scope: null, position: 1), null),
            ("Wklej tekst do T3", clarifyPasteSource, null),
            ("Wkleję pierwszy tekst", clarifyShelfPaste(scope: texts, position: 1), null),
            ("Wklej screen do T3", clarifyShelfTransfer, clarifyShelfTransfer),
            // Since ticket 38 (D3) a numbered entry without a named destination is pasted where the user works.
            ("Wklej screen 4 z półki", note(paste(4, content: image, scope: images)), note(paste(4, content: image, scope: images))),
            ("Wklej screen 4 do Safari", null, null),
            ("Wklej screen 4 do T3 Code i wyślij", clarifyShelfTransfer, clarifyShelfTransfer),
            ("Wklej do T3: screen 4", draftT3("screen 4"), draftT3("screen 4")),
            ("Wklej w T3 Code popraw screen 4", draftT3("popraw screen 4"), draftT3("popraw screen 4")),
            ("Wpisz w T3 Code: popraw testy", draftT3("popraw testy"), draftT3("popraw testy")),
            ("Zapisz na półce: dobry kadr", note(save(text, "dobry kadr")), note(save(text, "dobry kadr"))),
            ("Pokaż półkę", note(show), note(show)),
            ("Skopiuj ostatni wpis z półki", note(copyLatest), note(copyLatest)),
            ("Otwórz T3 Code", openT3, openT3),
            ("Ustaw effort na wysoki", effort("high"), effort("high")),
            ("Przełącz na Astrę", selectModel("codex/gpt-6.3-astra"), selectModel("codex/gpt-6.3-astra")),
            ("Ukryj pasek", hideBar, hideBar),
            ("Nowy wątek", newConversation, newConversation),
        ];
        foreach (var (input, expectedTolerant, expectedStrict) in cases) {
            Equal(Parse(input, tolerant: true), expectedTolerant, $"tolerant: {input}");
            Equal(Parse(input, tolerant: false), expectedStrict, $"strict: {input}");
        }
    }
}
