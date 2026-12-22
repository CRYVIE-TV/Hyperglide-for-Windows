namespace Hyperglide.Core;

/// <summary>Why an utterance was sent when it was (`commitReason` in the latency log).</summary>
public enum UtteranceEndReason { Silence, FixedPause, Conjunction }

/// <summary>How long the microphone has to be quiet before an utterance counts as finished (VoiceCommitMode.Auto). All times are quiet
/// audio since the last voiced window.</summary>
public static class UtteranceEnd
{
    /// <summary>The model starts on what was said so far, hoping that was all of it.</summary>
    public static readonly TimeSpan DecodeAfter = TimeSpan.FromSeconds(0.3);
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(0.6);
    /// <summary>For words that stop in the middle of a sentence (OpenEndings).</summary>
    public static readonly TimeSpan UnfinishedSilence = TimeSpan.FromSeconds(1.2);
    /// <summary>Less voice than this is a click or a cough, not something that can end.</summary>
    public static readonly TimeSpan ShortestSpeech = TimeSpan.FromSeconds(0.15);

    /// <summary>Nobody ends a sentence with these words: more is coming. Lower case.</summary>
    public static readonly IReadOnlySet<string> OpenEndings = new HashSet<string> { "i", "ale", "że", "oraz", "albo", "bo", "w", "na", "do", "z" };

    public static bool LooksUnfinished(string text) => TranscriptWords.Split(text) is [.., var last] && OpenEndings.Contains(last);

    /// <summary>The quiet needed after these words.</summary>
    /// <param name="live">The live words so far. They lag behind the audio.</param>
    /// <param name="decoded">The final model's text of all audio so far, when there is one. It decides, unless the live words are at
    /// least as many: then the model may have dropped a dangling one.</param>
    public static (TimeSpan Silence, UtteranceEndReason Reason) Required(string live, string? decoded = null)
    {
        bool liveCounts = decoded is null || TranscriptWords.Split(live).Count >= TranscriptWords.Split(decoded).Count;
        return (decoded is not null && LooksUnfinished(decoded)) || (liveCounts && LooksUnfinished(live))
            ? (UnfinishedSilence, UtteranceEndReason.Conjunction) : (Silence, UtteranceEndReason.Silence);
    }
}
