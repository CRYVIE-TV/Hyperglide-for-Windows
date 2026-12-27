using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

/// <summary>Whose words are whose, with something kept in every part. "app": the app takes them first; "": nobody, so they go on to the commands and the model.</summary>
public sealed class WholeWordsTests
{
    private static readonly Dictionary<string, string[]> Table = new()
    {
        [""] =
        [
            "tak", "nie", "cofnij", "undo", "stop", "przerwij", "pokaż", "co dalej", "co dalej?", "przypomnij mi o tym", "zapamiętaj to", "2", "jutro", "później", "zrób to", "jasne",
            "wznów", "dokończ", "kontynuuj", "anuluj", "nieważne", "dzięki", "yes", "no", "sure", "do it", "show me", "what's next", "what's next?", "remind me about it", "remember this",
            "continue", "cancel", "never mind", "co robisz", "wróć do oferty", "go back to the task about the offer", "co znalazłeś?", "what did you find?", "pokaż źródła",
            "przestań szukać", "stop the research", "co mam zaplanowane", "what's in my schedule", "w poniedziałek o 8 w tle porównaj ceny", "ile AI dziś zużyło", "faktura",
            "pokaż proponowaną procedurę", "jaki jest stan komputera", "cofnij przeniesienie plików", "undo the last move of files", "przenieś te pliki z powrotem",
            "co mam jutro w kalendarzu", "dodaj do kalendarza spotkanie jutro o 10", "add a meeting to my calendar tomorrow at 10", "znajdź plik z umową", "posprzątaj pulpit",
            "otwórz Excela", "open Notepad", "otwórz wikipedia.org w nowej karcie", "napisz maila do Anny, że się spóźnię", "email sam that I'm running late",
            "napisz na WhatsAppie do mamy, że już jadę", "jaka jest pogoda", "what time is it", "opowiedz mi dowcip", "przewiń w dół", "zamknij to okno", "głośniej", "włącz muzykę",
            "skopiuj to", "kup bilety do kina", "wyłącz komputer", "zadzwoń do mnie za 10 minut", "call me when it's done", "co nowego", "jakie mam powiadomienia", "przełącz na model Opus",
            "nowa rozmowa", "ukryj się", "przetłumacz zaznaczony tekst", "streść tę stronę", "what is on the screen", "napisz w Wordzie: mój cel to spokój",
            "zaznacz zadanie 1 jako zrobione w Trello", "dodaj zadanie w Todoist na jutro", "uruchom ponownie komputer", "uruchom testy", "pokaż pliki pobrane", "pokaż mi zadania na Jirze",
            "usuń ostatni slajd", "dokończ zdanie", "wróć do poprzedniej strony", "cofnij ostatnią zmianę w Wordzie", "undo the last change in Word",
            "przypomnij mi, jak się nazywa stolica Peru",
            "popraw się", "popraw ten tekst", "ulepsz to zdjęcie", "zaproponuj ulepszenia tej strony", "jak mogę się poprawić", "suggest improvements to this email", "how can I improve",
        ],
        ["app"] =
        [
            "zatrzymaj wszystko", "stop everything", "co o mnie pamiętasz",
        ],
        ["Background"] =
        [
            "co robisz w tle", "what are you doing in the background", "pokaż wynik zadania w tle", "wynik zadania 1 w tle", "przerwij zadanie w tle", "stop all background tasks",
            "zrób to, co proponujesz", "wykonaj propozycję", "accept the proposal", "wznów zadanie w tle", "dokończ zadanie 1 w tle", "w tle porównaj ceny pralek i lodówek",
            "in the background, compare ovens", "porównaj w tle dwa plany treningowe",
        ],
        ["LongTasks"] =
        [
            "dokończ zadanie", "dokończ zadanie 1", "wróć do zadania o ofercie", "co zostało do zrobienia", "finish the task", "what is left to do",
        ],
        ["Research"] =
        [
            "sprawdź w internecie, kiedy jest przesilenie", "sprawdź w internecie i w tle ceny paneli", "look up the height of Rysy", "find out when the next solar eclipse is",
            "poszukaj informacji o Peru",
        ],
        ["Goals"] =
        [
            "mój cel: przebiec maraton do 11 marca", "my goal: read twenty books by December", "dodaj cel nauczyć się pływać", "jak idą moje cele", "how are my goals going",
            "pokaż moje cele", "co dalej z hiszpańskim", "co dalej z celem hiszpański", "zrobiłem 3 lekcje w celu hiszpański", "wstrzymaj cel hiszpański", "wznów cel hiszpański",
            "wróć do celu hiszpański", "usuń cel hiszpański", "dodaj krok kupić zeszyt do celu hiszpański",
        ],
        ["Initiative"] =
        [
            "przypomnij mi o celu hiszpański jutro o 10", "przypomnij mi jutro o 9 o fakturach", "przypomnij mi za 20 minut o praniu", "remind me tomorrow at 9 to call the bank",
            "remind me in 20 minutes about the laundry", "codziennie o 18 sprawdź miejsce na dysku", "co mam w harmonogramie", "usuń przypomnienie 1", "usuń przypomnienie o śmieciach",
            "usuń wszystkie przypomnienia", "jutro o 10 zrób fakturę dla Nowaka", "jutro o 9 sprawdź w internecie kurs euro", "raport poranny", "pokaż raport poranny",
            "wyłącz raport poranny", "morning report at 7:30", "ustaw limit AI na 300", "how much AI did you use today", "cisza nocna od 23 do 7", "powiadamiaj mnie o mailach od Anny",
            "nie powiadamiaj mnie o mailach od Anny",
        ],
        ["Procedures"] =
        [
            "zrób fakturę dla Kowalskiego", "uruchom procedurę faktura", "pokaż procedurę faktura", "usuń procedurę faktura", "zapisz procedurę kopia: otwórz folder, potem skopiuj go",
            "zrób z tego procedurę", "moje procedury", "show my procedures", "save a procedure backup: open the folder, then copy it", "run the procedure faktura",
        ],
        ["Improvements"] =
        [
            "jak możesz się poprawić", "co byś w sobie poprawił?", "zaproponuj swoje ulepszenia", "how can you improve", "pokaż swoje ulepszenia", "jak działają twoje ulepszenia", "how are your improvements doing?",
            "cofnij ulepszenie", "undo your last improvement",
        ],
        ["Care"] =
        [
            "ile mam miejsca na dysku", "how much free space is left on my drive?", "jaka jest temperatura karty", "co spowalnia komputer", "what's slowing the PC?",
        ],
    };

    [Fact] public void EverySentenceReachesItsPart()
    {
        Assert.True(Table.Sum(t => t.Value.Length) >= 120);
        var wrong = new List<string>();
        foreach (var (part, sentences) in Table)
            foreach (var words in sentences)
            {
                using var rig = new WholeRig();
                rig.HasEverything();
                rig.Host.Now += TimeSpan.FromMinutes(6); // Long after anything was asked.
                if (rig.Say(words) is var by && by != part) wrong.Add($"\"{words}\": {by}, not {part}");
            }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }
}
