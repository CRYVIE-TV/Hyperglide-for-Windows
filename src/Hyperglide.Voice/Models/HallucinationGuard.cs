using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>What models write for silence and noise, learned from subtitles.</summary>
internal static class HallucinationGuard
{
    /// <summary>Nobody dictates these: dropped wherever they are the whole text or its last sentence.</summary>
    private static readonly string[] Credits =
    [
        "amara org", "napisy stworzone przez", "napisy wykonane przez", "napisy przez", "tłumaczenie i napisy", "subtitles by", "captions by",
        "subtitled by", "transcribed by", "translated by", "www mooji org", "untertitel", "sous titres", "sottotitoli",
    ];
    /// <summary>Things people do say, so they go only when there was hardly any voice for them.</summary>
    private static readonly HashSet<string> Farewells =
    [
        "dziękuję za oglądanie", "dziękuje za oglądanie", "dzięki za oglądanie", "dziękuję za uwagę", "dziękuję bardzo", "dziękuję", "dzięki",
        "do zobaczenia", "do zobaczenia w kolejnym odcinku", "do zobaczenia w następnym odcinku", "do zobaczenia w następnym filmie",
        "zapraszam do subskrypcji", "zapraszam do subskrybowania", "subskrybuj", "zostaw łapkę w górę",
        "thanks for watching", "thank you for watching", "thank you so much for watching", "thanks for listening", "thank you", "thank you very much",
        "please subscribe", "like and subscribe", "please like and subscribe", "see you in the next video", "see you next time", "bye", "bye bye",
        "you", "yeah", "so", "okay", "ok", "the", "a", "and", "no", "oh",
    ];
    private static readonly HashSet<string> Fillers = ["mhm", "mm", "mmm", "hm", "hmm", "hmmm", "uh", "um", "uhm", "eh", "ah", "e", "y", "yyy", "eee", "hum", "huh"];

    /// <summary>The text without what the model made up. <paramref name="voicedSeconds"/>: voice in the audio it was given.</summary>
    public static string Clean(string text, double voicedSeconds)
    {
        text = text.Trim();
        // Sound descriptions: "[muzyka]", "(applause)", "♪".
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|[♪♫]", " ");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        var words = TranscriptWords.Split(text);
        if (words.Count == 0) return "";
        if (words.All(Fillers.Contains) && voicedSeconds < 0.5) return "";
        if (Farewells.Contains(string.Join(' ', words)) && voicedSeconds < 0.12 * words.Count + 0.05) return "";
        // The last sentence.
        int cut = text.TrimEnd('.', '!', '?', '…', ' ').LastIndexOfAny(['.', '!', '?', '…', '\n']);
        // "Amara.org" has a period of its own.
        while (cut > 0 && cut + 1 < text.Length && !char.IsWhiteSpace(text[cut + 1])) cut = text.LastIndexOfAny(['.', '!', '?', '…', '\n'], cut - 1);
        var last = string.Join(' ', TranscriptWords.Split(text[(cut + 1)..].Replace('.', ' ')));
        if (Credits.Any(c => last.StartsWith(c) || last.EndsWith(c))) return cut > 0 ? Clean(text[..(cut + 1)], voicedSeconds) : "";
        return text;
    }
}
