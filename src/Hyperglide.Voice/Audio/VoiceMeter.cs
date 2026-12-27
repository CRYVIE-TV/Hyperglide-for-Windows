namespace Hyperglide.Voice;

/// <summary>What was heard so far, counted in audio rather than by the clock: a late buffer is not silence.</summary>
internal record struct VoiceActivity()
{
    /// <summary>Goes up with every window that sounds like speech.</summary>
    public int VoicedWindows;
    public double VoicedSeconds;
    /// <summary>Quiet audio since the last such window (infinite when there was none).</summary>
    public double Silence = double.PositiveInfinity;
    /// <summary>How far the loudest window rose above the noise floor, on the 0…1 level scale.</summary>
    public float Loudest;
}

/// <summary>Energy well above an adaptive noise floor. Not thread-safe.</summary>
internal sealed class VoiceMeter(float maxInitialNoiseFloor = 1)
{
    public const double WindowSeconds = 0.05;
    /// <summary>~7.5 dB on the 0…1 scale.</summary>
    private const float VoiceMargin = 0.15f;
    private const float NoiseFloorRise = 0.01f;

    private float? noiseFloor;
    public VoiceActivity Activity = new();

    public static int WindowFrames(int rate) => Math.Max(1, (int)(rate * WindowSeconds));

    /// <summary>The next window. True when it sounds like a voice.</summary>
    public bool Add(float level, double seconds)
    {
        // The floor follows quiet windows down at once and louder steady noise up slowly.
        float floor = noiseFloor is { } f ? level < f ? level : f + (level - f) * NoiseFloorRise : Math.Min(level, maxInitialNoiseFloor);
        noiseFloor = floor;
        Activity.Loudest = Math.Max(Activity.Loudest, level - floor);
        if (level <= floor + VoiceMargin)
        {
            Activity.Silence += seconds;
            return false;
        }
        Activity.VoicedWindows++;
        Activity.VoicedSeconds += seconds;
        Activity.Silence = 0;
        return true;
    }

    /// <summary>The level of each window. The loudest channel counts: an interface can carry the microphone on any.</summary>
    public static List<(float Level, int Frames)> Levels(ReadOnlySpan<float> interleaved, int channels, int rate, float quietest = Quietest)
    {
        var levels = new List<(float, int)>();
        int frames = interleaved.Length / channels, window = WindowFrames(rate);
        for (int start = 0; start < frames;)
        {
            int end = Math.Min(frames, start + window);
            // A few leftover frames say nothing about loudness: they belong to the window before them.
            if (frames - end < window / 5) end = frames;
            float peak = 0;
            for (int c = 0; c < channels; c++)
            {
                float power = 0;
                for (int i = start; i < end; i++) { float s = interleaved[i * channels + c]; power += s * s; }
                peak = Math.Max(peak, power);
            }
            levels.Add((Normalized(MathF.Sqrt(peak / (end - start)), quietest), end - start));
            start = end;
        }
        return levels;
    }

    public const float Quietest = -50;
    /// <summary>RMS on a −50…0 dBFS scale: room noise sits near 0, normal speech around the middle.</summary>
    private static float Normalized(float rms, float quietest) => rms > 0 ? Math.Clamp((20 * MathF.Log10(rms) - quietest) / 50, 0, 1) : 0;

    /// <summary>Seconds of voice in a finished recording.</summary>
    public static double VoicedSeconds(ReadOnlySpan<float> samples, int rate = Resampler.SpeechRate)
    {
        var meter = new VoiceMeter(0.2f);
        foreach (var (level, frames) in Levels(samples, 1, rate)) meter.Add(level, (double)frames / rate);
        return meter.Activity.VoicedSeconds;
    }
}
