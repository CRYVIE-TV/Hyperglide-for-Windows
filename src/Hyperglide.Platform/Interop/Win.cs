using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
namespace Hyperglide.Platform;

/// <summary>Small, synchronous Win32 window helpers. Any thread. None of them sends a message to another process, so a
/// hung app can't block the caller.</summary>
internal static unsafe class Win
{
    public static readonly uint OwnPid = (uint)Environment.ProcessId;

    public static HWND Foreground => PInvoke.GetForegroundWindow();
    public static PointD Cursor => PInvoke.GetCursorPos(out var p) ? new(p.X, p.Y) : PointD.Zero;
    public static HWND Root(HWND h) => PInvoke.GetAncestor(h, GET_ANCESTOR_FLAGS.GA_ROOT);
    public static HWND RootOwner(HWND h) => PInvoke.GetAncestor(h, GET_ANCESTOR_FLAGS.GA_ROOTOWNER);
    public static HWND Owner(HWND h) => PInvoke.GetWindow(h, GET_WINDOW_CMD.GW_OWNER);
    public static WINDOW_EX_STYLE ExStyle(HWND h) => (WINDOW_EX_STYLE)PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
    public static WINDOW_STYLE Style(HWND h) => (WINDOW_STYLE)PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_STYLE);

    public static uint Pid(HWND h)
    {
        uint pid = 0;
        if (!h.IsNull) PInvoke.GetWindowThreadProcessId(h, &pid);
        return pid;
    }

    /// <summary>The process whose app the window shows. Store apps live in a frame window of ApplicationFrameHost.</summary>
    public static uint AppPid(HWND h)
    {
        uint pid = Pid(h);
        if (pid == 0 || ClassName(h) != "ApplicationFrameWindow") return pid;
        uint found = 0;
        PInvoke.EnumChildWindows(h, (child, _) =>
        {
            uint p = Pid(child);
            if (p == pid || ClassName(child) != "Windows.UI.Core.CoreWindow") return true;
            found = p;
            return false;
        }, 0);
        return found == 0 ? pid : found;
    }

    public static string ClassName(HWND h)
    {
        Span<char> buffer = stackalloc char[256];
        int n = PInvoke.GetClassName(h, buffer);
        return n > 0 ? new(buffer[..n]) : "";
    }

    /// <summary>The caption. For another process Windows returns it without sending a message.</summary>
    public static string Title(HWND h)
    {
        Span<char> buffer = stackalloc char[512];
        int n = PInvoke.GetWindowText(h, buffer);
        return n > 0 ? new(buffer[..n]) : "";
    }

    /// <summary>The visible frame, without the invisible resize borders.</summary>
    public static RectD Frame(HWND h)
    {
        RECT r;
        if (PInvoke.DwmGetWindowAttribute(h, DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &r, (uint)sizeof(RECT)).Failed || r.right <= r.left)
            if (!PInvoke.GetWindowRect(h, &r)) return RectD.Zero;
        return ToRect(r);
    }

    public static bool IsCloaked(HWND h)
    {
        uint cloaked = 0;
        return PInvoke.DwmGetWindowAttribute(h, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, 4).Succeeded && cloaked != 0;
    }
    public static bool IsShown(HWND h) => !h.IsNull && PInvoke.IsWindowVisible(h) && !IsCloaked(h);

    /// <summary>A window the user would find with Alt+Tab.</summary>
    public static bool IsAppWindow(HWND h)
    {
        if (!IsShown(h) || PInvoke.GetWindowTextLength(h) == 0) return false;
        var ex = ExStyle(h);
        if (ex.HasFlag(WINDOW_EX_STYLE.WS_EX_APPWINDOW)) return true;
        return !ex.HasFlag(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) && !ex.HasFlag(WINDOW_EX_STYLE.WS_EX_NOACTIVATE) && Owner(h).IsNull
            && ClassName(h) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    /// <summary>Top-level windows, front to back.</summary>
    public static List<HWND> TopLevel(Func<HWND, bool>? filter = null)
    {
        var list = new List<HWND>();
        PInvoke.EnumWindows((h, _) => { if (filter?.Invoke(h) ?? true) list.Add(h); return true; }, 0);
        return list;
    }

    public static RectD ToRect(RECT r) => new(r.left, r.top, r.right - r.left, r.bottom - r.top);
    public static RECT ToRECT(RectD r) => new((int)Math.Floor(r.MinX), (int)Math.Floor(r.MinY), (int)Math.Ceiling(r.MaxX), (int)Math.Ceiling(r.MaxY));

    public static RectD VirtualScreen => new(
        PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN), PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN),
        PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN), PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN));
}

/// <summary>A monitor. Frame is in physical pixels.</summary>
internal sealed record Display(HMONITOR Handle, RectD Frame, bool Primary, string DeviceName)
{
    public static unsafe List<Display> All()
    {
        var list = new List<Display>();
        PInvoke.EnumDisplayMonitors(default, (RECT?)null, (m, _, _, _) => { if (Of(m) is { } d) list.Add(d); return true; }, 0);
        return list;
    }

    public static unsafe Display? Of(HMONITOR monitor)
    {
        MONITORINFOEXW info = default;
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        return PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info)
            ? new(monitor, Win.ToRect(info.monitorInfo.rcMonitor), (info.monitorInfo.dwFlags & 1) != 0, info.szDevice.ToString()) : null;
    }

    /// <summary>The monitor that holds the window's center, else the largest part of it, else the cursor, else the primary.</summary>
    public static Display? Pick(IReadOnlyList<Display> all, RectD? window, PointD cursor)
    {
        if (window is { IsEmpty: false } w)
        {
            if (all.FirstOrDefault(d => d.Frame.Contains(w.Center)) is { } center) return center;
            if (all.MaxBy(d => d.Frame.Intersection(w).Area) is { } most && most.Frame.Intersects(w)) return most;
        }
        return all.FirstOrDefault(d => d.Frame.Contains(cursor)) ?? all.FirstOrDefault(d => d.Primary) ?? all.FirstOrDefault();
    }
}
