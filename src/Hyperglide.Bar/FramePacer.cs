using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
namespace Hyperglide.Bar;

/// <summary>Even frames for the bar's transparent windows. Windows doesn't tie those to the screen, so WPF falls back to
/// a message timer that ticks every 15–20 ms and animations stutter. While something moves, this asks for a frame with
/// each desktop refresh instead, up to about 150 a second. Nothing runs while the bar is still. UI thread only.</summary>
internal static class FramePacer
{
    /// <summary>Every refresh up to 150 Hz, every second one above.</summary>
    private const double Shortest = 0.0065;
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    private static readonly AutoResetEvent wake = new(false);
    private static Dispatcher? dispatcher;
    private static UIElement? nudge;
    private static int holds, pending;
    private static double until;
    private static volatile bool active;

    /// <summary>Paced until the matching Release.</summary>
    public static void Hold() { holds++; Start(); }
    public static void Release() { holds--; }
    /// <summary>Paced for this long.</summary>
    public static void For(double seconds) { until = Math.Max(until, Look.Now + seconds); Start(); }

    private static void Start()
    {
        if (active || Look.FrozenAt is not null || (dispatcher ?? Dispatcher.CurrentDispatcher) != Dispatcher.CurrentDispatcher) return;
        if (dispatcher is null)
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            nudge = new();
            nudge.Arrange(new(0, 0, 1, 1)); // Only an element that was laid out once can ask for it again.
            new Thread(Loop) { IsBackground = true, Name = "Hyperglide frames", Priority = ThreadPriority.AboveNormal }.Start();
        }
        active = true;
        wake.Set();
    }

    private static void Loop()
    {
        double last = 0;
        while (true)
        {
            if (!active) wake.WaitOne();
            // Returns with the next refresh; without a compositor (some remote sessions) it fails at once.
            if (DwmFlush() != 0) Thread.Sleep(15);
            double now = Look.Now;
            if (now - last < Shortest) { if (now - last < 0.001) Thread.Sleep(1); continue; }
            last = now;
            if (dispatcher!.HasShutdownStarted) return;
            // A slow frame is skipped, never queued up.
            if (Interlocked.Exchange(ref pending, 1) == 0) dispatcher.BeginInvoke(DispatcherPriority.Render, Frame);
        }
    }

    private static void Frame()
    {
        Volatile.Write(ref pending, 0);
        if (holds <= 0 && Look.Now >= until) { active = false; return; }
        nudge!.InvalidateArrange(); // Layout work makes WPF compose a frame now.
    }
}
