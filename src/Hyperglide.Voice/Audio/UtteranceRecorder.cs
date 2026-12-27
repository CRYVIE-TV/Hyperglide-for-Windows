using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>Keeps the last 35 s of microphone audio in memory only and remembers where the current utterance began.
/// Record runs on the capture thread, the rest on the UI thread. One recorder serves every session: Erase zeroes it.</summary>
internal sealed class UtteranceRecorder
{
    public const int SampleRate = Resampler.SpeechRate;
    private readonly Lock gate = new();
    private readonly AudioRing ring = new((int)UtteranceAudioWindow.MaxSeconds * SampleRate);
    private readonly Resampler resampler = new();
    private long utteranceStart;
    private long? firstVoice, peekEnd, firstVoiceAfterPeek;
    private int recording;

    /// <summary>Identifies what is recorded now; Erase changes it.</summary>
    public int Recording { get { lock (gate) return recording; } }
    public bool IsErased { get { lock (gate) return ring.TotalWritten == 0; } }
    public double UtteranceSeconds { get { lock (gate) return (double)(ring.TotalWritten - utteranceStart) / SampleRate; } }

    public void Erase()
    {
        lock (gate)
        {
            ring.Clear();
            resampler.Reset();
            Begin(0, null);
            recording++;
        }
    }

    /// <summary>voicedFrame: the first frame (in the buffer's rate) that sounded like speech. Audio of another recording is dropped.</summary>
    public void Record(ReadOnlySpan<float> interleaved, int channels, int rate, int? voicedFrame, int? forRecording = null)
    {
        lock (gate)
        {
            if (forRecording is { } r && r != recording) return;
            var converted = resampler.Convert(interleaved, channels, rate);
            if (voicedFrame is { } frame)
            {
                long voice = ring.TotalWritten + (long)Math.Round((double)frame * SampleRate / rate);
                firstVoice ??= voice;
                if (peekEnd is not null) firstVoiceAfterPeek ??= voice;
            }
            ring.Append(converted);
            Array.Clear(converted);
        }
    }

    /// <summary>The utterance that just ended, or null (see <see cref="UtteranceAudioWindow"/>); the next one starts here.</summary>
    public float[]? TakeUtterance()
    {
        lock (gate)
        {
            var audio = UtteranceSoFar();
            Begin(ring.TotalWritten, null);
            return audio;
        }
    }

    /// <summary>The utterance up to now, without ending it.</summary>
    public float[]? PeekUtterance()
    {
        lock (gate)
        {
            peekEnd = ring.TotalWritten;
            firstVoiceAfterPeek = null;
            return UtteranceSoFar();
        }
    }

    /// <summary>The utterance was what PeekUtterance last returned: a voice that came in since belongs to the next one.</summary>
    public void EndUtteranceAtPeek()
    {
        lock (gate) Begin(peekEnd ?? ring.TotalWritten, firstVoiceAfterPeek);
    }

    /// <summary>For live words: the current utterance from a position on (null = its start), leaving everything as it is.</summary>
    public (float[] Audio, long End)? Snapshot(long? from)
    {
        lock (gate)
        {
            if (UtteranceAudioWindow.Select(utteranceStart, firstVoice, ring.TotalWritten, ring.OldestAvailable, SampleRate) is not { } range)
            {
                if (from is null) return null;
                range = (utteranceStart, ring.TotalWritten);
            }
            long start = Math.Max(range.Start, Math.Max(from ?? 0, ring.OldestAvailable));
            return ring.Samples(start, ring.TotalWritten) is { } audio ? (audio, ring.TotalWritten) : null;
        }
    }

    /// <summary>The latest sound of the current utterance and where it begins, on a grid of <paramref name="step"/>, so that the same moment has the same place next time.</summary>
    public (float[] Audio, long Start) Recent(double seconds, int step)
    {
        lock (gate)
        {
            long start = Math.Max(Math.Max(utteranceStart, ring.OldestAvailable), ring.TotalWritten - (long)(seconds * SampleRate));
            start = (start + step - 1) / step * step;
            return start < ring.TotalWritten && ring.Samples(start, ring.TotalWritten) is { } audio ? (audio, start) : ([], start);
        }
    }

    /// <summary>The utterance turns out to have begun here.</summary>
    public void BeginAt(long position) { lock (gate) Begin(position, position); }

    public void Restart()
    {
        lock (gate) Begin(ring.TotalWritten, null);
    }

    private float[]? UtteranceSoFar() =>
        UtteranceAudioWindow.Select(utteranceStart, firstVoice, ring.TotalWritten, ring.OldestAvailable, SampleRate) is { } r ? ring.Samples(r.Start, r.End) : null;

    private void Begin(long position, long? voice)
    {
        utteranceStart = position;
        firstVoice = voice;
        peekEnd = firstVoiceAfterPeek = null;
    }
}
