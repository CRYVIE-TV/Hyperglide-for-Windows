namespace Hyperglide.Core;

/// <summary>The field of a messaging app in which Return sends. Its name says who gets the message ("Message #general", "Napisz do @Ala").</summary>
public static partial class ChatField
{
    [GeneratedRegex(@"(?:^|\s)([@#]\S.*)$")] private static partial Regex Sigil();
    [GeneratedRegex(@"^(?:message|(?:type|write|send|enter)(?: a)?(?: new)?(?: message)?|write|(?:wpisz|napisz|wyślij|wyslij)(?: nową| nowa)?(?: wiadomość| wiadomosc)?|wiadomość|wiadomosc)\s+(?:to|in|do|na|w)\s+(\S.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Named();
    [GeneratedRegex(@"^(?:\(\d+\+?\)|[•●*]|\p{So})\s*")] private static partial Regex Unread();

    /// <summary>Null when the name doesn't tell.</summary>
    public static string? Recipient(string label)
    {
        var name = ObservationFormatter.Clean(label, 200);
        var match = Named().Match(name) is { Success: true } named ? named : Sigil().Match(name);
        return match.Success && match.Groups[1].Value.Trim() is { Length: > 0 } who ? who : null;
    }

    /// <summary>Without the count of unread messages or the turning sign of a running program, which change by themselves.</summary>
    public static string Title(string title) => Unread().Replace(title.Trim(), "");

    /// <summary>Editors keep an invisible character in an empty field.</summary>
    public static bool IsBlank(string? text) => text is null || text.All(c => char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Control);
    public static bool HasText(string? text) => !IsBlank(text);
}
