namespace Hyperglide.Commands;

/// <summary>The Polish command grammar. It matches whole, anchored phrases (tolerating capitalization, punctuation, missing
/// diacritics, inflection and the usual mishearings such as "te trzy kod"), respects negation and keeps dictated text verbatim.</summary>
public static partial class VoiceGrammar
{
    /// <summary>The command text is, or null when it is free-form, negated or outside the exact phrases. With tolerant off only
    /// the strict grammar counts: no mishearing is corrected and no incomplete paste is refused with a hint. The user's own
    /// shortcuts are checked against it, so that they win over a guess.</summary>
    public static VoiceCommand? Parse(string text, bool tolerant = true)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        var result = ParseCanonical(trimmed, tolerant);
        if (!tolerant || IsQuestion(trimmed) || result is not (null or VoiceCommand.ClarifyShelfTransfer)
            || CanonicalizedMisheardT3(trimmed) is not { } canonical) return result;
        return ParseCanonical(canonical, true) ?? result;
    }

    private static VoiceCommand? ParseCanonical(string trimmed, bool tolerant)
    {
        var tokens = CommandText.Tokenize(trimmed);
        if (tokens.Count == 0 || tokens[0].Start != 0) return null;
        var words = tokens.Words();
        // A question ("Okej, wkleić pierwszy tekst?") orders nothing: only the strict grammar may still match it.
        tolerant = tolerant && !IsQuestion(trimmed);
        // Only the Shelf grammar reads the corrected words. Dictation and notes below keep the user's own.
        var reading = tolerant ? ReadShelf(tokens, trimmed, PasteMishearings) : new Reading(tokens, trimmed);
        if (ParseShelfTransfer(reading, tolerant) is { } shelf) return shelf;
        if (ParseDraftT3(tokens, trimmed) is { } draft) return new VoiceCommand.DraftT3(draft);
        if (tolerant && ParseIncompletePaste(tokens, trimmed) is { } incomplete) return incomplete;
        if (ParseNote(words, tokens, trimmed) is { } note) return note;
        if (ContainsNegation(words)) return null;

        var named = ProductName.Canonicalized(words);
        var phrase = string.Join(' ', named);
        if (HideBarPhrases.Contains(phrase)) return new VoiceCommand.HideBar();
        if (ClearDrawingsPhrases.Contains(phrase)) return new VoiceCommand.ClearDrawings();
        if (NewConversationPhrases.Contains(WithoutPlease(named))) return new VoiceCommand.NewConversation();
        if (ConversationPhrases.TryGetValue(phrase, out bool on)) return new VoiceCommand.Conversation(on);
        if (ParseModel(phrase) is { } model) return new VoiceCommand.SelectModel(model);
        if (ParseEffort(phrase) is { } effort) return new VoiceCommand.Effort(effort);
        return ParseOpenT3(phrase) ? new VoiceCommand.OpenT3() : null;
    }

    private static VoiceCommand Note(NoteCommand command) => new VoiceCommand.Note(command);

    // Keeps the user's own punctuation and wording, including "nie" inside the note.
    private static VoiceCommand? ParseNote(List<string> words, List<Token> tokens, string original)
    {
        int start = WakePrefixCount(words, tokens, original);
        if (WithoutPlease(ProductName.Canonicalized(words)) is "pokaz schowek" or "otworz schowek z notatkami") return Note(new NoteCommand.Show());
        if (start >= words.Count) return null;
        bool IsDestination(int at) => ShelfDestinations.Any(d => words.StartsWith(at, d));
        string? At(int i) => i < words.Count ? words[i] : null;

        // The destination comes before the payload. "Notatki Apple" inside a Shelf entry is literal text.
        var verb = words[start];
        if (verb is "zapisz" or "dodaj" or "wrzuc" or "odloz")
        {
            int rest = start + 1;
            if (At(rest) == "mi") rest++;
            if (At(rest) is "nowy" or "nowa" or "nowe") rest++;
            if (At(rest) is "wpis" or "notatke" or "tekst") rest++;
            if (IsDestination(rest))
            {
                int end = rest + 2;
                end += ProductNameCount(words, tokens, original, end, stopAtComma: true);
                var text = CommandText.CleanDictation(original[tokens[end - 1].End..]);
                return CommandText.HasContent(text) ? Note(new NoteCommand.Save(NoteKind.Text, text)) : new VoiceCommand.ClarifyNote();
            }
        }

        foreach (var (prefix, kind) in SaveCommands)
        {
            if (!words.StartsWith(start, prefix)) continue;
            int count = start + prefix.Length;
            bool shelf = IsDestination(count);
            if (shelf) { count += 2; count += ProductNameCount(words, tokens, original, count, stopAtComma: true); }
            var tail = original[tokens[count - 1].End..];
            if (words.Count == count) return Note(new NoteCommand.Save(kind, ""));
            if (words.Count >= count + 2 && words[count] == "z" && words[count + 1] is "notatka" or "notatku" or "opisem") count += 2;
            else if (!tail.TrimStart(' ', '\t').StartsWith(':'))
            {
                if (shelf) return new VoiceCommand.ClarifyNote();
                break;
            }
            var payload = CommandText.CleanDictation(original[tokens[count - 1].End..]);
            return Note(new NoteCommand.Save(kind, CommandText.HasContent(payload) ? payload : ""));
        }

        // Only the address is a destination, never an app named later in a draft.
        bool Within(int count, Func<string, bool> test) => words.Skip(start).Take(count).Any(test);
        if (verb == "nie" && (Within(5, ShelfTargetWords.Contains)
            || At(start + 1) is "zapisuj" or "zapisz" or "dodawaj" or "dodaj" or "wrzucaj" or "wrzuc" or "odkladaj" or "odloz"
            && Within(7, ShelfTargetWords.Contains))) return new VoiceCommand.ClarifyNote();
        if (verb is not ("zapisz" or "dodaj" or "pokaz" or "otworz" or "skopiuj" or "notatka" or "zrob" or "utworz")) return null;
        if (words.StartsWith(start + 1, ["notatki", "apple"]) || words.StartsWith(start + 1, ["w", "notatkach", "apple"])
            || words.StartsWith(start + 1, ["do", "notatek", "apple"])) return null;
        return Within(4, w => w is "notatka" or "notatke" or "notatki" or "notatek" or "notatkach" || ShelfTargetWords.Contains(w))
            ? new VoiceCommand.ClarifyNote() : null;
    }

    private static readonly (string[] Prefix, NoteKind Kind)[] SaveCommands =
    [
        (["zapisz", "zaznaczenie"], NoteKind.Selection), (["zapisz", "zaznaczony", "tekst"], NoteKind.Selection),
        (["zapisz", "schowek"], NoteKind.Clipboard), (["zapisz", "ze", "schowka"], NoteKind.Clipboard),
        (["zapisz", "to"], NoteKind.Screen), (["zapisz", "ten", "ekran"], NoteKind.Screen),
        (["zapisz", "zrzut", "ekranu"], NoteKind.Screen), (["zapisz", "screen"], NoteKind.Screen), (["zapisz", "ekran"], NoteKind.Screen),
    ];

    // ---- Simple commands

    private static readonly HashSet<string> Negations = ["nie", "bez", "anuluj", "odwolaj", "przestan", "zostaw", "niech", "nigdy", "stop"];
    internal static bool ContainsNegation(IEnumerable<string> words) => words.Any(Negations.Contains);

    /// <summary>The utterance ends with a question mark, also inside "?!" or before a closing quote.</summary>
    private static bool IsQuestion(string text)
    {
        int last = text.Length - 1;
        while (last >= 0 && !char.IsLetterOrDigit(text[last])) last--;
        return last >= 0 && text.AsSpan(last).IndexOfAny('?', '？') >= 0;
    }

    private static readonly HashSet<string> HideBarPhrases =
        ["ukryj pasek", "ukryj pasek hyperglide", "schowaj pasek", "schowaj pasek hyperglide", "zwin pasek", "zwin pasek hyperglide"];
    private static readonly HashSet<string> ClearDrawingsPhrases =
    [
        "wyczysc adnotacje", "wyczysc adnotacje hyperglide", "usun adnotacje", "usun adnotacje hyperglide",
        "skasuj adnotacje", "skasuj adnotacje hyperglide", "wyczysc rysunki", "wyczysc rysunki hyperglide",
    ];
    private static readonly Dictionary<string, bool> ConversationPhrases =
        new (string Verb, bool On)[] { ("wlacz", true), ("rozpocznij", true), ("wylacz", false), ("zakoncz", false) }
            .SelectMany(v => new[] { ($"{v.Verb} rozmowe", v.On), ($"{v.Verb} rozmowe z hyperglide", v.On) }).ToDictionary(p => p.Item1, p => p.Item2);

    private static string WithoutPlease(IReadOnlyList<string> words)
    {
        int from = 0, to = words.Count;
        if (to - from > 1 && words[from] == "prosze") from++;
        if (to - from > 1 && words[to - 1] == "prosze") to--;
        return string.Join(' ', words.Skip(from).Take(to - from));
    }

    private static readonly HashSet<string> NewConversationPhrases = BuildNewConversation();
    private static HashSet<string> BuildNewConversation()
    {
        var phrases = new HashSet<string>
        {
            "przelacz na nowy watek", "przejdz na nowy watek", "przejdz do nowego watku",
            "wyczysc historie rozmowy z hyperglide", "wyczysc historie rozmowy hyperglide",
        };
        string[] suffixes = ["", " " + ProductName.Spoken, " z " + ProductName.Spoken];
        void Cross(string[] left, string[] right, string separator) { foreach (var l in left) foreach (var r in right) phrases.Add(l + separator + r); }
        string[] thread = ["nowy watek", "nowy wontek", "nowy wotek"];
        Cross(thread, suffixes, "");
        Cross(["otworz", "uruchom", "wlacz", "zacznij", "rozpocznij", "zrob", "utworz", "stworz", "daj"], thread, " ");
        Cross(["nowa rozmowa", "nowa rozmowe", "nowa rozmowo"], suffixes, "");
        Cross(["otworz", "uruchom", "wlacz", "zacznij", "rozpocznij", "zrob"], ["nowa rozmowa", "nowa rozmowe"], " ");
        Cross(["wyczysc", "usun", "skasuj", "zresetuj", "resetuj"],
            ["historie", "historje", "historia", "historie rozmowy", "historie rozmow", "historie czatu", "historie hyperglide",
             "historie z hyperglide", "historie paska", "konwersacje", "rozmowe", "watek"], " ");
        Cross(["zacznij od nowa", "zacznijmy od nowa", "zaczynamy od nowa", "zacznij rozmowe od nowa", "zacznij watek od nowa",
               "zacznij od nowa rozmowe", "zacznij od nowa watek"], suffixes, "");
        return phrases;
    }

    // ---- Model

    private static readonly string[] ModelVerbs =
    [
        "zmien model na ", "zmien model do ", "zmien model ", "zmien na ", "zmien do ", "przelacz model na ", "przelacz model do ",
        "przelacz sie na ", "przelacz na ", "przylacz na ", "przelacz do ", "ustaw model na ", "ustaw model ", "ustaw na ", "wroc do ", "wroc na ",
        "wracaj do ", "wracaj na ", "powrot do ", "wlacz model ", "wlacz ", "uruchom model ", "odpal model ", "wybierz model ", "wybierz ",
        "uzyj modelu ", "uzyj ",
    ];
    private static readonly Dictionary<string, string> ModelNames = BuildModels();
    private static Dictionary<string, string> BuildModels()
    {
        var map = new Dictionary<string, string>();
        void Add(string id, params string[] names) { foreach (var n in names) map[n] = id; }
        string[] accusative = ["wideo", "dzwieku", "audio", "obrazu", "wideo i dzwieku", "dzwieku i wideo", "wideo oraz dzwieku", "dzwieku oraz wideo",
            "wideo dzwieku", "dzwieku wideo", "wideo i audio", "audio i wideo", "wideo audio"];
        string[] suffixes = ["", .. accusative.Select(a => " do analizy " + a), .. accusative.Select(a => " pod analize " + a)];
        foreach (var name in new[]
        {
            "astra", "astre", "astry", "astro", "gpt 6.3 astra", "gpt 6.3 astre", "gpt 6.3 astry", "gpt 6 3 astra", "gpt 6 3 astre", "gpt 6 3 astry",
            "gpt6.3 astra", "gpt6.3 astre", "6.3 astra", "6.3 astre", "astra 6.3", "astre 6.3", "codex gpt 6.3 astra", "codex gpt 6.3 astre",
            "codex astra", "codex astre",
        })
            foreach (var suffix in suffixes) map[name + suffix] = "codex/gpt-6.3-astra";
        // GPT-6.2 always needs its number.
        Add("codex/gpt-6.2-sol", "gpt 6.2 sol", "gpt 6.2 sola", "gpt 6.2 solowi", "gpt 6 2 sol", "gpt 6 2 sola", "gpt6.2 sol", "gpt6.2 sola",
            "6.2 sol", "6.2 sola", "sol 6.2", "sola 6.2", "codex gpt 6.2 sol", "codex gpt 6.2 sola");
        Add("codex/gpt-6.2-astra", "gpt 6.2 astra", "gpt 6.2 astre", "gpt 6.2 astry", "gpt 6 2 astra", "gpt 6 2 astre", "gpt 6 2 astry",
            "gpt6.2 astra", "gpt6.2 astre", "6.2 astra", "6.2 astre", "astra 6.2", "astre 6.2", "codex gpt 6.2 astra", "codex gpt 6.2 astre");
        Add("sonnet", "sonnet", "sonneta", "sonnetem", "sonnetu", "sonet", "soneta", "sonetem", "sonetu",
            "claude sonnet", "claude sonneta", "claude sonet", "claude soneta");
        Add("opus", "opus", "opusa", "opusem", "opusie", "claude opus", "claude opusa");
        Add("haiku", "haiku", "hajku", "claude haiku", "claude hajku");
        return map;
    }
    private static string? ParseModel(string phrase)
    {
        foreach (var verb in ModelVerbs)
            if (phrase.StartsWith(verb, StringComparison.Ordinal) && ModelNames.TryGetValue(phrase[verb.Length..], out var id)) return id;
        return null;
    }

    // ---- Effort

    private static readonly Dictionary<string, string> EffortNames = new (string Level, string Names)[]
    {
        ("low", "low,niski,niska,niskie,nisko,maly,mala,male,lekki,minimalny,minimum,minimalne,lo,lou,love"),
        ("medium", "medium,sredni,srednia,srednie,sredniej,srednio,umiarkowany,normalny,standardowy"),
        ("high", "high,wysoki,wysoka,wysokie,wysoko,duzy,gleboki,haj,hai,hik,hikch,hikach,hitch"),
        ("xhigh", "xhigh,x high,extra high,ekstra high,bardzo wysoki,bardzo wysoka,bardzo wysokie,ekstra wysoki,ekstra haj,extra haj,x haj,iks haj,iks high"),
        ("ultra", "ultra"), ("persistent", "persistent,ciagly"),
        ("max", "max,maks,maksymalny,maksymalna,maksymalne,maksimum"),
    }.SelectMany(p => p.Names.Split(',').Select(n => (n, p.Level))).ToDictionary(p => p.n, p => p.Level);
    private static readonly HashSet<string> EffortNouns = ["effort", "efort", "eford", "efford", "effortu", "efortu", "wysilek", "wysilku",
        "rozumowanie", "rozumowania", "myslenie", "myslenia", "reasoning"];

    private static string? ParseEffort(string phrase)
    {
        var parts = phrase.SplitWords().ToList();
        string? First() => parts.Count > 0 ? parts[0] : null;
        string? Last() => parts.Count > 0 ? parts[^1] : null;
        void DropFirst(int n = 1) => parts.RemoveRange(0, n);
        void DropLast() => parts.RemoveAt(parts.Count - 1);
        if (First() == "prosze") DropFirst();
        if (Last() == "prosze") DropLast();
        if (First() == "zmienie" && parts.Count > 1 && parts[1] is "fort" or "fortna") DropFirst(2); // "zmień effort" split at the wrong syllable
        else
        {
            if (First() is "ustaw" or "zmien" or "wlacz" or "przelacz" or "przylacz" or "zwieksz" or "zwiekszy" or "zmniejsz" or "przestaw" or "daj")
            {
                DropFirst();
                if (First() is "mi" or "mnie") DropFirst();
            }
            if (First() == "poziom") DropFirst();
            if (First() is { } noun && EffortNouns.Contains(noun)) DropFirst();
            else if (Last() is { } last && EffortNouns.Contains(last))
            {
                DropLast();
                if (Last() == "poziom") DropLast();
            }
            else return null;
        }
        if (First() is "na" or "do") DropFirst();
        if (First() == "poziom") DropFirst();
        return EffortNames.GetValueOrDefault(string.Join(' ', parts));
    }

    /// <summary>The final decoder sometimes hears "efekt" for "effort". Only an explicit effort request in the live transcript can
    /// tell, never a guess about an unrelated word.</summary>
    public static string ReconciledTranscript(string live, string final)
    {
        if (live == final || CommandText.Length(final) >= 90 || CommandText.Length(live) >= 90 || Parse(live) is not VoiceCommand.Effort requested) return final;
        var words = CommandText.Tokenize(final).Words();
        int i = words.IndexOf("efekt");
        if (i < 0 || ContainsNegation(words)) return final;
        words[i] = "effort";
        return ParseEffort(string.Join(' ', words)) == requested.Level ? live : final;
    }

    // ---- T3 Code: open and draft

    private static readonly string[][] T3Names = [.. new[]
    {
        "t3 code beta", "t3 code", "t3 kod beta", "t3 kod", "t3code beta", "t3code", "t 3 code beta", "t 3 code", "t 3 kod beta", "t 3 kod",
        "t trzy code beta", "t trzy code", "t trzy kod beta", "t trzy kod", "te trzy code beta", "te trzy code", "te trzy kod beta", "te trzy kod",
        "te 3 code beta", "te 3 code", "te 3 kod beta", "te 3 kod", "t3 beta", "t3",
    }.Select(n => n.Split(' '))];
    private static readonly HashSet<string> OpenT3Phrases = [.. new[] { "otworz", "odpal", "uruchom", "wlacz", "pokaz", "przelacz na", "przejdz do", "wroc do" }
        .SelectMany(v => T3Names.Select(n => v + " " + string.Join(' ', n)))];
    private static bool ParseOpenT3(string phrase) => OpenT3Phrases.Contains(phrase);

    /// <summary>The longest prefix wins, so that an optional "prompt", "beta" or "tam" counts as part of the command.</summary>
    private static readonly string[][] DraftPrefixes = BuildDraftPrefixes();
    private static string[][] BuildDraftPrefixes()
    {
        var patterns = new List<string[]>();
        string[][] labels = [["prompt"], ["tekst"], ["wiadomosc"], []];
        foreach (var app in T3Names)
        {
            foreach (var verb in new[] { "przygotuj", "wpisz", "wstaw", "napisz", "wrzuc", "wklej" })
                foreach (var preposition in new[] { "w", "do" })
                    foreach (var label in labels) patterns.Add([verb, preposition, .. app, .. label]);
            patterns.Add(["przygotuj", "prompt", "w", .. app]);
            patterns.Add(["przygotuj", "prompt", "do", .. app]);
            foreach (var open in new[] { "otworz", "odpal", "uruchom", "wlacz" })
                foreach (string[] and in new string[][] { ["i"], [] })
                    foreach (var write in new[] { "wpisz", "przygotuj", "napisz", "wstaw" })
                        foreach (string[] place in new string[][] { ["tam"], ["w", "nim"], [] })
                            foreach (var label in labels) patterns.Add([open, .. app, .. and, write, .. place, .. label]);
        }
        return [.. patterns.OrderByDescending(p => p.Length)];
    }

    private static string? ParseDraftT3(List<Token> tokens, string original)
    {
        var words = tokens.Words();
        foreach (var prefix in DraftPrefixes)
        {
            if (!words.StartsWith(0, prefix) || original[tokens[0].Start..tokens[prefix.Length - 1].End].Contains(':')) continue;
            int consumed = prefix.Length;
            if (words.StartsWith(consumed, ["bez", "wysylania"]) && !original[tokens[consumed - 1].End..tokens[consumed + 1].End].Contains(':')) consumed += 2;
            var payload = CommandText.CleanDictation(original[tokens[consumed - 1].End..]);
            return payload.Length == 0 ? null : payload;
        }
        return null;
    }

    /// <summary>A phrase taking dictation must not turn into a different action when the user adds a word. Strict grammar only: the
    /// user's own phrase wins over a corrected mishearing. A command in disabled gives its prefixes away.</summary>
    internal static bool ConflictsWithDictationPrefix(List<string> words, IReadOnlySet<CommandFamily> disabled)
    {
        if (!disabled.Contains(CommandFamily.DraftT3) && DraftPrefixes.Any(p => p.AsReadOnly().StartsWith(0, words) || words.StartsWith(0, p))) return true;
        if (disabled.Contains(CommandFamily.ShelfT3)) return false;
        var phrase = RequestText(words);
        if (!(phrase + " ").Matches(ShortPastePrefix) && !(phrase + " ").Matches(ShortTransferPrefix)) return false;
        // Both "screen 4 do T3" and "do T3 screen 4", with the actual grammar.
        foreach (var suffix in new[] { "", " screen 1", " tekst", " 1", " do T3", " tekst do T3", " 1 do T3", " screen 1 do T3" })
        {
            var input = phrase + suffix;
            var tokens = CommandText.Tokenize(input);
            if (ParseShortPaste(tokens.Words(), tokens, input, false) is VoiceCommand.Note { Command: NoteCommand.DraftT3 or NoteCommand.Paste }) return true;
        }
        return false;
    }
}
