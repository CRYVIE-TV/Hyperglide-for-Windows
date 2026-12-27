using System.Globalization;
namespace Hyperglide.Assistant.Initiative;

/// <summary>Times and numbers as Jarvis says them, always in English, and as they are written, in the user's language.</summary>
internal static class Said
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly string[] Units = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty"], Tens = ["", "", "twenty", "thirty", "forty", "fifty"];

    public static string Count(int n) => n is >= 0 and <= 20 ? Units[n] : n.ToString(CultureInfo.InvariantCulture);
    public static string Count(int n, string one, string? many = null) => $"{Count(n)} {(n == 1 ? one : many ?? one + "s")}";

    /// <summary>In words: the voice reads "22:15" as it likes.</summary>
    public static string Time(TimeOnly t)
    {
        if (t.Minute == 0 && t.Hour is 0 or 12) return t.Hour == 0 ? "midnight" : "noon";
        var minutes = t.Minute == 0 ? "" : t.Minute < 10 ? " oh " + Units[t.Minute] : " " + (t.Minute < 20 ? Units[t.Minute] : Tens[t.Minute / 10] + (t.Minute % 10 == 0 ? "" : " " + Units[t.Minute % 10]));
        return Units[(t.Hour + 11) % 12 + 1] + minutes + (t.Hour < 5 ? " at night" : t.Hour < 12 ? " in the morning" : t.Hour < 18 ? " in the afternoon" : " in the evening");
    }
    public static string At(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var (local, days) = (Clock.Local(at, zone), Clock.Day(at, zone).DayNumber - Clock.Day(now, zone).DayNumber);
        return days switch { 0 => "today", 1 => "tomorrow", > 1 and < 7 => "on " + local.DayOfWeek, _ => local.ToString("'on' d MMMM", English) } + " at " + Time(TimeOnly.FromDateTime(local));
    }
    public static string At(When w, DateTimeOffset now, TimeZoneInfo zone) => w.Once is { } once ? At(once, now, zone)
        : (w.DayOfMonth > 0 ? "every month on day " + Count(w.DayOfMonth) : w.Days.Count == 7 ? "every day" : IsWorkWeek(w) ? "every weekday" : "every " + (w.Days.Count == 1 ? $"{w.Days[0]}" : string.Join(", ", w.Days.SkipLast(1)) + " and " + w.Days[^1])) + " at " + Time(w.Time);

    public static string Written(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var (local, days) = (Clock.Local(at, zone), Clock.Day(at, zone).DayNumber - Clock.Day(now, zone).DayNumber);
        var time = local.ToString("t", L10n.Culture);
        return days switch { -1 => L10n.Format("initiative.when.yesterday", time), 0 => L10n.Format("initiative.when.today", time), 1 => L10n.Format("initiative.when.tomorrow", time), _ => L10n.Format("initiative.when.day", local.ToString(days is > 300 or < -300 ? "dddd, d MMMM yyyy" : "dddd, d MMMM", L10n.Culture), time) };
    }
    public static string Written(When w, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (w.Once is { } once) return Written(once, now, zone);
        var time = Written(w.Time);
        return w.DayOfMonth > 0 ? L10n.Format("initiative.when.monthly", w.DayOfMonth, time) : w.Days.Count == 7 ? L10n.Format("initiative.when.daily", time) : IsWorkWeek(w) ? L10n.Format("initiative.when.weekdays", time)
            : L10n.Format("initiative.when.weekly", string.Join(", ", w.Days.Select(d => L10n.Culture.DateTimeFormat.GetDayName(d))), time);
    }
    public static string Written(TimeOnly t) => t.ToString("t", L10n.Culture);
    private static bool IsWorkWeek(When w) => w.Days.Count == 5 && !w.Days.Contains(DayOfWeek.Saturday) && !w.Days.Contains(DayOfWeek.Sunday);

    /// <summary>What the English voice may be given of words that came from elsewhere: only what is plainly English letters.</summary>
    public static bool IsReadable(string text) => text.Length is > 0 and <= 240 && text.All(c => c is >= ' ' and <= '~') && !text.Contains('@') && !text.Contains("://", StringComparison.Ordinal);
}
