using NAudio.Wave;
namespace Hyperglide.Voice;

/// <summary>How a voice swells, for the sphere on the desktop. The same sound always gives the same shape.</summary>
internal static class Loudness
{
    /// <summary>Quieter than the loud parts of the same sound by this much counts as silence, and so does this level anywhere.</summary>
    private const double Range = 32, Silence = -55;
    private const double Dark = 450, Bright = 2600;

    public static SoundShape Of(byte[] wav)
    {
        float[] x;
        int rate;
        try
        {
            using var reader = new WaveFileReader(new MemoryStream(wav));
            rate = reader.WaveFormat.SampleRate;
            x = TelephoneSpeech.FromWav(wav, rate);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IOException or InvalidOperationException or NotSupportedException) { return new([]); }
        int size = rate / SoundShape.Rate, count = size == 0 ? 0 : (x.Length + size - 1) / size;
        var all = new double[count]; var low = new double[count]; var high = new double[count];
        double a = 1 - Math.Exp(-2 * Math.PI * Dark / rate), b = 1 - Math.Exp(-2 * Math.PI * Bright / rate), below = 0, under = 0;
        for (int i = 0; i < x.Length; i++)
        {
            below += (x[i] - below) * a;
            under += (x[i] - under) * b;
            double over = x[i] - under;
            int step = i / size;
            all[step] += x[i] * x[i]; low[step] += below * below; high[step] += over * over;
        }
        var level = new double[count];
        for (int i = 0; i < count; i++) level[i] = 10 * Math.Log10(all[i] / size + 1e-12);
        var sorted = level.Order().ToArray();
        double loud = count == 0 ? 0 : sorted[(int)((count - 1) * 0.95)];
        var steps = new byte[count * SoundShape.Values];
        static byte Share(double value) => (byte)Math.Round(255 * Math.Clamp(value, 0, 1));
        for (int i = 0; i < count; i++)
        {
            double floor = Math.Max(loud - Range, Silence), amount = loud <= floor ? 0 : (level[i] - floor) / (loud - floor);
            if (amount <= 0) continue;
            steps[i * 3] = Share(Math.Pow(Math.Min(amount, 1), 1.4));
            steps[i * 3 + 1] = Share(low[i] / all[i] * 1.3);
            steps[i * 3 + 2] = Share(high[i] / all[i] * 1.8);
        }
        return new(steps);
    }
}
