using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>A source of live words for the current utterance. UI thread.</summary>
internal interface ILiveWords
{
    /// <summary>The current utterance's text so far (replaces the previous value).</summary>
    Action<string>? OnText { get; set; }
    /// <summary>Called again with a new sink after the microphone restarts.</summary>
    void Attach(SpeechAudioSink sink);
    /// <summary>The words so far were sent: start the next utterance with no text.</summary>
    void StartNextUtterance();
    /// <summary>The recording so far was taken off the recorder, but its words stay.</summary>
    void KeepWords();
    void End();
}

/// <summary>Shows only changes that last: words two decodes agreed on stay until two others agree on something else.</summary>
internal sealed class StableWords
{
    private string[] previous = [], agreed = [];

    public string Add(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int same = Common(previous, words);
        if (same > 0 && (same >= agreed.Length || Common(agreed, words) < same)) agreed = words[..same];
        previous = words;
        return string.Join(' ', agreed.Concat(words.Skip(agreed.Length)));
    }
    private static int Common(string[] a, string[] b)
    {
        int n = 0;
        while (n < a.Length && n < b.Length && VoiceLanguages.Normalized(a[n]) == VoiceLanguages.Normalized(b[n])) n++;
        return n;
    }
}

/// <summary>Live words from the local model: the utterance so far is decoded again and again while there is new voice in
/// it. One decode at a time, never in the way of a final one. Long speech is fixed piece by piece at quiet spots, so a
/// decode stays short.</summary>
internal sealed class DecodedLiveWords(UtteranceRecorder recorder, Func<float[], Task<string?>> decode, Func<double> now, Func<double, Task> sleep) : ILiveWords
{
    private const double Tick = 0.1, Interval = 0.35, SegmentAfter = 8, SegmentLimit = 25, TrailingQuiet = 0.2;

    private SpeechAudioSink? sink;
    private StableWords stable = new();
    private string kept = "", current = "";
    private long? from;
    private int utterance, decodedWindows;
    private bool ended, running, sawQuiet;

    public Action<string>? OnText { get; set; }

    public void Attach(SpeechAudioSink newSink)
    {
        (sink, decodedWindows) = (newSink, 0);
        if (running) return;
        running = true;
        _ = Run();
    }

    public void StartNextUtterance()
    {
        utterance++;
        (kept, current, from, stable) = ("", "", null, new());
        decodedWindows = sink?.Activity.VoicedWindows ?? 0;
        sawQuiet = true;
    }

    public void KeepWords()
    {
        utterance++;
        (kept, current, from, stable) = (Join(kept, current), "", null, new());
    }

    public void End() => ended = true;

    private static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + " " + b;

    private async Task Run()
    {
        double next = 0;
        while (!ended)
        {
            await sleep(Tick);
            if (ended || now() < next || sink is null) continue;
            var activity = sink.Activity;
            bool quiet = activity.Silence >= TrailingQuiet;
            // Once more when it gets quiet: the last word had no end before.
            if (activity.VoicedWindows == decodedWindows && (sawQuiet || !quiet)) continue;
            if (activity.VoicedSeconds < UtteranceEnd.ShortestSpeech.TotalSeconds || recorder.Snapshot(from) is not { } snapshot) continue;
            double seconds = (double)snapshot.Audio.Length / UtteranceRecorder.SampleRate, began = now();
            if (seconds < 0.3) continue;
            int mine = utterance;
            var text = await decode(snapshot.Audio);
            Array.Clear(snapshot.Audio);
            if (ended) return;
            if (text is null) continue; // The model is busy: soon again.
            next = now() + Math.Max(Interval - (now() - began), (now() - began) / 2);
            if (mine != utterance) continue;
            (decodedWindows, sawQuiet) = (activity.VoicedWindows, quiet);
            text = text.Trim();
            if (seconds >= SegmentLimit || seconds >= SegmentAfter && quiet)
            {
                (kept, current, from, stable) = (Join(kept, text), "", snapshot.End, new());
                OnText?.Invoke(kept);
            }
            else if (text.Length > 0)
            {
                current = stable.Add(text);
                OnText?.Invoke(Join(kept, current));
            }
        }
    }
}
