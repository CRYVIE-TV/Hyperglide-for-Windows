using System.Text;
using System.Text.RegularExpressions;
namespace Hyperglide.Voice;

/// <summary>A reply as it is said aloud: without marks nobody pronounces, in pieces of about a sentence.</summary>
internal static partial class SpokenText
{
    /// <summary>Shorter pieces sound chopped, so they join the next one.</summary>
    private const int Shortest = 24;
    /// <summary>A longer sentence is made in parts, or its first word would take seconds.</summary>
    private const int Longest = 130;

    public static IReadOnlyList<string> Pieces(string text, string language = "pl-PL")
    {
        List<string> pieces = [];
        var piece = "";
        text = Degrees().Replace(text, m => (language.StartsWith("pl") ? " stopni" : " degrees") + (m.Groups[1].Success ? " " : ""));
        foreach (var raw in Clean(text).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length > 0 && char.IsLetterOrDigit(line[^1])) line += "."; // A line without a full stop still ends there.
            foreach (var sentence in SentenceEnd().Split(line).SelectMany(Parts))
            {
                if (!sentence.Any(char.IsLetterOrDigit)) continue;
                piece = piece.Length == 0 ? sentence.Trim() : piece + " " + sentence.Trim();
                if (piece.Length >= Shortest) { pieces.Add(piece); piece = ""; }
            }
        }
        if (piece.Length > 0) pieces.Add(piece);
        return pieces;
    }

    /// <summary>A long sentence, cut after commas.</summary>
    private static IEnumerable<string> Parts(string sentence)
    {
        while (sentence.Length > Longest)
        {
            int cut = sentence.LastIndexOf(", ", Longest, StringComparison.Ordinal);
            if (cut < Shortest) break;
            yield return sentence[..(cut + 1)];
            sentence = sentence[(cut + 2)..];
        }
        yield return sentence;
    }

    private static string Clean(string text)
    {
        text = Link().Replace(text, "$1");
        text = Address().Replace(text, m => m.Groups[1].Value);
        var said = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
            if (rune.Value is '*' or '`' or '#' or '_' or '|' or '>' or '•') said.Append(' ');
            else if (rune.Value == '\n' || Rune.GetUnicodeCategory(rune) is not (System.Globalization.UnicodeCategory.OtherSymbol or System.Globalization.UnicodeCategory.Control
                or System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.Format)) said.Append(rune);
        return Spaces().Replace(said.ToString(), " ");
    }

    [GeneratedRegex(@"(?<=[.!?…][""”»)]?)\s+(?=[\p{Lu}\d„“""«(])")] private static partial Regex SentenceEnd();
    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")] private static partial Regex Link();
    [GeneratedRegex(@"https?://(?:www\.)?([^\s/?#]+)[^\s,;)]*")] private static partial Regex Address();
    /// <summary>The group tells that a letter follows ("20°F").</summary>
    [GeneratedRegex(@"\s?°(?:\s?C\b)?((?=\p{L}))?")] private static partial Regex Degrees();
    [GeneratedRegex(@"[^\S\n]+")] private static partial Regex Spaces();
}
