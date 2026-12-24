using System.Text.RegularExpressions;
namespace Hyperglide.Phone;

/// <summary>"O 22:15", "jutro o ósmej rano", "w piątek o wpół do dziewiątej", "tomorrow at 8 pm": a time of day, on a 24-hour clock unless the
/// words say which half of the day is meant.</summary>
/// <param name="InDays">0 today, 1 tomorrow; null when no day was said.</param>
public sealed partial record ClockTime(TimeOnly Time, int? InDays = null, DayOfWeek? On = null)
{
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private enum Part { None, Morning, Later, Night }

    [GeneratedRegex(@"\b(?:(?<d0>dzi[sś]|dzisiaj|today|tonight|this(?=\s+(?:morning|afternoon|evening)))|(?<d2>pojutrze|(?:the\s+)?day\s+after\s+tomorrow)|(?<d1>jutro|tomorrow)|(?:(?:we?|on|na)\s+)?(?:(?<w1>poniedzia[lł]ek|monday)|(?<w2>wtorek|tuesday)|(?<w3>[sś]rod[eęa]|wednesday)|(?<w4>czwartek|thursday)|(?<w5>pi[aą]tek|friday)|(?<w6>sobot[eęa]|saturday)|(?<w0>niedziel[eęa]|sunday)))\b", Loose)] private static partial Regex Day();
    [GeneratedRegex(@"(?<![\p{L}])(?:(?<am>rano|z\s+rana|przed\s+po[lł]udniem|in\s+the\s+morning|morning)|(?<pm>wieczorem|wiecz[oó]r|po\s+po[lł]udniu|in\s+the\s+(?:evening|afternoon)|evening|afternoon)|(?<night>w\s+nocy|at\s+night)|(?<=\d\s*|[a-z]\s+)(?:(?<ap>a\.?\s?m)|(?<pp>p\.?\s?m))\.?)(?![\p{L}])", Loose)] private static partial Regex Half();
    [GeneratedRegex(@"^(?:(?:o|na|at|for|by)\s+)*(?:godz(?:in[eęa]|inie|\.)?\s*)?(?<clock>.+?)(?:\s*o\s*(?:'|’)?\s*clock)?$", Loose)] private static partial Regex Clock();
    [GeneratedRegex(@"^(?<h>\d{1,2})(?:\s*[:.]\s*(?<m>\d{2})|\s+(?<m>[0-5]\d))?$")] private static partial Regex Digits();
    [GeneratedRegex(@"^(?:w\s*)?p[oó][lł]\s+do\s+(?<h>.+)$", Loose)] private static partial Regex HalfTo();
    [GeneratedRegex(@"^(?:za\s+)(?<m>\S+(?:\s+pi[eę][cć])?)\s+(?<h>\S+(?:\s+(?:pierwsz|drug|trzeci)\S+)?)$|^(?<m>\S+(?:\s+five)?)\s+(?:minutes\s+)?to\s+(?<h>\S+)$", Loose)] private static partial Regex Before();
    [GeneratedRegex(@"^(?<m>\S+(?:\s+(?:pi[eę][cć]|five))?)\s+(?:minut\w*\s+|minutes\s+)?(?:po|past)\s+(?<h>.+)$", Loose)] private static partial Regex After();

    public static ClockTime? Of(string words)
    {
        words = words.Trim().ToLowerInvariant();
        bool isTonight = words.Contains("tonight", StringComparison.Ordinal);
        int? inDays = null;
        DayOfWeek? on = null;
        if (Day().Matches(words) is { Count: > 0 } days)
        {
            if (days.Count > 1) return null;
            var name = days[0].Groups.Cast<Group>().First(g => g.Success && g.Name.Length == 2 && g.Name[0] is 'd' or 'w').Name;
            if (name[0] == 'd') inDays = name[1] - '0'; else on = (DayOfWeek)(name[1] - '0');
            words = words.Remove(days[0].Index, days[0].Length);
        }
        var part = isTonight ? Part.Later : Part.None;
        bool isEnglishHalf = false;
        if (Half().Matches(words) is { Count: > 0 } halves)
        {
            if (halves.Count > 1) return null;
            var g = halves[0].Groups;
            isEnglishHalf = g["ap"].Success || g["pp"].Success;
            part = g["am"].Success || g["ap"].Success ? Part.Morning : g["night"].Success ? Part.Night : Part.Later;
            words = words.Remove(halves[0].Index, halves[0].Length);
        }
        words = Regex.Replace(words, @"[\s,]+", " ").Trim();
        if (words is "w południe" or "w poludnie" or "at noon" or "noon") return part == Part.None ? new(new(12, 0), inDays, on) : null;
        if (words is "o północy" or "o polnocy" or "at midnight" or "midnight") return new(new(0, 0), inDays == 0 ? null : inDays, on);
        if (Clock().Match(words) is not { Success: true } said || Read(said.Groups["clock"].Value) is not var (hour, minute)) return null;
        if (hour == 24 && minute == 0) hour = 0;
        if (hour > 23 || minute > 59) return null;
        switch (part)
        {
            case Part.Morning when hour == 12 && isEnglishHalf: hour = 0; break;
            case Part.Morning when hour >= 12: return null;
            case Part.Later when hour == 0 || hour == 12 && isTonight: return null;
            case Part.Later when hour < 12: hour += 12; break;
            case Part.Night when hour == 12: hour = 0; break;
            case Part.Night when hour is >= 8 and < 12: hour += 12; break;
            case Part.Night when hour is >= 6 and < 20: return null;
        }
        // "Tonight at one" is after midnight.
        if (inDays == 0 && part == Part.Night && hour < 6) inDays = null;
        return new(new(hour, minute), inDays, on);
    }

    private static (int Hour, int Minute)? Read(string clock)
    {
        if (Digits().Match(clock) is { Success: true } d) return (int.Parse(d.Groups["h"].Value), d.Groups["m"].Success ? int.Parse(d.Groups["m"].Value) : 0);
        if (HalfTo().Match(clock) is { Success: true } half) return Hour(half.Groups["h"].Value) is { } next ? (Previous(next), 30) : null;
        if (After().Match(clock) is { Success: true } after) return Minutes(after.Groups["m"].Value) is { } m && Hour(after.Groups["h"].Value) is { } h ? (h, m) : null;
        if (Before().Match(clock) is { Success: true } before && Minutes(before.Groups["m"].Value) is > 0 and < 60 and var left && Hour(before.Groups["h"].Value) is { } to) return (Previous(to), 60 - left);
        var words = clock.Split(' ');
        // "Dwudziestej drugiej piętnaście": as many words as make an hour, the rest are minutes.
        for (int count = Math.Min(2, words.Length); count > 0; count--)
            if (Hour(string.Join(' ', words[..count])) is { } hour)
            {
                if (count == words.Length) return (hour, 0);
                if (Minutes(string.Join(' ', words[count..])) is { } minute) return (hour, minute);
            }
        return null;
        static int Previous(int hour) => hour is 1 or 0 ? hour == 1 ? 12 : 23 : hour - 1;
    }

    private static readonly string[] Hours = ["pierwsz", "drug", "trzeci", "czwart", "piąt", "szóst", "siódm", "ósm", "dziewiąt", "dziesiąt", "jedenast", "dwunast", "trzynast", "czternast", "piętnast", "szesnast", "siedemnast", "osiemnast", "dziewiętnast", "dwudziest"];
    private static readonly string[] English = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];
    /// <summary>"Ósmej", "ósmą", "ósma"; "dwudziestej drugiej"; "ten"; or digits.</summary>
    private static int? Hour(string said)
    {
        if (said.Length <= 2 && int.TryParse(said, out int number)) return number is >= 0 and <= 23 ? number : null;
        if (Array.IndexOf(English, said) is >= 0 and var e) return e + 1;
        var words = said.Split(' ');
        if (words.Length > 2 || words.Any(w => One(w) is null)) return null;
        if (words.Length == 1) return One(words[0]);
        return One(words[0]) == 20 && One(words[1]) is >= 1 and <= 3 and var last ? 20 + last : null;
        static int? One(string word)
        {
            foreach (var end in new[] { "iej", "ej", "ią", "ą", "ia", "a" })
                if (word.EndsWith(end, StringComparison.Ordinal) && Array.FindIndex(Hours, h => h == word[..^end.Length] || h == word[..^end.Length] + "i") is >= 0 and var i) return i + 1;
            return null;
        }
    }
    private static int? Minutes(string said) => said is "kwadrans" or "quarter" or "a quarter" ? 15 : said is "half" ? 30
        : CallRequest.NumberOf(said) is >= 0 and < 60 and var n ? (int)n : null;

    /// <summary>When that is next. Null: the day was said, and there the time is over.</summary>
    public DateTimeOffset? Next(DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var day = On is { } on ? today.AddDays(((int)on - (int)today.DayOfWeek + 7) % 7) : today.AddDays(InDays ?? 0);
        var at = At(day);
        if (at > now) return at;
        return On is not null ? At(day.AddDays(7)) : InDays is null ? At(day.AddDays(1)) : null;
        DateTimeOffset At(DateOnly date)
        {
            var local = date.ToDateTime(Time);
            if (zone.IsInvalidTime(local)) local = local.AddHours(1); // Skipped as summer time begins.
            return new(local, zone.GetUtcOffset(local));
        }
    }
    /// <summary>Whether a planned call is the one these words name.</summary>
    public bool Names(DateTimeOffset planned, DateTimeOffset now, TimeZoneInfo zone)
    {
        DateTime local = TimeZoneInfo.ConvertTime(planned, zone).DateTime, today = TimeZoneInfo.ConvertTime(now, zone).Date;
        return local.Hour == Time.Hour && local.Minute == Time.Minute && (InDays is null || (local.Date - today).Days == InDays) && (On is null || local.DayOfWeek == On);
    }
}

/// <summary>How the time of a planned call is written, in the user's language, and said, in English.</summary>
public static class PlannedTime
{
    public static string Written(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var (local, days) = Local(at, now, zone);
        var time = local.ToString("t", L10n.Culture);
        return days switch { 0 => L10n.Format("phone.call.today", time), 1 => L10n.Format("phone.call.tomorrow", time), _ => L10n.Format("phone.call.on_day", local.ToString("dddd, d MMMM", L10n.Culture), time) };
    }
    public static string Said(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var (local, days) = Local(at, now, zone);
        return days switch { 0 => "today", 1 => "tomorrow", _ => "on " + local.DayOfWeek } + " at " + Words(local.Hour, local.Minute);
    }
    private static (DateTime, int) Local(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone).DateTime;
        return (local, (local.Date - TimeZoneInfo.ConvertTime(now, zone).Date).Days);
    }
    private static readonly string[] Units = ["", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"], Tens = ["", "", "twenty", "thirty", "forty", "fifty"];
    /// <summary>In words: the voice reads "22:15" as it likes.</summary>
    internal static string Words(int hour, int minute)
    {
        if (minute == 0 && hour is 0 or 12) return hour == 0 ? "midnight" : "noon";
        var minutes = minute == 0 ? "" : minute < 10 ? " oh " + Units[minute] : " " + (minute < 20 ? Units[minute] : (Tens[minute / 10] + " " + Units[minute % 10]).TrimEnd());
        return Units[(hour + 11) % 12 + 1] + minutes + (hour < 5 ? " at night" : hour < 12 ? " in the morning" : hour < 18 ? " in the afternoon" : " in the evening");
    }
}
