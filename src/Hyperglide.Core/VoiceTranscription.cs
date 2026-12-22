namespace Hyperglide.Core;

// Pure decisions behind voice input: which text is sent, how long to wait for it, which languages a model covers, and which stretch
// of recorded audio an utterance is. The engines themselves live in Hyperglide.Voice.

public static class VoiceModels
{
    public static string DisplayName(this VoiceAccuracy model) => model == VoiceAccuracy.WhisperTurbo ? "Whisper large-v3-turbo" : "Parakeet TDT v3";
}

/// <summary>The languages of the on-device models, and which one to ask for.</summary>
public static class VoiceModelLanguages
{
    public static readonly IReadOnlySet<string> Parakeet = new HashSet<string>(
        "bg hr cs da nl en et fi fr de el hu it lv lt mt pl pt ro sk sl es sv ru uk".Split(' '));
    public static readonly IReadOnlySet<string> Whisper = new HashSet<string>((
        "en zh de es ru ko fr ja pt tr pl ca nl ar sv it id hi fi vi he uk el ms cs ro da hu ta no th ur hr bg lt la mi ml cy sk te fa lv bn sr az sl kn et mk br eu is hy "
        + "ne mn bs kk sq sw gl mr pa si km sn yo so af oc ka be tg sd gu am yi lo uz fo ht ps tk nn mt sa lb my bo tl mg as tt haw ln ha ba jw su yue").Split(' '));

    /// <summary>The model's language for a culture name ("en-IN", "pt_BR", "zh-Hans-CN"), or null when the model doesn't cover it.</summary>
    public static string? Language(string localeIdentifier, VoiceAccuracy model = VoiceAccuracy.ParakeetV3)
    {
        var code = string.Concat(localeIdentifier.Trim().TakeWhile(c => c is not ('-' or '_' or '@'))).ToLowerInvariant();
        if (model == VoiceAccuracy.WhisperTurbo) code = code switch { "nb" => "no", "iw" => "he", "in" => "id", "fil" => "tl", _ => code };
        return (model == VoiceAccuracy.WhisperTurbo ? Whisper : Parakeet).Contains(code) ? code : null;
    }
}

/// <summary>What came of asking the on-device model for an utterance's final text.</summary>
public abstract record ModelTranscript
{
    public sealed record Text(string Value) : ModelTranscript;
    /// <summary>Downloading, loading or warming up.</summary>
    public sealed record NotReady : ModelTranscript;
    /// <summary>No answer within the deadline.</summary>
    public sealed record TimedOut : ModelTranscript;
    /// <summary>The audio is longer than the model's window or partly gone from the buffer.</summary>
    public sealed record AudioUnavailable : ModelTranscript;
    public sealed record Failed(string Message) : ModelTranscript;
}

/// <summary>Which text an utterance is sent with: the final model's, or the live words the user saw while speaking.</summary>
public enum FinalTranscriptSource { Model, Live }

/// <summary>FallbackReason: why the model's text wasn't used (null when it was).</summary>
public sealed record FinalTranscriptChoice(string Text, FinalTranscriptSource Source, string? FallbackReason);

/// <summary>Picks the text a finished utterance is sent with: the final model's when it answered in time with something plausible,
/// otherwise the live words.</summary>
public static class FinalTranscriptDecision
{
    /// <summary>Longest wait for the model after the user paused; the live words are sent after that.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(800);
    /// <summary>More words per second of audio than anyone speaks means the decoder looped.</summary>
    internal const double MaxWordsPerSecond = 7;

    /// <param name="live">The live words for the utterance.</param>
    /// <param name="audioSeconds">Length of the audio the model transcribed.</param>
    public static FinalTranscriptChoice Choose(string live, ModelTranscript model, double audioSeconds)
    {
        live = live.Trim();
        var reason = model switch
        {
            ModelTranscript.Text t => Implausibility(t.Value.Trim(), live, audioSeconds),
            ModelTranscript.NotReady => "model not ready",
            ModelTranscript.TimedOut => "model too slow",
            ModelTranscript.AudioUnavailable => "audio unavailable",
            ModelTranscript.Failed f => "model failed: " + f.Message,
            _ => "unknown",
        };
        return reason is null ? new(((ModelTranscript.Text)model).Value.Trim(), FinalTranscriptSource.Model, null) : new(live, FinalTranscriptSource.Live, reason);
    }

    /// <summary>Why `text` looks like a decoding failure rather than what was said, or null when it looks fine.</summary>
    public static string? Implausibility(string text, string live, double audioSeconds)
    {
        var words = TranscriptWords.Split(text);
        if (words.Count == 0) return "empty";
        if (LongestRepeatRun(words) >= 4) return "repeated words";
        if (HasRepeatedPhrase(words)) return "repeated phrase";
        if (words.Count / Math.Max(audioSeconds, 0.5) > MaxWordsPerSecond) return "too many words for the audio";
        int liveCount = TranscriptWords.Split(live).Count;
        if (liveCount >= 4 && words.Count > liveCount * 3 + 4) return "much longer than the live text";
        // The clean transcript drops fillers and repeats, but never two thirds of a command.
        return liveCount >= 6 && words.Count * 3 < liveCount ? "much shorter than the live text" : null;
    }

    /// <summary>The longest run of one word repeated back to back ("no no no no" → 4), 0 for no words.</summary>
    internal static int LongestRepeatRun(IReadOnlyList<string> words)
    {
        int run = 0, longest = 0;
        for (int i = 0; i < words.Count; i++) longest = Math.Max(longest, run = i > 0 && words[i] == words[i - 1] ? run + 1 : 1);
        return longest;
    }

    /// <summary>A phrase of 2 to 6 words repeated three or more times back to back.</summary>
    internal static bool HasRepeatedPhrase(IReadOnlyList<string> words)
    {
        for (int length = 2; length <= 6; length++)
            for (int start = 0; start + length * 3 <= words.Count; start++)
                if (Enumerable.Range(start, length * 2).All(i => words[i] == words[i + length])) return true;
        return false;
    }
}

/// <summary>Splits transcripts into comparable words: lower case, punctuation removed (apostrophes inside words kept), abbreviations with
/// periods joined ("p.m." → "pm").</summary>
public static class TranscriptWords
{
    public static List<string> Split(string text) =>
    [
        // Hyphens and slashes separate words ("follow-up" → "follow up").
        .. text.ToLowerInvariant().Replace('’', '\'').Replace('-', ' ').Replace('/', ' ').SplitWords()
            .Select(t => string.Concat(t.Where(c => char.IsLetterOrDigit(c) || c == '\'')).Trim('\'')).Where(w => w.Length > 0),
    ];
}

/// <summary>Word error rate for comparing engines (the transcription bench).</summary>
public static class WordErrorRate
{
    /// <summary>Number words spelled out by some engines and written as digits by others.</summary>
    private static readonly Dictionary<string, string> Numbers = new[]
    {
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen",
        "seventeen", "eighteen", "nineteen", "twenty",
    }.Select((w, i) => (w, i)).Append(("thirty", 30)).Append(("forty", 40)).Append(("fifty", 50)).ToDictionary(p => p.Item1, p => p.Item2.ToString(CultureInfo.InvariantCulture));

    public static List<string> NormalizedWords(string text) => [.. TranscriptWords.Split(text).Select(w => Numbers.GetValueOrDefault(w, w))];

    /// <summary>Substitutions + deletions + insertions turning `reference` into `hypothesis`.</summary>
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
        var words = NormalizedWords(reference);
        return (EditDistance(words, NormalizedWords(hypothesis)), words.Count);
    }

    /// <summary>Errors per reference word (0 = perfect; can exceed 1 with many insertions).</summary>
    public static double Rate(string reference, string hypothesis)
    {
        var (errors, words) = Counts(reference, hypothesis);
        return words > 0 ? (double)errors / words : errors == 0 ? 0 : 1;
    }
}

/// <summary>The most recent stretch of mono audio, kept so a finished utterance can be transcribed again. Positions are absolute sample
/// indices since the recording started. Not thread-safe.</summary>
public sealed class AudioRing(int capacity)
{
    private readonly float[] storage = new float[capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity))];
    public int Capacity => storage.Length;
    /// <summary>Samples appended since creation.</summary>
    public long TotalWritten { get; private set; }
    /// <summary>The oldest absolute position still held.</summary>
    public long OldestAvailable => Math.Max(0, TotalWritten - Capacity);
    internal ReadOnlySpan<float> Storage => storage;

    public void Append(ReadOnlySpan<float> samples)
    {
        long position = TotalWritten;
        TotalWritten += samples.Length;
        if (samples.Length > Capacity)
        {
            position += samples.Length - Capacity;
            samples = samples[^Capacity..];
        }
        int head = (int)(position % Capacity), first = Math.Min(samples.Length, Capacity - head);
        samples[..first].CopyTo(storage.AsSpan(head));
        samples[first..].CopyTo(storage);
    }

    /// <summary>Erases what was recorded and starts over at position 0, in the same memory.</summary>
    public void Clear()
    {
        storage.AsSpan(0, (int)Math.Min(TotalWritten, Capacity)).Clear();
        TotalWritten = 0;
    }

    /// <summary>Samples from `start` up to `end` (absolute positions), or null if any of it is no longer (or not yet) held.</summary>
    public float[]? Samples(long start, long end)
    {
        if (start < OldestAvailable || end > TotalWritten || end < start) return null;
        var result = new float[end - start];
        if (result.Length == 0) return result;
        int from = (int)(start % Capacity), first = Math.Min(result.Length, Capacity - from);
        storage.AsSpan(from, first).CopyTo(result);
        storage.AsSpan(0, result.Length - first).CopyTo(result.AsSpan(first));
        return result;
    }
}

/// <summary>Which recorded samples belong to a finished utterance.</summary>
public static class UtteranceAudioWindow
{
    /// <summary>The longest utterance transcribed in one piece.</summary>
    public const double MaxSeconds = 35;
    /// <summary>Audio kept before the first sample loud enough to count as speech. Generous: in a noisy room the level detector can miss
    /// the first, softer words.</summary>
    public const double PreRollSeconds = 2;

    /// <summary>Absolute positions, or null when the utterance is longer than the window or its start is gone from the buffer.</summary>
    /// <param name="utteranceStart">Where this utterance began (the previous commit or the start of listening).</param>
    /// <param name="firstVoice">The first sample since then that sounded like speech, if any did.</param>
    /// <param name="end">Current position (the commit).</param>
    /// <param name="oldestAvailable">The oldest position the buffer still holds.</param>
    public static (long Start, long End)? Select(long utteranceStart, long? firstVoice, long end, long oldestAvailable, int sampleRate, double maxSeconds = MaxSeconds)
    {
        if (end <= utteranceStart) return null;
        // The earliest sample the model can get: held in the buffer and within one window of the end.
        long earliest = Math.Max(utteranceStart, Math.Max(oldestAvailable, end - (long)(maxSeconds * sampleRate)));
        long start = earliest;
        if (firstVoice is { } voice)
        {
            // Silence the user left before speaking is skipped, keeping the pre-roll before the speech.
            start = Math.Max(earliest, voice - (long)(PreRollSeconds * sampleRate));
            if (voice < start) return null; // The speech began before what the model can get.
        }
        // Without detected speech (quiet speech), the words are at the end, before the pause.
        return end > start ? (start, end) : null;
    }
}

public static class Timeouts
{
    /// <summary>Runs `operation` and returns its result, or null (default) if it hasn't finished after `timeout`. Work that ignores the
    /// cancellation, like a GPU inference, runs on and isn't waited for.</summary>
    /// <param name="delay">Waits for the timeout (tests).</param>
    public static async Task<T?> FirstResultAsync<T>(TimeSpan timeout, Func<CancellationToken, Task<T>> operation, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        using var stopWork = new CancellationTokenSource();
        using var stopTimer = new CancellationTokenSource();
        var token = stopWork.Token;
        var work = Task.Run(() => operation(token), CancellationToken.None);
        var timer = (delay ?? Task.Delay)(timeout, stopTimer.Token);
        if (await Task.WhenAny(work, timer).ConfigureAwait(false) == work)
        {
            stopTimer.Cancel();
            return await work.ConfigureAwait(false);
        }
        stopWork.Cancel();
        _ = work.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return default;
    }
}
