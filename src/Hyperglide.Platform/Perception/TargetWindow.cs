namespace Hyperglide.Platform;

/// <summary>The window the agent works in: the one in front, or the last other one while Hyperglide itself is in front.</summary>
public sealed class ForegroundTracker : IDisposable
{
    private readonly WINEVENTPROC callback; // Kept alive for Windows.
    private readonly Windows.Win32.UI.Accessibility.HWINEVENTHOOK hook;
    private HWND last;
    internal event Action<nint>? Activated;

    /// <summary>Needs a message loop on the creating thread (the UI thread); without one the window order decides.</summary>
    public ForegroundTracker()
    {
        callback = (_, _, h, _, _, _, _) => Note(h);
        hook = PInvoke.SetWinEventHook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND, default, callback, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);
        Note(Win.Foreground);
    }

    private void Note(HWND h)
    {
        h = Win.Root(h);
        if (h.IsNull || Win.Pid(h) == Win.OwnPid || !Win.IsShown(h) || IsShell(h)) return;
        last = h;
        Activated?.Invoke(h);
    }

    /// <summary>The taskbar and the task switcher come to the front for a moment between two apps.</summary>
    private static bool IsShell(HWND h) => Win.ClassName(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "XamlExplorerHostIslandWindow" or "ForegroundStaging" or "MultitaskingViewFrame";

    /// <summary>Zero when no app window is open, or the secure desktop (UAC, lock screen) is showing.</summary>
    public nint Target => Find();
    public bool OwnWindowInFront => Win.Pid(Win.Foreground) == Win.OwnPid;
    /// <summary>The process of the app in front; null when nothing is, as on the secure desktop. May be Hyperglide itself.</summary>
    public static AppIdentity? FrontApp => Win.Foreground is { IsNull: false } h ? AppIdentity.Of((int)Win.AppPid(h)) : null;

    private HWND Find()
    {
        var front = Win.Root(Win.Foreground);
        if (front.IsNull) return default;
        if (Win.Pid(front) != Win.OwnPid && !(IsShell(front) && Win.ClassName(front) != "Shell_TrayWnd")) return Enabled(front);
        if (Win.IsShown(last) && !PInvoke.IsIconic(last)) return Enabled(last);
        return Win.TopLevel(h => Win.IsAppWindow(h) && !PInvoke.IsIconic(h) && Win.Pid(h) != Win.OwnPid).FirstOrDefault();
    }

    /// <summary>A window blocked by its modal dialog stands for the dialog.</summary>
    private static HWND Enabled(HWND h)
    {
        if (PInvoke.IsWindowEnabled(h)) return h;
        var popup = PInvoke.GetLastActivePopup(h);
        return popup != h && Win.IsShown(popup) && PInvoke.IsWindowEnabled(popup) ? popup : h;
    }

    public void Dispose() => PInvoke.UnhookWinEvent(hook);
}
