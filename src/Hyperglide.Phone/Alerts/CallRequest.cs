using System.Globalization;
using System.Text.RegularExpressions;
namespace Hyperglide.Phone;

public enum CallWhen { Now, Later, WhenDone, Never, List, Unclear }

/// <summary>"Call me", "zadzwoń do mnie za 20 minut", "…i zadzwoń, gdy skończysz". Only whole, plain forms: anything else is the assistant's to read.</summary>
/// <param name="Rest">The task that is left without the words about the call.</param>
/// <param name="Named">The task it is to wait for, as the user called it: "…when you're done copying the photos".</param>
public sealed partial record CallRequest(CallWhen When, TimeSpan After, string Rest, string Named = "")
{
    /// <summary>The time of day: of the call that is wanted, or of the planned one that isn't any more.</summary>
    public ClockTime? At { get; init; }
    /// <summary>For Never. 0: no call at all; -1: "the call", whichever that is; else its place in the list.</summary>
    public int Number { get; init; }

    private const string TimeWords = @"(?<at>[^,;!?„“""\r\n]{1,60}?)";
    private const string Ask = @"(?:zadzwo[nń](?:\s+do\s+mnie)?|(?:prze|od)dzwo[nń]\s+do\s+mnie|zadzwonisz(?:\s+do\s+mnie)?|(?:czy\s+)?(?:mo[zż]esz|m[oó]g[lł](?:by[sś]|aby[sś]))\s+(?:do\s+mnie\s+zadzwoni[cć]|zadzwoni[cć](?:\s+do\s+mnie)?)|(?:(?:can|could|will|would)\s+you\s+(?:please\s+)?)?(?:(?:call|ring|phone)\s+me|give\s+me\s+a\s+(?:call|ring)))";
    [GeneratedRegex("^" + Polite + TimeWords + @"\s*,?\s*" + Ask + OnPhone + MayTell + @"\s*\??" + End, Loose)] private static partial Regex AtFirst();
    [GeneratedRegex("^" + Polite + Ask + @"\s+" + TimeWords + @"(?:\s+do\s+mnie)?" + OnPhone + MayTell + @"\s*\??" + End, Loose)] private static partial Regex AtLast();
    [GeneratedRegex("^" + Polite + @"(?:zaplanuj|ustaw|um[oó]w|schedule|plan|set\s+up)\s+(?:(?:mi|a|me\s+a)\s+)?(?:po[lł][aą]czenie|telefon|call)(?:\s+(?:do\s+mnie|ze\s+mn[aą]|to\s+me|with\s+me))?\s+" + TimeWords + End, Loose)] private static partial Regex Plan();
    /// <summary>Words of time that aren't understood in full: the user has to hear that, for nobody would call.</summary>
    [GeneratedRegex(@"^(?:(?:o|at|codziennie|co|every|each|pojutrze|jutro|dzi[sś]|dzisiaj|tomorrow|today|tonight|rano|wieczorem)\b|(?:we?|on|na)\s+(?:poniedz|wtor|[sś]rod|czwart|pi[aą]t|sobot|niedz|mon|tue|wed|thu|fri|sat|sun))", Loose)] private static partial Regex OfTime();
    /// <summary>Someone else is to be called.</summary>
    [GeneratedRegex(@"\bdo\s+(?!mnie\b|(?:pierwsz|drug|trzeci|czwart|pi[aą]t|sz[oó]st|si[oó]dm|[oó]sm|dziewi[aą]t|dziesi[aą]t|jedenast|dwunast)\w*)", Loose)] private static partial Regex Else();

    private const string Planned = @"(?:(?:moje|moich|my|the|te|all|wszystkie|wszystkich)\s+)*(?:(?:(?:zaplanowan\w+|planned|scheduled)\s+)?(?:po[lł][aą]cze(?:nia|[nń])|telefony|rozmowy|calls)|(?:po[lł][aą]czenia|telefony|rozmowy)\s+zaplanowane)";
    [GeneratedRegex("^" + Polite + @"(?:(?:jakie|kt[oó]re|ile)\s+(?:(?:s[aą]|masz|mam|mamy)\s+)?" + Planned + @"(?:\s+(?:s[aą]|masz|mam|mamy|zaplanowane))*|(?:poka[zż]|podaj|wymie[nń]|przeczytaj|wy[sś]wietl|show|list|read|tell)\s+(?:(?:mi|me)\s+)?(?:(?:the\s+)?list[eęa]?\s+(?:of\s+)?)?" + Planned + @"|(?:lista|list)\s+(?:of\s+)?" + Planned + @"|(?:masz|mam|s[aą])\s+(?:jakie[sś]\s+)?" + Planned + @"|(?:kiedy|o\s+kt[oó]rej)\s+(?:(?:masz\s+)?do\s+mnie\s+)?(?:zadzwonisz|zadzwoni[cć])(?:\s+do\s+mnie)?|(?:what|which)\s+calls\s+(?:are|do\s+(?:you|i)\s+have|have\s+you)\s+(?:planned|scheduled)|when\s+(?:will|are)\s+you\s+(?:going\s+to\s+)?call(?:ing)?\s+me)\s*\??" + End, Loose)] private static partial Regex Listed();

    private const string Drop = @"(?:odwo[lł]aj|anuluj|skasuj|usu[nń]|cancel|delete|remove)";
    [GeneratedRegex("^" + Polite + Drop + @"\s+(?:wszystkie|all)\s+" + Planned + End, Loose)] private static partial Regex DropAll();
    [GeneratedRegex("^" + Polite + "(?:" + Drop + @"\s+(?:(?:to|moje|the|my|that)\s+)?(?:(?:zaplanowane|planned|scheduled)\s+)?(?:po[lł][aą]czenie|telefon|rozmow[eę]|call)(?:\s+do\s+mnie)?(?:\s+(?:z|zaplanowane|planned))?|(?:jednak\s+)?nie\s+dzwo[nń](?:\s+do\s+mnie)?|(?:don(?:'|’)?t|do\s+not)\s+call\s+me)\s+" + TimeWords + End, Loose)] private static partial Regex DropAt();
    [GeneratedRegex("^" + Polite + Drop + @"\s+(?:(?:to|the)\s+)?(?:(?:po[lł][aą]czenie|telefon|call)\s+(?:nr|numer|number|no\.?|\#)?\s*(?<n>\d{1,2})|(?:(?<n1>pierwsze|first)|(?<n2>drugie|second)|(?<n3>trzecie|third)|(?<n4>czwarte|fourth)|(?<n5>pi[aą]te|fifth))\s+(?:zaplanowane\s+|planned\s+)?(?:po[lł][aą]czenie|call))" + End, Loose)] private static partial Regex DropNumber();
    [GeneratedRegex("^" + Polite + "(?:" + Drop + "|forget)", Loose)] private static partial Regex DropsOne();

    /// <summary>What is about a time of day or the calls planned for one.</summary>
    private static CallRequest? OfPlan(string text)
    {
        static CallRequest Of(CallWhen when) => new(when, default, "");
        if (Listed().IsMatch(text)) return Of(CallWhen.List);
        if (DropAll().IsMatch(text)) return Of(CallWhen.Never);
        if (DropNumber().Match(text) is { Success: true } numbered)
            return Of(CallWhen.Never) with { Number = numbered.Groups["n"].Success ? Math.Max(1, int.Parse(numbered.Groups["n"].Value)) : Enumerable.Range(1, 5).First(n => numbered.Groups["n" + n].Success) };
        if (DropAt().Match(text) is { Success: true } drop && ClockTime.Of(drop.Groups["at"].Value) is { } dropped) return Of(CallWhen.Never) with { At = dropped };
        foreach (var form in new[] { AtFirst(), AtLast(), Plan() })
            if (form.Match(text) is { Success: true } match)
            {
                var words = match.Groups["at"].Value.Trim();
                if (ClockTime.Of(words) is { } at) return Of(CallWhen.Later) with { At = at };
                if (OfTime().IsMatch(words) && !Else().IsMatch(words)) return Of(CallWhen.Unclear);
            }
        return null;
    }

    private const string Call = @"(?:zadzwo[nń](?:\s+do\s+mnie)?|(?:call|ring|phone)\s+me)", Me = @"(?:zadzwo[nń]\s+do\s+mnie|(?:call|ring|phone)\s+me)";
    private const string Polite = @"(?:(?:hej\s+)?jarvis\s*,?\s*)?(?:prosz[eę]\s*,?\s*|please\s*,?\s*)?", End = @"\s*(?:,?\s*(?:prosz[eę]|please|sir))?\s*[.!]*\s*$";
    private const string Done = @"(?:(?:gdy|kiedy|jak(?:\s+tylko)?|when|once|as\s+soon\s+as)\s+(?:ju[zż]\s+)?(?:(?:to(?:\s+zadanie)?|z\s+tym|zadanie)\s+)?(?:(?:sko|zako)[nń]czysz|zrobisz|b[eę]dzie\s+(?:gotowe|sko[nń]czone|zrobione)|si[eę]\s+(?:sko|zako)[nń]czy|b[eę]dziesz\s+gotowy|you\s*(?:'|’)?\s*(?:a?re)\s+(?:done|finished)|you\s+finish|(?:it|(?:the|this)\s+task)\s*(?:'|’)?\s*i?s\s+(?:done|finished|ready)|(?:the|this)\s+task\s+(?:finishes|ends))(?:\s+(?:(?:to\s+)?zadanie|tego\s+zadania|to|it|(?:the|this)\s+task))?|(?:zaraz\s+)?po\s+(?:zako[nń]czeniu|sko[nń]czeniu|wykonaniu)(?:\s+(?:tego|(?:tego\s+)?zadania))?)";
    /// <summary>"…i powiedz mi, jak poszło", "z wynikiem", "and tell me how it went".</summary>
    private const string Tell = @"(?:\s+(?:z\s+(?:wynikiem|rezultatem)|with\s+(?:the\s+)?results?)|\s*,?\s*(?:(?:i|and)\s+)?(?:kr[oó]tko\s+)?(?:powiedz|podaj|przeka[zż]|opowiedz|tell|give|let)\s*,?\s+(?:(?:mi|me)\s*,?\s+)?(?:(?:kr[oó]tko|briefly)\s*,?\s+)?(?:(?:(?:jaki\s+(?:jest|by[lł])|what|the|what\s+(?:is|was)\s+the)\s+)?(?:wynik|rezultat|result)|o\s+(?:wyniku|rezultacie)|jak\s+(?:posz[lł]o|wysz[lł]o)|co\s+(?:wysz[lł]o|zrobi[lł]e[sś])|(?:know\s+)?how\s+it\s+went))";
    private const string MayTell = "(?:" + Tell + ")?";
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex("^" + Polite + Me + OnPhone + MayTell + End, Loose)] private static partial Regex Now();
    private const string OnPhone = @"(?:\s+(?:teraz|zaraz|od\s+razu|na\s+(?:m[oó]j\s+)?(?:telefon|numer|linphone|linphone.?a)|na\s+(?:moj[aą]\s+)?kom[oó]rk[eę]|now|back|right\s+now|on\s+(?:my\s+)?(?:phone|linphone)))*";
    /// <summary>"Możesz do mnie zadzwonić?", "zadzwoń na mój telefon", "give me a call".</summary>
    [GeneratedRegex("^" + Polite + @"(?:(?:czy\s+)?(?:mo[zż]esz|m[oó]g[lł](?:by[sś]|aby[sś]))\s+(?:prosz[eę]\s+)?(?:(?:do\s+mnie\s+)?(?:za|od|prze)?dzwoni[cć](?:\s+do\s+mnie)?)|(?:chc[eę]|chcia[lł](?:bym|abym)),?\s+(?:[zż]eby[sś]|aby[sś])\s+do\s+mnie\s+zadzwoni[lł]a?|(?:prze|od)dzwo[nń]\s+do\s+mnie|zadzwo[nń]\s+na\s+(?:m[oó]j\s+(?:telefon|numer)|moj[aą]\s+kom[oó]rk[eę])|(?:can|could|would)\s+you\s+(?:please\s+)?(?:(?:call|ring|phone)\s+me|give\s+me\s+a\s+(?:call|ring))|give\s+me\s+a\s+(?:call|ring)|(?:call|ring)\s+my\s+(?:phone|mobile))" + OnPhone + MayTell + @"\s*\??" + End, Loose)] private static partial Regex Asked();
    [GeneratedRegex("^" + Polite + @"(?:zadzwo[nń]$|zadzwo[nń][.!])", Loose)] private static partial Regex Alone();
    [GeneratedRegex("^" + Polite + Ask + OnPhone + @"\s+(?:za|in)\s+(?<time>.+?)(?:\s+do\s+mnie)?" + MayTell + @"\s*\??" + End, Loose)] private static partial Regex Later();
    [GeneratedRegex("^" + Polite + @"(?:za|in)\s+(?<time>[^,]+?),?\s+" + Ask + OnPhone + MayTell + @"\s*\??" + End, Loose)] private static partial Regex LaterFirst();
    [GeneratedRegex(@"[\s,.;]*(?:\b(?:i|a\s+potem|potem|and|then|and\s+then)\s+)?" + Call + OnPhone + MayTell + @"\s*,?\s*" + Done + MayTell + End, Loose)] private static partial Regex WhenDone();
    [GeneratedRegex(@"(?:^|[\s,.;]+)(?:(?:i|a|and)\s+)?" + Done + @"\s*,?\s*(?:to\s+)?" + Call + OnPhone + MayTell + End, Loose)] private static partial Regex WhenDoneFirst();
    /// <summary>A task first, and a call with its result: without "when you're done", but nothing else can be meant.</summary>
    [GeneratedRegex(@"[\s,.;]+(?:i|a\s+potem|potem|and|then|and\s+then)\s+" + Me + OnPhone + Tell + End, Loose)] private static partial Regex WithResult();
    private const string Ends = @"(?:(?:gdy|kiedy|jak(?:\s+tylko)?)\s+(?:ju[zż]\s+)?(?:sko|zako)[nń]czysz|po\s+(?:zako[nń]czeniu|sko[nń]czeniu)|(?:when|once|as\s+soon\s+as)\s+you\s*(?:(?:'|’)?\s*(?:a?re)\s+(?:done|finished)(?:\s+with)?|finish))\s+(?<what>[^,.;:!?\r\n""]{2,100}?)";
    [GeneratedRegex("^" + Polite + Call + OnPhone + MayTell + @"\s*,?\s*" + Ends + MayTell + End, Loose)] private static partial Regex WhenNamed();
    [GeneratedRegex("^" + Polite + Ends + @"\s*,\s*(?:to\s+)?" + Call + OnPhone + MayTell + End, Loose)] private static partial Regex WhenNamedFirst();
    /// <summary>More than one thing: the assistant has to read it.</summary>
    [GeneratedRegex(@"\b(?:i|a|oraz|potem|and|then)\b", Loose)] private static partial Regex More();
    /// <summary>The words about the call are part of what is to be written: after a colon, or in quotes still open.</summary>
    [GeneratedRegex(@":[^\\/]*$|„[^”""]*$|“[^”]*$|^[^""]*""[^""]*(?:""[^""]*""[^""]*)*$", Loose)] private static partial Regex Quoting();
    /// <summary>They may be a message to someone, who is to call and tell the result.</summary>
    [GeneratedRegex(@"^" + Polite + @"(?:napisz|odpisz|wy[sś]lij|powiedz|przeka[zż]|zapisz|zanotuj|przet[lł]umacz|write|reply|send|tell|message|text|note|translate)\b", Loose)] private static partial Regex Writing();
    [GeneratedRegex("^" + Polite + @"(?:(?:ju[zż]\s+)?nie\s+dzwo[nń](?:\s+(?:ju[zż]|do\s+mnie))*|(?:odwo[lł]aj|anuluj)\s+(?:to\s+)?(?:po[lł][aą]czenie|dzwonienie|telefon)(?:\s+do\s+mnie)?|(?:don(?:'|’)?t|do\s+not)\s+(?:call|ring|phone)\s+me(?:\s+any\s*more)?|(?:cancel|forget)\s+(?:the|that|my)\s+call)" + End, Loose)] private static partial Regex Never();
    [GeneratedRegex(@"^(?:(?<half>p[oó][lł]|half\s+an)|(?<more>p[oó][lł]torej)|(?<n>\d{1,3}|[\p{L} ]+?))?\s*(?<unit>sekund\w*|seconds?|sec|minut\w*|minute\w*|min|kwadrans|godzin\w*|hours?)$", Loose)] private static partial Regex Time();

    /// <summary>What people say, or the speech model hears, before the request itself: "Ty, …", "Czy zadzwoń…", "No dobra, …".</summary>
    [GeneratedRegex(@"^(?:(?:(?:hej\s+|hey\s+)?jarvis|ty|czy|no|to|a|dobra|dobrze|ok|okej|okay|s[lł]uchaj|wi[eę]c|prosz[eę]|please|so|well|(?:[yeę]{2,}|[yeę]|[hm]{2,}|um|uh)m*)(?:\s*[,.…]+\s*|\s+))+", Loose)] private static partial Regex Filler();
    /// <summary>The user corrects themselves. "Nie" alone needs a pause after it or a new request: "o 18, nie o 19" may mean either.</summary>
    [GeneratedRegex(@"(?:^|[\s,.;:!?…–-]+)(?:(?:(?:o\s+)?nie|no)(?=\s*[,.;!?…–-]|\s+(?:zadzwo[nń]|przedzwo[nń]|oddzwo[nń]|call\b|ring\b|czekaj|zaczekaj|wait\b|jednak|inaczej|przepraszam|sorry)|\s*$)|albo\s+(?:nie|jednak|lepiej|raczej)|(?:to\s+)?znaczy|poprawka|przepraszam|sorry|(?:za)?czekaj|inaczej|jednak|raczej|lepiej|or\s+rather|actually|i\s+mean|wait|make\s+(?:it|that))(?=[\s,.;:!?…–-]|$)", Loose)] private static partial Regex Corrects();
    [GeneratedRegex(@"\s+(?:za|o|na|in|at)$", Loose)] private static partial Regex BrokenOff();

    public static CallRequest? Of(string text)
    {
        text = text.Trim();
        if (text.Length > 2000) return null;
        return Corrected(text) ?? OfPlain(text) ?? (Filler().Match(text) is { Success: true } filler ? OfPlain(text[filler.Length..]) : null);
    }

    /// <summary>"Zadzwoń do mnie o 18:30. Nie, o 20:23": the last one counts. Every part has to be about the call and its time; anything else is the assistant's to read.</summary>
    private static CallRequest? Corrected(string text)
    {
        if (!Corrects().IsMatch(text)) return null;
        static CallRequest? Part(string part) => (OfPlain(part) ?? OfPlain(Filler().Replace(part, ""))) is { When: CallWhen.Now or CallWhen.Later or CallWhen.Unclear } found ? found : null;
        CallRequest? last = null;
        foreach (var piece in Corrects().Split(text))
        {
            var part = piece.Trim(' ', ',', '.', ';', ':', '!', '?', '…', '-', '–');
            if (part.Length == 0) continue;
            var read = last is null ? Part(part) ?? Part(BrokenOff().Replace(part, "")) : Part(part) ?? Part("zadzwoń do mnie " + part);
            if (read is null) return null;
            last = read;
        }
        return last;
    }

    private static CallRequest? OfPlain(string text)
    {
        if (Never().IsMatch(text)) return new(CallWhen.Never, default, "") { Number = DropsOne().IsMatch(text) ? -1 : 0 };
        if (Now().IsMatch(text) || Asked().IsMatch(text) || Alone().IsMatch(text)) return new(CallWhen.Now, default, "");
        foreach (var form in new[] { Later(), LaterFirst() })
            if (form.Match(text) is { Success: true } later && Span(later.Groups["time"].Value) is { } span) return new(CallWhen.Later, span, "");
        if (OfPlan(text) is { } planned) return planned;
        foreach (var form in new[] { WhenDone(), WhenDoneFirst() })
            if (form.Match(text) is { Success: true } done)
            {
                var rest = Regex.Replace(text[..done.Index].Trim(' ', ',', '.', ';'), "^" + Polite + "$", "", Loose);
                return rest.Length > 0 && Quoting().IsMatch(text[..done.Index]) ? null : new(CallWhen.WhenDone, default, rest);
            }
        foreach (var form in new[] { WhenNamed(), WhenNamedFirst() })
            if (form.Match(text) is { Success: true } named) return More().IsMatch(named.Groups["what"].Value) ? null : new(CallWhen.WhenDone, default, "", named.Groups["what"].Value.Trim());
        if (WithResult().Match(text) is { Success: true, Index: > 0 } told && !Quoting().IsMatch(text[..told.Index]) && !Writing().IsMatch(text))
            return new(CallWhen.WhenDone, default, text[..told.Index].Trim(' ', ',', '.', ';'));
        return null;
    }

    private static readonly Dictionary<string, int> Numbers = new()
    {
        ["jedna"] = 1, ["jedną"] = 1, ["jeden"] = 1, ["one"] = 1, ["a"] = 1, ["an"] = 1, ["dwie"] = 2, ["dwa"] = 2, ["two"] = 2, ["trzy"] = 3, ["three"] = 3, ["cztery"] = 4, ["four"] = 4, ["pięć"] = 5, ["five"] = 5,
        ["sześć"] = 6, ["six"] = 6, ["siedem"] = 7, ["seven"] = 7, ["osiem"] = 8, ["eight"] = 8, ["dziewięć"] = 9, ["nine"] = 9, ["dziesięć"] = 10, ["ten"] = 10, ["piętnaście"] = 15, ["fifteen"] = 15,
        ["dwadzieścia"] = 20, ["twenty"] = 20, ["zero"] = 0, ["oh"] = 0, ["jedenaście"] = 11, ["eleven"] = 11, ["dwanaście"] = 12, ["twelve"] = 12, ["trzynaście"] = 13, ["thirteen"] = 13, ["czternaście"] = 14, ["fourteen"] = 14, ["szesnaście"] = 16, ["sixteen"] = 16,
        ["siedemnaście"] = 17, ["seventeen"] = 17, ["osiemnaście"] = 18, ["eighteen"] = 18, ["dziewiętnaście"] = 19, ["nineteen"] = 19, ["trzydzieści"] = 30, ["thirty"] = 30, ["czterdzieści"] = 40, ["forty"] = 40, ["pięćdziesiąt"] = 50, ["fifty"] = 50,
    };

    internal static double? NumberOf(string said)
    {
        if (double.TryParse(said, NumberStyles.None, CultureInfo.InvariantCulture, out double number)) return number;
        number = 0;
        foreach (var word in said.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (Numbers.TryGetValue(word, out int value)) number += value; else return null;
        return number;
    }

    internal static TimeSpan? Span(string words)
    {
        if (Time().Match(words.Trim().ToLowerInvariant()) is not { Success: true } m) return null;
        double number = 1;
        if (m.Groups["half"].Success) number = 0.5;
        else if (m.Groups["more"].Success) number = 1.5;
        else if (m.Groups["n"].Value.Trim() is { Length: > 0 } said)
        {
            if (NumberOf(said) is not { } read) return null;
            number = read;
        }
        var unit = m.Groups["unit"].Value;
        double minutes = number * (unit == "kwadrans" ? 15 : unit.StartsWith('g') || unit.StartsWith('h') ? 60 : unit.StartsWith('s') ? 1 / 60.0 : 1);
        return minutes is >= 10 / 60.0 and <= 24 * 60 ? TimeSpan.FromMinutes(minutes) : null;
    }
}
