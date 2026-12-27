using System.Text.RegularExpressions;
namespace Hyperglide.Assistant.Initiative;

internal abstract record SettingWish
{
    /// <param name="Answers">0: no limit.</param>
    public sealed record Limit(int Answers) : SettingWish;
    public sealed record MoreToday(int Answers) : SettingWish;
    public sealed record LimitToday(int Answers) : SettingWish;
    public sealed record More(int Answers) : SettingWish;
    public sealed record Usage(bool Yesterday) : SettingWish;
    public sealed record Report(bool IsOn, TimeOnly? At) : SettingWish;
    public sealed record ReportNow : SettingWish;
    /// <summary>Both the same: none.</summary>
    public sealed record Night(int From, int To) : SettingWish;
    public sealed record AddRule(MailRule Rule) : SettingWish;
    public sealed record DropRule(MailRule Rule) : SettingWish;
}

/// <summary>"Zwiększ dzienny limit AI do 500", "ile AI dziś zużyłeś", "raport poranny o 7:30", "powiadamiaj mnie o mailach od Anny". Whole, plain forms; a limit always names the AI, for a bank has a daily limit too.</summary>
internal static partial class SettingWords
{
    private const RegexOptions Plain = FlatText.Plain;
    private const string Polite = FlatText.Polite, End = FlatText.End;
    private const string Ai = @"(?:ai|a\.i\.|si|sztucznej\s+inteligencji)", Daily = @"(?:(?:moj|dzienny|dzisiejszy|the|my|daily|today's)\s+)*", ForToday = @"(?:\s+(?:na\s+)?(?:dzis|dzisiaj)|\s+(?:for\s+)?today)";
    private const string N = @"(?<n>\d{1,3}(?:[ .,]\d{3})+|\d{1,6}|[a-z]+(?:\s+[a-z]+)?)", Answers = @"(?:\s+(?:odpowiedzi|zapytan|answers|requests))?(?:\s+(?:dziennie|na\s+dzien|a\s+day|per\s+day|daily))?";
    private const string LimitOf = "(?:" + Daily + "limit(?:u)?\\s+(?:(?:odpowiedzi|dla|na|for|on|of)\\s+)?(?:" + Ai + ")(?:\\s+(?:dzienny|dziennie))?|(?:" + Daily + ")" + "ai\\s+(?:daily\\s+)?limit)";

    [GeneratedRegex(Polite + @"(?:(?:zwieksz|podnies|zmniejsz|obniz|ustaw|zmien|raise|increase|lower|reduce|decrease|set|change)\s+(?:mi\s+)?(?<t>(?:dzis|dzisiaj)\s+)?" + LimitOf + "(?<t>" + ForToday + @")?\s+(?:do|na|to|at)\s+" + N + Answers + "(?<t>" + ForToday + ")?)" + End, Plain)] private static partial Regex Sets();
    [GeneratedRegex(Polite + @"(?:(?:zwieksz|podnies|raise|increase)\s+(?:mi\s+)?(?<t>(?:dzis|dzisiaj)\s+)?" + LimitOf + "(?<t>" + ForToday + @")?\s+(?:o|by)\s+" + N + Answers + "(?<t>" + ForToday + ")?)" + End, Plain)] private static partial Regex Raises();
    [GeneratedRegex(Polite + @"(?:(?:pozwol|zezwol)\s+(?:mi\s+|sobie\s+)?(?:dzis|dzisiaj)\s+na\s+" + N + @"\s+(?:odpowiedzi\s+)?ai\s+wiecej|(?:pozwol|zezwol)\s+(?:mi\s+|sobie\s+)?(?:dzis|dzisiaj)\s+na\s+(?:dodatkowe\s+|jeszcze\s+)" + N + @"\s+odpowiedzi(?:\s+ai)?|allow\s+" + N + @"\s+more\s+ai\s+(?:answers|requests)\s+today)" + End, Plain)] private static partial Regex Allows();
    [GeneratedRegex(Polite + @"(?:(?:wylacz|usun|skasuj|zdejmij|turn\s+off|remove|disable)\s+" + LimitOf + @"|(?:turn|switch)\s+" + LimitOf + @"\s+off|(?:bez|brak)\s+limitu\s+" + Ai + @"|no\s+ai\s+limit)" + End, Plain)] private static partial Regex Lifts();
    [GeneratedRegex(Polite + @"(?:ile\s+(?:(?<t>dzis|dzisiaj|wczoraj)\s+)?(?:(?:odpowiedzi\s+)?ai\s+)?(?:juz\s+)?(?:(?<t>dzis|dzisiaj|wczoraj)\s+)?(?:zuzyles|zuzylas|zuzylem|zuzylam|zuzylismy|wykorzystales|wykorzystalem|wykorzystalismy|zuzyto)(?:\s+(?<t>dzis|dzisiaj|wczoraj))?(?:\s+ai)?(?:\s+(?<t>dzis|dzisiaj|wczoraj))?"
        + @"|(?:jakie\s+(?:jest|bylo)|pokaz|podaj)\s+(?:(?<t>dzisiejsze|wczorajsze)\s+)?zuzycie\s+ai(?:\s+(?<t>dzis|dzisiaj|z\s+wczoraj|wczoraj))?|ile\s+(?:mi\s+|nam\s+)?(?:jeszcze\s+)?zostalo\s+(?:(?:dzis|dzisiaj)\s+)?(?:(?:z\s+)?(?:dziennego\s+)?limitu\s+)?ai(?:\s+na\s+dzis)?|jaki\s+(?:jest|mam)\s+(?:dzienny\s+)?limit\s+ai"
        + @"|how\s+much\s+(?:of\s+the\s+)?ai\s+(?:have\s+(?:you|i|we)\s+used|did\s+(?:you|i|we)\s+use)(?:\s+(?:so\s+far\s+)?(?<t>today|yesterday))?|(?:what(?:'s|\s+is|\s+was)|show(?:\s+me)?)\s+(?:(?:my|the|your)\s+)?(?:(?<t>today's|yesterday's)\s+)?ai\s+usage(?:\s+(?<t>today|yesterday))?|how\s+much\s+ai\s+is\s+left(?:\s+today)?|what(?:'s|\s+is)\s+(?:the|my)\s+(?:daily\s+)?ai\s+limit)" + End, Plain)] private static partial Regex Asks();

    private const string Morning = @"(?:(?:moj|the|my)\s+)?(?:raport\s+poranny|poranny\s+raport|morning\s+report|morning\s+briefing)";
    [GeneratedRegex(Polite + "(?:(?:(?:ustaw|zrob|dawaj|przestaw|zmien|wlacz|set|move|change|turn\\s+on)\\s+(?:mi\\s+)?)?" + Morning + @"\s+(?:(?:na|to|for)\s+)?(?<at>.+?))" + End, Plain)] private static partial Regex Reports();
    [GeneratedRegex(Polite + "(?:(?<on>wlacz|przywroc|turn\\s+on|enable)|(?<off>wylacz|turn\\s+off|disable|stop))\\s+" + Morning + End, Plain)] private static partial Regex Switches();
    [GeneratedRegex(Polite + @"(?:(?:pokaz|podaj|daj|zrob|przeczytaj|show|give|make|read)\s+(?:mi\s+|me\s+)?)?" + Morning + "(?:\\s+(?:teraz|now))?" + End, Plain)] private static partial Regex ReportsNow();
    [GeneratedRegex(Polite + @"(?:(?:ustaw\s+)?(?:cisz[ea]\s+nocn[aey]|cisza\s+w\s+nocy)\s+od\s+(?<a>\d{1,2})(?::00)?\s+do\s+(?<b>\d{1,2})(?::00)?|(?:set\s+)?(?:the\s+)?(?:night\s+quiet|quiet\s+hours|quiet\s+at\s+night)\s+(?:from\s+)?(?<a>\d{1,2})(?::00)?\s+(?:to|until|till)\s+(?<b>\d{1,2})(?::00)?|(?<none>(?:wylacz\s+cisze\s+nocna|turn\s+off\s+(?:the\s+)?(?:night\s+quiet|quiet\s+hours))))" + End, Plain)] private static partial Regex Nights();

    private const string Mails = @"(?:(?:nowych\s+|waznych\s+)?(?:mailach|e-?mailach|wiadomosciach\s+(?:e-?mail|mailowych))|(?:new\s+)?(?:e-?mails?|mail)(?:\s+messages)?)", Urgent = @"(?:,?\s*(?<u>pilnie|(?:takze|rowniez|tez)?\s*w\s+nocy|urgently|(?:also|even)?\s*at\s+night))?";
    private const string Of1 = @"(?:(?<from>od|from)\s+(?<who>.+?)|(?:ze\s+slowem|ze\s+slowami|o\s+temacie|z\s+tematem|with\s+the\s+words?|with\s+the\s+subject)\s+(?<word>.+?))";
    [GeneratedRegex(Polite + @"(?:(?:powiadamiaj|informuj|zawiadamiaj|powiadom)\s+mnie\s+" + "(?:(?<u>pilnie)\\s+)?o\\s+" + Mails + @"|(?:(?:notify|alert)\s+me\s+(?:(?<u>urgently)\s+)?(?:about|of|when\s+i\s+get)|tell\s+me\s+(?:(?<u>urgently)\s+)?when\s+i\s+get)\s+" + Mails + @")\s+" + Of1 + Urgent + End, Plain)] private static partial Regex Watches();
    [GeneratedRegex(Polite + @"(?:(?:juz\s+)?nie\s+(?:powiadamiaj|informuj|zawiadamiaj)\s+mnie\s+(?:juz\s+)?o\s+" + Mails + @"|przestan\s+mnie\s+(?:powiadamiac|informowac)\s+o\s+" + Mails + @"|(?:don't|do\s+not|stop)\s+(?:notify|alert|tell)(?:ing)?\s+me\s+(?:about|of)\s+" + Mails + @")\s+" + Of1 + End, Plain)] private static partial Regex Unwatches();

    public static SettingWish? Of(string said, DateTimeOffset now, TimeZoneInfo zone)
    {
        var text = FlatText.Whole(said.Trim());
        if (text.Length is 0 or > 200) return null;
        var flat = FlatText.Of(text);
        if (Sets().Match(flat) is { Success: true } sets && NumberOf(sets.Groups["n"].Value) is > 0 and var to) return sets.Groups["t"].Success || Today().IsMatch(flat) ? new SettingWish.LimitToday(to) : new SettingWish.Limit(to);
        if (Raises().Match(flat) is { Success: true } raises && NumberOf(raises.Groups["n"].Value) is > 0 and var by) return raises.Groups["t"].Success || Today().IsMatch(flat) ? new SettingWish.MoreToday(by) : new SettingWish.More(by);
        if (Allows().Match(flat) is { Success: true } allows && NumberOf(allows.Groups["n"].Value) is > 0 and var more) return new SettingWish.MoreToday(more);
        if (Lifts().IsMatch(flat)) return new SettingWish.Limit(0);
        if (flat.Contains("ai", StringComparison.Ordinal) && NamesAi().IsMatch(flat) && Asks().Match(flat) is { Success: true } asks) return new SettingWish.Usage(asks.Groups["t"].Captures.Any(c => c.Value.Contains("wczoraj", StringComparison.Ordinal) || c.Value.StartsWith("yesterday", StringComparison.Ordinal)));
        if (Switches().Match(flat) is { Success: true } switches) return new SettingWish.Report(switches.Groups["on"].Success, null);
        if (ReportsNow().IsMatch(flat)) return new SettingWish.ReportNow();
        if (Reports().Match(flat) is { Success: true } report && TimeOf(report.Groups["at"].Value, now, zone) is { } at) return new SettingWish.Report(true, at);
        if (Nights().Match(flat) is { Success: true } night)
        {
            if (night.Groups["none"].Success) return new SettingWish.Night(0, 0);
            int a = int.Parse(night.Groups["a"].Value) % 24, b = int.Parse(night.Groups["b"].Value) % 24;
            return int.Parse(night.Groups["a"].Value) > 24 || int.Parse(night.Groups["b"].Value) > 24 ? null : new SettingWish.Night(a, b);
        }
        if (Unwatches().Match(flat) is { Success: true } un && Rule(text, un) is { } gone) return new SettingWish.DropRule(gone);
        if (Watches().Match(flat) is { Success: true } on && Rule(text, on) is { } rule) return new SettingWish.AddRule(rule);
        return null;
    }
    [GeneratedRegex(@"\b(?:dzisiejszy|today's)\b", Plain)] private static partial Regex Today();
    [GeneratedRegex(@"\bai\b", Plain)] private static partial Regex NamesAi();

    /// <summary>More than a name: "od Anny i Marka", "od wczoraj", "od Anny, ale nie (w nocy)". A rule of these words would never fit, or do the opposite.</summary>
    [GeneratedRegex(@"(?:^|[\s,])(?:i|oraz|lub|albo|ani|ale|nie|tylko|gdy|kiedy|jesli|jak|ktor\w*|dotyczac\w*|w|we|o|na|do|z|ze|po|przed|and|or|but|not|only|about|to|on|in|at|if|when|that|which|with|wczoraj\w*|yesterday|teraz|now)(?=$|[\s,])|^[\d\s:.]+$", Plain)] private static partial Regex Beyond();
    [GeneratedRegex(@"(?:^|[\s,])(?:nie|not|never|tylko|only)$", Plain)] private static partial Regex Denies();

    private static MailRule? Rule(string text, Match m)
    {
        var part = m.Groups["who"] is { Success: true } who ? who : m.Groups["word"];
        if (m.Groups["who"].Success ? Beyond().IsMatch(part.Value) || ScheduleWords.OfDays().IsMatch(part.Value) : Denies().IsMatch(part.Value)) return null;
        return MailRule.Of(text.Substring(part.Index, part.Length), !m.Groups["who"].Success, m.Groups["u"].Success);
    }

    /// <summary>"O 7:30", "7", "at half past seven".</summary>
    private static TimeOnly? TimeOf(string words, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (ScheduleWords.OfDays().IsMatch(words)) return null; // The report of one day is no new time for all.
        foreach (var said in new[] { words, "o " + words })
            if (new WhenReader(said, said, now, zone).At(0) is { } read && read.End == said.Length && read.When is { IsGuessed: false, Once: { } once } && !said.StartsWith("za ", StringComparison.Ordinal) && !said.StartsWith("in ", StringComparison.Ordinal)) return TimeOnly.FromDateTime(Clock.Local(once, zone));
        return null;
    }

    private static readonly Dictionary<string, int> Hundreds = new()
    {
        ["sto"] = 100, ["stu"] = 100, ["dwiescie"] = 200, ["dwustu"] = 200, ["trzysta"] = 300, ["trzystu"] = 300, ["czterysta"] = 400, ["czterystu"] = 400, ["piecset"] = 500, ["pieciuset"] = 500, ["szescset"] = 600, ["szesciuset"] = 600, ["siedemset"] = 700, ["siedmiuset"] = 700,
        ["osiemset"] = 800, ["osmiuset"] = 800, ["dziewiecset"] = 900, ["dziewieciuset"] = 900, ["tysiac"] = 1000, ["tysiaca"] = 1000, ["dwa tysiace"] = 2000, ["dwoch tysiecy"] = 2000, ["piecdziesiat"] = 50, ["piecdziesieciu"] = 50, ["fifty"] = 50,
        ["hundred"] = 100, ["a hundred"] = 100, ["one hundred"] = 100, ["two hundred"] = 200, ["three hundred"] = 300, ["four hundred"] = 400, ["five hundred"] = 500, ["six hundred"] = 600, ["seven hundred"] = 700, ["eight hundred"] = 800, ["nine hundred"] = 900, ["thousand"] = 1000, ["a thousand"] = 1000, ["one thousand"] = 1000, ["two thousand"] = 2000,
    };
    private static int? NumberOf(string said) => Hundreds.TryGetValue(said, out int n) ? n : int.TryParse(said.Replace(" ", "").Replace(".", "").Replace(",", ""), out int digits) && digits is > 0 and <= AiLimit.Highest ? digits : null;
}
