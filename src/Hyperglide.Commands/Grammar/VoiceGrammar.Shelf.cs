using System.Globalization;
using System.Text.RegularExpressions;
namespace Hyperglide.Commands;

public static partial class VoiceGrammar
{
    /// <summary>An utterance as the Shelf grammar reads it: Tokens index into Text.</summary>
    private sealed record Reading(List<Token> Tokens, string Text);

    private static readonly string[][] ShelfDestinations =
        [["na", "polce"], ["na", "polke"], ["do", "polki"], ["na", "pulce"], ["na", "pulke"], ["do", "pulki"]];
    private static readonly HashSet<string> ShelfTargetWords = ["polce", "polke", "polki", "pulce", "pulke", "pulki"];
    private static readonly string[] Ordinals =
    [
        "pierwszy", "drugi", "trzeci", "czwarty", "piaty", "szosty", "siodmy", "osmy", "dziewiaty", "dziesiaty", "jedenasty", "dwunasty",
        "trzynasty", "czternasty", "pietnasty", "szesnasty", "siedemnasty", "osiemnasty", "dziewietnasty", "dwudziesty",
    ];
    private static readonly string[] Cardinals =
    [
        "zero", "jeden", "dwa", "trzy", "cztery", "piec", "szesc", "siedem", "osiem", "dziewiec", "dziesiec", "jedenascie", "dwanascie",
        "trzynascie", "czternascie", "pietnascie", "szesnascie", "siedemnascie", "osiemnascie", "dziewietnascie", "dwadziescia",
    ];
    /// <summary>Every inflected form with its position. "Ostatni" is the newest, 1.</summary>
    private static readonly Dictionary<string, int> OrdinalForms = BuildOrdinals();
    private static Dictionary<string, int> BuildOrdinals()
    {
        var forms = new Dictionary<string, int>();
        void Add(int position, params string[] words) { foreach (var w in words) forms[w] = position; }
        Add(0, "zerowy", "zerowa", "zerowe", "zerowego");
        Add(1, "ostatni", "ostatnia", "ostatnie", "ostatniego", "najnowszy", "najnowsza", "najnowsze", "najnowszego");
        for (int i = 0; i < Ordinals.Length; i++)
        {
            var word = Ordinals[i];
            if (word == "drugi") Add(2, "drugi", "druga", "drugie", "drugiego");
            else if (word == "trzeci") Add(3, "trzeci", "trzecia", "trzecie", "trzeciego");
            else Add(i + 1, word, word[..^1] + "a", word[..^1] + "e", word[..^1] + "ego");
        }
        return forms;
    }

    private const string NewThreadPattern = "(?:do nowego watku|w nowym watku|w nowy watek)";
    private const string CurrentThreadPattern = "(?:do (?:obecnego|biezacego) watku|w (?:obecnym|biezacym) watku)";
    private const string ThreadPattern = "(?:" + NewThreadPattern + "|" + CurrentThreadPattern + ")";
    private const string DestinationPattern = "(?:" + ThreadPattern + " (?:w )?t3|(?:do|w) t3(?: " + ThreadPattern + ")?)";
    private const string ShortPastePrefix = "^(?:wklej|wstaw) (?:mi )?(?:prosze )?(?:mi )?";
    private const string ShortTransferPrefix = "^(?:wrzuc|przenies|zalacz|dolacz) (?:mi )?";
    private static readonly HashSet<string> MoveVerbs = ["wklej", "wstaw", "wrzuc", "przenies", "zalacz", "dolacz"];
    /// <summary>What speech recognition makes of "wklej", besides the split "w klej".</summary>
    private static readonly HashSet<string> PasteMishearings = ["wklei", "wkleic", "wklejaj"];
    /// <summary>Words said before a paste command. Longer ones first.</summary>
    private static readonly string[][] Introductions = [["no", "to"], ["no"], ["okej"], ["ok"], ["dobra"]];
    private const string SafeSuffixPattern = "(?: bez wysylania| (?:ale |i )?(?:nic )?nie wysylaj(?: tego)?)?$";
    private const string SendVerbPattern = @"\b(?:wyslij|wysylaj|przeslij|przesylaj|opublikuj)\b";
    private const string T3NamePattern = "(?:t3code|(?:te|t) ?(?:trzy|3)(?: (?:code|kod))?)(?: beta)?";
    /// <summary>DestinationPattern as spoken, before the name of T3 is normalized.</summary>
    private const string SpokenDestinationPattern = "(?:" + ThreadPattern + " (?:w )?" + T3NamePattern + "|(?:do|w) " + T3NamePattern + "(?: " + ThreadPattern + ")?)";
    private const string SendObjectPattern = "(?: (?:to|go|ja|teraz|od razu|wiadomosc))*";
    /// <summary>A closing "… i wyślij", "… a następnie od razu to wyślij", "… i wyślij go do T3". T3 is the only destination.</summary>
    private const string SendSuffixPattern = "(?: (?:i|oraz|po czym|(?:i |a )?(?:potem|nastepnie|pozniej)))?(?: od razu)?(?: (?:to|go|ja))? "
        + SendVerbPattern + SendObjectPattern + "(?: " + SpokenDestinationPattern + ")?" + SendObjectPattern + "(?: prosze)?$";
    private const string ExplicitT3Pattern = @"\b((?:do|w) )(?:t3code|t3(?: (?:code|kod))?|t ?(?:trzy|3)(?: (?:code|kod))?|te ?3(?: (?:code|kod))?|te trzy (?:code|kod|beta))(?: beta)?\b";
    private const string BareTeTrzyPattern = @"\b((?:do|w) )te trzy(?=$| (?:bez wysylania|(?:ale |i )?(?:nic )?nie wysylaj|(?:razem |wraz )?z (?:jego |tym )?opisem|(?:i|plus) (?:jego )?opis|opis|do nowego watku|w nowym watku|w nowy watek|do (?:obecnego|biezacego) watku|w (?:obecnym|biezacym) watku|i |oraz |a potem |od razu |wyslij|wysylaj|przeslij|przesylaj|opublikuj|screen|skrin|zrzut|obraz|zdjecie|grafike|wpis|tekst|\d))";
    private const string RequestVerbPattern = "^(?:nie )?(?:polka|wybierz|zaznacz|skopiuj|kopiuj|wez|pobierz|wklej|wklejaj|przenies|wstaw|wrzuc|zalacz|dolacz|otworz|otwieraj|utworz|wyslij|pokaz|pokazuj|wyswietl|wyswietlaj|usun|skasuj|wyczysc|zamknij|ukryj|schowaj|przeczytaj|odczytaj|edytuj|cofnij|mozesz|czy mozesz) ";
    private static readonly string[][] ProductNames = [.. ProductName.SpokenForms.Select(f => f.Split(' ')).OrderByDescending(f => f.Length)];
    private static readonly HashSet<string> OrdinalSuffixes =
    [
        "szy", "sza", "sze", "szego", "wszy", "gi", "ga", "gie", "giego", "ci", "cia", "cie", "ciego", "ty", "ta", "te", "tego",
        "my", "ma", "me", "mego", "wy", "wa", "we", "wego",
    ];
    private const string ImagePattern = @"\b(?:screen(?:a|shot|shota)?|skrin(?:a)?|zrzut(?: ekranu)?|obraz(?:ek)?|zdjecie|grafike)\b";
    private const string ImageTokenPattern = "^(?:screen(?:a|shot|shota)?|skrin(?:a)?|zrzut|obraz(?:ek)?|zdjecie|grafike)$";
    private const string NumberedNounPattern = @"\b(?:screen(?:a|u|shot|shota)?|skrin(?:a)?|zrzut(?:u)?(?: ekranu)?|obraz(?:ek|ka)?|zdjeci[ea]|grafik[ei]|wpis(?:u)?|tekst(?:u)?)\b";
    private const string CaptionPhrasePattern = "(?:(?:razem |wraz )?z (?:jego |tym )?(?:opisem|podpisem)|(?:i|plus) (?:jego )?(?:opis|podpis))";

    private static string Gap(List<Token> tokens, string original, int next) => original[tokens[next - 1].End..tokens[next].Start];

    private static int ProductNameCount(List<string> words, List<Token> tokens, string original, int index, bool stopAtComma)
    {
        if (index >= words.Count) return 0;
        if (index > 0 && Gap(tokens, original, index) is var gap && (gap.Contains(':') || stopAtComma && gap.Contains(','))) return 0;
        return ProductNames.FirstOrDefault(n => words.StartsWith(index, n))?.Length ?? 0;
    }

    private static int WakePrefixCount(List<string> words, List<Token> tokens, string original)
    {
        bool ColonBefore(int i) => i > 0 && i < words.Count && Gap(tokens, original, i).Contains(':');
        int index = words.Count > 0 && words[0] == "hej" ? 1 : 0;
        if (ColonBefore(index)) return 0;
        index += words.StartsWith(index, ["hyper", "hyperglide"]) ? 2 : ProductNameCount(words, tokens, original, index, false);
        if (index < words.Count && words[index] == "prosze" && !ColonBefore(index)) index++;
        return ColonBefore(index) ? 0 : index;
    }

    /// <summary>"2-gi" is one word.</summary>
    private static List<string> CollapseOrdinals(List<Token> tokens, string original)
    {
        var result = new List<string>(tokens.Count);
        for (int i = 0; i < tokens.Count; i++)
        {
            result.Add(tokens[i].Normalized);
            if (i + 1 < tokens.Count && IsNumeric(tokens[i].Normalized) && OrdinalSuffixes.Contains(tokens[i + 1].Normalized)
                && Gap(tokens, original, i + 1) == "-") i++;
        }
        return result;
    }

    private static bool NamesOnlyT3(string body, bool allowSend = false)
    {
        var suffix = allowSend ? @"\b" : SafeSuffixPattern;
        return body.Matches("^(?:wpis|tekst) " + DestinationPattern + suffix) || body.Matches("^" + DestinationPattern + " (?:wpis|tekst)" + suffix);
    }

    private static int? CardinalPosition(string word) => Array.IndexOf(Cardinals, word) is >= 0 and var i ? i : null;
    private static int? OrdinalPosition(string word) => OrdinalForms.TryGetValue(word, out int i) ? i : null;
    private static bool IsNumeric(string word) => word.Any(char.IsAsciiDigit) && word.All(c => char.IsAsciiDigit(c) || c == '.');
    private static bool IsNumber(string word) => IsNumeric(word) || CardinalPosition(word) is not null || OrdinalPosition(word) is not null;
    private static int? Digits(string word) => int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

    private enum PositionKind { None, Valid, Invalid }
    private readonly record struct PositionParse(PositionKind Kind, int Value = 0, int From = 0, int To = 0);

    /// <summary>An explicit position before or after the noun: an ordinal or digits on either side, a cardinal after it, or
    /// "nr"/"numer" with a number. Zero, fractions, overflow, a missing number and two positions are invalid.</summary>
    private static PositionParse ParsePosition(List<string> parts, int noun)
    {
        var invalid = new PositionParse(PositionKind.Invalid);
        int? before = null, after = null;
        int end = noun;
        if (noun > 0)
        {
            before = OrdinalPosition(parts[noun - 1]);
            if (before is null && IsNumeric(parts[noun - 1]) && (before = Digits(parts[noun - 1])) is null) return invalid;
        }
        if (noun + 1 < parts.Count)
        {
            var next = parts[noun + 1];
            if (next is "numer" or "nr")
            {
                if (noun + 2 >= parts.Count) return invalid;
                after = Digits(parts[noun + 2]) ?? CardinalPosition(parts[noun + 2]) ?? OrdinalPosition(parts[noun + 2]);
                if (after is null) return invalid;
                end = noun + 2;
            }
            else
            {
                if (IsNumeric(next)) { after = Digits(next); if (after is null) return invalid; }
                else after = CardinalPosition(next) ?? OrdinalPosition(next);
                end = noun + 1;
            }
        }
        if (before is not null && after is not null) return invalid;
        if ((before ?? after) is not { } position) return default;
        return position <= 0 ? invalid : before is not null ? new(PositionKind.Valid, position, noun - 1, noun) : new(PositionKind.Valid, position, noun, end);
    }

    private static string RequestText(List<string> words) => WithoutPlease(ProductName.Canonicalized(words))
        .Sub(@"\bhyper hyperglide\b", "hyperglide").Sub("^(?:hej )?(?:hyperglide )?(?:prosze )?", "");

    private static string NormalizeT3(string text, bool allowBareTeTrzy) => allowBareTeTrzy
        ? text.Sub(@"\b" + T3NamePattern + @"\b", "t3") : text.Sub(ExplicitT3Pattern, "$1t3").Sub(BareTeTrzyPattern, "$1t3");

    private static bool IsFileNameAfter(string original, int end) => end < original.Length && (original[end] is '_' or '/' or '\\'
        || original[end] == '.' && end + 1 < original.Length && char.IsLetter(original[end + 1]));
    private static bool IsFileNameNumber(Token token, string original) => IsFileNameAfter(original, token.End)
        || token.Start > 0 && (original[token.Start - 1] is '_' or '/' or '\\'
            || original[token.Start - 1] == '-' && token.Start > 1 && char.IsLetterOrDigit(original[token.Start - 2]));
    private static bool IsFileNameWord(Token token, string original) => IsFileNameAfter(original, token.End)
        || token.Start > 0 && original[token.Start - 1] is '-' or '_' or '/' or '\\';

    private static readonly HashSet<string> FileNouns = ["wpis", "tekst", "tekstu", "element", "notatke"];
    private static readonly HashSet<string> CaptionNouns = ["wpis", "element", "notatke"];

    private static bool HasFileNameAtNoun(List<Token> tokens, string original)
    {
        bool IsFile(int i) => i >= 0 && i < tokens.Count && char.IsNumber(tokens[i].Normalized[0]) && IsFileNameNumber(tokens[i], original);
        for (int i = 0; i < tokens.Count; i++)
            if (IsNoun(tokens, i, true, FileNouns) && (IsFileNameWord(tokens[i], original)
                || IsFile(i + 1) || IsFile(i - 1) || i + 2 < tokens.Count && tokens[i + 1].Normalized is "nr" or "numer" && IsFile(i + 2))) return true;
        return false;
    }

    private static bool IsNoun(List<Token> tokens, int index, bool allowEntry, HashSet<string> entryNouns)
    {
        var word = tokens[index].Normalized;
        if (word == "ekranu") return index > 0 && tokens[index - 1].Normalized == "zrzut";
        return word.Matches(ImageTokenPattern) || allowEntry && entryNouns.Contains(word);
    }

    /// <summary>"screen 2 + opis": the plus sign isn't a word.</summary>
    private static bool HasPlusCaption(List<Token> tokens, string original, bool allowEntry)
    {
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i + 1].Normalized is not ("opis" or "podpis") || Gap(tokens, original, i + 1).Trim() != "+") continue;
            if (IsNoun(tokens, i, allowEntry, CaptionNouns)) return true;
            if (!IsNumber(tokens[i].Normalized)) continue;
            if (i >= 1 && IsNoun(tokens, i - 1, allowEntry, CaptionNouns)) return true;
            if (i >= 2 && tokens[i - 1].Normalized is "nr" or "numer" && IsNoun(tokens, i - 2, allowEntry, CaptionNouns)) return true;
        }
        return false;
    }

    /// <summary>Takes out an explicit caption phrase beside the noun. Null when there is none.</summary>
    private static string? WithoutCaption(string normalized, List<Token> tokens, string original, bool allowEntry)
    {
        List<(string Pattern, string With)> slots =
        [
            (@"\b(?:opis|podpis) i wpis\b", "wpis"),
            (@"\b(wpis|element|notatke) " + CaptionPhrasePattern + @"\b", "$1"),
            (@"\b(polki(?: hyperglide)?) " + CaptionPhrasePattern + @"\b", "$1"),
            (@"\b(t3) " + CaptionPhrasePattern + @"(?=(?: bez wysylania| (?:ale |i )?(?:nic )?nie wysylaj(?: tego)?)?$)", "$1"),
        ];
        if (HasPlusCaption(tokens, original, allowEntry)) slots.Add((@"\b(wpis|element|notatke) (?:opis|podpis)\b", "$1"));
        foreach (var (pattern, with) in slots)
            if (normalized.Matches(pattern)) return CommandText.Rx(pattern).Replace(normalized, with, 1);
        return null;
    }

    private static bool HasNegativeNumber(string text) => text.Matches(@"[\p{Pd}−﹣－]\s*\d");

    /// <summary>Corrects clear mishearings of a paste command for the Shelf grammar only: an introduction ("okej, …") is dropped, a
    /// misheard verb becomes "wklej" and "text" becomes "tekst". An utterance with a colon or quotes, a negated one and words
    /// dictated to T3 stay as they were said.</summary>
    private static Reading ReadShelf(List<Token> tokens, string original, HashSet<string> mishearings)
    {
        var unchanged = new Reading(tokens, original);
        if (original.Contains(':') || CommandText.ContainsQuotes(original)) return unchanged;
        var spoken = tokens.Words();
        int introduction = Introductions.FirstOrDefault(i => spoken.StartsWith(0, i))?.Length ?? 0;
        var text = original;
        var heard = new List<Token>(tokens);
        if (introduction > 0)
        {
            if (tokens.Count <= introduction) return unchanged;
            text = original[tokens[introduction].Start..];
            heard = CommandText.Tokenize(text);
        }
        var words = heard.Words();
        int verb = WakePrefixCount(words, heard, text);
        if (verb >= words.Count) return unchanged;
        if (mishearings.Contains(words[verb])) heard[verb] = heard[verb] with { Normalized = "wklej" };
        else if (words.StartsWith(verb, ["w", "klej"]))
        {
            heard[verb] = new(heard[verb].Start, heard[verb + 1].End, "wklej");
            heard.RemoveAt(verb + 1);
        }
        else if (introduction > 0 && !MoveVerbs.Contains(words[verb])) return unchanged;

        if (!words.Any(w => w is "text" or "textu") || Negations.Contains(words[verb])
            || !words.Any(ShelfTargetWords.Contains) && ParseDraftT3(heard, text) is not null) return new(heard, text);
        var now = heard.Words();
        for (int i = 0; i < heard.Count; i++)
        {
            if (now[i] is not ("text" or "textu")) continue;
            // "Wrzuć text na półkę" saves a note, which owns its words.
            if (words[verb] == "wrzuc" && ShelfDestinations.Any(d => now.StartsWith(i + 1, d))) continue;
            heard[i] = heard[i] with { Normalized = now[i] == "text" ? "tekst" : "tekstu" };
        }
        return new(heard, text);
    }

    private static VoiceCommand? ParseShelfTransfer(Reading reading, bool tolerant)
    {
        var words = reading.Tokens.Words();
        return ParseShelfRequest(words, reading.Tokens, reading.Text, tolerant) ?? ParseShortPaste(words, reading.Tokens, reading.Text, tolerant);
    }

    /// <summary>Drops a closing request to send, which a paste never does, so that the words before it choose the hint. A T3 named
    /// only there ("… teks i wyślij go do T3") stays as the destination.</summary>
    private static Reading WithoutSend(Reading reading)
    {
        var words = string.Join(' ', reading.Tokens.Words());
        var request = CommandText.Rx(SendSuffixPattern).Match(words);
        if (!request.Success) return reading;
        int CountBefore(int index) => words[..index].SplitWords().Length;
        int kept = CountBefore(request.Index);
        if (kept == 0 || reading.Tokens[kept - 1].Normalized == "nie") return reading;
        var tokens = reading.Tokens.Take(kept).ToList();
        if (!words[..request.Index].Matches(SpokenDestinationPattern)
            && CommandText.Rx(SpokenDestinationPattern).Match(words, request.Index) is { Success: true } target)
        {
            int from = CountBefore(target.Index), to = CountBefore(target.Index + target.Length);
            tokens.AddRange(reading.Tokens.Skip(from).Take(to - from));
        }
        return new(tokens, reading.Text);
    }

    /// <summary>A whole utterance that is almost a numbered paste: cut off ("wklej pierwszy", "… teks"), ambiguous ("… pierwsze
    /// teksty", "… jeden tekst"), announced ("wkleję pierwszy tekst") or without a source ("wklej tekst do T3"), also when it
    /// ends with "i wyślij". It is only refused with a hint. Any other word leaves it to the model.</summary>
    private static VoiceCommand? ParseIncompletePaste(List<Token> tokens, string original)
    {
        if (original.Contains(':') || CommandText.ContainsQuotes(original)) return null;
        var reading = WithoutSend(ReadShelf(tokens, original, [.. PasteMishearings, "wkleje"]));
        // Only a whole matched utterance is refused below, so a new thread named anywhere in it is its destination.
        bool newThread = string.Join(' ', tokens.Words()).Matches(NewThreadPattern);
        if (tokens.Any(t => t.Normalized == "wkleje") && ParseShelfTransfer(reading, true) is VoiceCommand.Note { Command: var note })
        {
            if (note is NoteCommand.DraftT3 { Position: { } p } d) return new VoiceCommand.ClarifyShelfPaste(d.Scope, p, newThread);
            if (note is NoteCommand.Paste paste) return new VoiceCommand.ClarifyShelfPaste(paste.Scope, paste.Position, newThread);
        }
        if (HasFileNameAtNoun(reading.Tokens, reading.Text)) return null;

        var normalized = NormalizeT3(RequestText(CollapseOrdinals(reading.Tokens, reading.Text)), false);
        var prefix = CommandText.Rx(ShortPastePrefix).Match(normalized);
        if (!prefix.Success) return null;
        const string tail = "(?: (?:tutaj|tu|teraz))?(?: " + DestinationPattern + ")?" + SafeSuffixPattern;
        var parts = normalized[prefix.Length..].Sub(tail, "").Split(' ').ToList();

        if (parts.Count == 1 && parts[0] is "tekst" or "tekstu" or "teks" or "wpis" && normalized.Matches(" " + DestinationPattern + SafeSuffixPattern))
            return new VoiceCommand.ClarifyPasteSource();
        VoiceCommand Hint(NoteScope? scope, int? position) =>
            new VoiceCommand.ClarifyShelfPaste(scope, position > 0 && !HasNegativeNumber(original) ? position : null, newThread);
        if (parts.Count == 1 && OrdinalPosition(parts[0]) is { } only) return Hint(null, only);
        int noun = parts.FindIndex(p => p is "tekst" or "teks" or "teksty" or "notatke");
        if (noun < 0 || parts.Where((p, i) => i != noun && !IsNumber(p) && p is not ("nr" or "numer")).Any()) return null;
        var scope = parts[noun] == "notatke" ? NoteScope.All : NoteScope.Texts;
        var position = ParsePosition(parts, noun);
        return position.Kind switch
        {
            PositionKind.Valid => Hint(scope, position.Value),
            PositionKind.Invalid => Hint(scope, null),
            _ => parts[0] == "jeden" ? Hint(scope, 1) : null, // "Wklej tekst" has no number to refuse.
        };
    }

    /// <summary>Replaces a numbered noun, when tolerant along with a "here" or "now" said right after it.</summary>
    private static void CollapseNoun(List<string> parts, PositionParse range, string noun, bool tolerant)
    {
        int end = range.To;
        if (tolerant && end + 1 < parts.Count && parts[end + 1] is "tutaj" or "tu" or "teraz") end++;
        parts.RemoveRange(range.From, end - range.From + 1);
        parts.Insert(range.From, noun);
    }

    /// <summary>Short Shelf commands with an explicit entry number, with or without T3 as the destination. Plain "wklej", file names,
    /// colon dictation, quotes, other destinations and phrases without a number are left alone.</summary>
    private static VoiceCommand? ParseShortPaste(List<string> words, List<Token> tokens, string original, bool tolerant)
    {
        if (tokens.Count < 3 || tokens[0].Start != 0 || original.Contains(':') || HasFileNameAtNoun(tokens, original)) return null;
        var normalized = NormalizeT3(RequestText(CollapseOrdinals(tokens, original)), false);
        bool hasT3 = normalized.Matches(@"\b(?:do|w) t3\b") || normalized.Matches(@"^(?:nie )?(?:otworz|utworz) nowy watek w t3\b");
        bool hasQuotes = CommandText.ContainsQuotes(original);
        if (hasQuotes && !hasT3) return null;

        string body;
        bool isRefusedVerb = false, opensThread = false;
        string? After(string pattern) => CommandText.Rx(pattern).Match(normalized) is { Success: true } m ? normalized[m.Length..] : null;
        if (After(ShortPastePrefix) is { } pasted) body = pasted;
        else if (!hasT3) return null;
        else if (After("^(?:otworz|utworz) nowy watek w t3 i (?:wklej|zalacz) (?:tam )?") is { } opened) { body = opened; opensThread = true; }
        else if (After(ShortTransferPrefix) is { } moved) body = moved;
        else if (normalized.Matches("^(?:nie |bez wklejania |anuluj |odwolaj )")) { body = normalized; isRefusedVerb = true; }
        else return null;

        // Free prose like "wklej w t3 popraw testy" (no colon) is a draft.
        if (normalized.Matches(@"^(?:wklej|wstaw|wrzuc) (?:w|do) t3\b"))
        {
            var after = normalized.Sub("^(?:wklej|wstaw|wrzuc) (?:w|do) t3(?: " + ThreadPattern + ")? ", "");
            if (after == normalized) return null;
            var first = after.SplitWords().FirstOrDefault() ?? "";
            if (first != "nie" && OrdinalPosition(first) is null && !IsNumeric(first) && !first.Matches(NumberedNounPattern)) return null;
        }

        VoiceCommand unclear = new VoiceCommand.ClarifyShelfTransfer();
        VoiceCommand? UnclearIfT3() => hasT3 && normalized.Matches(NumberedNounPattern)
            && (normalized.Matches(@"\b(?:\d+|nr|numer|" + string.Join('|', Cardinals) + @")\b") || normalized.SplitWords().Any(w => OrdinalPosition(w) is not null))
            ? unclear : null;
        if (hasQuotes || isRefusedVerb) return UnclearIfT3();

        // A second noun after a send verb must not change which entry was asked for.
        var send = CommandText.Rx(SendVerbPattern).Match(body);
        var argument = send.Success ? body[..send.Index] : body;
        bool hasImage = argument.Matches(ImagePattern), hasText = argument.SplitWords().Any(w => w is "tekst" or "tekstu");
        if (hasImage && hasText) return UnclearIfT3();
        var content = hasImage ? NoteContent.Image : hasText ? NoteContent.Text : NoteContent.Entry;
        if (hasImage) body = body.Sub(ImagePattern, "wpis");
        var parts = body.Split(' ').ToList();
        int noun = parts.FindIndex(p => p is "wpis" or "tekst" or "tekstu");
        if (noun < 0) return UnclearIfT3();

        var position = ParsePosition(parts, noun);
        if (position.Kind == PositionKind.Invalid) return unclear;
        if (position.Kind == PositionKind.None)
        {
            if (!hasT3 || !hasImage || opensThread) return null;
            body = WithoutCaption(body, tokens, original, false) ?? body;
            return NamesOnlyT3(body) || send.Success && NamesOnlyT3(body, true) ? unclear : null;
        }
        CollapseNoun(parts, position, parts[noun] == "tekstu" ? "tekst" : parts[noun], tolerant);
        body = string.Join(' ', parts);
        if (HasNegativeNumber(original)) return unclear;
        if (!hasText && WithoutCaption(body, tokens, original, !hasImage) is { } updated) { body = updated; content = NoteContent.ImageWithCaption; }

        bool endsAtNoun = body.Matches("^(?:wpis|tekst)" + SafeSuffixPattern);
        bool isHere = !hasT3 && !opensThread && endsAtNoun;
        if (isHere || (opensThread ? endsAtNoun : hasT3 && NamesOnlyT3(body)))
        {
            var scope = hasImage ? NoteScope.Images : hasText ? NoteScope.Texts : NoteScope.All;
            if (isHere) return Note(new NoteCommand.Paste(position.Value, content, scope));
            bool create = opensThread || body.Matches(NewThreadPattern);
            return Note(new NoteCommand.DraftT3(create, position.Value, content, scope, !create));
        }
        if (hasT3) return unclear;
        return send.Success && (body.StartsWith("wpis ", StringComparison.Ordinal) || body.StartsWith("tekst ", StringComparison.Ordinal)) ? unclear : null;
    }

    // Spelling corrections stay local to commands. A dictated note or T3 prompt is never rewritten.
    private static VoiceCommand? ParseShelfRequest(List<string> words, List<Token> tokens, string original, bool tolerant)
    {
        if (tokens.Count == 0 || tokens[0].Start != 0) return null;
        VoiceCommand unclear = new VoiceCommand.ClarifyShelfTransfer();
        var normalized = RequestText(words);
        // "z półki" and "spółki" sound alike. Only a complete, explicit Shelf command can read private text.
        if (words.Any(w => w is "spolki" or "spulki") && !original.Contains(':')
            && (normalized.Matches(@"^(?:nie )?(?:wklej|wstaw|wrzuc|skopiuj) (?:z )?sp[ou]lki\b")
                || normalized.Matches(RequestVerbPattern) && (normalized.Matches(ImagePattern)
                    || normalized.SplitWords().Any(w => w is "wpis" or "wpisu" or "tekst" or "tekstu" or "element" or "notatke")))) return unclear;
        if (!words.Any(w => w is "polka" or "polke" or "polki" or "polce" or "pulka" or "pulke" or "pulki" or "pulce")) return null;

        normalized = normalized.Sub(@"\bpul(k[aei]|ce)\b", "pol$1");
        const string show = "(?:pokaz|otworz|wyswietl|(?:czy )?mozesz (?:mi )?(?:pokazac|otworzyc|wyswietlic)) ";
        const string shelf = "(?:(?:moja|moje|nasza|nasze|te|ta) )?(?:polke|polka|okno polki|zawartosc polki|co (?:jest|mam) na polce)";
        if (normalized.Matches("^" + show + "(?:mi )?(?:prosze )?" + shelf + "(?: (?:w )?hyperglide)?$")) return Note(new NoteCommand.Show());
        if (normalized is "skopiuj ostatni wpis z polki" or "skopiuj ostatni wpis z polki hyperglide") return Note(new NoteCommand.CopyLatest());
        // Unrecognized Shelf requests stay local. The save grammar and explicit dictation own their payloads.
        if (!normalized.Matches(RequestVerbPattern)
            || normalized.Matches(@"^wrzuc (?:(?:mi|nowy|wpis|notatke|tekst) )*(?:na pol[ck]e|do polki)\b")) return null;
        // A bare "te trzy" means T3 only in this anchored transfer, never in ordinary dictation.
        normalized = NormalizeT3(normalized, true);
        if (normalized == "polka do t3") return Note(new NoteCommand.DraftT3(false));
        if (ParseDraftT3(tokens, original) is { } draft
            && (original[..^draft.Length].Contains(':') || normalized.SplitWords().FirstOrDefault() is not ("wklej" or "wstaw" or "wrzuc"))) return null;

        bool hasImage = normalized.Matches(ImagePattern), hasText = normalized.SplitWords().Contains("tekst");
        if (hasImage && hasText) return unclear;
        var content = hasImage ? NoteContent.Image : hasText ? NoteContent.Text : NoteContent.Entry;
        if (hasImage) normalized = normalized.Sub(ImagePattern, "wpis").Replace(" jako zalacznik", "");
        if (HasNegativeNumber(original) || CommandText.ContainsQuotes(original)) return unclear;
        // A position is read only beside the entry noun, never from the digit in T3.
        int? position = null;
        var parts = normalized.Split(' ').ToList();
        int noun = parts.FindIndex(p => p is "wpis" or "tekst" or "element" or "notatke");
        if (noun >= 0)
        {
            var found = ParsePosition(parts, noun);
            if (found.Kind == PositionKind.Invalid) return unclear;
            if (found.Kind == PositionKind.Valid)
            {
                position = found.Value;
                CollapseNoun(parts, found, "wpis", tolerant);
                normalized = string.Join(' ', parts);
            }
        }
        // Only an explicit request sends the caption along; otherwise an image always goes alone.
        if (!hasText && normalized.SplitWords().Any(CaptionNouns.Contains) && WithoutCaption(normalized, tokens, original, !hasImage) is { } updated)
        {
            normalized = updated;
            content = NoteContent.ImageWithCaption;
        }
        var scope = position is null ? NoteScope.All : hasImage ? NoteScope.Images : hasText ? NoteScope.Texts : NoteScope.All;
        const string source = "(?:wpis |tekst )?z (?:(?:mojej|tej|naszej) )?polki(?: hyperglide)?";
        if (position is { } number)
        {
            if (normalized.Matches("^(?:wybierz|zaznacz|pokaz|otworz) (?:mi )?wpis (?:z polki|na polce)(?: hyperglide)?$"))
                return Note(new NoteCommand.Select(number, content, scope));
            if (content != NoteContent.ImageWithCaption && normalized.Matches("^skopiuj (?:mi )?wpis z polki(?: hyperglide)?$"))
                return Note(new NoteCommand.CopyEntry(number, content, scope));
        }
        const string action = "(?:wklej|wstaw|wrzuc|przenies|zalacz|dolacz) (?:mi )?";
        const string copy = "(?:skopiuj|wez|pobierz) " + source + " (?:i )?(?:wklej|wstaw|wrzuc|zalacz) (?:go |ja |to )?(?:tam )?";
        const string open = "(?:otworz|utworz) nowy watek w t3 i (?:wklej|zalacz) (?:tam )?" + source;
        if (normalized.Matches("^(" + action + source + " " + DestinationPattern + "|" + copy + DestinationPattern + "|"
            + action + DestinationPattern + " " + source + "|" + open + ")" + SafeSuffixPattern))
        {
            bool create = normalized.Matches(NewThreadPattern) || normalized.Contains("nowy watek");
            return Note(new NoteCommand.DraftT3(create, position, content, scope, normalized.Matches(CurrentThreadPattern)));
        }
        // "Wklej tekst 1 z półki" names no destination, like the short form without the Shelf.
        if (position is { } here && normalized.Matches(ShortPastePrefix + source + SafeSuffixPattern)) return Note(new NoteCommand.Paste(here, content, scope));
        return unclear;
    }

    // ---- The one closed list of misheard T3 destinations

    private const string MisheardCode = "(?:kold|kolt|koud)";
    private static readonly Regex MisheardT3 = BuildMisheardT3();
    private static Regex BuildMisheardT3()
    {
        var ordinal = "(?:" + string.Join('|', OrdinalForms.Where(f => f.Value > 0).Select(f => f.Key)) + ")";
        var number = @"(?:[1-9]\d*|" + string.Join('|', Cardinals.Skip(1)) + ")";
        const string image = "(?:screen(?:a|shot|shota)?|skrin(?:a)?|zrzut(?: ekranu)?|obraz(?:ek)?|zdjecie|grafike)";
        string Numbered(string noun) => $@"(?:(?:[1-9]\d*|{ordinal}) {noun}|{noun} (?:(?:nr|numer) )?{number}|{noun} {ordinal})";
        const string destination = "(?:(?:do|w) (?:t3|t ?(?:trzy|3)|te ?(?:trzy|3)) " + MisheardCode + "(?: beta)?"
            + "|(?:dot3|dote ?3|dote trzy)(?: (?:code|kod|" + MisheardCode + "))?(?: beta)?)";
        return new("^(?:(?:no to|no|okej|ok|dobra) )?(?:hej )?(?:hyperglide )?(?:prosze )?(?:wklej|wstaw) (?:mi )?(?:prosze )?(?:mi )?"
            + "(?:" + Numbered("(?:wpis|" + image + ")") + "(?: " + CaptionPhrasePattern + ")?|" + Numbered("(?:tekst|tekstu)") + ")"
            + "(?: z (?:(?:mojej|tej|naszej) )?p[ou]lki(?: hyperglide)?)?"
            // Only the new-thread form: a current-thread phrase with a misheard name keeps the base result.
            + "(?: " + NewThreadPattern + ")? (" + destination + ")"
            + "(?: bez wysylania| (?:ale |i )?(?:nic )?nie wysylaj(?: tego)?)?(?: prosze)?$", RegexOptions.CultureInvariant);
    }

    /// <summary>Rewrites only a misheard T3 Code of the closed list to "do T3 Code" / "w T3 Code". Null for everything else.</summary>
    private static string? CanonicalizedMisheardT3(string text)
    {
        // A question mark anywhere, not only at the end, keeps the base result.
        if (text.Contains(':') || text.Contains('?') || CommandText.ContainsQuotes(text) || HasNegativeNumber(text)) return null;
        var tokens = CommandText.Tokenize(text);
        if (tokens.Count == 0 || tokens[0].Start != 0
            || !tokens.Any(t => t.Normalized is "kold" or "kolt" or "koud" or "dote" or "dote3" or "dot3") || HasFileNameAtNoun(tokens, text)) return null;
        var joined = string.Join(' ', tokens.Words());
        if (MisheardT3.Match(joined) is not { Success: true } match) return null;
        var group = match.Groups[1];
        int start = joined[..group.Index].SplitWords().Length, count = group.Value.SplitWords().Length;
        return text[..tokens[start].Start] + (group.Value.StartsWith("w ", StringComparison.Ordinal) ? "w T3 Code" : "do T3 Code") + text[tokens[start + count - 1].End..];
    }
}
