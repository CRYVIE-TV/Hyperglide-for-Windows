using System.Text;
namespace Hyperglide.Voice;

// Pure decisions behind voice input (upstream UtteranceEnd.swift and VoiceTranscription.swift).

/// <summary>How long the microphone has to be quiet before an utterance counts as finished (VoiceCommitMode.Auto).
/// Seconds of quiet audio since the last voiced window.</summary>
internal static class UtteranceEnd
{
    /// <summary>The model starts on what was said so far, hoping that was all of it.</summary>
    public const double DecodeAfter = 0.3;
    public const double Silence = 0.6;
    /// <summary>For words that stop in the middle of a sentence (<see cref="OpenEndings"/>).</summary>
    public const double UnfinishedSilence = 1.2;
    /// <summary>Less voice than this is a click or a cough, not something that can end.</summary>
    public const double ShortestSpeech = 0.15;

    public static readonly IReadOnlySet<string> OpenEndings =
        new HashSet<string> { "i", "ale", "że", "oraz", "albo", "bo", "w", "na", "do", "z" };

    public static bool LooksUnfinished(string text) => TranscriptWords.Split(text) is [.., var last] && OpenEndings.Contains(last);

    /// <summary>The quiet needed after these words. The decoded text decides, unless the live words are at least as
    /// many: then the final pass may have dropped a dangling one.</summary>
    public static double Required(string live, string? decoded = null)
    {
        bool liveCounts = decoded is null || TranscriptWords.Split(live).Count >= TranscriptWords.Split(decoded).Count;
        return (decoded is not null && LooksUnfinished(decoded)) || (liveCounts && LooksUnfinished(live)) ? UnfinishedSilence : Silence;
    }
}

/// <summary>Languages the engines cover, and which one to ask for.</summary>
public static class VoiceLanguages
{
    private static readonly HashSet<string> Parakeet =
    [
        "bg", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "de", "el", "hu", "it",
        "lv", "lt", "mt", "pl", "pt", "ro", "sk", "sl", "es", "sv", "ru", "uk",
    ];
    private static readonly HashSet<string> Whisper = [.. (
        "en zh de es ru ko fr ja pt tr pl ca nl ar sv it id hi fi vi he uk el ms cs ro da hu ta no th ur hr bg lt la mi ml cy sk te fa lv " +
        "bn sr az sl kn et mk br eu is hy ne mn bs kk sq sw gl mr pa si km sn yo so af oc ka be tg sd gu am yi lo uz fo ht ps tk nn mt sa " +
        "lb my bo tl mg as tt haw ln ha ba jw su yue").Split(' ')];

    public static IReadOnlySet<string> Supported(VoiceAccuracy model) => model == VoiceAccuracy.ParakeetV3 ? Parakeet : Whisper;

    /// <summary>The model's language for "en-US", "pt_BR", "zh-Hans-CN"…, or null when the model doesn't cover it.</summary>
    public static string? For(string locale, VoiceAccuracy model)
    {
        var code = locale.Trim().Split('-', '_', '@')[0].ToLowerInvariant();
        if (model == VoiceAccuracy.WhisperTurbo && code == "nb") code = "no";
        return Supported(model).Contains(code) ? code : null;
    }

    /// <summary>The chosen speech locale, or the Windows display language.</summary>
    public static string Locale(AppSettings settings) =>
        settings.VoiceLocale.Trim() is { Length: > 0 } chosen ? chosen : System.Globalization.CultureInfo.CurrentUICulture.Name;
    public static string? For(AppSettings settings) => For(Locale(settings), settings.VoiceAccuracy);
}

public enum TranscriptStatus { Text, NotReady, TimedOut, AudioUnavailable, Failed }

/// <summary>What came of asking the model for an utterance's text.</summary>
public sealed record TranscriptOutcome(TranscriptStatus Status, string Value = "")
{
    public static readonly TranscriptOutcome NotReady = new(TranscriptStatus.NotReady);
    public static readonly TranscriptOutcome TimedOut = new(TranscriptStatus.TimedOut);
    public static readonly TranscriptOutcome AudioUnavailable = new(TranscriptStatus.AudioUnavailable);
    public static TranscriptOutcome Text(string text) => new(TranscriptStatus.Text, text);
    public static TranscriptOutcome Failed(string reason) => new(TranscriptStatus.Failed, reason);
    public bool IsText => Status == TranscriptStatus.Text;
}

/// <summary>Which text an utterance is sent with: the final decode's when plausible, else the live words.</summary>
internal static class FinalTranscriptDecision
{
    /// <summary>More words per second than anyone speaks means the decoder looped.</summary>
    private const double MaxWordsPerSecond = 7;

    public readonly record struct Choice(string Text, bool FromModel, string? FallbackReason);

    public static Choice Choose(string live, TranscriptOutcome model, double audioSeconds)
    {
        live = live.Trim();
        if (!model.IsText)
            return new(live, false, model.Status switch
            {
                TranscriptStatus.NotReady => "model not ready", TranscriptStatus.TimedOut => "model too slow",
                TranscriptStatus.AudioUnavailable => "audio unavailable", _ => "model failed: " + model.Value,
            });
        var text = model.Value.Trim();
        return Implausibility(text, live, audioSeconds) is { } reason ? new(live, false, reason) : new(text, true, null);
    }

    /// <summary>Why the text looks like a decoding failure rather than what was said, or null.</summary>
    public static string? Implausibility(string text, string live, double audioSeconds)
    {
        var words = TranscriptWords.Split(text);
        if (words.Count == 0) return "empty";
        if (LongestRepeatRun(words) >= 4) return "repeated words";
        if (HasRepeatedPhrase(words)) return "repeated phrase";
        if (words.Count / Math.Max(audioSeconds, 0.5) > MaxWordsPerSecond) return "too many words for the audio";
        int liveCount = TranscriptWords.Split(live).Count;
        if (liveCount >= 4 && words.Count > liveCount * 3 + 4) return "much longer than the live words";
        if (liveCount >= 6 && words.Count * 3 < liveCount) return "much shorter than the live words";
        return null;
    }

    private static int LongestRepeatRun(List<string> words)
    {
        int run = 1, longest = 1;
        for (int i = 1; i < words.Count; i++) longest = Math.Max(longest, run = words[i] == words[i - 1] ? run + 1 : 1);
        return longest;
    }

    /// <summary>A phrase of 2…6 words three or more times back to back.</summary>
    private static bool HasRepeatedPhrase(List<string> words)
    {
        for (int length = 2; length <= 6; length++)
            for (int start = 0; start + length * 3 <= words.Count; start++)
                if (Enumerable.Range(start, length * 2).All(i => words[i] == words[i + length])) return true;
        return false;
    }
}

/// <summary>Comparable words: lower case, no punctuation (apostrophes inside words kept), "p.m." → "pm".</summary>
internal static class TranscriptWords
{
    public static List<string> Split(string text)
    {
        var result = new List<string>();
        foreach (var token in text.ToLowerInvariant().Replace('’', '\'').Split([' ', '-', '/', '\t', '\r', '\n', '\u00a0'], StringSplitOptions.RemoveEmptyEntries))
        {
            var word = new string([.. token.Where(c => char.IsLetterOrDigit(c) || c == '\'')]).Trim('\'');
            if (word.Length > 0) result.Add(word);
        }
        return result;
    }

    /// <summary>Letters and digits only: what counts as new speech.</summary>
    public static string Normalized(string text)
    {
        var b = new StringBuilder(text.Length);
        foreach (char c in text) if (char.IsLetterOrDigit(c)) b.Append(char.ToLowerInvariant(c));
        return b.ToString();
    }
}

/// <summary>Word error rate for the bench.</summary>
internal static class WordErrorRate
{
    private static readonly Dictionary<string, string> Numbers = (
        "zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen twenty")
        .Split(' ').Select((w, i) => (w, i.ToString())).Concat([("thirty", "30"), ("forty", "40"), ("fifty", "50")])
        .ToDictionary(p => p.Item1, p => p.Item2);

    public static List<string> NormalizedWords(string text) => [.. TranscriptWords.Split(text).Select(w => Numbers.GetValueOrDefault(w, w))];

    public static int EditDistance(IReadOnlyList<string> reference, IReadOnlyList<string> hypothesis)
    {
        var previous = Enumerable.Range(0, hypothesis.Count + 1).ToArray();
        for (int i = 1; i <= reference.Count; i++)
        {
            var current = new int[hypothesis.Count + 1];
            current[0] = i;
            for (int j = 1; j <= hypothesis.Count; j++)
                current[j] = Math.Min(previous[j - 1] + (reference[i - 1] == hypothesis[j - 1] ? 0 : 1), Math.Min(previous[j], current[j - 1]) + 1);
            previous = current;
        }
        return previous[^1];
    }

    public static (int Errors, int Words) Counts(string reference, string hypothesis)
    {
        var r = NormalizedWords(reference);
        return (EditDistance(r, NormalizedWords(hypothesis)), r.Count);
    }

    public static double Rate(string reference, string hypothesis)
    {
        var (errors, words) = Counts(reference, hypothesis);
        return words > 0 ? (double)errors / words : errors == 0 ? 0 : 1;
    }
}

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
