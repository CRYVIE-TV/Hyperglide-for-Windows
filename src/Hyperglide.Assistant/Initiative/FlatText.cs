using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace Hyperglide.Assistant.Initiative;

/// <summary>Lower case without diacritics, letter for letter: a place in it is the same place in the original.</summary>
internal static class FlatText
{
    public static string Whole(string text) { try { return text.Normalize(); } catch (ArgumentException) { return text; } }

    public static string Of(string text) => string.Create(text.Length, text, static (into, from) =>
    {
        for (int i = 0; i < from.Length; i++) into[i] = Letter(from[i]);
    });
    private static char Letter(char c)
    {
        if (c < 128) return char.ToLowerInvariant(c);
        if (c is 'ł' or 'Ł') return 'l';
        if (c is '’' or '‘') return '\'';
        if (char.IsWhiteSpace(c)) return ' ';
        if (char.IsSurrogate(c)) return c;
        return char.ToLowerInvariant(c.ToString().Normalize(NormalizationForm.FormD)[0]);
    }

    /// <summary>On one line, without what nobody sees: a question must show all that is agreed to, and in its order.</summary>
    public static string Single(string text) => string.Join(' ', string.Concat(text.EnumerateRunes().Where(r => Rune.GetUnicodeCategory(r) != UnicodeCategory.Format)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A name before, a "please" there: they change nothing.</summary>
    public const string Polite = @"^(?:(?:(?:hej|hey|ok|okej)\s+)?d?[jz]ar[vw]is\s*[,.!?:]?\s*)?(?:(?:prosze|please)\s*,?\s*)?";
    public const string End = @"\s*(?:,?\s*(?:prosze|please|sir))?\s*[.!?]*\s*$";
    public const RegexOptions Plain = RegexOptions.CultureInvariant;
}
