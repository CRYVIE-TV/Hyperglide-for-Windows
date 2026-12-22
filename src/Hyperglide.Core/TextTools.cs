using System.Runtime.CompilerServices;
namespace Hyperglide.Core;

internal static class CoreModule
{
#pragma warning disable CA2255 // Registers this library's strings whoever loads it first.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register() => L10n.Register(typeof(CoreModule).Assembly);
}

/// <summary>Ordinal string helpers: nothing here may depend on the Windows language.</summary>
internal static class TextTools
{
    public static bool Begins(this string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);
    public static bool Ends(this string s, string suffix) => s.EndsWith(suffix, StringComparison.Ordinal);
    public static bool Has(this string s, string part) => s.Contains(part, StringComparison.Ordinal);
    public static int R(double v) => (int)Math.Clamp(Math.Round(v, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
    public static bool IsNewline(char c) => c is '\n' or '\r' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029';
    public static string[] SplitWords(this string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    public static string CollapseSpaces(this string s) => string.Join(' ', s.SplitWords());

    /// <summary>The first `max - 1` characters and "…" when `s` is longer than `max` characters (text elements).</summary>
    public static string Shorten(this string s, int max)
    {
        if (s.Length <= max) return s;
        var info = new StringInfo(s);
        return info.LengthInTextElements <= max ? s : info.SubstringByTextElements(0, max - 1) + "…";
    }

    /// <summary>Words of letters (and digits when asked), in order.</summary>
    public static List<string> Words(string s, Func<char, bool> keep)
    {
        var result = new List<string>();
        int start = -1;
        for (int i = 0; i <= s.Length; i++)
        {
            bool inside = i < s.Length && keep(s[i]);
            if (inside && start < 0) start = i;
            else if (!inside && start >= 0) { result.Add(s[start..i]); start = -1; }
        }
        return result;
    }

    public static bool StartsWithWords(this IReadOnlyList<string> words, string[] phrase)
    {
        if (words.Count < phrase.Length) return false;
        for (int i = 0; i < phrase.Length; i++) if (words[i] != phrase[i]) return false;
        return true;
    }

    /// <summary>Lower case without diacritics ("Wyślij" is "wyslij"), invisible format characters removed unless kept.</summary>
    public static string Fold(string text, bool dropInvisible = true)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.IsAscii) { sb.Append((char)(rune.Value is >= 'A' and <= 'Z' ? rune.Value + 32 : rune.Value)); continue; }
            if (rune.Value is 'ł' or 'Ł') { sb.Append('l'); continue; }
            if (dropInvisible && Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format) continue;
            if (rune.Value == 0xFFFD) { sb.Append('\uFFFD'); continue; }
            foreach (var part in rune.ToString().Normalize(NormalizationForm.FormD).EnumerateRunes())
                if (Rune.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark) sb.Append(Rune.ToLowerInvariant(part).ToString());
        }
        return sb.ToString();
    }
}
