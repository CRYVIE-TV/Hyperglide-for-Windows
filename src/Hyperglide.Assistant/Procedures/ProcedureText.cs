using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Procedures;

/// <summary>A procedure as text: the same in the question, in the editor and in what the AI words.</summary>
internal static partial class ProcedureText
{
    public const int LongestName = 60, MostWords = 6, LongestWords = 80, MostSteps = 15, LongestStep = 200, MostBlanks = 5, BlanksAPhrase = 3;

    /// <summary>On one line and without what nobody sees or what turns the writing round: the question must show all that is agreed to.</summary>
    public static string Clean(string text)
    {
        var s = new StringBuilder();
        foreach (var r in FlatText.Whole(text).EnumerateRunes())
            if (Rune.IsWhiteSpace(r)) s.Append(' ');
            else if (Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) && r.Value is not (0xFFFD or 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800) && !IsUnseenMark(r.Value)) s.Append(r);
        return string.Join(' ', s.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
    /// <summary>Marks that draw nothing: a row of them can carry whole sentences that only the model would read.</summary>
    private static bool IsUnseenMark(int r) => r is 0x034F or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);
    public static ProcedureBody Clean(ProcedureBody b) => new()
    {
        Name = Bare(Clean(b.Name)), Words = [.. b.Words.Select(w => Bare(Called(Clean(w)))).Where(w => w.Length > 0).DistinctBy(Fold)], Steps = [.. b.Steps.Select(s => Begun(Clean(s))).Where(s => s.Length > 0)],
        AskBefore = Clean(b.AskBefore).TrimEnd('.', ' '), WorkedWhen = Clean(b.WorkedWhen).TrimEnd('.', ' '),
    };
    /// <summary>His name is gone from what is said to him before anybody compares it, and alone it only calls him.</summary>
    private static string Called(string words) => words[Polite().Match(FlatText.Of(words)).Length..];
    [GeneratedRegex(@"^(?:(?:(?:hej|hey|ok|okej)\s+)?d?[jz]ar[vw]is(?!\p{L})\s*[,.!?:]?\s*)?", FlatText.Plain)] private static partial Regex Polite();
    private static string Bare(string text) => text.Trim(' ', '"', '„', '”', '“', '«', '»', '.', ',', ':', ';', '!', '?');
    private static string Begun(string step) => step.Trim(' ', ',', ';') is { Length: > 0 } s ? char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..].TrimEnd('.', ' ') : "";

    /// <summary>For comparing: letters, digits and the marks of blanks, single spaces.</summary>
    public static string Fold(string text) => string.Join(' ', Tokens(text));
    public static List<string> Tokens(string text) => [.. Marks().Replace(FlatText.Of(FlatText.Whole(text)).Replace("'", ""), " ").Split(' ', StringSplitOptions.RemoveEmptyEntries)];
    [GeneratedRegex(@"[^\p{L}\p{N}{}]+")] private static partial Regex Marks();
    /// <summary>But for the ending: "faktura" and "fakturę". In a short word two letters are more than that: "Nowak" isn't "Nowik".</summary>
    public static bool IsSame(string a, string b)
    {
        int same = 0, shorter = Math.Min(a.Length, b.Length);
        while (same < shorter && a[same] == b[same]) same++;
        return a == b || !a.Any(char.IsDigit) && !b.Any(char.IsDigit) && same >= 3 && same >= shorter - (shorter > 5 ? 2 : 1) && Math.Abs(a.Length - b.Length) <= 3;
    }

    [GeneratedRegex(@"\{(?<name>[\p{L}\p{N}][\p{L}\p{N} ]{0,29})\}")] public static partial Regex Blank();
    public static IEnumerable<string> BlanksIn(string text) => Blank().Matches(text).Select(m => m.Groups["name"].Value.Trim());

    // ---- To text and back

    public static string Write(ProcedureBody b)
    {
        var s = new StringBuilder($"{L10n.Tr("procedures.text.name")}: {b.Name}");
        if (b.Words.Count > 0) s.Append($"\n{L10n.Tr("procedures.text.words")}: {string.Join("; ", b.Words)}");
        s.Append($"\n{L10n.Tr("procedures.text.steps")}:").Append(Numbered(b));
        if (b.AskBefore.Length > 0) s.Append($"\n{L10n.Tr("procedures.text.ask")}: {b.AskBefore}");
        if (b.WorkedWhen.Length > 0) s.Append($"\n{L10n.Tr("procedures.text.check")}: {b.WorkedWhen}");
        return s.ToString();
    }
    public static string Numbered(ProcedureBody b) => string.Concat(b.Steps.Select((s, i) => $"\n{i + 1}. {s}"));

    [GeneratedRegex(@"^[\s*#]*(?:(?<name>nazwa|name)|(?<words>wywolanie|slowa|words|called\s+by)|(?<steps>kroki|steps)|(?<ask>(?:zapytaj|pytaj)\s+przed|ask\s+(?:first\s+)?before)|(?<check>udalo\s+sie\s*,?\s+gdy|gotowe\s*,?\s+gdy|(?:it\s+)?worked\s+when|done\s+when))[\s*]*:[\s*]*", FlatText.Plain)] private static partial Regex Heading();
    [GeneratedRegex(@"^\s*(?:\d{1,2}[.)]|[-•*–])\s+")] private static partial Regex Number();

    /// <summary>With its headings in either language. Null: there is no name or no step.</summary>
    public static ProcedureBody? Read(string text)
    {
        string name = "", ask = "", check = "", at = "";
        List<string> words = [], steps = [];
        foreach (var line in FlatText.Whole(text).ReplaceLineEndings("\n").Split('\n'))
        {
            var rest = line;
            if (Heading().Match(FlatText.Of(line)) is { Success: true } h)
            {
                at = new[] { "name", "words", "steps", "ask", "check" }.First(g => h.Groups[g].Success);
                rest = line[h.Length..];
            }
            if (string.IsNullOrWhiteSpace(rest)) continue;
            switch (at)
            {
                case "name": name = (name + " " + rest).Trim(); break;
                case "words": words.AddRange(rest.Split(';')); break;
                case "steps": steps.Add(Number().Replace(rest, "")); break;
                case "ask": ask = (ask + " " + rest).Trim(); break;
                case "check": check = (check + " " + rest).Trim(); break;
            }
        }
        var body = Clean(new ProcedureBody { Name = name, Words = words, Steps = steps, AskBefore = ask, WorkedWhen = check });
        return body.Name.Length == 0 || body.Steps.Count == 0 ? null : body;
    }

    // ---- As the user says it

    [GeneratedRegex(@"[""„”“«][^""„”“»]*[""”“»]")] private static partial Regex Quoted();
    private const string Then = @"(?:potem|nastepnie|na\s+koncu|na\s+koniec|w\s+koncu|wreszcie|then|after\s+that|finally|lastly)";
    [GeneratedRegex(@"\s*[\r\n]+\s*(?:(?:\d{1,2}[.)]|[-•*–])\s+)?|\s*;\s*|(?:\s*[,.]\s*|\s+)(?:(?:a|i|oraz|and)\s+)?" + Then + @"(?![\p{L}])\s*,?\s*|\s*[,.]\s*(?:pozniej|next)\s*,?\s+|(?<!\b(?:np|itp|itd|nr|ul|dr|e\.g|i\.e|m\.in|\d))\.\s+(?=\S)", FlatText.Plain)] private static partial Regex Breaks();
    [GeneratedRegex(@"^\s*(?:(?:\d{1,2}[.)]|[-•*–])\s+)?(?:(?:najpierw|po\s+pierwsze|first(?:\s+of\s+all)?)(?![\p{L}])\s*,?\s*)?", FlatText.Plain)] private static partial Regex Start();
    [GeneratedRegex(@"^(?:(?:zawsze|always)\s+)?(?:(?:zapytaj|pytaj|spytaj)(?:\s+mnie)?\s+(?:zawsze\s+)?(?:przed\s*:?\s+|(?=zanim\s))|ask(?:\s+me)?\s+(?:first\s+)?before\s*:?\s+)", FlatText.Plain)] private static partial Regex Asks();
    [GeneratedRegex(@"^(?:udalo\s+sie|gotowe|zrobione|skonczone|(?:it\s+)?worked|it\s+is\s+done|it's\s+done|done)\s*,?\s*(?:gdy|kiedy|jesli|when|if|once)\s*:?\s+", FlatText.Plain)] private static partial Regex Checks();
    [GeneratedRegex(@"^(?:wywolanie|slowa|words)\s*:\s*", FlatText.Plain)] private static partial Regex Calls();

    /// <summary>"Najpierw otwórz Excela, potem wpisz kwotę. Zapytaj przed wysłaniem."</summary>
    public static ProcedureBody Dictated(string name, string said)
    {
        said = FlatText.Whole(said);
        if (said.Split('\n').Skip(1).Any(l => Heading().IsMatch(FlatText.Of(l))) && Read($"Name: {name}\nSteps: {said}") is { } written) return written;
        string ask = "", check = "";
        List<string> words = [], steps = [];
        foreach (var piece in Pieces(said))
        {
            var flat = FlatText.Of(piece);
            if (Asks().Match(flat) is { Success: true } a) ask = Joined(ask, piece[a.Length..]);
            else if (Checks().Match(flat) is { Success: true } c) check = Joined(check, piece[c.Length..]);
            else if (Calls().Match(flat) is { Success: true } w) words.Add(piece[w.Length..]);
            else steps.Add(piece);
        }
        return Clean(new ProcedureBody { Name = name, Words = words, Steps = steps, AskBefore = ask, WorkedWhen = check });
    }
    private static string Joined(string a, string b) => a.Length == 0 ? b : a + ", " + b;
    /// <summary>What stands in quotes stays whole: it is the text of something.</summary>
    public static List<string> Pieces(string said)
    {
        var flat = FlatText.Of(said);
        int from = Start().Match(flat).Length;
        var quotes = Quoted().Matches(said);
        var pieces = new List<string>();
        foreach (Match b in Breaks().Matches(flat))
        {
            if (b.Index < from || quotes.Any(q => b.Index > q.Index && b.Index < q.Index + q.Length - 1)) continue;
            pieces.Add(said[from..b.Index]);
            from = b.Index + b.Length;
        }
        pieces.Add(said[from..]);
        return [.. pieces.Select(p => p.Trim()).Where(p => p.Any(char.IsLetterOrDigit))];
    }

    /// <summary>In words that aren't the user's, what stands in quotes may have been typed or read on the screen: it stays only when the user said it.</summary>
    public static ProcedureBody WithoutForeignQuotes(ProcedureBody b, string said)
    {
        var heard = " " + Fold(said) + " ";
        string Own(string text) => Quoted().Replace(text, q => Fold(q.Value) is var inside && (inside.Length == 0 || heard.Contains(" " + inside + " ", StringComparison.Ordinal)) ? q.Value : "“…”");
        return b with { Name = Own(b.Name), Words = [.. b.Words.Select(Own)], Steps = [.. b.Steps.Select(Own)], AskBefore = Own(b.AskBefore), WorkedWhen = Own(b.WorkedWhen) };
    }

    // ---- What may be kept

    /// <summary>Why it can't be saved, in the user's language, whatever the other procedures are. Null: it can.</summary>
    /// <param name="isTaken">The words already mean something else.</param>
    public static string? Problem(ProcedureBody b, Func<string, bool> isTaken)
    {
        if (b.Name.Length is 0 or > LongestName || !b.Name.Any(char.IsLetter) || b.Name.IndexOfAny(['{', '}']) >= 0) return L10n.Format("procedures.wrong.name", LongestName);
        if (b.Steps.Count is 0 or > MostSteps || b.Steps.Append(b.AskBefore).Append(b.WorkedWhen).Any(s => s.Length > LongestStep)) return L10n.Format("procedures.wrong.steps", MostSteps, LongestStep);
        if (b.Texts.Any(ConversationMemory.HoldsSecret)) return L10n.Tr("procedures.wrong.secret");
        if (b.Blanks.Count > MostBlanks || b.Texts.Any(t => Blank().Replace(t, "").IndexOfAny(['{', '}']) >= 0)) return L10n.Format("procedures.wrong.blanks", MostBlanks);
        if (b.Words.Count > MostWords) return L10n.Format("procedures.wrong.many_words", MostWords);
        foreach (var w in b.Words) if (ProblemOf(w, isTaken) is { } why) return why;
        return null;
    }
    public static string? ProblemOf(string words, Func<string, bool> isTaken)
    {
        // One word is said too easily, and two blanks side by side can't be told apart.
        if (words.Length > LongestWords || Tokens(Blank().Replace(words, " ")).Count < 2 || Blank().Count(words) > BlanksAPhrase || Tight().IsMatch(words) || Blank().IsMatch(words) && Tokens(Blank().Replace(words, " ")).All(w => w.Length < 4 || Plainest.Contains(w))) return L10n.Format("procedures.wrong.words", words, LongestWords);
        return new[] { "Notepad", "onet.pl", "" }.Any(value => isTaken(Blank().Replace(words, value))) ? L10n.Format("procedures.wrong.taken", words) : null;
    }
    /// <summary>With nothing but these before a blank it would take every other sentence: "napisz do {osoba}", "zrób mi {co}".</summary>
    private static readonly HashSet<string> Plainest = ["zrob", "napisz", "wyslij", "odpisz", "powiedz", "zapytaj", "otworz", "pokaz", "znajdz", "poszukaj", "sprawdz", "uruchom", "wlacz", "wylacz", "zamknij", "dodaj", "usun", "zapisz", "wpisz", "daj", "przez",
        "write", "send", "tell", "open", "show", "find", "look", "check", "make", "close", "start", "delete", "remove", "save", "type", "give", "please", "with", "from", "about", "prosze"];
    [GeneratedRegex(@"^\W*\{|\}\W*\{|\w\{|\}\w")] private static partial Regex Tight();
}
