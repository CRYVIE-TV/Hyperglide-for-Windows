using System.Numerics;
namespace Hyperglide.Voice;

/// <summary>What makes the voice sound like a computer in the house: a little more clarity, a faint double and a short room.</summary>
internal static class JarvisSound
{
    private const double TailSeconds = 0.3, Loudness = 0.085;

    public static float[] Apply(ReadOnlySpan<float> voice, int rate)
    {
        var x = new float[voice.Length + (int)(TailSeconds * rate)];
        voice.CopyTo(x);
        HighPass(x, rate, 110);
        Peak(x, rate, 300, -2.5, 1);
        Peak(x, rate, 3200, 3.2, 0.9);

        var y = (float[])x.Clone();
        foreach (var (delay, swing, speed, gain) in new[] { (13, 0.7, 0.31, 0.22f), (21, 0.9, 0.23, 0.16f) })
            for (int i = 0; i < y.Length; i++)
            {
                double at = i - (delay + swing * Math.Sin(2 * Math.PI * speed * i / rate)) * rate / 1000;
                if (at < 0) continue;
                int k = (int)at;
                y[i] += gain * (float)(x[k] + (x[k + 1] - x[k]) * (at - k));
            }
        Room(x, y, rate);
        Level(y);
        return y;
    }

    private static void Room(float[] x, float[] y, int rate)
    {
        // Backwards, so each sample is one plain dot product with what came before it.
        var random = new Random(1);
        var room = new float[(int)(0.3 * rate)];
        double energy = 0;
        for (int i = 0; i < room.Length; i++)
        {
            double v = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()) * Math.Exp(-i / (0.055 * rate));
            energy += v * v;
            room[^(i + 1)] = (float)v;
        }
        float gain = (float)(0.16 / Math.Sqrt(energy));
        var padded = new float[room.Length - 1 + x.Length];
        x.CopyTo(padded, room.Length - 1);
        Parallel.For(0, y.Length, i =>
        {
            var sum = Vector<float>.Zero;
            int k = 0;
            for (; k <= room.Length - Vector<float>.Count; k += Vector<float>.Count) sum += new Vector<float>(room, k) * new Vector<float>(padded, i + k);
            float rest = Vector.Sum(sum);
            for (; k < room.Length; k++) rest += room[k] * padded[i + k];
            y[i] += gain * rest;
        });
    }

    /// <summary>Every sentence equally loud, with soft peaks.</summary>
    private static void Level(float[] y)
    {
        double sum = 0;
        int count = 0;
        foreach (var v in y) if (Math.Abs(v) > 0.01f) { sum += v * v; count++; }
        if (count == 0) return;
        float gain = (float)(Loudness / Math.Sqrt(sum / count));
        for (int i = 0; i < y.Length; i++) y[i] = MathF.Tanh(y[i] * gain * 1.1f) / 1.1f;
    }

    private static void HighPass(float[] x, int rate, double hz)
    {
        double w = 2 * Math.PI * hz / rate, a = Math.Sin(w) / (2 * 0.707), c = Math.Cos(w);
        Filter(x, (1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + a, -2 * c, 1 - a);
    }
    private static void Peak(float[] x, int rate, double hz, double db, double q)
    {
        double g = Math.Pow(10, db / 40), w = 2 * Math.PI * hz / rate, a = Math.Sin(w) / (2 * q), c = Math.Cos(w);
        Filter(x, 1 + a * g, -2 * c, 1 - a * g, 1 + a / g, -2 * c, 1 - a / g);
    }
    private static void Filter(float[] x, double b0, double b1, double b2, double a0, double a1, double a2)
    {
        double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double y = (b0 * x[i] + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2) / a0;
            (x2, x1, y2, y1) = (x1, x[i], y1, y);
            x[i] = (float)y;
        }
    }
}
