namespace Hyperglide.Voice;

/// <summary>Parakeet picks the language itself and hears a lone Polish "Tak." as Ukrainian "Так.". Text in another
/// script than the chosen language's is written back in Latin letters, by Polish spelling.</summary>
internal static class ScriptGuard
{
    private static readonly HashSet<string> Cyrillic = ["bg", "ru", "uk", "sr", "mk", "be", "kk", "mn", "tg", "tt", "ba"];
    private const string From = "абвгґдеёєжзиіїйклмнопрстуфхцчшщъыьэюя";
    private static readonly string[] To =
        "a b w g g d e jo je ż z i i ji j k l m n o p r s t u f ch c cz sz szcz  y  e ju ja".Split(' ');

    public static bool IsForeign(string text, string language) =>
        !Cyrillic.Contains(language) && text.Any(c => c is >= '\u0400' and <= '\u052F');

    public static string Latinized(string text, string language)
    {
        if (!IsForeign(text, language)) return text;
        var b = new System.Text.StringBuilder();
        foreach (char c in text)
        {
            int i = From.IndexOf(char.ToLowerInvariant(c));
            if (i < 0) { b.Append(c); continue; }
            var s = To[i];
            // "ье" and friends: the soft sign has no letter of its own here.
            b.Append(char.IsUpper(c) && s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s);
        }
        return b.ToString();
    }
}
