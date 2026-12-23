namespace Hyperglide.Voice.Tests;

public sealed class TelephoneTests
{
    [Theory]
    [InlineData(24000)]
    [InlineData(22050)]
    public void SpeechKeepsItsPitchAndNothingFoldsBack(int rate)
    {
        float[] Tone(double hz) => [.. Enumerable.Range(0, rate).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * hz * i / rate)))];
        double Level(float[] x) => Math.Sqrt(x.Skip(400).SkipLast(400).Average(v => v * v));
        var y = TelephoneSpeech.Resample(Tone(1000), rate);
        Assert.InRange(y.Length, 7999, 8000);
        Assert.InRange(Level(y), 0.34, 0.37);
        Assert.InRange(y.Skip(400).Take(7000).Zip(y.Skip(401)).Count(p => p.First < 0 != p.Second < 0), 1740, 1760);
        Assert.True(Level(TelephoneSpeech.Resample(Tone(5000), rate)) < 0.004);
    }
}
