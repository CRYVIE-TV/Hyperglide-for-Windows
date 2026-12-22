namespace Hyperglide.Voice;

/// <summary>The most recent stretch of 16 kHz mono audio. Positions are absolute sample indices since the recording
/// started. Not thread-safe.</summary>
internal sealed class AudioRing(int capacity)
{
    internal readonly float[] Storage = new float[capacity];
    private int head;
    public long TotalWritten { get; private set; }
    public long OldestAvailable => Math.Max(0, TotalWritten - capacity);

    public void Append(ReadOnlySpan<float> samples)
    {
        TotalWritten += samples.Length;
        if (samples.Length > capacity) samples = samples[^capacity..];
        int first = Math.Min(samples.Length, capacity - head);
        samples[..first].CopyTo(Storage.AsSpan(head));
        samples[first..].CopyTo(Storage);
        head = (head + samples.Length) % capacity;
    }

    /// <summary>Zeroes what was recorded and starts over at 0 in the same memory.</summary>
    public void Clear()
    {
        Array.Clear(Storage);
        head = 0;
        TotalWritten = 0;
    }

    /// <summary>Null if any of the range is no longer (or not yet) held.</summary>
    public float[]? Samples(long from, long to)
    {
        if (from < OldestAvailable || to > TotalWritten || to < from) return null;
        var result = new float[to - from];
        if (result.Length == 0) return result;
        int index = (int)(((head - (TotalWritten - from)) % capacity + capacity) % capacity);
        int first = Math.Min(result.Length, capacity - index);
        Storage.AsSpan(index, first).CopyTo(result);
        Storage.AsSpan(0, result.Length - first).CopyTo(result.AsSpan(first));
        return result;
    }
}

/// <summary>Which recorded samples belong to a finished utterance.</summary>
internal static class UtteranceWindow
{
    public const int MaxSeconds = 35;
    /// <summary>Kept before the first voiced window. Generous: in a noisy room the detector misses soft first words.</summary>
    public const int PreRollSeconds = 2;

    /// <summary>Null: longer than the window, or its start is gone from the buffer.</summary>
    public static (long From, long To)? Select(long utteranceStart, long? firstVoice, long end, long oldestAvailable, int rate)
    {
        if (end <= utteranceStart) return null;
        long earliest = Math.Max(utteranceStart, Math.Max(oldestAvailable, end - (long)MaxSeconds * rate));
        long start = earliest;
        if (firstVoice is { } voice)
        {
            start = Math.Max(earliest, voice - (long)PreRollSeconds * rate);
            if (voice < start) return null;
        }
        return end > start ? (start, end) : null;
    }
}

/// <summary>Keeps the last 35 s of microphone audio in memory only and remembers where the current utterance began.
/// Record runs on the capture thread, the rest on the UI thread. One recorder serves every session: Erase zeroes it.</summary>
internal sealed class UtteranceRecorder
{
    public const int SampleRate = Resampler.SpeechRate;
    private readonly Lock gate = new();
    private readonly AudioRing ring = new(UtteranceWindow.MaxSeconds * SampleRate);
    private readonly Resampler resampler = new();
    private long utteranceStart;
    private long? firstVoice, peekEnd, firstVoiceAfterPeek;
    private int recording;

    /// <summary>Identifies what is recorded now; Erase changes it.</summary>
    public int Recording { get { lock (gate) return recording; } }
    public bool IsErased { get { lock (gate) return ring.TotalWritten == 0 && Array.TrueForAll(ring.Storage, s => s == 0); } }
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

    /// <summary>The utterance that just ended, or null (see <see cref="UtteranceWindow"/>); the next one starts here.</summary>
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
            if (UtteranceWindow.Select(utteranceStart, firstVoice, ring.TotalWritten, ring.OldestAvailable, SampleRate) is not { } range)
            {
                if (from is null) return null;
                range = (utteranceStart, ring.TotalWritten);
            }
            long start = Math.Max(range.From, Math.Max(from ?? 0, ring.OldestAvailable));
            return ring.Samples(start, ring.TotalWritten) is { } audio ? (audio, ring.TotalWritten) : null;
        }
    }

    public void Restart()
    {
        lock (gate) Begin(ring.TotalWritten, null);
    }

    private float[]? UtteranceSoFar() =>
        UtteranceWindow.Select(utteranceStart, firstVoice, ring.TotalWritten, ring.OldestAvailable, SampleRate) is { } r ? ring.Samples(r.From, r.To) : null;

    private void Begin(long position, long? voice)
    {
        utteranceStart = position;
        firstVoice = voice;
        peekEnd = firstVoiceAfterPeek = null;
    }
}
