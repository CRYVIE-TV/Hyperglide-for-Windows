namespace Hyperglide;

/// <summary>How the mouth looks while a sound is heard: for every step the opening, the width and the roundness, a byte each.</summary>
public sealed record MouthShapes(byte[] Steps)
{
    public const int Rate = 50, Values = 3;
    public double Seconds => (double)Steps.Length / Values / Rate;

    /// <summary>In between two steps; closed before and after the sound.</summary>
    public (float Open, float Wide, float Round) At(double seconds)
    {
        double at = seconds * Rate;
        int first = (int)Math.Floor(at);
        float part = (float)(at - first);
        float Value(int value) => (1 - part) * Step(first, value) + part * Step(first + 1, value);
        return (Value(0), Value(1), Value(2));
    }
    private float Step(int step, int value) => step < 0 || (step + 1) * Values > Steps.Length ? 0 : Steps[step * Values + value] / 255f;
}
