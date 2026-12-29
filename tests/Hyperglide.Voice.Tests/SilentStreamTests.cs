namespace Hyperglide.Voice.Tests;

public class SilentStreamTests
{
    private sealed class Stream
    {
        public double Now;
        public int Looks, Deaf;
        public bool Elsewhere;
        public Action? DuringGrace;
        public readonly SilentStream Watch;
        public Stream() => Watch = new(() => Now, () => { Looks++; return Elsewhere; }, s => { Now += s; DuringGrace?.Invoke(); }, () => Deaf++);
        /// <summary>A tick a second, with this in the microphone.</summary>
        public void Run(int seconds, float level) { for (int i = 0; i < seconds; i++) { Now++; Watch.Heard([0, level, -level]); Watch.Tick(); } }
    }

    [Fact]
    public void AStreamThatStaysSilentWhileTheDeviceHearsIsOpenedAgainOnce()
    {
        var s = new Stream();
        s.Run(20, 0.003f); // The noise of a quiet room.
        Assert.Equal((0, 0), (s.Looks, s.Deaf));
        s.Elsewhere = true;
        s.Run(2, 0);
        Assert.Equal(0, s.Deaf);
        s.Run(20, 0);
        Assert.Equal((1, 1), (s.Looks, s.Deaf));
    }

    [Fact]
    public void AMutedMicrophoneOrANoiseGateIsLeftAloneAndLookedAtSeldom()
    {
        var s = new Stream();
        s.Run(120, 0.0000009f); // A muted microphone isn't quite zero: -121 dB.
        Assert.Equal(0, s.Deaf);
        Assert.InRange(s.Looks, 8, 14);
        // The mixer changes to the other microphone after a long silence: found within seconds.
        s.Elsewhere = true;
        s.Run(11, 0);
        Assert.Equal(1, s.Deaf);
    }

    [Fact]
    public void WhoBeginsToSpeakDuringTheLookIsNotCutOff()
    {
        var s = new Stream { Elsewhere = true };
        s.DuringGrace = () => s.Watch.Heard([0.1f]);
        s.Run(4, 0);
        Assert.Equal((1, 0), (s.Looks, s.Deaf));
    }

    [Fact]
    public void NoBuffersAtAllCountAsSilence()
    {
        var s = new Stream { Elsewhere = true };
        for (int i = 0; i < 4; i++) { s.Now++; s.Watch.Tick(); }
        Assert.Equal(1, s.Deaf);
    }
}
