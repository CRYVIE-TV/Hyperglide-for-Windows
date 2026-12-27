namespace Hyperglide.Platform;

/// <summary>Notices a game, a film or a presentation that fills a screen, also one in a window without a frame, and remembers it while the
/// user works on another screen. One thread at a time.</summary>
public sealed class FullScreenWatch
{
    private HWND filled;

    public bool Look()
    {
        var front = Win.Foreground;
        if (Fills(front)) filled = front;
        else if (!filled.IsNull && !Fills(filled)) filled = default;
        return !filled.IsNull || Presence.IsFullScreen;
    }

    /// <summary>Only what is in front counts, not a film on another screen.</summary>
    public static bool IsFrontFull => Fills(Win.Foreground);

    private static bool Fills(HWND h)
    {
        if (!Win.IsShown(h) || PInvoke.IsIconic(h) || Win.Pid(h) == Win.OwnPid) return false;
        return Display.Of(PInvoke.MonitorFromWindow(h, Windows.Win32.Graphics.Gdi.MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST)) is { } screen
            && Fills(Win.Frame(h), screen.Frame, (uint)Win.Style(h), (uint)Win.ExStyle(h), Win.ClassName(h));
    }

    /// <summary>A window over the whole screen, taskbar included. One with a title bar or a frame to resize is only a large window, and the desktop is none.</summary>
    internal static bool Fills(RectD window, RectD screen, uint style, uint extended, string name)
    {
        const uint caption = 0xC00000, frame = 0x40000, transparent = 0x20, tool = 0x80, noActivate = 0x8000000;
        return window.MinX <= screen.MinX && window.MinY <= screen.MinY && window.MaxX >= screen.MaxX && window.MaxY >= screen.MaxY
            && (style & caption) != caption && (style & frame) == 0 && (extended & (transparent | tool | noActivate)) == 0
            && name is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow" or "Windows.UI.Core.CoreWindow" or "MultitaskingViewFrame" or "ForegroundStaging");
    }
}
