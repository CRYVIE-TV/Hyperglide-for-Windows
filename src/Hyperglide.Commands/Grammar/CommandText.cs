using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
namespace Hyperglide.Commands;

internal static class ModuleSetup
{
    [ModuleInitializer]
    internal static void Register() => L10n.Register(typeof(ModuleSetup).Assembly);
}

/// <summary>A word of an utterance: its place in the original text and its spelling without case and diacritics.</summary>
public readonly record struct Token(int Start, int End, string Normalized);

/// <summary>Text helpers shared by every local grammar.</summary>
public static class CommandText
{
    private static readonly ConcurrentDictionary<string, Regex> Cache = new();
    internal static Regex Rx(string pattern) => Cache.GetOrAdd(pattern, p => new Regex(p, RegexOptions.CultureInvariant));
    internal static bool Matches(this string text, string pattern) => Rx(pattern).IsMatch(text);
    internal static string Sub(this string text, string pattern, string with) => Rx(pattern).Replace(text, with);

    /// <summary>Characters as the user sees them.</summary>
    internal static int Length(string text) => new StringInfo(text).LengthInTextElements;

    /// <summary>Lower case without diacritics ("Półkę" → "polke").</summary>
    public static string Fold(string text)
    {
        var decomposed = text.Replace('ł', 'l').Replace('Ł', 'l').Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) result.Append(c);
        return result.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    /// <summary>Splits text into normalized words with their original places, so that dictated words can be cut out verbatim.
    /// A decimal separator between digits ("6.3", "6,3") stays inside one word, normalized to a dot.</summary>
    public static List<Token> Tokenize(string text)
    {
        var result = new List<Token>();
        int start = -1;
        for (int i = 0; i < text.Length;)
        {
            int length = StringInfo.GetNextTextElementLength(text, i);
            bool decimalSeparator = text[i] is '.' or ',' && length == 1 && start >= 0 && i > 0 && char.IsAsciiDigit(text[i - 1])
                && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]);
            if (decimalSeparator || IsWord(text, i, length)) { if (start < 0) start = i; }
            else if (start >= 0) { Add(start, i); start = -1; }
            i += length;
        }
        if (start >= 0) Add(start, text.Length);
        return result;
        void Add(int from, int to) => result.Add(new(from, to, Fold(text[from..to].Replace(',', '.'))));
    }

    private static bool IsWord(string text, int index, int length)
    {
        for (int i = index; i < index + length;)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune)) return false;
            if (!Rune.IsLetterOrDigit(rune) && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)) return false;
            i += rune.Utf16SequenceLength;
        }
        return length > 0;
    }
    internal static bool IsWordAt(string text, int index) => IsWord(text, index, StringInfo.GetNextTextElementLength(text, index));

    internal static List<string> Words(this IEnumerable<Token> tokens) => [.. tokens.Select(t => t.Normalized)];
    internal static string[] SplitWords(this string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>words, from index at, begin with sequence.</summary>
    internal static bool StartsWith(this IReadOnlyList<string> words, int at, IReadOnlyList<string> sequence)
    {
        if (at < 0 || at + sequence.Count > words.Count) return false;
        for (int i = 0; i < sequence.Count; i++) if (words[at + i] != sequence[i]) return false;
        return true;
    }

    private const string QuoteMarks = "\"'`«»‘’‚‛“”„‟‹›⹂「」『』〝〞〟﹁﹂﹃﹄＂＇｢｣";
    public static bool ContainsQuotes(ReadOnlySpan<char> text) => text.IndexOfAny(QuoteMarks) >= 0;

    /// <summary>Drops the separators a dictated text starts with (":", ",", dashes) and the outer white space. Everything else
    /// stays as it was said.</summary>
    public static string CleanDictation(string tail)
    {
        // Dictation often puts a full stop after the command. ".git" and the like stay whole.
        if (tail.StartsWith(". ", StringComparison.Ordinal)) return tail[2..].Trim();
        int start = 0;
        while (start < tail.Length && (char.IsWhiteSpace(tail[start]) || tail[start] is ':' or ',' or '-' or '–' or '—')) start++;
        return tail[start..].Trim();
    }

    internal static bool HasContent(string text) => text.Any(char.IsLetterOrDigit);
    internal static bool HasNewline(string text) => text.AsSpan().IndexOfAny("\n\r\u000b\f\u0085\u2028\u2029") >= 0;
    internal static readonly char[] Newlines = ['\n', '\r', '\u000b', '\f', '\u0085', '\u2028', '\u2029'];
}
