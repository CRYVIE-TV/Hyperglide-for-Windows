using System.Text.RegularExpressions;
namespace Hyperglide.Assistant.Initiative;

/// <summary>Once at a moment, or again and again at a time of the user's own clock.</summary>
internal sealed record When
{
    public DateTimeOffset? Once { get; init; }
    public IReadOnlyList<DayOfWeek> Days { get; init; } = [];
    /// <summary>Every month; 31 is its last day in a shorter one.</summary>
    public int DayOfMonth { get; init; }
    public TimeOnly Time { get; init; }
    /// <summary>That moment is over.</summary>
    public bool IsPast { get; init; }
    /// <summary>No hour was said, only a day.</summary>
    public bool IsGuessed { get; init; }
    public bool Repeats => Days.Count > 0 || DayOfMonth > 0;

    public static readonly DayOfWeek[] EveryDay = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public bool Fits(DateOnly day) => Days.Contains(day.DayOfWeek) || DayOfMonth > 0 && day.Day == Math.Min(DayOfMonth, DateTime.DaysInMonth(day.Year, day.Month));

    /// <summary>The first time after this moment, on a later day than `last`. Null when it doesn't repeat.</summary>
    public DateTimeOffset? Next(DateTimeOffset after, DateOnly? last, TimeZoneInfo zone)
    {
        if (!Repeats) return null;
        var day = Clock.Day(after, zone);
        if (last is { } l && l >= day) day = l.AddDays(1);
        for (int i = 0; i < 400; i++, day = day.AddDays(1))
            if (Fits(day) && Clock.At(day, Time, zone) is var at && at > after) return at;
        return null;
    }
}

/// <summary>The user's wall clock.</summary>
internal static class Clock
{
    public static DateTime Local(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).DateTime;
    public static DateOnly Day(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(Local(at, zone));

    /// <summary>An hour that is skipped in spring counts as the one after it; one that comes twice in autumn as its first.</summary>
    public static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time);
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new(local, zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local));
    }
}

/// <summary>Reads "jutro o 9", "codziennie o wpół do ósmej wieczorem", "every Monday and Friday at 8 pm", "za 20 minut" at a place of a flat text. Strict: what isn't understood in full isn't taken.</summary>
internal sealed partial class WhenReader(string text, string flat, DateTimeOffset now, TimeZoneInfo zone)
{
    private const RegexOptions Plain = FlatText.Plain;
    private const string Stop = @"(?![\p{L}\d])";
    private const string Hour = @"(?:(?:pierwsz|drug|trzeci|czwart|piat|szost|siodm|osm|dziewiat|dziesiat|jedenast|dwunast|trzynast|czternast|pietnast|szesnast|siedemnast|osiemnast|dziewietnast)(?:iej|ej|ia|a)|dwudziest(?:ej|a)(?:\s+(?:pierwsz|drug|trzeci)(?:iej|ej|ia|a))?)";
    private const string EnglishHour = @"(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)";
    private const string Number = @"(?:\d{1,3}|(?:dwadziescia|trzydziesci|czterdziesci|piecdziesiat|twenty|thirty|forty|fifty)(?:[\s-]+(?:jeden|dwa|trzy|cztery|piec|szesc|siedem|osiem|dziewiec|one|two|three|four|five|six|seven|eight|nine))?"
        + @"|jedna|jeden|dwie|dwa|trzy|cztery|piec|szesc|siedem|osiem|dziewiec|dziesiec|dwanascie|pietnascie|an?|one|two|three|four|five|six|seven|eight|nine|ten|twelve|fifteen)";
    private const string PolishDay = @"(?:poniedzialek|wtorek|srod[ea]|czwartek|piatek|sobot[ea]|niedziel[ea])", EnglishDay = @"(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)";
    private const string And = @"(?:\s*,\s*(?:(?:i|oraz|and)\s+)?|\s+(?:i|oraz|and)\s+)";
    private const string Months = @"(?:stycznia|lutego|marca|kwietnia|maja|czerwca|lipca|sierpnia|wrzesnia|pazdziernika|listopada|grudnia|january|february|march|april|may|june|july|august|september|october|november|december)";

    [GeneratedRegex(@"\G(?:(?:za|in)\s+(?:(?<ph>poltorej\s+godziny)|(?<hf>(?:pol|half\s+an?)\s+(?:godziny|hour))|(?:(?<n>" + Number + @")\s+)?(?<u>minut[ey]?|min|kwadrans(?:e|ow)?|godzin[eya]?|godz|h|dzien|dni|tydzien|tygodni[ea]?|minutes?|mins?|hours?|hrs?|days?|weeks?)))" + Stop, Plain)] private static partial Regex Relative();
    [GeneratedRegex(@"\G(?:(?:codziennie\s+)?(?:w\s+(?:dni\s+(?:robocze|powszednie)|kazdy\s+dzien\s+roboczy)|co\s+dzien\s+roboczy|od\s+poniedzialku\s+do\s+piatku)|(?:every|each)\s+(?:weekday|workday|working\s+day)|on\s+(?:weekdays|workdays|working\s+days)|(?:every\s+day\s+)?(?:from\s+)?monday\s+(?:to|through)\s+friday)" + Stop, Plain)] private static partial Regex WorkDays();
    [GeneratedRegex(@"\G(?:w\s+(?:weekendy|kazdy\s+weekend)|co\s+weekend|on\s+weekends|(?:every|each)\s+weekend)" + Stop, Plain)] private static partial Regex Weekends();
    [GeneratedRegex(@"\G(?:(?<am>co\s+rano|kazdego\s+(?:ranka|poranka)|(?:every|each)\s+morning)|(?<pm>co\s+wieczor|kazdego\s+wieczoru|(?:every|each)\s+evening)|codziennie|co\s*dzien(?:nie)?|kazdego\s+dnia|(?:every|each)\s*day|daily)" + Stop, Plain)] private static partial Regex Daily();
    [GeneratedRegex(@"\G(?:(?:co\s+tydzien\s+)?(?:co|w\s+kazd[yae])\s+(?<d>" + PolishDay + ")(?:" + And + @"(?:(?:co|we?|w\s+kazd[yae])\s+)?(?<d>" + PolishDay + @"))*|co\s+tydzien\s+we?\s+(?<d>" + PolishDay + ")(?:" + And + @"(?:we?\s+)?(?<d>" + PolishDay + @"))*|we?\s+(?<d>poniedzialki|wtorki|srody|czwartki|piatki|soboty)(?:" + And + @"(?:we?\s+)?(?<d>poniedzialki|wtorki|srody|czwartki|piatki|soboty|niedziele))*"
        + @"|(?:(?:every|each)\s+(?:week\s+on\s+)?)(?<d>" + EnglishDay + ")(?:" + And + @"(?:(?:every|each|on)\s+)?(?<d>" + EnglishDay + @"))*|(?:every\s+week\s+)?on\s+(?<d>" + EnglishDay + @"s)(?:" + And + @"(?:on\s+)?(?<d>" + EnglishDay + "s))*)" + Stop, Plain)] private static partial Regex Weekly();
    [GeneratedRegex(@"\G(?:(?:co\s+miesiac|kazdego\s+miesiaca)\s*,?\s+(?<n>\d{1,2})\.?(?:\s*-?go)?(?:\s+dnia)?|(?<n>\d{1,2})\.?(?:\s*-?go)?\s+(?:dnia\s+)?kazdego\s+miesiaca|(?:every|each)\s+month\s+on\s+the\s+(?<n>\d{1,2})(?:st|nd|rd|th)?|on\s+the\s+(?<n>\d{1,2})(?:st|nd|rd|th)?\s+of\s+(?:every|each)\s+month)" + Stop, Plain)] private static partial Regex Monthly();
    [GeneratedRegex(@"\G(?:(?<d0>dzis(?:iaj)?|today|this(?=\s+(?:morning|afternoon|evening)))|(?<t>tonight)|(?<d1>jutro|tomorrow)|(?<d2>pojutrze|(?:the\s+)?day\s+after\s+tomorrow)|(?:(?:we?|na)\s+(?:(?:ten|najblizsz[yae])\s+)?(?<w>" + PolishDay + @")|(?:(?:on|this)\s+)?(?<w>" + EnglishDay + ")))" + Stop, Plain)] private static partial Regex Named();
    [GeneratedRegex(@"\G(?:(?<y>20\d\d)-(?<m>\d\d)-(?<d>\d\d)|(?:(?:(?<p>w\s+dniu|dnia)|na|on)\s+)?(?<d>\d{1,2})\.(?<m>\d{1,2})(?:\.(?<y>20\d\d)|\.(?!\d))?(?:\s*(?:r\.|roku))?|(?:(?:w\s+dniu|dnia|on|na)\s+)?(?:the\s+)?(?<d>\d{1,2})(?:\.|st|nd|rd|th)?\s+(?:of\s+)?(?<mn>" + Months + @")(?:,?\s+(?<y>20\d\d)(?:\s*(?:r\.|roku))?)?|(?:on\s+)?(?<mn>" + Months + @")\s+(?:the\s+)?(?<d>\d{1,2})(?:st|nd|rd|th)?(?:,?\s+(?<y>20\d\d))?)(?![\p{L}\d:])", Plain)] private static partial Regex Date();
    [GeneratedRegex(@"\G(?:(?:(?:w|at)\s+)?(?<noon>(?<=\bw\s+)(?:samo\s+)?poludnie|noon|midday)|(?:(?:o|at)\s+)?(?<midnight>(?<=\bo\s+)polnocy|midnight)"
        + @"|(?:o\s+)?w?\s?pol\s+do\s+(?<half>" + Hour + @"|\d{1,2})|(?:at\s+)?half\s+past\s+(?<hp>" + EnglishHour + @"|\d{1,2})|(?:at\s+)?(?<em>a\s+quarter|quarter|" + Number + @")\s+(?:minutes\s+)?(?<es>past|to)\s+(?<eh>" + EnglishHour + @"|\d{1,2})"
        + @"|(?:o\s+)?(?<pm>kwadrans|" + Number + @")\s+po\s+(?<ph>" + Hour + @")|za\s+(?<bm>kwadrans|" + Number + @")\s+(?<bh>" + Hour + @")"
        + @"|(?:o|na)\s+(?:godzin(?:ie|e)\s+)?(?<h>" + Hour + @")(?:\s+(?<mi>" + Number + @"))?"
        + @"|(?<at>(?:o|at|na)\s+(?:godz(?:inie|ine|\.)?\s*)?|godz(?:ina|\.)?\s*)?(?<h>\d{1,2})(?:\s*(?<sep>[:.])\s*(?<mi>\d\d)|\s+(?<mi>[0-5]\d)|-?(?:tej|ej|ta))?(?:\s*(?<half2>[ap])\.?\s?m\b\.?)?(?:\s*o'?\s*clock)?"
        + @"|(?<at>at)\s+(?<h>" + EnglishHour + @")(?:\s+(?<mi>" + Number + @"))?(?:\s*(?<half2>[ap])\.?\s?m\b\.?)?(?:\s*o'?\s*clock)?)" + Stop, Plain)] private static partial Regex Time();
    [GeneratedRegex(@"\G(?:(?<am>rano|z\s+rana|przed\s+poludniem|in\s+the\s+morning|morning)|(?<pm>po\s+poludniu|in\s+the\s+afternoon|afternoon)|(?<ev>wieczorem|in\s+the\s+evening|evening)|(?<ng>w\s+nocy|at\s+night))" + Stop, Plain)] private static partial Regex Part();
    [GeneratedRegex(@"\G[\s,]*")] private static partial Regex Gap();

    private enum Half { None, Morning, Afternoon, Evening, Night }

    /// <summary>The words of time that begin here, and where they end. Null: there are none, or they contradict each other.</summary>
    public (When When, int End)? At(int start)
    {
        int pos = start, end = start;
        TimeSpan? span = null; int days = -1; DayOfWeek? on = null; DateOnly? date = null; bool hasYear = false;
        List<DayOfWeek>? every = null; int month = 0; (int H, int M)? time = null; bool isTwelve = false, isMidnight = false; var half = Half.None;
        while (pos < flat.Length)
        {
            Match m;
            // "5.03" alone may be a time.
            if (days < 0 && on is null && date is null && (m = Date().Match(flat, pos)).Success && (m.Groups["mn"].Success || m.Groups["y"].Success || m.Groups["p"].Success))
            {
                if (DateOf(m) is not { } d) return null;
                (date, hasYear) = (d, m.Groups["y"].Success);
            }
            // "Za kwadrans dziewiąta" before "za kwadrans".
            else if (time is null && (m = Time().Match(flat, pos)).Success && ReadTime(m, ref half, ref isTwelve, ref isMidnight) is { } t)
            {
                // "Na 15.03" is a day as well as a time.
                if (m.Value.StartsWith("na ", StringComparison.Ordinal) && m.Groups["sep"].Value == "." && t.Item1 is > 0 and < 24 && t.Item2 is > 0 and <= 12) return null;
                time = t;
            }
            else if (span is null && (m = Relative().Match(flat, pos)).Success) { if (Span(m) is not { } s) return null; span = s; }
            else if (every is null && month == 0 && (m = WorkDays().Match(flat, pos)).Success) every = [.. When.EveryDay[..5]];
            else if (every is null && month == 0 && (m = Weekends().Match(flat, pos)).Success) every = [.. When.EveryDay[5..]];
            else if (every is null && month == 0 && (m = Weekly().Match(flat, pos)).Success) every = [.. m.Groups["d"].Captures.Select(c => DayOf(c.Value)).Distinct()];
            else if (every is null && month == 0 && (m = Daily().Match(flat, pos)).Success)
            {
                every = [.. When.EveryDay];
                if (m.Groups["am"].Success || m.Groups["pm"].Success) { if (half != Half.None) return null; half = m.Groups["am"].Success ? Half.Morning : Half.Evening; }
            }
            else if (every is null && month == 0 && (m = Monthly().Match(flat, pos)).Success) { month = int.Parse(m.Groups["n"].Value); if (month is < 1 or > 31) return null; }
            else if (days < 0 && on is null && date is null && (m = Named().Match(flat, pos)).Success)
            {
                if (m.Groups["w"] is { Success: true } w)
                {
                    // Without its tail "w niedziele" may be every Sunday or the next one.
                    if (w.Value == "niedziele" && text[w.Index + w.Length - 1] is 'e' or 'E') return null;
                    on = DayOf(w.Value);
                }
                else { days = m.Groups["d1"].Success ? 1 : m.Groups["d2"].Success ? 2 : 0; if (m.Groups["t"].Success) { if (half != Half.None) return null; half = Half.Evening; } }
            }
            else if (half == Half.None && (m = Part().Match(flat, pos)).Success) half = m.Groups["am"].Success ? Half.Morning : m.Groups["pm"].Success ? Half.Afternoon : m.Groups["ev"].Success ? Half.Evening : Half.Night;
            else break;
            end = m.Index + m.Length;
            pos = end + Gap().Match(flat, end).Length;
        }
        if (end == start) return null;
        return Resolve(span, days, on, date, hasYear, every, month, time, isTwelve, isMidnight, half) is { } when ? (when, end) : null;
    }

    private When? Resolve(TimeSpan? span, int days, DayOfWeek? on, DateOnly? date, bool hasYear, List<DayOfWeek>? every, int month, (int H, int M)? time, bool isTwelve, bool isMidnight, Half half)
    {
        bool hasDay = days >= 0 || on is not null || date is not null, repeats = every is not null || month > 0;
        if (repeats && (hasDay || span is not null) || span is not null && hasDay) return null;
        if (span is { } s && s < TimeSpan.FromDays(1)) return time is null && half == Half.None ? new() { Once = now + s } : null;
        bool guessed = time is null;
        int hour, minute = 0;
        if (time is { } said) { if (Hours(said.H, half, isTwelve, days == 0) is not { } h) return null; (hour, minute) = (h, said.M); }
        else if (days == 0 && half == Half.None || half == Half.Night) return null;
        else hour = half switch { Half.Morning => 8, Half.Afternoon => 15, Half.Evening => 19, _ => 9 };
        var at = new TimeOnly(hour, minute);
        // "Friday at 24:00" is the end of that day.
        bool isEnd = time is { H: 24 };
        if (isEnd && (minute > 0 || repeats && every is not { Count: 7 })) return null;
        if (repeats) return new() { Days = every ?? [], DayOfMonth = month, Time = at, IsGuessed = guessed };

        var today = Clock.Day(now, zone);
        // "Tonight at one" and "today at midnight" are after midnight.
        if (!isEnd && days == 0 && (isMidnight || time is not null && half == Half.Night && hour < 6 && Clock.Local(now, zone).Hour >= 6)) days = 1;
        if (isEnd && (span is not null || hasDay))
        {
            var last = span is { } far ? today.AddDays((int)far.TotalDays) : date ?? (on is { } wanted ? today.AddDays(((int)wanted - (int)today.DayOfWeek + 7) % 7) : today.AddDays(days));
            var end = Clock.At(last.AddDays(1), at, zone);
            return end <= now && !hasYear ? null : new() { Once = end, Time = at, IsPast = end <= now };
        }
        DateOnly day;
        if (span is { } later) day = today.AddDays((int)later.TotalDays);
        else if (date is { } d)
        {
            day = d;
            if (!hasYear) for (int i = 0; i < 8 && (day.Day != d.Day || Clock.At(day, at, zone) <= now); i++) if (Try(d.Year + i + 1, d) is { } next) day = next;
        }
        else if (on is { } w) { day = today.AddDays(((int)w - (int)today.DayOfWeek + 7) % 7); if (Clock.At(day, at, zone) <= now) day = day.AddDays(7); }
        else if (days >= 0) day = today.AddDays(days);
        else { day = today; if (Clock.At(day, at, zone) <= now) day = day.AddDays(1); }
        var once = Clock.At(day, at, zone);
        return new() { Once = once, Time = at, IsPast = once <= now, IsGuessed = guessed };
        static DateOnly? Try(int year, DateOnly like) => like.Day <= DateTime.DaysInMonth(year, like.Month) ? new(year, like.Month, like.Day) : null;
    }

    /// <summary>On a 24-hour clock unless the words say which half of the day is meant.</summary>
    private static int? Hours(int hour, Half half, bool isTwelve, bool isToday)
    {
        if (hour == 24) hour = 0;
        if (isTwelve) return hour is < 1 or > 12 ? null : half switch { Half.Morning => hour % 12, Half.None => null, _ => hour % 12 + 12 };
        return half switch
        {
            Half.None => hour,
            Half.Morning => hour < 12 ? hour : null,
            Half.Afternoon => hour is >= 12 ? hour : hour is >= 1 and <= 7 ? hour + 12 : null,
            Half.Evening => hour is >= 15 ? hour : hour is >= 3 and < 12 ? hour + 12 : null,
            _ => hour == 12 ? 0 : hour is >= 8 and < 12 ? hour + 12 : hour is >= 6 and < 20 ? null : hour,
        };
    }

    private static (int, int)? ReadTime(Match m, ref Half half, ref bool isTwelve, ref bool isMidnight)
    {
        var g = m.Groups;
        if (g["noon"].Success) return (12, 0);
        if (g["midnight"].Success) { isMidnight = true; return (0, 0); }
        (int, int)? Before(string to, int minutes) => HourOf(to) is { } h ? ((h is 0 ? 23 : h is 1 ? 12 : h - 1), 60 - minutes) : null;
        if (g["half"].Success) return Before(g["half"].Value, 30);
        if (g["hp"].Success) return HourOf(g["hp"].Value) is { } h1 ? (h1, 30) : null;
        if (g["em"].Success) return Minutes(g["em"].Value) is { } a and > 0 and < 60 ? g["es"].Value == "to" ? Before(g["eh"].Value, a) : HourOf(g["eh"].Value) is { } h2 ? (h2, a) : null : null;
        if (g["pm"].Success) return Minutes(g["pm"].Value) is { } b and > 0 and < 60 && HourOf(g["ph"].Value) is { } h3 ? (h3, b) : null;
        if (g["bm"].Success) return Minutes(g["bm"].Value) is { } c and > 0 and < 60 ? Before(g["bh"].Value, c) : null;
        if (!g["at"].Success && g["h"].Value.All(char.IsDigit) && g["sep"].Value != ":" && !g["half2"].Success) return null; // A bare number.
        if (HourOf(g["h"].Value) is not { } hour) return null;
        int minute = 0;
        if (g["mi"].Success) { if (Minutes(g["mi"].Value) is not (>= 0 and < 60 and var read)) return null; minute = read; }
        if (g["half2"].Success) { if (half != Half.None || hour is < 1 or > 12) return null; isTwelve = true; half = g["half2"].Value == "a" ? Half.Morning : Half.Afternoon; }
        return (hour, minute);
    }

    private static readonly string[] Ordinals = ["pierwsz", "drug", "trzeci", "czwart", "piat", "szost", "siodm", "osm", "dziewiat", "dziesiat", "jedenast", "dwunast", "trzynast", "czternast", "pietnast", "szesnast", "siedemnast", "osiemnast", "dziewietnast", "dwudziest"];
    private static readonly string[] English = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];
    private static int? HourOf(string said)
    {
        if (int.TryParse(said, out int digits)) return digits is >= 0 and <= 24 ? digits : null;
        if (Array.IndexOf(English, said) is >= 0 and var e) return e + 1;
        int sum = 0;
        foreach (var word in said.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (Ordinal(word) is { } n) sum += n; else return null;
        return sum <= 24 ? sum : null;
        static int? Ordinal(string word)
        {
            foreach (var end in new[] { "iej", "ej", "ia", "a" })
                if (word.EndsWith(end, StringComparison.Ordinal) && Array.FindIndex(Ordinals, o => o == word[..^end.Length] || o == word[..^end.Length] + "i") is >= 0 and var i) return i + 1;
            return null;
        }
    }
    private static int? Minutes(string said) => said is "kwadrans" or "quarter" || said.StartsWith("a ", StringComparison.Ordinal) ? 15 : NumberOf(said);

    private static readonly Dictionary<string, int> Numbers = new()
    {
        ["a"] = 1, ["an"] = 1, ["jedna"] = 1, ["jeden"] = 1, ["one"] = 1, ["dwie"] = 2, ["dwa"] = 2, ["two"] = 2, ["trzy"] = 3, ["three"] = 3, ["cztery"] = 4, ["four"] = 4, ["piec"] = 5, ["five"] = 5, ["szesc"] = 6, ["six"] = 6, ["siedem"] = 7, ["seven"] = 7,
        ["osiem"] = 8, ["eight"] = 8, ["dziewiec"] = 9, ["nine"] = 9, ["dziesiec"] = 10, ["ten"] = 10, ["dwanascie"] = 12, ["twelve"] = 12, ["pietnascie"] = 15, ["fifteen"] = 15, ["dwadziescia"] = 20, ["twenty"] = 20, ["trzydziesci"] = 30, ["thirty"] = 30,
        ["czterdziesci"] = 40, ["forty"] = 40, ["piecdziesiat"] = 50, ["fifty"] = 50,
    };
    private static int? NumberOf(string said)
    {
        if (int.TryParse(said, out int digits)) return digits;
        int sum = 0;
        foreach (var word in said.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries)) if (Numbers.TryGetValue(word, out int n)) sum += n; else return null;
        return sum;
    }

    private static TimeSpan? Span(Match m)
    {
        if (m.Groups["ph"].Success) return TimeSpan.FromMinutes(90);
        if (m.Groups["hf"].Success) return TimeSpan.FromMinutes(30);
        int n = 1;
        if (m.Groups["n"] is { Success: true } said) { if (NumberOf(said.Value) is not (> 0 and var read)) return null; n = read; }
        var u = m.Groups["u"].Value;
        return u[0] switch { 'm' => TimeSpan.FromMinutes(n), 'k' => TimeSpan.FromMinutes(15 * n), 'g' or 'h' => TimeSpan.FromHours(n), 'w' => TimeSpan.FromDays(7 * n), 'd' => TimeSpan.FromDays(n), _ => TimeSpan.FromDays(7 * n) } is var span
            // "In 24 hours" is a span, "in 2 days" a day at an hour.
            && u[0] is 'm' or 'k' or 'g' or 'h' && span >= TimeSpan.FromDays(1) ? null : span;
    }

    private static DayOfWeek DayOf(string word) => word[..2] switch
    {
        "po" or "mo" => DayOfWeek.Monday, "wt" or "tu" => DayOfWeek.Tuesday, "sr" or "we" => DayOfWeek.Wednesday, "cz" or "th" => DayOfWeek.Thursday, "pi" or "fr" => DayOfWeek.Friday, "so" or "sa" => DayOfWeek.Saturday, _ => DayOfWeek.Sunday,
    };
    private static readonly string[] MonthNames = [.. Months[3..^1].Split('|')];
    private DateOnly? DateOf(Match m)
    {
        int day = int.Parse(m.Groups["d"].Value), month = m.Groups["mn"].Success ? Array.IndexOf(MonthNames, m.Groups["mn"].Value) % 12 + 1 : int.Parse(m.Groups["m"].Value);
        int year = m.Groups["y"].Success ? int.Parse(m.Groups["y"].Value) : Clock.Day(now, zone).Year;
        if (month is < 1 or > 12 || day < 1) return null;
        // The 29th of February without a year: the next one there is.
        if (!m.Groups["y"].Success) while (month == 2 && day == 29 && !DateTime.IsLeapYear(year)) year++;
        return day <= DateTime.DaysInMonth(year, month) ? new(year, month, day) : null;
    }
}
