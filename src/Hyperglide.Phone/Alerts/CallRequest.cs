using System.Globalization;
using System.Text.RegularExpressions;
namespace Hyperglide.Phone;

public enum CallWhen { Now, Later, WhenDone }

/// <summary>"Call me", "zadzwoń do mnie za 20 minut", "…i zadzwoń, gdy skończysz". Only whole, plain forms: anything else is the assistant's to read.</summary>
/// <param name="Rest">The task that is left without the words about the call.</param>
public sealed partial record CallRequest(CallWhen When, TimeSpan After, string Rest)
{
    private const string Call = @"(?:zadzwo[nń](?:\s+do\s+mnie)?|(?:call|ring|phone)\s+me)", Me = @"(?:zadzwo[nń]\s+do\s+mnie|(?:call|ring|phone)\s+me)";
    private const string Polite = @"(?:(?:hej\s+)?jarvis\s*,?\s*)?(?:prosz[eę]\s*,?\s*|please\s*,?\s*)?", End = @"\s*(?:,?\s*(?:prosz[eę]|please|sir))?\s*[.!]*\s*$";
    private const string Done = @"(?:gdy|kiedy|jak(?:\s+tylko)?|when|once|as\s+soon\s+as)\s+(?:ju[zż]\s+)?(?:(?:to|z\s+tym|zadanie)\s+)?(?:sko[nń]czysz|zrobisz|b[eę]dzie\s+gotowe|si[eę]\s+sko[nń]czy|b[eę]dziesz\s+gotowy|you\s*(?:'|’)?\s*(?:a?re)\s+(?:done|finished)|you\s+finish|it\s*(?:'|’)?\s*i?s\s+(?:done|finished|ready))(?:\s+(?:to|zadanie|it))?";
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex("^" + Polite + Me + OnPhone + End, Loose)] private static partial Regex Now();
    private const string OnPhone = @"(?:\s+(?:teraz|zaraz|od\s+razu|na\s+(?:m[oó]j\s+)?(?:telefon|numer|linphone|linphone.?a)|na\s+(?:moj[aą]\s+)?kom[oó]rk[eę]|now|back|right\s+now|on\s+(?:my\s+)?(?:phone|linphone)))*";
    /// <summary>"Możesz do mnie zadzwonić?", "zadzwoń na mój telefon", "give me a call".</summary>
    [GeneratedRegex("^" + Polite + @"(?:(?:czy\s+)?(?:mo[zż]esz|m[oó]g[lł](?:by[sś]|aby[sś]))\s+(?:prosz[eę]\s+)?(?:(?:do\s+mnie\s+)?(?:za|od|prze)?dzwoni[cć](?:\s+do\s+mnie)?)|(?:chc[eę]|chcia[lł](?:bym|abym)),?\s+(?:[zż]eby[sś]|aby[sś])\s+do\s+mnie\s+zadzwoni[lł]a?|(?:prze|od)dzwo[nń]\s+do\s+mnie|zadzwo[nń]\s+na\s+(?:m[oó]j\s+(?:telefon|numer)|moj[aą]\s+kom[oó]rk[eę])|(?:can|could|would)\s+you\s+(?:please\s+)?(?:(?:call|ring|phone)\s+me|give\s+me\s+a\s+(?:call|ring))|give\s+me\s+a\s+(?:call|ring)|(?:call|ring)\s+my\s+(?:phone|mobile))" + OnPhone + @"\s*\??" + End, Loose)] private static partial Regex Asked();
    [GeneratedRegex("^" + Polite + @"(?:zadzwo[nń]$|zadzwo[nń][.!])", Loose)] private static partial Regex Alone();
    [GeneratedRegex("^" + Polite + Call + @"\s+(?:za|in)\s+(?<time>.+?)" + End, Loose)] private static partial Regex Later();
    [GeneratedRegex("^" + Polite + @"(?:za|in)\s+(?<time>[^,]+?),?\s+" + Me + End, Loose)] private static partial Regex LaterFirst();
    [GeneratedRegex(@"[\s,.;]*(?:\b(?:i|a\s+potem|potem|and|then|and\s+then)\s+)?" + Call + @"\s*,?\s*" + Done + End, Loose)] private static partial Regex WhenDone();
    [GeneratedRegex(@"(?:^|[\s,.;]+)(?:(?:i|a|and)\s+)?" + Done + @"\s*,?\s*(?:to\s+)?" + Call + End, Loose)] private static partial Regex WhenDoneFirst();
    [GeneratedRegex(@"^(?:(?<half>p[oó][lł]|half\s+an)|(?<n>\d{1,3}|[\p{L} ]+?))?\s*(?<unit>minut\w*|minute\w*|min|kwadrans|godzin\w*|hours?)$", Loose)] private static partial Regex Time();

    public static CallRequest? Of(string text)
    {
        text = text.Trim();
        if (text.Length > 2000) return null;
        if (Now().IsMatch(text) || Asked().IsMatch(text) || Alone().IsMatch(text)) return new(CallWhen.Now, default, "");
        foreach (var form in new[] { Later(), LaterFirst() })
            if (form.Match(text) is { Success: true } later && Span(later.Groups["time"].Value) is { } span) return new(CallWhen.Later, span, "");
        foreach (var form in new[] { WhenDone(), WhenDoneFirst() })
            if (form.Match(text) is { Success: true } done)
            {
                var rest = Regex.Replace(text[..done.Index].Trim(' ', ',', '.', ';'), "^" + Polite + "$", "", Loose);
                return new(CallWhen.WhenDone, default, rest);
            }
        return null;
    }

    private static readonly Dictionary<string, int> Numbers = new()
    {
        ["jedna"] = 1, ["jedną"] = 1, ["jeden"] = 1, ["one"] = 1, ["a"] = 1, ["an"] = 1, ["dwie"] = 2, ["dwa"] = 2, ["two"] = 2, ["trzy"] = 3, ["three"] = 3, ["cztery"] = 4, ["four"] = 4, ["pięć"] = 5, ["five"] = 5,
        ["sześć"] = 6, ["six"] = 6, ["siedem"] = 7, ["seven"] = 7, ["osiem"] = 8, ["eight"] = 8, ["dziewięć"] = 9, ["nine"] = 9, ["dziesięć"] = 10, ["ten"] = 10, ["piętnaście"] = 15, ["fifteen"] = 15,
        ["dwadzieścia"] = 20, ["twenty"] = 20, ["trzydzieści"] = 30, ["thirty"] = 30, ["czterdzieści"] = 40, ["forty"] = 40, ["pięćdziesiąt"] = 50, ["fifty"] = 50,
    };

    internal static TimeSpan? Span(string words)
    {
        if (Time().Match(words.Trim().ToLowerInvariant()) is not { Success: true } m) return null;
        double number = 1;
        if (m.Groups["half"].Success) number = 0.5;
        else if (m.Groups["n"].Value.Trim() is { Length: > 0 } said)
        {
            if (!double.TryParse(said, NumberStyles.None, CultureInfo.InvariantCulture, out number))
            {
                number = 0;
                foreach (var word in said.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (Numbers.TryGetValue(word, out int value)) number += value; else return null;
            }
        }
        var unit = m.Groups["unit"].Value;
        double minutes = number * (unit == "kwadrans" ? 15 : unit.StartsWith('g') || unit.StartsWith('h') ? 60 : 1);
        return minutes is >= 0.5 and <= 24 * 60 ? TimeSpan.FromMinutes(minutes) : null;
    }
}
