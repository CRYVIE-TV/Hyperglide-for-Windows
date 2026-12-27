using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Goals;

/// <summary>"Do czerwca", "do końca roku", "do piątku", "by June 5": a day something is to be done by. On flat text.</summary>
internal static partial class GoalDates
{
    private const string Months = "stycznia|lutego|marca|kwietnia|maja|czerwca|lipca|sierpnia|wrzesnia|pazdziernika|listopada|grudnia|january|february|march|april|may|june|july|august|september|october|november|december";
    private const string Year = @"(?:,?\s+(?<y>20\d\d)(?!\d)(?:\s+roku|\s+r\.?(?!\p{L}))?)?", EndOf = @"(?:(?:samego\s+)?konca|(?:the\s+)?end\s+of)";
    private const string Day = @"(?:(?<y>20\d\d)-(?<m>\d\d)-(?<d>\d\d)|(?<d>\d{1,2})\.(?<m>\d{1,2})(?:\.(?<y>20\d\d))?|(?:the\s+)?(?<d>\d{1,2})(?:\.|st|nd|rd|th)?\s+(?:of\s+)?(?<mn>" + Months + ")" + Year + "|(?<mn>" + Months + @")\s+(?:the\s+)?(?<d>\d{1,2})(?!\d)(?:st|nd|rd|th)?" + Year
        + "|(?:(?<end>" + EndOf + @")\s+)?(?<mn>" + Months + ")" + Year + "|" + EndOf + @"\s+(?:(?:tego|biezacego|the|this)\s+)?(?<unit>roku|miesiaca|tygodnia|year|month|week)|" + EndOf + @"\s+(?<y>20\d\d)(?:\s+roku)?"
        + @"|(?<t>jutra|jutro|tomorrow)|(?<w>poniedzial(?:ku|ek)|wtor(?:ku|ek)|srod[ye]|czwart(?:ku|ek)|piat(?:ku|ek)|sobot[ye]|niedziel[ie]|monday|tuesday|wednesday|thursday|friday|saturday|sunday))(?![\p{L}\d])";
    [GeneratedRegex(@"\G(?:do|by|until|till|before)\s+" + Day, FlatText.Plain)] private static partial Regex Until();
    [GeneratedRegex(@"\G(?:(?:do|na|we?|by|until|till|before|on|due)\s+)?" + Day, FlatText.Plain)] private static partial Regex Any();

    /// <param name="mayBeBare">In a field for a day: also without a word before it.</param>
    public static (DateOnly Day, int End)? At(string flat, int start, DateOnly today, bool mayBeBare = false) =>
        (mayBeBare ? Any() : Until()).Match(flat, start) is { Success: true } m && Read(m, today) is { } day && day >= today ? (day, m.Index + m.Length) : null;

    /// <summary>The day at the end or the start of a text, and the text without it.</summary>
    public static (string Text, DateOnly? Day) Split(string text, DateOnly today)
    {
        text = FlatText.Whole(text).Trim();
        var flat = FlatText.Of(text);
        for (int i = 1; i < flat.Length; i++)
            if (flat[i - 1] is ' ' or ',' && At(flat, i, today) is { } last && flat[last.End..].Trim(' ', '.', '!').Length == 0) return (text[..i].TrimEnd(' ', ','), last.Day);
        return At(flat, 0, today) is { } first && text[first.End..].TrimStart(' ', ',', ':') is { Length: > 0 } rest ? (rest, first.Day) : (text, null);
    }
    /// <summary>A field that holds nothing but a day.</summary>
    public static DateOnly? Whole(string text, DateOnly today) => FlatText.Of(FlatText.Whole(text).Trim()) is var flat && At(flat, 0, today, true) is { } read && read.End == flat.Length ? read.Day : null;

    private static readonly string[] Names = Months.Split('|');
    private static DateOnly? Read(Match m, DateOnly today)
    {
        var g = m.Groups;
        if (g["t"].Success) return today.AddDays(1);
        if (g["w"].Success) return today.AddDays((DayOf(g["w"].Value) - (int)today.DayOfWeek + 7) % 7 is 0 ? 7 : (DayOf(g["w"].Value) - (int)today.DayOfWeek + 7) % 7);
        if (g["unit"].Success) return g["unit"].Value[0] switch
        {
            'r' or 'y' => new(today.Year, 12, 31), 'm' => EndOfMonth(today.Year, today.Month), _ => today.AddDays((7 - (int)today.DayOfWeek) % 7),
        };
        int year = g["y"].Success ? int.Parse(g["y"].Value) : today.Year;
        if (!g["mn"].Success && !g["m"].Success) return new(year, 12, 31);
        int month = g["mn"].Success ? Array.IndexOf(Names, g["mn"].Value) % 12 + 1 : int.Parse(g["m"].Value);
        if (month is < 1 or > 12) return null;
        // "By June" is before it begins.
        DateOnly? Of(int y) => g["end"].Success ? EndOfMonth(y, month) : !g["d"].Success ? new(y, month, 1) : int.Parse(g["d"].Value) is >= 1 and var d && d <= DateTime.DaysInMonth(y, month) ? new(y, month, d) : null;
        if (g["y"].Success) return Of(year);
        for (int y = year; y < year + 8; y++) if (Of(y) is { } day && day >= today) return day;
        return null;
    }
    private static DateOnly EndOfMonth(int year, int month) => new(year, month, DateTime.DaysInMonth(year, month));
    private static int DayOf(string w) => w[..2] switch { "po" or "mo" => 1, "wt" or "tu" => 2, "sr" or "we" => 3, "cz" or "th" => 4, "pi" or "fr" => 5, "so" or "sa" => 6, _ => 0 };
}
