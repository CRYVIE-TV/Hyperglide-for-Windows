namespace Hyperglide.Platform.Tests;

public class FullScreenTests
{
    private static readonly RectD Screen = new(0, 0, 2560, 1440);
    private const uint Popup = 0x80000000, Caption = 0xC00000, Frame = 0x40000;

    [Fact]
    public void Only_a_window_without_a_frame_over_everything_fills_the_screen()
    {
        Assert.True(FullScreenWatch.Fills(Screen, Screen, Popup, 0, "UnityWndClass"));
        Assert.True(FullScreenWatch.Fills(new(-1, -1, 2562, 1442), Screen, Popup, 8, "Game"));
        Assert.False(FullScreenWatch.Fills(new(0, 0, 2560, 1392), Screen, Popup, 0, "Game")); // Above the taskbar.
        Assert.False(FullScreenWatch.Fills(new(-8, -8, 2576, 1456), Screen, Caption | Frame, 0, "Notepad")); // Maximized with a hidden taskbar.
        Assert.False(FullScreenWatch.Fills(Screen, Screen, Popup, 0, "WorkerW")); // The desktop.
        Assert.False(FullScreenWatch.Fills(Screen, Screen, Popup, 0x20 | 0x80, "Overlay")); // Something that lets clicks through.
    }
}
