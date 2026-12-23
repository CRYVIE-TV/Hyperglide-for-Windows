using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>Tells the user from Jarvis' own voice, which the microphone hears from loudspeakers, by comparing the words with what is being read.</summary>
internal static class OwnVoice
{
    /// <summary>Sounds of a listener, and what the model makes of a cough: no reason to fall silent.</summary>
    private static readonly HashSet<string> Listening = [.. "mhm mm mmm hm hmm hmmm yhm yhy aha uhm uh um eh ehm ah oh oo ok okay okej yeah yea yep yes tak no dobra sir".Split(' ')];

    private static readonly HashSet<string> Sounds = [.. "mhm mm mmm hm hmm hmmm yhm yhy aha uhm uh um eh ehm ah oh oo".Split(' ')];

    /// <summary>In a conversation, where a lone "tak" is an answer.</summary>
    public static bool SaysSomething(string heard, bool complete) => TranscriptWords.Split(heard).Count(w => !Sounds.Contains(w)) >= (complete ? 1 : 2);

    private static bool Same(string a, string b) => a == b || Math.Min(a.Length, b.Length) >= 4
        && WordErrorRate.EditDistance([.. a.Select(c => c.ToString())], [.. b.Select(c => c.ToString())]) * 3 <= Math.Max(a.Length, b.Length);

    /// <summary>Most of the words come in the order in which they are being read. Also true without any word.</summary>
    public static bool Is(string heard, string read)
    {
        var (a, b) = (WordErrorRate.NormalizedWords(heard), WordErrorRate.NormalizedWords(read));
        var best = new int[a.Count + 1, b.Count + 1];
        for (int i = 1; i <= a.Count; i++)
            for (int j = 1; j <= b.Count; j++)
                best[i, j] = Same(a[i - 1], b[j - 1]) ? best[i - 1, j - 1] + 1 : Math.Max(best[i - 1, j], best[i, j - 1]);
        return best[a.Count, b.Count] * 5 >= a.Count * 3;
    }

    public static bool Shares(string heard, string read)
    {
        var words = WordErrorRate.NormalizedWords(read);
        return WordErrorRate.NormalizedWords(heard).Any(h => words.Any(r => Same(h, r)));
    }

    /// <summary>Without the words of his that the recording began with.</summary>
    /// <param name="certain">His voice was heard before; otherwise a single word may just as well be the user's.</param>
    public static string Without(string heard, string read, bool certain)
    {
        var words = WordErrorRate.NormalizedWords(read);
        var said = heard.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int own = said.TakeWhile(w => WordErrorRate.NormalizedWords(w) is var parts && parts.All(p => words.Any(r => Same(p, r)))).Count();
        if (own == 0 || own == 1 && !certain) return heard;
        var rest = string.Join(' ', said[own..]);
        return rest.Length == 0 ? "" : char.ToUpper(rest[0]) + rest[1..];
    }

    /// <summary>Words that take the floor.</summary>
    /// <param name="complete">Nothing more is coming, so one word is enough.</param>
    /// <param name="read">What is being read, when the microphone is known to hear it: then its words don't count, and one other may be misheard.</param>
    public static bool CutsIn(string heard, bool complete, string? read = null)
    {
        var words = TranscriptWords.Split(heard).Where(w => w.Length >= 3 && !Listening.Contains(w) && (read is null || !Shares(w, read))).Count();
        return words >= (complete && read is null ? 1 : 2);
    }
}
