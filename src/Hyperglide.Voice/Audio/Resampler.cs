namespace Hyperglide.Voice;

/// <summary>Turns a stream of captured buffers into 16 kHz mono, keeping the filter's state between buffers.
/// Windowed-sinc, so no sample at the start is lost or shifted; about a millisecond of the end is held back.
/// Rebuilds itself when the input format changes. Not thread-safe.</summary>
internal sealed class Resampler(int outputRate = Resampler.SpeechRate)
{
    public const int SpeechRate = 16_000;
    private const int ZeroCrossings = 12;

    private int inputRate, channels, half, up, down;
    private float[][] phases = [];
    private float[] history = [];
    private int historyCount;
    /// <summary>Input position (in 1/up samples, relative to history[0]) of the next output sample.</summary>
    private long next;

    public void Reset()
    {
        Array.Clear(history);
        inputRate = historyCount = 0;
        next = 0;
    }

    private void Configure(int rate, int channelCount)
    {
        (inputRate, channels) = (rate, channelCount);
        int g = (int)System.Numerics.BigInteger.GreatestCommonDivisor(rate, outputRate);
        (up, down) = (outputRate / g, rate / g);
        double cutoff = Math.Min(1.0, (double)outputRate / rate) * 0.94;
        half = (int)Math.Ceiling(ZeroCrossings / cutoff);
        phases = new float[up][];
        for (int p = 0; p < up; p++)
        {
            var taps = new float[2 * half];
            double sum = 0;
            for (int i = 0; i < taps.Length; i++)
            {
                double x = i - (half - 1) - (double)p / up;
                double window = 0.5 + 0.5 * Math.Cos(Math.PI * Math.Clamp(x / half, -1, 1));
                double value = (x == 0 ? 1 : Math.Sin(Math.PI * cutoff * x) / (Math.PI * cutoff * x)) * window;
                taps[i] = (float)value;
                sum += value;
            }
            for (int i = 0; i < taps.Length; i++) taps[i] = (float)(taps[i] / sum);
            phases[p] = taps;
        }
        history = new float[Math.Max(rate, 2 * half)];
        historyCount = half - 1; // Silence before the first sample.
        next = 0;
    }

    /// <summary>Several channels are averaged.</summary>
    public float[] Convert(ReadOnlySpan<float> interleaved, int channelCount, int rate)
    {
        if (channelCount < 1 || rate < 1) return [];
        int frames = interleaved.Length / channelCount;
        if (frames == 0) return [];
        if (rate == outputRate && channelCount == 1) return interleaved.ToArray();
        if (rate != inputRate || channelCount != channels) Configure(rate, channelCount);

        if (history.Length < historyCount + frames) Array.Resize(ref history, historyCount + frames + rate / 10);
        for (int i = 0, at = 0; i < frames; i++)
        {
            float sum = 0;
            for (int c = 0; c < channelCount; c++) sum += interleaved[at++];
            history[historyCount++] = sum / channelCount;
        }
        if (rate == outputRate)
        {
            var mono = history.AsSpan(half - 1, frames).ToArray();
            historyCount = half - 1;
            return mono;
        }
        var output = new List<float>((int)((long)frames * outputRate / rate) + 2);
        while (next / up + 2 * half <= historyCount)
        {
            var taps = phases[next % up];
            var window = history.AsSpan((int)(next / up), taps.Length);
            output.Add(System.Numerics.Tensors.TensorPrimitives.Dot(window, taps));
            next += down;
        }
        int used = (int)Math.Min(next / up, historyCount);
        history.AsSpan(used, historyCount - used).CopyTo(history);
        history.AsSpan(historyCount - used, used).Clear();
        historyCount -= used;
        next -= (long)used * up;
        return [.. output];
    }
}
