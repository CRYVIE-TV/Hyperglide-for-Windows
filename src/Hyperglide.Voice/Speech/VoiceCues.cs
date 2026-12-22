namespace Hyperglide.Voice;

public enum VoiceCue { Start, End }

/// <summary>Quiet two-note sounds for push-to-talk (upstream ZergCue): rising when the microphone opens, falling when it
/// closes. Synthesized here; no recorded samples.</summary>
public sealed class VoiceCues
{
    internal const int SampleRate = 48_000;
    private readonly ISoundOutput output;
    private CancellationTokenSource? playing;

    public VoiceCues() : this(new WasapiOutput()) { }
    internal VoiceCues(ISoundOutput output) => this.output = output;

    public void Play(VoiceCue cue)
    {
        Stop();
        playing = new();
        _ = output.PlayAsync(Wav(cue), playing.Token);
    }

    public void Stop()
    {
        playing?.Cancel();
        playing = null;
    }

    private readonly record struct Tone(double Start, double Duration, double From, double To, double Glide, double Gain, double Harmonic, double Attack, double Release);

    internal static float[] Samples(VoiceCue cue) => cue == VoiceCue.Start
        ? Render(0.110, 0.16, 0.008, 0.016,
            new(0.000, 0.062, 554.37, 587.33, 0.020, 0.85, 0.12, 0.012, 0.024),
            new(0.036, 0.074, 880.00, 880.00, 0, 0.95, 0.10, 0.012, 0.036))
        : Render(0.120, 0.145, 0.008, 0.018,
            new(0.000, 0.062, 783.99, 783.99, 0, 0.85, 0.12, 0.012, 0.024),
            new(0.038, 0.082, 587.33, 568.00, 0.082, 0.92, 0.08, 0.012, 0.042));

    internal static byte[] Wav(VoiceCue cue) => WavFile.Encode(Samples(cue), SampleRate);

    private static float[] Render(double duration, double gain, double fadeIn, double fadeOut, params ReadOnlySpan<Tone> tones)
    {
        var mix = new double[(int)Math.Round(duration * SampleRate)];
        foreach (var t in tones)
        {
            int start = (int)Math.Round(t.Start * SampleRate), end = Math.Min(mix.Length, (int)Math.Round((t.Start + t.Duration) * SampleRate));
            double phase = 0;
            for (int i = start; i < end; i++)
            {
                double time = (double)(i - start) / SampleRate;
                double ratio = t.Glide > 0 ? Math.Min(1, time / t.Glide) : 1;
                phase += 2 * Math.PI * (t.From + (t.To - t.From) * (0.5 - 0.5 * Math.Cos(Math.PI * ratio))) / SampleRate;
                mix[i] += ((1 - t.Harmonic) * Math.Sin(phase) + t.Harmonic * Math.Sin(2 * phase)) * Envelope(time, t.Duration, t.Attack, t.Release) * t.Gain;
            }
        }
        double peak = mix.Max(Math.Abs);
        return [.. mix.Select((v, i) => (float)(v * gain / peak * Envelope((double)i / SampleRate, duration, fadeIn, fadeOut)))];
    }

    private static double Envelope(double time, double duration, double attack, double release)
    {
        double value = 1, remaining = duration - time;
        if (time < attack) value *= 0.5 - 0.5 * Math.Cos(Math.PI * time / attack);
        if (remaining < release) value *= 0.5 - 0.5 * Math.Cos(Math.PI * Math.Max(0, remaining) / release);
        return value;
    }
}
