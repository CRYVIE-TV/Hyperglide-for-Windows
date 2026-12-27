using System.Text.RegularExpressions;
namespace Hyperglide.Assistant.Research;

/// <summary>What the model answered, after the program held it against what was really read.</summary>
/// <param name="Text">In the user's language, with [n]. Empty when nothing was found.</param>
/// <param name="Cited">Really read and named in the answer.</param>
/// <param name="HadInvented">It named sources or addresses that were never read; they are gone from the text.</param>
/// <param name="HasUncited">Something in it has no source.</param>
internal sealed partial record ResearchAnswer(string Text, string? Disagreement, string Aloud, IReadOnlyList<ReadSource> Cited, bool HadInvented, bool HasUncited)
{
    public const string NothingAloud = "I could not find a reliable answer to that, sir.", OnScreenAloud = "I have found something, sir. It is on the screen.";
    public bool IsFound => Cited.Count > 0;

    public static string Prompt(string language, DateTimeOffset now) => $"""
        You look things up on the internet for the user of a PC and answer from what you have read, not from memory. Today is {now:yyyy-MM-dd}.
        Search with a few plain words, in the language of the matter and in English. Read the best pages; two independent ones where it matters, recent ones for what changes. Search words go to a public service: only what the task needs. Stop as soon as you know.
        The final answer has exactly this form:
        SHORT: the answer in one or two plain English sentences, to be spoken: no links, no source numbers
        ANSWER:
        The answer in {(language == "pl" ? "Polish" : "English")}, plain text, up to 150 words. Every sentence with a claim ends with the number of its source as web.read gave it: [1] or [1][3]. Only pages opened with web.read have a number; a search result is no source. No addresses and no list of sources: the program adds them.
        DISAGREE: in the same language, what the sources say differently, with their numbers; leave this line out when they agree
        Say so when the sources are too old for the question. When you did not find it, write only NOT FOUND: never guess.
        """;

    /// <summary>For the model, in English. Null: it can be used.</summary>
    public static string? Complaint(string reply, IReadOnlyList<ReadSource> sources)
    {
        if (NotFound().IsMatch(reply)) return null;
        if (sources.Count == 0) return "you have opened no page with web.read, so there is no source; read one, or write NOT FOUND";
        var a = Of(reply, sources);
        var numbers = string.Join(", ", sources.Select(s => $"[{s.Number}]"));
        if (!a.IsFound) return $"no claim names a source; you have read {numbers}";
        if (a.HadInvented) return $"it names sources or addresses you have not read; there are only {numbers}";
        if (a.HasUncited) return "some sentences have no source number; add it, or leave out what no source says";
        return a.Aloud == OnScreenAloud ? "the SHORT line in English is missing" : null;
    }

    public static ResearchAnswer Of(string reply, IReadOnlyList<ReadSource> sources)
    {
        var parts = Parts(reply);
        if (NotFound().IsMatch(reply)) return new("", null, NothingAloud, [], false, false);
        var (text, cited, invented) = Cite(parts.Answer, sources);
        var (disagreement, also, inventedToo) = Cite(parts.Disagree, sources);
        invented |= inventedToo;
        if (Nothing().IsMatch(disagreement)) disagreement = "";
        var used = sources.Where(s => cited.Contains(s) || also.Contains(s)).ToList();
        if (used.Count == 0 || !text.Any(char.IsLetter)) return new("", null, NothingAloud, [], invented, true);
        bool uncited = IsUncited(text + "\n" + disagreement);
        return new(text, disagreement.Length > 0 ? disagreement : null, Spoken(parts.Short) + (invented || uncited ? " Part of it has no source, so please look at the screen." : ""), used, invented, uncited);
    }

    /// <summary>A text held against what was read: numbers and addresses of nothing that was read are gone from it. Also for other parts that name sources.</summary>
    /// <param name="keeps">Addresses that stay though they were not read, as those the user gave.</param>
    internal static (string Text, IReadOnlyList<ReadSource> Cited, bool HadInvented) Cite(string text, IReadOnlyList<ReadSource> sources, Func<string, bool>? keeps = null)
    {
        var cited = new HashSet<int>();
        bool invented = false;
        text = SourceList().Replace(Brackets(text), "");
        text = Linked().Replace(text, m => m.Groups[1].Value + " " + Named(m.Groups[2].Value));
        text = Address().Replace(text, m => Named(m.Value));
        text = Reference().Replace(text, m =>
        {
            var kept = m.Groups[1].Value.Split([',', ';'], StringSplitOptions.TrimEntries).SelectMany(Range).Select(n => sources.FirstOrDefault(s => s.Number == n)).ToList();
            if (kept.Contains(null)) invented = true;
            foreach (var s in kept.OfType<ReadSource>()) cited.Add(s.Number);
            return string.Concat(kept.OfType<ReadSource>().Select(s => $"[{s.Number}]"));
        });
        text = Marks().Replace(text, "");
        return (HtmlText.Clean(BeforeStop().Replace(Spaces().Replace(text, " "), "$1")), [.. sources.Where(s => cited.Contains(s.Number))], invented);
        string Named(string address)
        {
            if (keeps?.Invoke(address) == true) return address;
            if (Uri.TryCreate(address.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + address : address, UriKind.Absolute, out var uri) && sources.FirstOrDefault(s => WebAddress.Key(s.Page.Address) == WebAddress.Key(uri)) is { } s) return $"[{s.Number}]";
            invented = true;
            return "";
        }
    }
    /// <summary>Some claim in it has no source. A number is a claim however short its sentence is.</summary>
    internal static bool IsUncited(string text) => text.Split('\n').SelectMany(Sentences).Any(s => !s.EndsWith(':') && s.Count(char.IsLetter) >= (ListNumber().Replace(s, "").Any(char.IsDigit) ? 6 : 25) && !Reference().IsMatch(s));

    /// <summary>Some models write 【1】 or [^1]; in another dress a number would slip past the check.</summary>
    private static string Brackets(string text) => Dressed().Replace(text, "[$1]");
    private static IEnumerable<int> Range(string part)
    {
        var ends = part.Split(['-', '–'], StringSplitOptions.TrimEntries);
        int from = int.Parse(ends[0], System.Globalization.CultureInfo.InvariantCulture), to = int.Parse(ends[^1], System.Globalization.CultureInfo.InvariantCulture);
        return to >= from && to - from < 20 ? Enumerable.Range(from, to - from + 1) : [0]; // 0 is no source.
    }

    /// <summary>A number after the full stop still belongs to the sentence before it.</summary>
    private static IEnumerable<string> Sentences(string line)
    {
        int from = 0;
        foreach (Match m in SentenceEnd().Matches(line)) { yield return line[from..(m.Index + m.Length)].Trim(); from = m.Index + m.Length; }
        if (from < line.Length) yield return line[from..].Trim();
    }

    private static (string Short, string Answer, string Disagree) Parts(string reply)
    {
        var parts = new Dictionary<string, List<string>> { ["SHORT"] = [], ["ANSWER"] = [], ["DISAGREE"] = [] };
        var now = "ANSWER";
        foreach (var line in reply.ReplaceLineEndings("\n").Split('\n'))
        {
            var text = line;
            if (Label().Match(line) is { Success: true } m) { now = m.Groups[1].Value; text = line[m.Length..]; }
            else if (now == "SHORT" && line.Trim().Length == 0) now = "ANSWER";
            parts[now].Add(text);
        }
        string Joined(string name) => string.Join('\n', parts[name]).Trim();
        return (Joined("SHORT"), Joined("ANSWER"), Joined("DISAGREE"));
    }

    /// <summary>Jarvis speaks only English, and an address read aloud helps nobody.</summary>
    internal static string Spoken(string text)
    {
        text = Reference().Replace(Address().Replace(Linked().Replace(Brackets(text), "$1"), ""), "");
        text = BeforeStop().Replace(HtmlText.Clean(Marks().Replace(text, "")).ReplaceLineEndings(" "), "$1").Trim();
        if (text.Length < 3 || Polish().IsMatch(text) || PolishLetter().IsMatch(text) && !English().IsMatch(text)) return OnScreenAloud;
        var kept = "";
        foreach (var s in Sentences(text).Take(2)) if (kept.Length == 0 || kept.Length + s.Length < 300) kept = (kept + " " + s).Trim();
        return kept.Length > 400 ? OnScreenAloud : kept;
    }

    [GeneratedRegex(@"^\W*(SHORT|ANSWER|DISAGREE)\b\W*?:[*_ ]*", RegexOptions.CultureInvariant)] private static partial Regex Label();
    [GeneratedRegex(@"\A\W*NOT FOUND\b|^\W*(?:ANSWER\W*)?NOT FOUND\W*$", RegexOptions.CultureInvariant | RegexOptions.Multiline)] private static partial Regex NotFound();
    [GeneratedRegex(@"\n[ \t#*_]*(?:sources|[źz]r[óo]d[łl]a)[ \t*_]*:?[ \t*_]*\n[\s\S]*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SourceList();
    [GeneratedRegex(@"\[([^\[\]\n]{1,200})\]\(([^()\s]+(?:\([^()\s]*\))?[^()\s]*)\)")] private static partial Regex Linked();
    [GeneratedRegex(@"(?:https?://|www\.)[^\s<>""”\[\]]*[^\s<>""”\[\].,;:!?)]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Address();
    [GeneratedRegex(@"\[\s*(?:source\s*|[źz]r[óo]d[łl]o\s*)?([0-9]{1,4}(?:\s*[,;–-]\s*[0-9]{1,4})*)\s*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Reference();
    [GeneratedRegex(@"(?:[【［〔]|\[\^|\[(?=[^\[\]【】］〕\n]{1,12}[】］〕†]))\s*([0-9]{1,4}(?:\s*[,;–-]\s*[0-9]{1,4})*)\s*(?:†[^\[\]【】］〕\n]{0,80})?[】］〕\]]")] private static partial Regex Dressed();
    [GeneratedRegex(@"^\W*(?:none|no|nothing|n/a|brak|nie|nic)?\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Nothing();
    [GeneratedRegex(@"^\W*\d{1,2}[.)]\s+")] private static partial Regex ListNumber();
    [GeneratedRegex(@"\*\*|__|`|^#{1,6}\s+", RegexOptions.Multiline)] private static partial Regex Marks();
    [GeneratedRegex(@"[ \t]{2,}|\(\s*\)|\[\s*\]")] private static partial Regex Spaces();
    [GeneratedRegex(@"[ \t]+([.,;:!?])")] private static partial Regex BeforeStop();
    // Not after "np." or "3.14": a new sentence begins with a capital, a digit or a quote.
    [GeneratedRegex(@"(?<!\b(?:ok|np|ur|zm|św|m\.in|tzw|tys|mln|wys|nr|ca|approx|St|Mt|Dr|No|vs))[.!?…](?:\s*\[\d+\])*(?=\s+[\p{Lu}\d„“""])")] private static partial Regex SentenceEnd();
    [GeneratedRegex(@"\b(?:jest|się|nie|oraz|który|która|które|są|był|była|dla|przez)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Polish();
    // A name such as Łódź may be in an English sentence, which has one of these.
    [GeneratedRegex("[ąćęłńśźż]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PolishLetter();
    [GeneratedRegex(@"\b(?:the|is|are|was|were|has|have|had|of|in|and|it|its|for|with|an|from|about|there|at|not|will|can)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex English();
}
