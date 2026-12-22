using System.Text;
namespace Hyperglide.Commands;

/// <summary>One row each of the table that rules an interpretation by the model out.</summary>
[Flags]
public enum ShelfHardReasons
{
    None = 0, Negation = 1,
    /// <summary>"… i wyślij", Enter.</summary>
    Sending = 2,
    /// <summary>Zero, negative, a fraction (also in words) or two numbers.</summary>
    UnusableNumber = 4,
    QuoteOrColon = 8,
    /// <summary>Two entries at once, also an image and a text.</summary>
    SeveralEntries = 16,
    /// <summary>The grammar itself answers with a hint about the paste, its source or a note.</summary>
    GrammarHint = 32,
    /// <summary>"spółki" heard for "z półki".</summary>
    MisheardShelf = 64,
    /// <summary>From the Shelf to a destination other than T3 Code or the field the user works in.</summary>
    OtherDestination = 128,
    OntoShelf = 256,
    /// <summary>A question (also by its mark alone, except "Możesz …?") or a subordinate clause.</summary>
    QuestionOrClause = 512,
    NewThreadWithoutT3 = 1024,
    SecondAction = 2048,
    /// <summary>Delete, clear, edit, read, close or undo.</summary>
    OtherVerb = 4096,
}

/// <summary>Whether the model may interpret a sentence about the Shelf. It never changes what VoiceGrammar.Parse returns.</summary>
public sealed record ShelfRequestAssessment(bool IsQualified, ShelfHardReasons HardReasons)
{
    public bool AllowsInterpretation => IsQualified && HardReasons == ShelfHardReasons.None;
}

public enum ShelfOperation { Paste, Copy, Show }
public enum ShelfDestination { Here, T3, T3New }

/// <summary>What a qualified request says by itself, read without the model. The answer is compared with it, so that neither a
/// caption nor a mistake of the model changes the command, the destination or the entry. Number is null when the sentence
/// names none ("ostatni" is 1).</summary>
public sealed record ShelfRequestFacts(ShelfOperation Operation, NoteScope Scope, int? Number, ShelfDestination Destination,
    bool IsCurrentThread, bool HasCaption)
{
    public CommandFamily Family => Operation switch
    {
        ShelfOperation.Paste => CommandFamily.ShelfT3, ShelfOperation.Copy => CommandFamily.Recall, _ => CommandFamily.Show,
    };
}

public static partial class VoiceGrammar
{
    /// <summary>fromAssistantShortcut: the text is the expansion of the user's own shortcut to the assistant, which never qualifies.</summary>
    public static ShelfRequestAssessment AssessShelfRequest(string text, bool fromAssistantShortcut) => Requests.Assess(text, fromAssistantShortcut);
    /// <summary>The facts of a request AssessShelfRequest allows. Null when one of them is unclear: no answer could then be
    /// checked, so the model isn't asked.</summary>
    public static ShelfRequestFacts? FactsOfShelfRequest(string text) => Requests.Facts(text);

    // Nested, so that its tables are built after those of the grammar.
    private static class Requests
    {
        private static readonly HashSet<string> PasteForms = ["wklej", "wkleic", "wklei", "wklejaj", "wstaw", "wstawic", "wrzuc", "wrzucic",
            "przenies", "przeniesc", "zalacz", "zalaczyc", "dolacz", "dolaczyc"];
        private static readonly HashSet<string> CopyForms = ["skopiuj", "skopiowac", "kopiuj", "kopiowac", "pobierz", "pobrac"];
        private static readonly HashSet<string> ShowForms = ["pokaz", "pokazac", "pokazuj", "wyswietl", "wyswietlic", "wyswietlaj",
            "otworz", "otworzyc", "otwieraj", "wybierz", "wybrac", "zaznacz", "zaznaczyc"];
        private static readonly HashSet<string> Operations = [.. PasteForms, .. CopyForms, .. ShowForms];
        /// <summary>Said before the verb and skipped. Longer ones first.</summary>
        private static readonly string[][] Openings = [.. Introductions, ["czy", "mozesz"], ["mozesz"], ["wez"], ["prosze"], ["sluchaj"],
            ["chce"], ["chcialbym"], ["chcialabym"], ["hej"], ["hyperglide"]];
        private static readonly HashSet<string> OpeningWords = [.. Openings.SelectMany(o => o)];
        private static readonly HashSet<string> ImageNouns = ["screen", "screena", "screenu", "screenshot", "screenshota", "skrin", "skrina",
            "zrzut", "zrzutu", "obraz", "obrazu", "obrazek", "obrazka", "zdjecie"];
        private static readonly HashSet<string> TextNouns = ["tekst", "tekstu", "text", "textu"];
        private static readonly HashSet<string> EntryNouns = [.. ImageNouns, .. TextNouns, "wpis", "wpisu", "notatka", "notatke"];
        /// <summary>Several entries at once. "zdjęcia" and "notatki" may also be the genitive of one; which is meant can't be told
        /// from the word, so they are refused on purpose.</summary>
        private static readonly HashSet<string> PluralNouns = ["screeny", "screenshoty", "skriny", "zrzuty", "obrazy", "obrazki", "zdjecia",
            "teksty", "wpisy", "notatki"];
        /// <summary>Words that may stand before the first verb, besides nouns and numbers. Any other may be a verb itself.</summary>
        private static readonly HashSet<string> NonVerbs = ["mi", "i", "oraz", "plus", "z", "do", "w", "ten", "ta", "tego", "tej", "mojej",
            "naszej", "polki", "polka", "ekranu", "nr", "numer", "opis", "podpis", "opisem", "podpisem", "jego", "t3", "nowy", "nowego", "nowym",
            "watek", "watku", "tu", "tutaj", "teraz"];
        private static readonly HashSet<string> ClipboardWords = ["schowek", "schowka", "schowku", "schowkiem", "schowkowi", "clipboard", "clipboardu"];
        private static readonly HashSet<string> PlacePrepositions = ["do", "w", "we", "na", "pod", "nad", "po", "przy", "przed", "za", "obok", "kolo",
            "miedzy", "pomiedzy", "ku", "u", "dla", "ponizej", "powyzej", "wewnatrz"];
        /// <summary>What may follow "półka" when it means the Shelf. Another word ("z półki sklepowej") may describe a different one.</summary>
        private static readonly HashSet<string> AfterShelf = [.. PlacePrepositions, "i", "oraz", "plus", "a", "potem", "nastepnie", "pozniej", "mi",
            "ten", "z", "razem", "wraz", "tu", "tutaj", "teraz", "t3"];
        private static readonly HashSet<string> FractionWords = ["minus", "pol", "poltora", "poltorej", "polowa", "polowe", "polowy", "polowke",
            "cwierc", "cwierci", "cwiartka", "cwiartke"];
        private static readonly HashSet<string> OtherVerbs = ["usun", "usunac", "skasuj", "skasowac", "wyczysc", "wyczyscic", "edytuj", "edytowac",
            "przeczytaj", "przeczytac", "zamknij", "zamknac", "cofnij", "cofnac"];
        private static readonly string[][] Questions = [["jak"], ["gdzie"], ["dlaczego"], ["czemu"], ["kiedy"], ["czy", "moge"], ["czy", "da", "sie"]];
        private static readonly HashSet<string> CaptionWords = ["opis", "opisu", "opisem", "podpis", "podpisu", "podpisem"];

        private const string SendingPattern = SendVerbPattern + @"|\b(?:wyslac|wysylac|przeslac|przesylac|opublikowac|nadaj|nadac|poslij|poslac|send|submit"
            + "|zatwierdz|zatwierdzic|wysylka|wysylki|wysylke|wyslaniem|wysylaniem|przeslaniem|(?:enter|return)(?:a|em)?)\\b";
        private const string OntoShelfPattern = @"(?:na|do) (?:(?:moja|moje|mojej|te|tej|nasza|nasze|naszej) )?(?:polke|polce|polki)\b";
        /// <summary>The place where the user works now, the only one besides T3 Code that is no other destination.</summary>
        private const string HerePattern = "(?:w to pole|w tym polu|tutaj|tu)";
        /// <summary>"z wykresem za marzec" describes the entry. "za tydzień" may tell when to act, so only months count.</summary>
        private const string MonthPattern = "za (?:styczen|luty|marzec|kwiecien|maj|czerwiec|lipiec|sierpien|wrzesien|pazdziernik|listopad|grudzien)";
        /// <summary>Any preposition of a place counts, unless what follows is known. "po prostu" and "po czym" name no place.</summary>
        private static readonly string OtherDestinationPattern = @"\b(?!(?:" + ThreadPattern + "|(?:do|w) t3|" + HerePattern + "|po prostu|po czym|"
            + MonthPattern + @")\b|" + OntoShelfPattern + ")(?:" + string.Join('|', PlacePrepositions) + @") \w";
        private const string ConnectorPattern = "(?:i|oraz|plus|a|potem|nastepnie|pozniej|po czym)";
        /// <summary>Words that add no action to the one before them.</summary>
        private const string KnownPlacePattern = "(?:z (?:(?:mojej|tej|naszej) )?polki(?: hyperglide)?|" + DestinationPattern + "|" + HerePattern + "|teraz)";
        /// <summary>After a connector: the caption of the same entry and nothing else until the end or the next connector.</summary>
        private const string CaptionTailPattern = "^(?:z (?:jego )?(?:opisem|podpisem)|(?:jego )?(?:opis|podpis))(?: " + KnownPlacePattern + @"\b)*(?:$| "
            + ConnectorPattern + @"\b)";
        /// <summary>After "weź/skopiuj &lt;entry&gt; i wklej": that entry again and a place.</summary>
        private static readonly string PastePairPattern = "^(?: (?:mi|go|ja|je|to|tam|prosze|z (?:jego )?(?:opisem|podpisem)|" + KnownPlacePattern + @")\b)*(?:$| "
            + ConnectorPattern + @"\b| " + OtherDestinationPattern + ")";
        private const string PlaceUnit = "^" + HerePattern + "(?= |$)";
        private const string AnchorUnit = "^(?:z (?:(?:mojej|tej|naszej) )?(?:polki|polka)(?: hyperglide)?|" + DestinationPattern + "|" + ThreadPattern + ")(?= |$)";
        private const string FillerUnit = "^(?:prosze|mi|ten|teraz|nr|numer|po prostu|(?:razem |wraz )?z (?:jego |tym )?(?:opisem|podpisem)|" + MonthPattern + ")(?= |$)";
        private const string CaptionUnit = "^(?:(?:razem |wraz )?z (?:jego |tym )?(?:opisem|podpisem)|(?:i|oraz|plus) (?:jego )?(?:opis|podpis))(?= |$)";
        /// <summary>Common orders that are none of the three operations.</summary>
        private const string OrderPattern = @"^(?:\w+(?:pisz|nij|uj)|dodaj|podaj|oddaj|nagraj|odczytaj|czekaj|poczekaj|zrob|zmien"
            + "|zamien|popraw|sprawdz|znajdz|stworz|utworz|uruchom|odpal|wlacz|wylacz|przelacz|przesun|przetlumacz|streszcz"
            + "|powiedz|zadzwon|przejdz|wroc|odloz|schowaj|ukryj|obroc|skroc|ocen|porownaj|usun|policz|powieksz|pomniejsz|zmniejsz|wyczysc)$";
        /// <summary>The denominator of a fraction, by the endings of an ordinal: "setną", "trzecich", "dwudziestej".</summary>
        private const string DenominatorPattern = "^(?:drug(?:a|ie|iej|ich)|trzeci(?:a|e|ej|ch)|(?:czwart|piat|szost|siodm|osm|dziewiat"
            + @"|\w*(?:dziesiat|nast|dziest|setn|tysieczn|milionow))(?:a|e|ej|ych))$";
        /// <summary>Words that point at an entry in a way that can't be checked: other forms of numbers and places relative to another
        /// entry. "drugi od końca" would even pass for the second one.</summary>
        private const string UncheckedPositionPattern = "^(?:"
            + "(?:pierwsz|drug|trzec|czwart|piat|szost|siodm|osm|dziewiat|dziesiat|ostatn|najnowsz|setn)(?:y|i|a|e|ego|iego|emu|iemu|ym|im|ej|iej|ych|ich|ymi|imi)"
            + "|jedn(?:a|o|e|ego|emu|ym|ej|ych)|dwie|dwoch|dwom|dwoma|trzech|trzem|trzema|czterech|czterem|czterema"
            + "|pieciu|szesciu|siedmiu|osmiu|dziewieciu|dziesieciu|(?:jedyn|dwoj|troj|czwor|piat|szost|siodem|osem|dziewiat|dziesiat)k(?:a|e|i|o|ie)"
            + @"|\w+(?:nascie|nast\w*|dziesci|dziesiat|dziest\w*)|sto|dwiescie|trzysta|czterysta|(?:piec|szesc|siedem|osiem|dziewiec)set|tysi[ae]c\w*"
            + @"|(?:przedostatni|poprzedni|kolejn|nastepn|najstarsz|starsz|nowsz|najswiezsz|wczesniejsz|pozniejsz|srodkow)\w*"
            + "|ostatnio|konca|koncu|poczatku|para|pare|kilka|oba|obie|wszystkie|wszystko)$";
        private const string NewThreadWords = @"\bnow(?:y|ego|ym) wat(?:ek|ku)\b";

        private static bool IsEntry(string word) => EntryNouns.Contains(word) || PluralNouns.Contains(word);
        private static bool IsNonVerb(string word) => NonVerbs.Contains(word) || IsEntry(word) || IsNumber(word);
        private static string From(IReadOnlyList<string> words, int index) => string.Join(' ', words.Skip(index));

        public static ShelfRequestAssessment Assess(string text, bool fromAssistantShortcut)
        {
            var original = text.Trim();
            var tokens = CommandText.Tokenize(original);
            // "… bez wysyłania" at the end only repeats what always holds, so it is no negation.
            var phrase = Phrase(CollapseOrdinals(tokens, original)).Sub(SafeSuffixPattern, "");
            var words = phrase.SplitWords().ToList();
            bool fromShelf = NamesShelf(words) && !NamesOtherSource(tokens, original);
            bool qualified = !fromAssistantShortcut && tokens.Count > 0 && tokens[0].Start == 0 && fromShelf
                && words.Any(EntryNouns.Contains) && FirstVerbIsOperation(words);

            var reasons = ShelfHardReasons.None;
            void Add(ShelfHardReasons reason, bool when) { if (when) reasons |= reason; }
            Add(ShelfHardReasons.Negation, ContainsNegation(words));
            Add(ShelfHardReasons.Sending, phrase.Matches(SendingPattern) || original.AsSpan().IndexOfAny("⏎↵↩") >= 0);
            Add(ShelfHardReasons.UnusableNumber, HasUnusableNumber(words) || HasNegativeNumber(original));
            Add(ShelfHardReasons.QuoteOrColon, original.Contains(':') || CommandText.ContainsQuotes(original));
            Add(ShelfHardReasons.SeveralEntries, words.Count(EntryNouns.Contains) > 1 || words.Any(PluralNouns.Contains));
            Add(ShelfHardReasons.GrammarHint, Parse(text) is VoiceCommand.ClarifyPasteSource or VoiceCommand.ClarifyNote or VoiceCommand.ClarifyShelfPaste);
            Add(ShelfHardReasons.MisheardShelf, words.Any(w => w is "spolki" or "spulki"));
            Add(ShelfHardReasons.OtherDestination, fromShelf && phrase.Matches(OtherDestinationPattern));
            Add(ShelfHardReasons.OntoShelf, phrase.Matches(@"\b" + OntoShelfPattern));
            Add(ShelfHardReasons.QuestionOrClause, IsUnpoliteQuestion(original, words) || IsQuestionOrClause(words));
            Add(ShelfHardReasons.NewThreadWithoutT3, phrase.Matches(NewThreadWords) && !words.Contains("t3"));
            // "screen 1 i tekst 2" is refused as such; it asks for no other action.
            bool more = (reasons & (ShelfHardReasons.SeveralEntries | ShelfHardReasons.UnusableNumber)) != 0;
            Add(ShelfHardReasons.SecondAction, Enumerable.Range(0, words.Count).Any(i => StartsSecondAction(words, i, more)));
            if (fromShelf) reasons |= AfterOperation(words, Pauses(tokens, original), Instrumentals(tokens, original));
            Add(ShelfHardReasons.OtherVerb, words.Any(OtherVerbs.Contains));
            return new(qualified, reasons);
        }

        /// <summary>The words without the wake phrase, with the Shelf, "wklej" and T3 spelled one way.</summary>
        private static string Phrase(List<string> words) =>
            NormalizeT3(RequestText(words).Sub(@"\bpul(k[aei]|ce)\b", "pol$1").Sub(@"\bw klej\b", "wklej"), true);

        /// <summary>The indices, in the words of Phrase, before which the user paused. The dot of an ordinal ("2. wpis") is no pause.</summary>
        private static HashSet<int> Pauses(List<Token> tokens, string original)
        {
            var result = new HashSet<int>();
            for (int i = 1; i < tokens.Count; i++)
            {
                var gap = Gap(tokens, original, i);
                if (gap.AsSpan().IndexOfAny(",.;!…—–()\n") < 0 && !gap.Contains(" - ")) continue;
                if (gap.StartsWith('.') && IsNumeric(tokens[i - 1].Normalized) && IsEntry(tokens[i].Normalized)) continue;
                // The words before the pause, counted after the same rewriting. The last one only keeps "proszę" in place.
                List<string> before = [.. CollapseOrdinals(tokens[..i], original), "x"];
                result.Add(Phrase(before).SplitWords().Length - 1);
            }
            return result;
        }

        /// <summary>"z wykresem", "z mapą": the instrumental describes the entry, while the genitive ("z pliku") names a source. Read
        /// before diacritics are dropped, because "mapą" and "maila" would look alike.</summary>
        private static bool IsInstrumental(Token token, string original)
        {
            var word = original[token.Start..token.End].ToLowerInvariant().Normalize(NormalizationForm.FormC);
            return word.Length > 2 && new[] { "em", "ą", "ami", "ymi", "imi", "ym", "im" }.Any(e => word.EndsWith(e, StringComparison.Ordinal));
        }
        private static HashSet<string> Instrumentals(List<Token> tokens, string original) =>
            [.. tokens.Where(t => IsInstrumental(t, original)).Select(t => t.Normalized)];

        /// <summary>"z" or "ze" before anything but the Shelf and a description of the entry.</summary>
        private static bool NamesOtherSource(List<Token> tokens, string original)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Normalized is not ("z" or "ze")) continue;
                int next = i + 1;
                if (next + 1 < tokens.Count && tokens[next].Normalized is "mojej" or "tej" or "naszej" or "jego" or "tym") next++;
                if (next >= tokens.Count) return true;
                if (tokens[next].Normalized is not ("polki" or "polka" or "pulki" or "pulka") && !IsInstrumental(tokens[next], original)) return true;
            }
            return false;
        }

        /// <summary>Reads what follows the first operation. Until the source, a place or a pause the entry may be described freely
        /// ("screen o sprzedaży"), only not with another order. After it every word must belong to a known continuation.</summary>
        private static ShelfHardReasons AfterOperation(List<string> words, HashSet<int> pauses, HashSet<string> descriptions)
        {
            int operation = words.FindIndex(Operations.Contains);
            if (operation < 0) return ShelfHardReasons.None;
            bool hasEntry = words.Take(operation).Any(IsEntry), closed = false;
            bool hasSource = false; // "Wklej z półki. Obróć screen 2": a pause after the source ends the command too.
            int placeEnd = -1, index = operation + 1;
            while (index < words.Count)
            {
                var word = words[index];
                var rest = From(words, index);
                int Length(string pattern) => CommandText.Rx(pattern).Match(rest) is { Success: true } m ? m.Value.SplitWords().Length : 0;
                if ((hasEntry || hasSource) && pauses.Contains(index)) closed = true;

                if (Length("^" + ConnectorPattern + "(?= |$)") > 0)
                {
                    // StartsSecondAction checks everything after a connector. Only "skopiuj i wklej screen 2" goes on.
                    if (hasEntry || word is not ("i" or "oraz") || !IsTakeAndPaste(words, index, words.Skip(index + 1).ToList())) return ShelfHardReasons.None;
                    int paste = words.FindIndex(index + 1, Operations.Contains);
                    if (paste < 0) return ShelfHardReasons.None;
                    index = paste + 1;
                    continue;
                }
                // Each of these is a hard reason already, and what follows belongs to it.
                if (Negations.Contains(word)) return ShelfHardReasons.None;
                if (word is "jak" or "gdzie" or "ze" or "zeby" && words.Skip(index + 1).Any(Operations.Contains)) return ShelfHardReasons.None;

                if (Length(PlaceUnit) is > 0 and var place)
                {
                    index += place;
                    // "wklej tu drugi screen": before the entry only a named field must stand alone.
                    if (hasEntry || word == "w") placeEnd = index;
                    if (hasEntry) closed = true;
                    continue;
                }
                if (Length(AnchorUnit) is > 0 and var anchor)
                {
                    index += anchor;
                    hasSource = true;
                    if (hasEntry) closed = true;
                    continue;
                }
                if (Length(FillerUnit) is > 0 and var filler) { index += filler; continue; }
                if (IsEntry(word) || IsNumber(word)) { hasEntry |= IsEntry(word); index++; continue; }
                if (word is "z" or "ze" && words.Skip(index + 1).TakeWhile(descriptions.Contains).Count() is > 0 and var described) { index += described + 1; continue; }
                // Another destination, or cut off before it was named.
                if (PlacePrepositions.Contains(word)) return index + 1 == words.Count ? ShelfHardReasons.OtherDestination : ShelfHardReasons.None;
                if (Operations.Contains(word) || word.Matches(OrderPattern)) return ShelfHardReasons.SecondAction;
                if (index == placeEnd && !pauses.Contains(index)) return ShelfHardReasons.OtherDestination; // "w to pole Safari"
                if (closed) return ShelfHardReasons.SecondAction;
                index++;
            }
            return ShelfHardReasons.None;
        }

        private static int OpeningLength(List<string> words, int index) => Openings.FirstOrDefault(o => words.StartsWith(index, o))?.Length ?? 0;
        private static int Start(List<string> words)
        {
            int start = 0;
            while (start < words.Count && OpeningLength(words, start) is > 0 and var length) start += length;
            return start;
        }

        /// <summary>The Shelf is the source in one of three ways: "z [mojej] półki", its mishearing "z półką" right after the number of
        /// an entry, or "Półka, wklej …" at the start.</summary>
        private static bool NamesShelf(List<string> words)
        {
            if (words.Any(ClipboardWords.Contains)) return false;
            int start = Start(words);
            if (start + 1 < words.Count && words[start] == "polka" && (Operations.Contains(words[start + 1]) || OpeningLength(words, start + 1) > 0)) return true;
            for (int i = 0; i < words.Count; i++)
            {
                bool genitive = words[i] == "polki";
                if (!genitive && words[i] != "polka") continue;
                int source = i - 1;
                if (genitive && source > 0 && words[source] is "mojej" or "tej" or "naszej") source--;
                if (source < 0 || words[source] != "z" || !genitive && (source == 0 || !IsNumber(words[source - 1]))) continue;
                if (i + 1 >= words.Count) return true;
                var next = words[i + 1];
                if (AfterShelf.Contains(next) || IsEntry(next) || IsNumber(next) || Operations.Contains(next) || OpeningLength(words, i + 1) > 0) return true;
            }
            return false;
        }

        private static bool FirstVerbIsOperation(List<string> words)
        {
            for (int i = 0; i < words.Count;)
            {
                if (Operations.Contains(words[i])) return true;
                int opening = OpeningLength(words, i);
                if (opening == 0 && !IsNonVerb(words[i])) return false;
                i += Math.Max(opening, 1);
            }
            return false;
        }

        private static bool HasUnusableNumber(List<string> words)
        {
            var numbers = words.Where(IsNumber).ToList();
            static bool IsFeminine(string w) => w is "jedna" or "jedno" or "dwie"; // no position on their own
            // "jedną setną", "dziesiątą część": a counted ordinal is a denominator, also one too high for a position.
            for (int i = 0; i + 1 < words.Count; i++)
                if ((IsFeminine(words[i]) || IsNumeric(words[i]) || CardinalPosition(words[i]) is not null) && words[i + 1].Matches(DenominatorPattern)
                    || words[i + 1] is "czesc" or "czesci" && words[i].Matches(DenominatorPattern)) return true;
            return numbers.Count + words.Count(IsFeminine) > 1 || words.Any(FractionWords.Contains)
                || numbers.Any(n => (Digits(n) ?? CardinalPosition(n) ?? OrdinalPosition(n) ?? 0) == 0);
        }

        /// <summary>A question mark anywhere, except the one closing "Czy możesz …?" or "Możesz …?".</summary>
        private static bool IsUnpoliteQuestion(string original, List<string> words)
        {
            int mark = original.AsSpan().IndexOfAny('?', '？');
            if (mark < 0) return false;
            return !words.Take(Start(words)).Contains("mozesz") || original.Skip(mark).Any(char.IsLetterOrDigit);
        }

        private static bool IsQuestionOrClause(List<string> words)
        {
            int start = Start(words);
            if (Questions.Any(q => words.StartsWith(start, q))) return true;
            // A polite "czy możesz" is an introduction. Any other "czy" asks or offers a choice.
            if (words.Skip(start).Contains("czy")) return true;
            int operation = words.FindLastIndex(Operations.Contains);
            // "że" is normalized to "ze". The preposition is never needed before the verb of a request.
            return operation >= 0 && words.Take(operation).Any(w => w is "jak" or "gdzie" or "ze" or "zeby");
        }

        /// <summary>The word at index connects something to the request. Only the caption of the entry and "weź/skopiuj … i wklej"
        /// belong to the same action. Everything else is a second one.</summary>
        private static bool StartsSecondAction(List<string> words, int index, bool hasMoreEntries)
        {
            var phrase = From(words, index);
            var connector = CommandText.Rx("^" + ConnectorPattern + @"\b").Match(phrase);
            if (!connector.Success) return false;
            var next = phrase[connector.Length..].SplitWords().ToList();
            if (string.Join(' ', next).Matches(CaptionTailPattern)) return false;
            if (words[index] is "i" or "oraz" && IsTakeAndPaste(words, index, next)) return false;
            return !hasMoreEntries || next.Count == 0 || !IsEntry(next[0]) && !IsNumber(next[0]);
        }

        /// <summary>"Weź screen 2 z półki" + "wklej [go] [tutaj]", or "weź" + "wklej screen 2 z półki".</summary>
        private static bool IsTakeAndPaste(List<string> words, int count, List<string> next)
        {
            var before = words.Take(count).ToList();
            var rest = next.SkipWhile(w => w is "mi" or "prosze").ToList();
            if (rest.Count == 0 || !PasteForms.Contains(rest[0]) || !before.Any(w => w == "wez" || CopyForms.Contains(w))
                || !before.All(w => CopyForms.Contains(w) || IsNonVerb(w) || OpeningWords.Contains(w))) return false;
            return !before.Any(IsNonVerb) || string.Concat(rest.Skip(1).Select(w => " " + w)).Matches(PastePairPattern);
        }

        /// <summary>What may come right after a numbered entry: nothing, the source, a destination, the current place, the caption,
        /// "proszę" or "z" with a description. Anything else may count something other than entries.</summary>
        private static bool MayFollowNumber(List<string> next, HashSet<string> descriptions)
        {
            var rest = next.SkipWhile(w => w == "prosze").ToList();
            if (rest.Count == 0 || rest[0] is "z" or "ze" && rest.Count > 1 && descriptions.Contains(rest[1])) return true;
            var phrase = string.Join(' ', rest);
            return phrase.Matches(AnchorUnit) || phrase.Matches(PlaceUnit) || phrase.Matches(CaptionUnit);
        }

        public static ShelfRequestFacts? Facts(string text)
        {
            var original = text.Trim();
            var tokens = CommandText.Tokenize(original);
            var phrase = Phrase(CollapseOrdinals(tokens, original)).Sub(SafeSuffixPattern, "");
            var words = phrase.SplitWords().ToList();
            var said = words.Where(w => w != "t3").ToList(); // Its digit is no position.

            bool pastes = said.Any(PasteForms.Contains), copies = said.Any(CopyForms.Contains), shows = said.Any(ShowForms.Contains);
            ShelfOperation operation;
            if (pastes && !shows) operation = ShelfOperation.Paste; // "skopiuj … i wklej" is one paste.
            else if (copies && !pastes && !shows) operation = ShelfOperation.Copy;
            else if (shows && !pastes && !copies) operation = ShelfOperation.Show;
            else return null;

            var nouns = said.Where(EntryNouns.Contains).ToList();
            if (nouns.Count != 1) return null;
            var scope = ImageNouns.Contains(nouns[0]) ? NoteScope.Images : TextNouns.Contains(nouns[0]) ? NoteScope.Texts : NoteScope.All;
            int numbers = said.Count(IsNumber);
            if (numbers > 1 || said.Any(w => !IsNumber(w) && (w.Any(char.IsNumber) || w.Matches(UncheckedPositionPattern)))) return null;
            // Only a number beside the noun names the entry. In "screen z wykresem 2" it belongs to the description.
            var parts = words.ToList();
            int screen = parts.FindIndex(p => p is "zrzut" or "zrzutu");
            if (screen >= 0 && screen + 1 < parts.Count && parts[screen + 1] == "ekranu") parts.RemoveAt(screen + 1);
            var position = ParsePosition(parts, parts.IndexOf(nouns[0]));
            int? number = null;
            if (position.Kind == PositionKind.Valid)
            {
                // "screen 2 razy": standing beside the noun doesn't make it the number of an entry.
                if (!MayFollowNumber(parts.Skip(position.To + 1).ToList(), Instrumentals(tokens, original))) return null;
                number = position.Value;
            }
            else if (position.Kind == PositionKind.Invalid || numbers > 0) return null;

            bool caption = said.Any(CaptionWords.Contains);
            bool isNew = phrase.Matches(NewThreadWords), isCurrent = phrase.Matches(@"\b" + CurrentThreadPattern + @"\b");
            var destination = ShelfDestination.Here;
            if (words.Contains("t3"))
            {
                // Only as the place to paste into ("do T3"), not as what the entry is about.
                if (operation != ShelfOperation.Paste || !phrase.Matches(@"\b" + DestinationPattern + @"\b") || isNew && isCurrent) return null;
                destination = isNew ? ShelfDestination.T3New : ShelfDestination.T3;
            }
            else if (said.Contains("watek") || said.Contains("watku")) return null; // A thread without T3 is no field the user works in.
            // Copying takes no caption, and no answer could say that it was asked for.
            return operation == ShelfOperation.Copy && caption ? null : new(operation, scope, number, destination, isCurrent, caption);
        }
    }
}
