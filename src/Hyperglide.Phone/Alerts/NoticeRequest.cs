using System.Text.RegularExpressions;
namespace Hyperglide.Phone;

public enum NoticeWish { List, Read, Mute, Unmute }

/// <summary>"Co mnie ominęło", "przeczytaj powiadomienia", "wycisz Discorda na godzinę". Only whole, plain forms: anything else is the assistant's to read.</summary>
/// <param name="App">As the user called it, maybe inflected; empty for all.</param>
/// <param name="For">How long to be silent; null when it wasn't said.</param>
public sealed partial record NoticeRequest(NoticeWish Wish, string App = "", TimeSpan? For = null)
{
    /// <summary>Just "przeczytaj": means the notifications only right after he told of them.</summary>
    public bool IsBare { get; init; }

    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Polite = @"^(?:(?:hej\s+)?jarvis\s*,?\s*)?(?:prosz[eę]\s*,?\s*|please\s*,?\s*)?", End = @"\s*(?:,?\s*(?:prosz[eę]|please|sir))?\s*[.!?]*\s*$";
    private const string App1 = @"(?<app>[\p{L}\d]+(?:\s+(?:canary|ptb|teams\w*))?)", Of1 = @"(?:\s+(?:z|ze|na|w|od|from|on|in)\s+" + App1 + ")", News = @"(?:powiadomienia|notifications)", Mails = @"(?:wiadomo[sś]ci|messages)";

    [GeneratedRegex(Polite + @"(?:co\s+(?:mnie\s+omin[eę][lł]o|przegapi[lł][ae]m)|what(?:\s+have\s+i|\s+did\s+i|(?:'|’)?ve\s+i)\s+miss(?:ed)?)" + Of1 + "?" + End, Loose)] private static partial Regex Missed();
    [GeneratedRegex(Polite + @"(?:(?:czy\s+)?(?:mam|s[aą]|przysz[lł]y)|jakie\s+(?:mam|s[aą])|(?:do\s+i\s+have|are\s+there))\s+(?:(?:jakie[sś]|nowe|any|new)\s+)*(?:" + News + Of1 + "?|" + Mails + Of1 + ")" + End, Loose)] private static partial Regex Any();
    [GeneratedRegex(Polite + @"(?:przeczytaj|poka[zż]|read|show)\s+(?:(?:mi|me|te|the|my|moje|nowe|new)\s+)*(?:" + News + Of1 + "?|" + Mails + Of1 + ")" + End, Loose)] private static partial Regex Reads();
    [GeneratedRegex(Polite + @"(?:przeczytaj|read)(?:\s+(?:je|j[aą]|to|them|it))?" + End, Loose)] private static partial Regex Bare();
    [GeneratedRegex(Polite + @"(?:wycisz|ucisz|mute|silence|snooze)\s+(?:(?:" + News + Of1 + "?)|" + App1 + @")(?:\s+(?:na|przez|for)\s+(?<time>.+?))?" + End, Loose)] private static partial Regex Mutes();
    [GeneratedRegex(Polite + @"(?:(?:odcisz|unmute)\s+(?:(?:" + News + Of1 + "?)|" + App1 + @")|(?:w[lł][aą]cz|przywr[oó][cć]|turn\s+on|resume)\s+(?:(?:z\s+powrotem|znowu|ponownie|the)\s+)*" + News + Of1 + @"?(?:\s+(?:z\s+powrotem|again))?)" + End, Loose)] private static partial Regex Unmutes();

    public static NoticeRequest? Of(string text)
    {
        text = text.Trim();
        if (text.Length > 200) return null;
        NoticeRequest From(NoticeWish wish, Match m) => new(wish, m.Groups["app"].Value);
        if (Missed().Match(text) is { Success: true } missed) return From(NoticeWish.List, missed);
        if (Any().Match(text) is { Success: true } any) return From(NoticeWish.List, any);
        if (Reads().Match(text) is { Success: true } reads) return From(NoticeWish.Read, reads);
        if (Bare().IsMatch(text)) return new(NoticeWish.Read) { IsBare = true };
        if (Unmutes().Match(text) is { Success: true } un) return From(NoticeWish.Unmute, un);
        if (Mutes().Match(text) is not { Success: true } mute) return null;
        if (!mute.Groups["time"].Success) return From(NoticeWish.Mute, mute);
        return CallRequest.Span(mute.Groups["time"].Value) is { } span ? From(NoticeWish.Mute, mute) with { For = span } : null;
    }

    /// <summary>"Discorda", "Discordzie", "WhatsAppa": the name with an ending.</summary>
    public bool Names(string app)
    {
        string said = App.ToLowerInvariant(), name = app.ToLowerInvariant();
        if (App.Length == 0 || said == name) return true;
        // "Teams" for Microsoft Teams.
        return !name.Contains(' ') ? Inflected(said, name) : !said.Contains(' ') && name.StartsWith("microsoft ", StringComparison.Ordinal) && Inflected(said, name["microsoft ".Length..]);
    }
    private static bool Inflected(string said, string name) => name.Length >= 4 && said.StartsWith(name, StringComparison.Ordinal) && said.Length <= name.Length + 3;
}
