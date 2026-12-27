using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Procedures;

internal abstract record ProcedureWish
{
    /// <summary>Dictated or written out.</summary>
    public sealed record Save(string Name, string Steps) : ProcedureWish;
    /// <summary>What was just done is to be kept.</summary>
    public sealed record Keep(string Name) : ProcedureWish;
    /// <param name="IsBare">The word "procedure" wasn't said: then only its whole name counts.</param>
    public sealed record Run(string What, bool IsBare) : ProcedureWish;
    public sealed record List : ProcedureWish;
    public sealed record Show(string What) : ProcedureWish;
    public sealed record Suggested : ProcedureWish;
    /// <param name="How">What is to be different. Empty: he is to propose something.</param>
    public sealed record Change(string What, string How) : ProcedureWish;
    public sealed record Back(string What) : ProcedureWish;
    public sealed record Remove(string What) : ProcedureWish;
}

/// <summary>What the user says about procedures: whole, plain forms. Whatever names a procedure counts only when there is one of that name; the rest is the assistant's to read.</summary>
internal static partial class ProcedureWords
{
    private const RegexOptions Plain = FlatText.Plain, Lines = FlatText.Plain | RegexOptions.Singleline;
    private const string Polite = FlatText.Polite, End = FlatText.End, Me = @"(?:(?:mi|sobie|me)\s+)?", The = @"(?:(?:the|my|moja|moje)\s+)?", Named = @"(?:(?:o\s+nazwie|pod\s+nazwa|called|named)\s+)?";
    private const string It = Polite + @"(?:", AsName = @"(?:\s*[,:]?\s+" + Named + @"(?<name>[^\r\n]{1,80}?))?" + End;

    [GeneratedRegex(It + @"(?:zapisz|zapamietaj|dodaj|utworz|stworz|save|add|create|make|remember)\s+" + Me + @"(?:(?:nowa|a|the|new)\s+)*|zrob\s+" + Me + @"nowa\s+)procedure\s+" + Named + @"(?<name>[^:\r\n]{1,80}?)\s*(?::\s*|[\r\n]+\s*|(?:\s*[,–-]\s*|\s+)(?=(?:najpierw|first)(?!\p{L})))(?<rest>\S.*)$", Lines)] private static partial Regex Saves();
    [GeneratedRegex(It + @"(?:zapamietaj|zapisz|naucz\s+sie)\s*,?\s+(?:(?:sobie|to)\s*,?\s+)*jak\s+(?:(?:to|tego)\s+)?(?:zrobiles|zrobilas|zrobiliscie|sie\s+to\s+robi)(?:\s+to)?|(?:remember|save|learn)\s+how\s+(?:you\s+did|to\s+do|you\s+have\s+done)\s+(?:it|that|this))" + End, Plain)] private static partial Regex KeepsHow();
    [GeneratedRegex(It + @"(?:zrob|stworz|utworz)\s+" + Me + @"z\s+tego(?:\s+zadania)?\s+procedure|(?:zapisz|zapamietaj|zachowaj)\s+" + Me + @"to(?:\s+zadanie)?\s+jako\s+procedure|(?:make|create)\s+" + Me + @"a\s+procedure\s+(?:out\s+of|from|of)\s+(?:this|that|it)(?:\s+task)?|(?:make|turn)\s+(?:this|that|it)\s+(?:into\s+)?a\s+procedure|(?:save|remember|keep)\s+(?:this|that|it)(?:\s+task)?\s+as\s+a\s+procedure)" + AsName, Plain)] private static partial Regex Keeps();

    private const string Do = @"(?:zrob|wykonaj|uruchom|odpal|wlacz|rozpocznij|zacznij|przeprowadz|powtorz|do|run|start|perform|execute|launch|repeat)";
    [GeneratedRegex(It + Do + @"\s+" + Me + @"(?:(?:teraz|now)\s+)?" + The + @"procedure\s+" + Named + @"(?<what>[^\r\n]+?))" + End, Plain)] private static partial Regex Runs();
    [GeneratedRegex(It + @"(?:do|run|start|perform|execute|launch|repeat)\s+" + The + @"(?<what>[^\r\n]+?)\s+procedure)" + End, Plain)] private static partial Regex RunsLast();
    [GeneratedRegex(It + @"(?:uruchom|wykonaj|odpal|zrob|run|execute|perform|do)\s+" + The + @"(?<what>[^\r\n]+?))" + End, Plain)] private static partial Regex RunsBare();

    [GeneratedRegex(It + @"(?:pokaz|podaj|wyswietl|wymien|przeczytaj)\s+" + Me + @"(?:(?:moje|swoje|wszystkie|zapisane)\s+)*(?:liste\s+procedur|procedury)|jakie\s+(?:(?:mam|masz|znasz|sa)\s+)?(?:zapisane\s+)?procedury(?:\s+(?:mam|masz|znasz|sa))?(?:\s+zapisane)?|(?:moje\s+)?procedury|lista\s+procedur|(?:show|list)\s+" + Me + @"(?:(?:my|the|your|all|saved)\s+)*procedures|(?:what|which)\s+procedures\s+(?:do\s+(?:i|you)\s+(?:have|know)|are\s+(?:there|saved)|have\s+(?:i|you)\s+got)|(?:my\s+)?procedures)" + End, Plain)] private static partial Regex Lists();
    [GeneratedRegex(It + @"(?:pokaz|wyswietl|przeczytaj|show|read)\s+" + Me + The + @"procedure\s+" + Named + @"(?<what>[^\r\n]+?))" + End, Plain)] private static partial Regex Shows();
    [GeneratedRegex(It + @"pokaz\s+" + Me + @"(?:te\s+)?(?:propozycje\s+procedury|(?:pro)?ponowana\s+procedure)|show\s+" + Me + @"(?:(?:the|that|your)\s+)?(?:(?:suggested|proposed)\s+procedure|procedure\s+(?:proposal|suggestion)))" + End, Plain)] private static partial Regex Suggests();
    [GeneratedRegex(It + @"(?:popraw|zmien|napraw|edytuj|fix|change|repair|correct|edit|update)\s+" + Me + The + @"procedure\s+(?<what>[^:,\r\n]+?)(?:\s*[:,]\s*(?<how>\S.*?))?)" + End, Lines)] private static partial Regex Changes();
    [GeneratedRegex(It + @"(?:przywroc|wroc\s+do|cofnij\s+do|restore|go\s+back\s+to|bring\s+back)\s+(?:the\s+)?(?:poprzedni(?:a|ej)|wczesniejsz(?:a|ej)|previous|last|earlier)\s+(?:wersje|wersji|version)\s+(?:of\s+)?(?:the\s+)?procedur[aey]\s+|(?:cofnij|undo)\s+(?:(?:ostatnia|the|last)\s+)*(?:zmiane|change)\s+(?:(?:w|of|to|in)\s+)?(?:the\s+)?procedur(?:y|ze|e)\s+)(?<what>[^\r\n]+?)" + End, Plain)] private static partial Regex GoesBack();
    [GeneratedRegex(It + @"(?:usun|skasuj|wykasuj|delete|remove)\s+" + Me + The + @"procedure\s+(?<what>[^\r\n]+?))" + End, Plain)] private static partial Regex Removes();
    /// <summary>"Zapisz procedurę reklamacji w pliku: …" is about a document.</summary>
    [GeneratedRegex(@"(?:^|\s)(?:w|we|do|na|in|to|into|on|as|jako)\s+(?:\S+\s+)?(?:list[aye]?|plik\w*|folder\w*|word\w*|excel\w*|arkusz\w*|notatnik\w*|notat\w*|notion\w*|onenote|pulpi\w*|dokumen\w*|files?|documents?|desktop|notepad|notes?|pdf\w*|(?:e-?)?mail\w*|kalendarz\w*|calendar)(?!\p{L})", Plain)] private static partial Regex InAFile();

    [GeneratedRegex(@"\s{2,}")] private static partial Regex Gaps();

    public static ProcedureWish? Of(string input)
    {
        // Long gaps in a pasted text would keep the patterns busy for ever.
        var text = Gaps().Replace(FlatText.Whole(input.Trim()), m => m.Value.Contains('\n') ? "\n" : " ");
        if (text.Length > 4000) return null;
        var flat = FlatText.Of(text);
        string Part(Match m, string group) => m.Groups[group] is { Success: true } g ? text.Substring(g.Index, g.Length).Trim(' ', '"', '„', '”', '“', '«', '»', ',') : "";
        if (Saves().Match(flat) is { Success: true } saves) return InAFile().IsMatch(saves.Groups["name"].Value) ? null : new ProcedureWish.Save(Part(saves, "name"), text[saves.Groups["rest"].Index..]);
        if (Changes().Match(flat) is { Success: true } changes) return new ProcedureWish.Change(Part(changes, "what"), Part(changes, "how"));
        if (text.Length > 300) return null;
        if (KeepsHow().IsMatch(flat)) return new ProcedureWish.Keep("");
        if (Keeps().Match(flat) is { Success: true } keeps) return InAFile().IsMatch(keeps.Groups["name"].Value) ? null : new ProcedureWish.Keep(Part(keeps, "name"));
        if (Lists().IsMatch(flat)) return new ProcedureWish.List();
        if (Suggests().IsMatch(flat)) return new ProcedureWish.Suggested();
        if (GoesBack().Match(flat) is { Success: true } back) return new ProcedureWish.Back(Part(back, "what"));
        if (Shows().Match(flat) is { Success: true } shows) return new ProcedureWish.Show(Part(shows, "what"));
        if (Removes().Match(flat) is { Success: true } removes) return new ProcedureWish.Remove(Part(removes, "what"));
        if (Runs().Match(flat) is { Success: true } runs) return new ProcedureWish.Run(Part(runs, "what"), false);
        if (RunsLast().Match(flat) is { Success: true } last) return new ProcedureWish.Run(Part(last, "what"), false);
        return RunsBare().Match(flat) is { Success: true } bare ? new ProcedureWish.Run(Part(bare, "what"), true) : null;
    }

    // ---- Which one is meant

    /// <summary>The one of that name, whatever its ending; null also when it could be several.</summary>
    public static Procedure? Find(string what, IEnumerable<Procedure> all)
    {
        var said = ProcedureText.Tokens(what);
        var named = all.Where(p => Begins(said, p) == said.Count).ToList();
        return named.FirstOrDefault(p => ProcedureText.Fold(p.Body.Name) == string.Join(' ', said)) ?? (named.Count == 1 ? named[0] : null);
    }
    /// <summary>The one whose name these words begin with, and what comes after it.</summary>
    public static (Procedure Procedure, string After)? FindFirst(string what, IEnumerable<Procedure> all)
    {
        if (Find(what, all) is { } whole) return (whole, "");
        var parts = what.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        // A part may hold several words, or none: "faktura-vat", "–".
        for (int take = parts.Length - 1; take > 0; take--)
            if (Find(string.Join(' ', parts[..take]), all) is { } found) return (found, string.Join(' ', parts[take..]));
        return null;
    }
    /// <summary>How many of the words said the name takes up; 0: they aren't its.</summary>
    private static int Begins(List<string> said, Procedure p)
    {
        var name = ProcedureText.Tokens(p.Body.Name);
        return name.Count > 0 && name.Count <= said.Count && name.Zip(said).All(x => ProcedureText.IsSame(x.First, x.Second)) ? name.Count : 0;
    }

    /// <summary>What the user said for the blanks after the name: "klient: Kowalski, kwota 100", or with a single blank just the value.</summary>
    public static Dictionary<string, string> Values(IReadOnlyList<string> blanks, string rest)
    {
        var found = new Dictionary<string, string>();
        rest = FlatText.Whole(rest).Trim(' ', ',', ':', '-', '–', '.');
        if (rest.Length == 0) return found;
        var flat = FlatText.Of(rest);
        var names = string.Join('|', blanks.Select(b => Regex.Escape(FlatText.Of(b))).OrderByDescending(b => b.Length));
        foreach (var b in blanks)
            if (Regex.Match(flat, $@"(?:^|[\s,;]){Regex.Escape(FlatText.Of(b))}(?:\s*[:=–-]\s*|\s+(?:to\s+|is\s+)?)(?<v>\S.*?)(?=\s*[,;]|\s+(?:(?:i|a|oraz|and)\s+)?(?:{names})(?:\s|[:=])|\s*$)", Plain) is { Success: true } m)
                found[b] = rest.Substring(m.Groups["v"].Index, m.Groups["v"].Length).Trim(' ', '"', '„', '”', '“');
        if (found.Count == 0 && blanks.Count == 1) found[blanks[0]] = rest[Joins().Match(flat).Length..].Trim(' ', '"', '„', '”', '“');
        return found.Where(v => v.Value.Length > 0).ToDictionary();
    }
    [GeneratedRegex(@"^(?:dla|for|with|z|ze|o|na|do|to|about)\s+", Plain)] private static partial Regex Joins();

    /// <summary>The procedure whose own words these are, exactly, with what stands in its blanks.</summary>
    public static (Procedure Procedure, Dictionary<string, string> Values)? Own(string input, IEnumerable<Procedure> all)
    {
        var text = FlatText.Whole(input.Trim());
        if (text.Length is 0 or > 300 || text.Contains('\n')) return null;
        var flat = FlatText.Of(text);
        // Words without blanks first: they say more clearly what is meant.
        foreach (var (p, words) in all.SelectMany(p => p.Body.Words.Select(w => (p, w))).OrderBy(x => ProcedureText.Blank().Count(x.w)).ThenByDescending(x => x.w.Length))
            if (Pattern(words, out var blanks).Match(flat) is { Success: true } m)
                return (p, blanks.Select((b, i) => (b, Value: text.Substring(m.Groups["b" + i].Index, m.Groups["b" + i].Length).Trim(' ', '"', '„', '”', '“', ','))).Where(v => v.Value.Length > 0).DistinctBy(v => v.b).ToDictionary(v => v.b, v => v.Value));
        return null;
    }
    private static Regex Pattern(string words, out List<string> blanks)
    {
        blanks = [];
        var s = new System.Text.StringBuilder(Polite);
        int from = 0;
        static string Literal(string text) => string.Join(@"[\s,.:;–-]+", ProcedureText.Tokens(text).Select(Regex.Escape));
        foreach (Match b in ProcedureText.Blank().Matches(words))
        {
            if (Literal(words[from..b.Index]) is { Length: > 0 } before) s.Append(before).Append(@"[\s,:–-]+");
            s.Append($"(?<b{blanks.Count}>.+?)");
            blanks.Add(b.Groups["name"].Value.Trim());
            from = b.Index + b.Length;
            if (Literal(words[from..]).Length > 0) s.Append(@"[\s,:–-]+");
        }
        // Many blanks in a long sentence must not take for ever.
        return new Regex(s.Append(Literal(words[from..])).Append(End).ToString(), Plain | RegexOptions.NonBacktracking);
    }

    /// <summary>The one procedure an ordinary sentence clearly fits: all that its name or its words say is in it, and that is at least two words. Null also when several do.</summary>
    public static Procedure? Fits(string instruction, IEnumerable<Procedure> all)
    {
        var said = ProcedureText.Tokens(instruction);
        var found = all.Select(p => (Procedure: p, Words: p.Body.Words.Append(p.Body.Name).Select(w => Telling(ProcedureText.Blank().Replace(w, " "))).Where(w => w.Count >= 2 && w.All(x => said.Any(o => ProcedureText.IsSame(x, o)))).Select(w => w.Count).DefaultIfEmpty().Max())).Where(f => f.Words > 0).ToList();
        return found.Where(f => f.Words == found.Max(x => x.Words)).ToList() is [var one] ? one.Procedure : null;
    }
    /// <summary>The words that say what a text is about.</summary>
    public static List<string> Telling(string text) => [.. ProcedureText.Tokens(text).Where(w => w.Length >= 3 && !w.All(char.IsDigit)).Except(Common).Distinct()];
    private static readonly string[] Common = ["the", "and", "for", "with", "from", "that", "this", "then", "all", "please", "jarvis", "dla", "oraz", "nad", "pod", "przy", "tym", "tego", "ten", "potem", "ktore", "ktory", "prosze", "mnie", "moj", "moje", "moja", "teraz", "now", "procedure", "procedury", "procedura"];
}
