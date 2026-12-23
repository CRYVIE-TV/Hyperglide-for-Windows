namespace Hyperglide.Voice.Tests;

public class LoudnessTests
{
    private const int Rate = 24000;
    private static float[] Tone(double hertz, double seconds, double volume) => [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(i => (float)(volume * Math.Sin(2 * Math.PI * hertz * i / Rate)))];

    [Fact]
    public void The_shape_follows_the_sound()
    {
        var wav = WavFile.Encode([.. Tone(200, 0.5, 0.5), .. new float[Rate / 2], .. Tone(5000, 0.5, 0.5), .. Tone(200, 0.5, 0.05)], Rate);
        var shape = Loudness.Of(wav);
        Assert.Equal(2, shape.Seconds, 2);
        var (dark, silent, bright, soft) = (shape.At(0.25), shape.At(0.75), shape.At(1.25), shape.At(1.75));
        Assert.True(dark.Level > 0.9 && dark.Low > 0.8 && dark.High < 0.1);
        Assert.Equal((0f, 0f, 0f), silent);
        Assert.True(bright.Level > 0.9 && bright.Low < 0.1 && bright.High > 0.6);
        Assert.InRange(soft.Level, 0.05f, 0.5f);
        Assert.Equal(shape.Steps, Loudness.Of(wav).Steps);
    }

    [Fact]
    public void Silence_and_nonsense_have_no_shape()
    {
        Assert.All(Loudness.Of(WavFile.Encode(new float[Rate], Rate)).Steps, b => Assert.Equal(0, b));
        Assert.Empty(Loudness.Of([1, 2, 3]).Steps);
        Assert.Empty(Loudness.Of([]).Steps);
        Assert.Empty(Loudness.Of(WavFile.Encode(ReadOnlySpan<float>.Empty, Rate)).Steps);
    }

    [Fact]
    public async Task Each_piece_is_announced_and_a_stop_is_told()
    {
        var sound = new FakeSound();
        var told = new List<string>();
        var wav = WavFile.Encode(Tone(200, 0.2, 0.5), Rate);
        using var speaker = new ReplySpeaker(new AppSettings(null) { SpeakReplies = true }, sound, (_, _) => Task.FromResult<byte[]?>(wav), () => 0);
        speaker.Sounding += s => told.Add("sound " + s.Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        speaker.Hushed += () => told.Add("hush");
        speaker.Stop();
        Assert.Empty(told); // Nothing was heard.
        speaker.Speak("Done.");
        speaker.Stop();
        Assert.Equal(["sound 0.2", "hush"], told);
        // On the phone he is heard elsewhere.
        speaker.Call = new CallAudio(_ => Task.FromResult(true), () => { });
        speaker.Speak("Done.");
        await Task.Delay(50);
        Assert.Single(told, "sound 0.2");
    }
}
