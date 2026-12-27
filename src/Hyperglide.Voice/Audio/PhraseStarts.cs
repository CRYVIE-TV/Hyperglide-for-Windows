namespace Hyperglide.Voice;

/// <summary>Where someone begins to speak after a short pause, or begins to speak above what else is going on (others from a loudspeaker, music).</summary>
internal static class PhraseStarts
{
    public const int Window = Resampler.SpeechRate / 20;
    /// <summary>So much louder than the 150 ms before. Within a sentence the voice hardly ever falls and rises that far for so long.</summary>
    private const double Rise = 12;
    private const double Quietest = -56;

    /// <summary>Positions in the sound (16 kHz mono), a moment before the first loud window: a "Dż" begins softly.</summary>
    public static List<int> In(ReadOnlySpan<float> audio)
    {
        var starts = new List<int>();
        int n = audio.Length / Window;
        Span<double> before = [Quietest, Quietest, Quietest, Quietest];
        for (int i = 0, last = -4; i < n; i++)
        {
            float power = System.Numerics.Tensors.TensorPrimitives.SumOfSquares(audio.Slice(i * Window, Window)) / Window;
            double level = Math.Max(Quietest, 10 * Math.Log10(power + 1e-12));
            // The window just before may already be the rise.
            if (level >= Math.Max(before[0], Math.Max(before[1], before[2])) + Rise && i - last > 3) { starts.Add(Math.Max(0, i - 1) * Window); last = i; }
            (before[0], before[1], before[2], before[3]) = (before[1], before[2], before[3], level);
        }
        return starts;
    }
}
