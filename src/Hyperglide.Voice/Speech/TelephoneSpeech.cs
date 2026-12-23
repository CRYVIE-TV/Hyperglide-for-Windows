using NAudio.Wave;
namespace Hyperglide.Voice;

/// <summary>Jarvis for a telephone line: the same voice, at 8 kHz.</summary>
public static class TelephoneSpeech
{
    public const int Rate = 8000;

    /// <summary>English; Windows' own voice when that of Jarvis isn't here. Null when there is none.</summary>
    public static async Task<float[]?> MakeAsync(JarvisVoice jarvis, string text)
    {
        var all = new List<float>();
        foreach (var piece in SpokenText.Pieces(text, "en-GB"))
            if ((await jarvis.SynthesizeAsync(piece, "en-GB").ConfigureAwait(false) ?? await SpeechVoices.SynthesizeAsync(piece, "en-GB").ConfigureAwait(false)) is { } wav)
            {
                all.AddRange(FromWav(wav));
                all.AddRange(new float[Rate / 5]);
            }
        return all.Count == 0 ? null : [.. all];
    }

    internal static float[] FromWav(byte[] wav, int to = Rate)
    {
        using var reader = new WaveFileReader(new MemoryStream(wav));
        var bytes = new byte[reader.Length];
        int length = reader.ReadAtLeast(bytes, bytes.Length, false), channels = reader.WaveFormat.Channels;
        var x = Pcm.ToFloat(bytes.AsSpan(0, length), reader.WaveFormat);
        var mono = new float[x.Length / channels];
        for (int i = 0; i < mono.Length; i++) for (int c = 0; c < channels; c++) mono[i] += x[i * channels + c] / channels;
        return reader.WaveFormat.SampleRate == to ? mono : Resample(mono, reader.WaveFormat.SampleRate, to);
    }

    /// <summary>Through a windowed sinc that lets nothing above 0.45 of the new rate fold back.</summary>
    internal static float[] Resample(float[] x, int rate, int to = Rate)
    {
        double step = (double)rate / to, cut = 2 * Math.Min(0.45 * to / rate, 0.45);
        int reach = (int)Math.Ceiling(24 / cut);
        var y = new float[(int)(x.Length / step)];
        for (int i = 0; i < y.Length; i++)
        {
            double at = i * step, sum = 0;
            for (int k = Math.Max(0, (int)at - reach + 1); k <= Math.Min(x.Length - 1, (int)at + reach); k++)
            {
                double d = k - at, a = Math.PI * d * cut;
                sum += x[k] * cut * (Math.Abs(a) < 1e-9 ? 1 : Math.Sin(a) / a) * (0.5 + 0.5 * Math.Cos(Math.PI * d / reach));
            }
            y[i] = (float)Math.Clamp(sum, -1, 1);
        }
        return y;
    }
}
