namespace Hyperglide.Voice;

/// <summary>Finds a stream that has gone deaf. A mixer such as Sonar can change the microphone behind its own one: for Windows nothing happened, and what was open
/// may stay silent for good. Silence alone proves nothing (a muted microphone, a noise gate), so the device is listened to a second time beside it, and only when
/// sound comes there and not here the stream is opened again. A microphone the user has muted stays silent, and no other one is taken instead.</summary>
/// <param name="hearsElsewhere">Listens to the device for a moment on a stream of its own. Also true when another microphone should be open by now.</param>
internal sealed class SilentStream(Func<double> now, Func<bool> hearsElsewhere, Action<double> sleep, Action deaf)
{
    /// <summary>Softer than this is no sound at all: about -100 dBFS, far below the noise of any microphone.</summary>
    public const float Nothing = 0.00001f;
    internal const double FirstLook = 3, LongestPause = 10, Grace = 0.3;
    private double lastSound = now(), nextLook = now() + FirstLook, pause = FirstLook;
    private int looking;
    private volatile bool told;

    /// <summary>For every buffer, before anything is taken out of it. Capture thread.</summary>
    public void Heard(ReadOnlySpan<float> samples)
    {
        foreach (var s in samples)
            if (s is > Nothing or < -Nothing) { Volatile.Write(ref lastSound, now()); return; }
    }

    /// <summary>About once a second, on any thread; a look still under way is not joined by another.</summary>
    public void Tick()
    {
        if (told || Interlocked.Exchange(ref looking, 1) == 1) return;
        try
        {
            double at = now(), heard = Volatile.Read(ref lastSound);
            if (at - heard < FirstLook) { pause = FirstLook; nextLook = 0; return; }
            if (at < nextLook) return;
            if (hearsElsewhere())
            {
                sleep(Grace); // The user may just have begun to speak: then it comes here as well.
                if (Volatile.Read(ref lastSound) == heard) { told = true; deaf(); return; }
            }
            pause = Math.Min(LongestPause, pause * 2);
            nextLook = now() + pause;
        }
        finally { Volatile.Write(ref looking, 0); }
    }
}
