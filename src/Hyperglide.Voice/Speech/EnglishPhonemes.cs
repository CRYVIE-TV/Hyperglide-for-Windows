using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace Hyperglide.Voice;

/// <summary>British pronunciation in the voice's own signs. Its word list lacks most inflected words, numbers and names, and the
/// library leaves out what it lacks, so every word is worked out here: word list, endings, compounds, abbreviations, then letter by
/// letter by Polish rules, as an unknown word is most often a Polish name.</summary>
internal sealed partial class EnglishPhonemes
{
    private static readonly Dictionary<string, string> Own = new()
    {
        ["i"] = "ˌI", ["a"] = "ə", ["to"] = "tə", ["ok"] = "ˌQkˈA", ["okay"] = "ˌQkˈA", ["microsoft"] = "mˈIkɹəsˌɒft", ["spotify"] = "spˈɒtɪfˌI",
        ["github"] = "ɡˈɪthʌb", ["wifi"] = "wˈIfI", ["wi-fi"] = "wˈIfI", ["hyperglide"] = "hˈIpəɡlˌId", ["jarvis"] = "ʤˈɑːvɪs", ["claude"] = "klˈɔːd",
        ["codex"] = "kˈQdɛks", ["obs"] = "ˌQbˌiːˈɛs", ["powerpoint"] = "pˈWəpYnt", ["whatsapp"] = "wˈɒtsap", ["gmail"] = "ʤˈiːmAl",
    };
    private static readonly Dictionary<char, string> Letters = new()
    {
        ['a'] = "ˈA", ['b'] = "bˈiː", ['c'] = "sˈiː", ['d'] = "dˈiː", ['e'] = "ˈiː", ['f'] = "ˈɛf", ['g'] = "ʤˈiː", ['h'] = "ˈAʧ", ['i'] = "ˈI", ['j'] = "ʤˈA",
        ['k'] = "kˈA", ['l'] = "ˈɛl", ['m'] = "ˈɛm", ['n'] = "ˈɛn", ['o'] = "ˈQ", ['p'] = "pˈiː", ['q'] = "kjˈuː", ['r'] = "ˈɑː", ['s'] = "ˈɛs", ['t'] = "tˈiː",
        ['u'] = "jˈuː", ['v'] = "vˈiː", ['w'] = "dˈʌbᵊljuː", ['x'] = "ˈɛks", ['y'] = "wˈI", ['z'] = "zˈɛd",
    };
    // Longest first. A vowel sign starts a syllable.
    private static readonly (string Written, string Said)[] Polish =
    [
        ("dzi", "ʤ"), ("dź", "ʤ"), ("dż", "ʤ"), ("dz", "dz"), ("sz", "ʃ"), ("cz", "ʧ"), ("rz", "ʒ"), ("ch", "h"), ("ph", "f"), ("ck", "k"), ("qu", "kw"), ("oo", "uː"), ("ee", "iː"),
        ("ą", "ɒn"), ("ę", "ɛn"), ("ó", "uː"), ("ł", "w"), ("ń", "n"), ("ś", "ʃ"), ("ć", "ʧ"), ("ź", "ʒ"), ("ż", "ʒ"), ("a", "a"), ("b", "b"), ("c", "ts"), ("d", "d"), ("e", "ɛ"),
        ("f", "f"), ("g", "ɡ"), ("h", "h"), ("i", "iː"), ("j", "j"), ("k", "k"), ("l", "l"), ("m", "m"), ("n", "n"), ("o", "ɒ"), ("p", "p"), ("q", "k"), ("r", "ɹ"), ("s", "s"),
        ("t", "t"), ("u", "uː"), ("v", "v"), ("w", "v"), ("x", "ks"), ("y", "ɪ"), ("z", "z"),
    ];
    private const string Vowels = "aɑɐɒæɔəɛɜiɪuʊʌAIOQWYᵊ", PolishVowels = "aeiouyąęó";
    private readonly Dictionary<string, string> words;

    public EnglishPhonemes(string lexicon) : this(File.ReadLines(lexicon)) { }
    /// <param name="lexicon">Lines of a word and its signs, with spaces between them. The first of equal words counts.</param>
    internal EnglishPhonemes(IEnumerable<string> lexicon)
    {
        words = new(200_000);
        foreach (var line in lexicon)
            if (line.IndexOf(' ') is > 0 and var at) words.TryAdd(line[..at], line[at..].Replace(" ", ""));
        foreach (var (word, said) in Own) words[word] = said;
    }

    public string Of(string text)
    {
        var said = new StringBuilder();
        var tokens = Token().Matches(EnglishNumbers.Spell(text)).Select(m => m.Value).ToList();
        var sounds = tokens.ConvertAll(t => char.IsLetter(t[0]) ? Word(t) : "");
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (!char.IsLetter(token[0]))
            {
                if (said.Length > 0 && said[^1] == ' ') said.Length--;
                said.Append(token[0]).Append(' ');
                continue;
            }
            var word = sounds[i];
            var next = i + 1 < tokens.Count ? sounds[i + 1].TrimStart('ˈ', 'ˌ') : "";
            bool vowel = next.Length > 0 && Vowels.Contains(next[0]);
            if (vowel && token.Equals("the", StringComparison.OrdinalIgnoreCase)) word = "ði";
            if (token.Equals("to", StringComparison.OrdinalIgnoreCase)) word = vowel ? "tʊ" : next.Length == 0 ? "tuː" : "tə";
            said.Append(word).Append(' ');
        }
        return said.ToString().TrimEnd();
    }

    private string Word(string written)
    {
        written = written.Replace('’', '\'').Trim('\'');
        var word = written.ToLowerInvariant();
        bool capitals = written.Length is > 1 and <= 5 && written.All(char.IsUpper);
        if (capitals && (written.Length <= 3 || !words.ContainsKey(word)) && !Own.ContainsKey(word) && word.All(Letters.ContainsKey)) return string.Concat(word.Select(c => Letters[c]));
        if (Known(word) is { } known) return known;
        var parts = Hump().Split(written);
        if (parts.Length > 1) return string.Concat(parts.Select(Word));
        for (int cut = word.Length - 3; cut >= 3; cut--)
            if (words.TryGetValue(word[..cut], out var first) && Known(word[cut..]) is { } second) return first + second.Replace('ˈ', 'ˌ');
        if (word.Length <= 5 && word.All(Letters.ContainsKey) && !word.Any(PolishVowels.Contains)) return string.Concat(word.Select(c => Letters[c]));
        return ByLetter(word);
    }

    /// <summary>From the word list, also with an ending the list leaves out.</summary>
    private string? Known(string word)
    {
        if (words.TryGetValue(word, out var said)) return said;
        if (word.EndsWith("'s") && Known(word[..^2]) is { } owner) return owner + S(owner);
        if (word.EndsWith('s') && !word.EndsWith("ss") && Stem(word, "s", "es") is { } many) return many + S(many);
        if (word.EndsWith("ed") && Stem(word, "ed", "d") is { } past) return past + (past[^1] is 't' or 'd' ? "ɪd" : "pkfθsʃʧ".Contains(past[^1]) ? "t" : "d");
        if (word.EndsWith("ing") && Stem(word, "ing") is { } going) return going + (word[..^3].EndsWith('r') && Vowels.Contains(going.TrimEnd('ː')[^1]) ? "ɹɪŋ" : "ɪŋ");
        if (word.EndsWith("ly") && Stem(word, "ly") is { } manner) return manner + "li";
        return null;
    }
    private static string S(string said) => "szʃʒʧʤ".Contains(said[^1]) ? "ɪz" : "ptkfθ".Contains(said[^1]) ? "s" : "z";

    private string? Stem(string word, params string[] endings)
    {
        foreach (var ending in endings)
        {
            var stem = word[..^ending.Length];
            if (stem.Length < 2) continue;
            if (words.TryGetValue(stem, out var said)) return said;
            if (stem.EndsWith("i") && words.TryGetValue(stem[..^1] + "y", out said)) return said;
            if (stem.EndsWith("ie") && words.TryGetValue(stem[..^2] + "y", out said)) return said;
            if (ending == "ing" && words.TryGetValue(stem + "e", out said)) return said;
            if (stem.Length > 3 && stem[^1] == stem[^2] && words.TryGetValue(stem[..^1], out said)) return said;
        }
        return null;
    }

    private static string ByLetter(string word)
    {
        List<string> said = [];
        for (int i = 0; i < word.Length;)
        {
            var rest = word.AsSpan(i);
            // "ni", "si", "ci", "zi" before a vowel are one soft sound.
            if (rest.Length > 2 && (rest[0] is 'n' or 's' or 'c' or 'z') && rest[1] == 'i' && PolishVowels.Contains(rest[2]))
            {
                said.Add(rest[0] switch { 'n' => "nj", 's' => "ʃ", 'c' => "ʧ", _ => "ʒ" });
                i += 2;
                continue;
            }
            int step = 1;
            foreach (var (written, sound) in Polish)
                if (rest.StartsWith(written)) { said.Add(sound); step = written.Length; break; }
            i += step;
        }
        // Polish stresses the last syllable but one.
        var syllables = Enumerable.Range(0, said.Count).Where(i => Vowels.Contains(said[i][0])).ToList();
        if (syllables.Count > 0) { int at = syllables[Math.Max(0, syllables.Count - 2)]; said[at] = "ˈ" + said[at]; }
        return string.Concat(said);
    }

    [GeneratedRegex(@"\p{L}[\p{L}'’]*|[.,!?;:—…]")] private static partial Regex Token();
    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")] private static partial Regex Hump();
}

/// <summary>Numbers, times and signs in words.</summary>
internal static partial class EnglishNumbers
{
    private static readonly string[] Small = "zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen".Split(' ');
    private static readonly string[] Tens = ", , twenty thirty forty fifty sixty seventy eighty ninety".Split(' ');

    public static string Spell(string text)
    {
        text = Time().Replace(text, m =>
        {
            int hour = int.Parse(m.Groups[1].Value), minute = int.Parse(m.Groups[2].Value);
            return Words(hour) + (minute == 0 ? hour is > 0 and < 13 ? " o'clock" : " hundred" : minute < 10 ? " oh " + Words(minute) : " " + Words(minute));
        });
        text = Money().Replace(text, m => $"{m.Groups[2].Value} {m.Groups[1].Value switch { "£" => "pounds", "$" => "dollars", _ => "euros" }}");
        text = Ordinal().Replace(text, m => OrdinalOf(long.Parse(m.Groups[1].Value)));
        text = Number().Replace(text, m =>
        {
            var whole = m.Groups[1].Value;
            var said = whole.Length == 4 && int.Parse(whole) is >= 1100 and < 2100 and var year ? Year(year)
                : long.TryParse(whole.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < 1_000_000_000_000 && !(whole.Length > 1 && whole[0] == '0') ? Words(n)
                : string.Join(' ', whole.Where(char.IsAsciiDigit).Select(c => Small[c - '0']));
            if (m.Groups[2].Success) said = (whole.Length == 4 ? Words(long.Parse(whole)) : said) + " point " + string.Join(' ', m.Groups[2].Value.Select(c => Small[c - '0']));
            return $" {said} ";
        });
        text = InnerDot().Replace(text, " dot ");
        text = text.Replace("%", " percent ").Replace("&", " and ").Replace("+", " plus ").Replace("@", " at ").Replace("=", " equals ").Replace("€", " euros ").Replace("£", " pounds ").Replace("$", " dollars ");
        return Dash().Replace(text, "—");
    }

    private static string Year(int year) => year % 1000 < 10 ? Words(year)
        : Words(year / 100) + (year % 100 == 0 ? " hundred" : year % 100 < 10 ? " oh " + Words(year % 100) : " " + Words(year % 100));

    internal static string Words(long n)
    {
        if (n < 20) return Small[n];
        if (n < 100) return Tens[n / 10] + (n % 10 > 0 ? " " + Small[n % 10] : "");
        if (n < 1000) return Small[n / 100] + " hundred" + (n % 100 > 0 ? " and " + Words(n % 100) : "");
        var (size, name) = n < 1_000_000 ? (1000L, "thousand") : n < 1_000_000_000 ? (1_000_000L, "million") : (1_000_000_000L, "billion");
        return Words(n / size) + " " + name + (n % size > 0 ? (n % size < 100 ? " and " : " ") + Words(n % size) : "");
    }

    private static string OrdinalOf(long n)
    {
        var said = Words(n);
        int at = said.LastIndexOf(' ') + 1;
        var last = said[at..];
        return said[..at] + (last switch
        {
            "one" => "first", "two" => "second", "three" => "third", "five" => "fifth", "eight" => "eighth", "nine" => "ninth", "twelve" => "twelfth",
            _ => last.EndsWith('y') ? last[..^1] + "ieth" : last + "th",
        });
    }

    [GeneratedRegex(@"\b([01]?\d|2[0-3]):([0-5]\d)\b")] private static partial Regex Time();
    [GeneratedRegex(@"([£$€])\s?(\d[\d,]*(?:\.\d+)?)")] private static partial Regex Money();
    [GeneratedRegex(@"\b(\d{1,9})(?:st|nd|rd|th)\b")] private static partial Regex Ordinal();
    [GeneratedRegex(@"(\d{1,3}(?:,\d{3})+|\d+)(?:\.(\d+))?")] private static partial Regex Number();
    [GeneratedRegex(@"(?<=[\p{L}\d])\.(?=[\p{L}\d])")] private static partial Regex InnerDot();
    [GeneratedRegex(@"\s+[-–—]\s+|—")] private static partial Regex Dash();
}
