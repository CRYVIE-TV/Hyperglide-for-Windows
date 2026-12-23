using Windows.Win32.UI.Input.KeyboardAndMouse;
namespace Hyperglide.Platform;

/// <summary>Brings another app's window to the front. Windows lets only the app in front (or the one that got the last input) do that.</summary>
public static class WindowActivator
{
    /// <summary>Desktop tests set it, so no key event is sent and no input state shared while a window that isn't the test's is in front.</summary>
    internal static Func<bool>? MayTouchFront { get; set; }

    /// <summary>One try; whether it worked shows in the foreground window a moment later.</summary>
    public static unsafe void TryActivate(nint window)
    {
        var h = (HWND)window;
        if (!PInvoke.IsWindow(h) || Win.Foreground == h) return;
        if (PInvoke.IsIconic(h)) PInvoke.ShowWindow(h, SHOW_WINDOW_CMD.SW_RESTORE);
        if (PInvoke.SetForegroundWindow(h) && Win.Root(Win.Foreground) == h) return;
        if (MayTouchFront?.Invoke() == false) return;
        // An input event of ours makes us the last input's owner. This key has no meaning in any layout.
        INPUT[] keys = [Key(0), Key(KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP)];
        PInvoke.SendInput(keys, sizeof(INPUT));
        PInvoke.SetForegroundWindow(h);
        if (Win.Root(Win.Foreground) == h || PInvoke.IsHungAppWindow(Win.Foreground)) return;
        if (MayTouchFront?.Invoke() == false) return;
        // Last resort: share the input state of the window in front.
        uint front = PInvoke.GetWindowThreadProcessId(Win.Foreground, null), own = PInvoke.GetCurrentThreadId();
        if (front == 0 || front == own || !PInvoke.AttachThreadInput(own, front, true)) return;
        try { PInvoke.BringWindowToTop(h); PInvoke.SetForegroundWindow(h); }
        finally { PInvoke.AttachThreadInput(own, front, false); }
    }

    /// <summary>Tries until the window (or a dialog of its app) is in front, for at most `timeout`.</summary>
    public static async Task<bool> ActivateAsync(nint window, TimeSpan timeout, CancellationToken cancel)
    {
        uint pid = Win.AppPid((HWND)window);
        bool Front() => Win.Root(Win.Foreground) == (HWND)window || (pid != 0 && Win.AppPid(Win.Foreground) == pid);
        for (long start = Stopwatch.GetTimestamp(); !cancel.IsCancellationRequested;)
        {
            if (Front()) return true;
            if (Stopwatch.GetElapsedTime(start) >= timeout) return false;
            TryActivate(window);
            await Precise.Delay(25, cancel);
        }
        return Front();
    }

    private static INPUT Key(KEYBD_EVENT_FLAGS flags)
    {
        INPUT i = default;
        i.type = INPUT_TYPE.INPUT_KEYBOARD;
        i.Anonymous.ki = new() { wVk = (VIRTUAL_KEY)0xE8, dwFlags = flags, dwExtraInfo = (nuint)SyntheticInput.EventTag };
        return i;
    }
}
