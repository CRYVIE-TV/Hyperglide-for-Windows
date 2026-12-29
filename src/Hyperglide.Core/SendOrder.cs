namespace Hyperglide.Core;

/// <summary>One person the user told Jarvis to write to, in their own words: "napisz Ani na Discordzie, że…", "tell Sam I'm late". It is the consent to one message to that
/// person. Read strictly: a missed order costs a question, a misread one a message to somebody else.</summary>
/// <param name="Name">The first name as the user said it, folded, maybe inflected.</param>
/// <param name="Surname">When it was said.</param>
/// <param name="Genitive">After "do" or "zapytaj": a name that ends in "a" is then somebody else's ("do Karola" is Karol, never Karola).</param>
/// <param name="Exact">Said in English, where names have no endings: "tell Paula" is never Paul.</param>
public sealed partial record SendOrder(string Name, string? Surname = null, bool Genitive = false, bool Exact = false)
{
    private static readonly HashSet<string> EnglishVerbs = ["send", "write", "tell", "message", "text", "dm", "ask", "inform", "reply", "answer", "remind", "thank", "let"];
    /// <summary>They ask for the accusative, which men's names share with the genitive: "zapytaj Paula".</summary>
    private static readonly HashSet<string> AccusativeVerbs = ["zapytaj", "spytaj", "poinformuj", "powiadom", "popros"];
    private static readonly HashSet<string> Verbs =
    [
        "napisz", "napisac", "wyslij", "wyslac", "przeslij", "przeslac", "odpisz", "odpisac", "odpowiedz", "powiedz", "przekaz", "przypomnij", "podziekuj", "pogratuluj", "znac", .. AccusativeVerbs, .. EnglishVerbs,
    ];
    /// <summary>What may stand right before such a verb for it to be an order. After anything else ("jak napisać", "that he should tell") it isn't one.</summary>
    private static readonly HashSet<string> Before = ["i", "a", "oraz", "potem", "nastepnie", "teraz", "prosze", "mozesz", "jarvis", "hej", "and", "then", "now", "please", "you", "hey", "also"];
    /// <summary>Goes between the verb and the person.</summary>
    private static readonly HashSet<string> Fillers = ["prosze", "szybko", "teraz", "od", "mnie", "razu", "wiadomosc", "krotka", "sms", "sms-a", "smsa", "a", "an", "the", "message", "short", "quick", "please"];
    /// <summary>The message begins, or something else than who gets it.</summary>
    private static readonly HashSet<string> Ends = ["ze", "zeby", "czy", "o", "z", "ktory", "that", "saying", "about", "if", "whether", "when", "i'm", "we", "he", "she", "they", "but", "ale"];
    private static readonly HashSet<string> Places = ["na", "w", "przez", "on", "in", "via", "over", "at"];
    /// <summary>Nobody's name: whom they mean can't be checked.</summary>
    private static readonly HashSet<string> Nobody =
    [
        "jej", "jemu", "mu", "im", "niej", "niego", "nich", "mi", "nam", "mnie", "wszystkim", "wszystkich", "kazdemu", "komus", "her", "him", "them", "me", "us", "everyone", "everybody", "someone", "it", "this", "that",
        "do", "to", "na", "w", "on", "in", "i", "a", "and", "back", "tam", "tu", "grupy", "group",
    ];

    [GeneratedRegex(@"[""„”“«][^""„”“»]*[""”“»]")] private static partial Regex Quoted();
    [GeneratedRegex(@"\b(?:nie (?:wysylaj|wysylac|wyslij|pisz|odpisuj|odpowiadaj|napisz|daj znac|dawaj znac)|bez wysylania|przed wyslaniem|zanim (?:wyslesz|napiszesz|odpiszesz)|(?:najpierw|zanim) (?:mi )?pokaz|pokaz mi (?:najpierw|przed)|zapytaj mnie|spytaj mnie|szkic\w*|draft\w*|don.?t (?:send|reply|write|message)|do not (?:send|reply|write|message)|not send|without sending|before (?:sending|you send)|ask me|show me (?:first|before))\b",
        RegexOptions.CultureInvariant)] private static partial Regex Held();

    /// <summary>The user wants to see it first, or doesn't want it sent: no order counts, earlier ones included.</summary>
    public static bool HoldsBack(string text) => Held().IsMatch(TextTools.Fold(Quoted().Replace(text, " ")));

    // Everything before the text of the message: nobody is named, so it is whoever the open conversation is with.
    [GeneratedRegex(@"^(?:(?:jarvis|hej|hey|prosze|please|ok|okej|and|now|teraz)[, ]+)*(?:(?:odpisz|odpowiedz)(?: (?:mu|jej|im|tu|tutaj|na to|na te wiadomosc))?|(?:wyslij|wysylaj)(?: (?:to|ja|te wiadomosc|wiadomosc|teraz|juz))*|reply(?: (?:to )?(?:him|her|them|this|that|it|here))?|answer (?:him|her|them)|send (?:it|this|that|the message|this message)(?: now)?)(?=$| (?:ze|zeby|that|saying|with)\b| *[:,.!–—-])",
        RegexOptions.CultureInvariant)] private static partial Regex Open();
    /// <summary>"Odpisz, że już jadę", "send it": an order about the conversation that is open as they say it.</summary>
    public static bool IsForOpenConversation(string text) => !HoldsBack(text) && In(text).Count == 0 && Open().IsMatch(TextTools.Fold(Quoted().Replace(text, " : ")).Trim())
        && !Regex.IsMatch(TextTools.Fold(Quoted().Replace(text, " ")), @"\b(?:mail\w*|e-mail\w*|email\w*|sms\w*)\b", RegexOptions.CultureInvariant);

    private sealed record Word(string Folded, bool IsCapital, bool EndsPhrase, bool StartsText);

    public static List<SendOrder> In(string text)
    {
        var orders = new List<SendOrder>();
        if (HoldsBack(text)) return orders;
        // What stands in quotes is the message.
        var words = Quoted().Replace(text, " ").ReplaceLineEndings(" . ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(raw =>
        {
            var core = raw.Trim(',', '.', ':', ';', '!', '?', '(', ')', '-', '–', '—');
            return new Word(TextTools.Fold(core), core.Length > 0 && char.IsUpper(core[0]), raw[^1] is ',' or '.' or ':' or ';' or '!' or '?' or ')' or '–' or '—' || raw == "-", raw[^1] is ':' or '–' or '—' || raw == "-");
        }).ToList();
        bool inMessage = false;
        for (int i = 0; i < words.Count; i++)
        {
            inMessage |= i > 0 && words[i - 1].StartsText && orders.Count > 0;
            if (inMessage) { if (i > 0 && words[i - 1].EndsPhrase && !words[i - 1].StartsText && words[i].IsCapital) inMessage = false; else continue; }
            if (words[i].Folded is "ze" or "that" && orders.Count > 0) { inMessage = true; continue; }
            // "daj znać Ani": the order is in the word before.
            bool known = words[i].Folded == "znac";
            if (known && (i == 0 || words[i - 1].Folded is not ("daj" or "dac"))) continue;
            if (!IsOrderAt(known ? i - 1 : i)) continue;
            if (!Verbs.Contains(words[i].Folded) || words[i].EndsPhrase) continue;
            // "let Sam know", never "let Sam in".
            if (words[i].Folded == "let" && !words.Skip(i + 2).Take(2).Any(w => w.Folded == "know")) continue;
            i = Read(words, i + 1, orders) - 1;
        }
        return orders;

        bool IsOrderAt(int i) => i == 0 || words[i - 1].EndsPhrase || words[i - 1].Folded.Length == 0 || Before.Contains(words[i - 1].Folded);
    }

    /// <summary>Who the order beginning at `at` names. Gives where to read on.</summary>
    private static int Read(List<Word> words, int at, List<SendOrder> orders)
    {
        int end = at;
        while (end < words.Count && !Ends.Contains(words[end].Folded) && !(end > at && Verbs.Contains(words[end].Folded) && Before.Contains(words[end - 1].Folded)) && words[end].Folded.Length > 0) if (words[end++].EndsPhrase) break;
        var preposition = Enumerable.Range(at, end - at).Where(i => words[i].Folded is "do" or "to").ToList();
        // "send see you to Bob at five to Anna": nobody can say which.
        if (preposition.Count > 1) return end;
        bool genitive = preposition.Count == 1 && words[preposition[0]].Folded == "do", exact = !genitive && EnglishVerbs.Contains(words[at - 1].Folded);
        int who = at;
        if (preposition.Count == 1 && (genitive || preposition[0] == at || words[at - 1].Folded is "send" or "write" or "reply" or "message" or "text" or "answer")) who = preposition[0] + 1;
        else
            while (who < end && !words[who].EndsPhrase && (Fillers.Contains(words[who].Folded) || Places.Contains(words[who].Folded)))
                who += Places.Contains(words[who].Folded) ? 2 : 1;
        while (who < end && !Nobody.Contains(words[who].Folded) && words[who].Folded.All(c => char.IsLetter(c) || c is '.' or '_' or '@' or '-' || char.IsAsciiDigit(c)) && words[who].Folded.Length >= 2)
        {
            var name = words[who];
            var surname = !name.EndsPhrase && who + 1 < end && words[who + 1] is { IsCapital: true, Folded.Length: >= 2 } next && !Places.Contains(next.Folded) ? next : null;
            orders.Add(new(name.Folded.TrimStart('@'), surname?.Folded, genitive || AccusativeVerbs.Contains(words[at - 1].Folded), exact));
            // "to Ala and Bartek": a further person, not a further job.
            int and = who + (surname is null ? 1 : 2);
            if ((surname ?? name).EndsPhrase || and + 1 >= end || words[and].Folded is not ("i" or "oraz" or "and") || !words[and + 1].IsCapital) break;
            who = and + 1;
        }
        return Math.Max(end, at);
    }

    // ---- Whether that is who gets it

    // How the endings of a name change, from the form the user said to the plain one.
    private static readonly (string Said, string Plain)[] Endings =
    [
        ("", "a"), ("e", "a"), ("ie", "a"), ("zie", "a"), ("y", "a"), ("ce", "ka"), ("dze", "ga"), ("rze", "ra"), ("ej", "a"), ("iej", "a"), // Ani, Kasię, Ewie, Magdzie, Magdy, Ance, Oldze, Barbarze, Nowakowej, Kowalskiej
        ("owi", ""), ("iowi", ""), ("a", ""), ("kowi", "ek"), ("ka", "ek"), ("lowi", "el"), ("la", "el"), ("rowi", "er"), ("ra", "er"), ("emu", ""), ("ego", ""), ("emu", "y"), ("ego", "y"), // Adamowi, Bartkowi, Pawła, Kowalskiemu
    ];

    internal static bool SameName(string said, string plain, bool genitive)
    {
        if (said == plain) return !(genitive && plain.Ends("a"));
        if (said.Ends("i") && plain.Ends("a") && said[..^1] == plain[..^1] && plain.Length >= 3 && plain[^2] is 'l' or 'k' or 'g' or 'i' or 'j') return true; // Oli, Moniki, Marii
        // "Paula" for Paul is no dative: after "powiedz" it is Paula, or nobody knows who.
        return Endings.Any(e => (genitive || e.Said is not ("a" or "ka" or "la" or "ra" or "ego")) && said.Ends(e.Said) && plain.Ends(e.Plain) && said.Length - e.Said.Length is >= 2 and var stem && stem == plain.Length - e.Plain.Length && said.AsSpan(0, stem).SequenceEqual(plain.AsSpan(0, stem))
            && (e.Said.Length > 0 || said[^1] == 'i'));
    }

    private bool IsSurname(string plain) => Exact ? Surname == plain : SameName(Surname!, plain, Genitive);
    /// <summary>"Marka", "Jackowi" are Marek and Jacek; Mark and Jack have the same forms, so for them he asks.</summary>
    private bool IsFirstName(string plain) => Exact ? Name == plain : SameName(Name, plain, Genitive) && (Name == plain || !(plain.Length > 2 && plain[^1] == 'k' && plain[^2] is not ('a' or 'e' or 'i' or 'o' or 'u' or 'y')));

    /// <summary>Whether `recipient`, as the app shows it, is one person and this one.</summary>
    /// <param name="labels">What else is on the screen: when it shows somebody else of that name, it isn't clear who is meant.</param>
    public bool Covers(string recipient, IEnumerable<string>? labels = null)
    {
        var shown = recipient.Trim();
        if (shown.StartsWith('@')) shown = shown[1..];
        // An address counts only when the user gave it.
        if (shown.Contains('@') || Name.Contains('@')) return Surname is null && TextTools.Fold(shown) == Name;
        if (shown.IndexOfAny(['#', ',', ';', '&', '+', '<', '(', '/']) >= 0) return false;
        var words = RiskGate.Words(shown);
        if (words.Count is 0 or > 3 || words.Any(w => w is "i" or "and" or "oraz" or "grupa" or "group" or "team")) return false;
        if (TextTools.Fold(shown) == Name && Surname is null) return !(Genitive && Name.Ends("a")) && !IsAmbiguous(words, 0, labels); // A nickname with digits or dots.
        int at = words.FindIndex(IsFirstName);
        if (at < 0) return false;
        if (Surname is not null) return words.Where((_, i) => i != at).Any(w => IsSurname(w) && w != words[at]);
        return !IsAmbiguous(words, at, labels);
    }

    private bool IsAmbiguous(List<string> recipient, int at, IEnumerable<string>? labels) => labels?.Any(label =>
    {
        var words = RiskGate.Words(label);
        int same = words.Count is > 0 and <= 6 ? words.FindIndex(w => Exact ? Name == w : SameName(Name, w, Genitive)) : -1;
        if (same < 0) return false;
        if (words[same] != recipient[at]) return true; // Another name altogether: "Karola" beside "Karol".
        // A capital after it: a surname, not "Ala is typing".
        var next = label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).SkipWhile(w => !RiskGate.Words(w).Contains(words[same])).Skip(1).FirstOrDefault();
        return next is { Length: > 1 } && char.IsUpper(next[0]) && same + 1 < words.Count && !recipient.Contains(words[same + 1]);
    }) == true;
}
