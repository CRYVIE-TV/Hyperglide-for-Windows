namespace Hyperglide;

/// <summary>How a sound swells while it is heard: for every step its loudness, and how much of it is dark and bright, a byte each.</summary>
public sealed record SoundShape(byte[] Steps)
{
    public const int Rate = 50, Values = 3;
    public double Seconds => (double)Steps.Length / Values / Rate;

    /// <summary>In between two steps; silent before and after the sound.</summary>
    public (float Level, float Low, float High) At(double seconds)
    {
        double at = seconds * Rate;
        int first = (int)Math.Floor(at);
        float part = (float)(at - first);
        float Value(int value) => (1 - part) * Step(first, value) + part * Step(first + 1, value);
        return (Value(0), Value(1), Value(2));
    }
    private float Step(int step, int value) => step < 0 || (step + 1) * Values > Steps.Length ? 0 : Steps[step * Values + value] / 255f;
}
