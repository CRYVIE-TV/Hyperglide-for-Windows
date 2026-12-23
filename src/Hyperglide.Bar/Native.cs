using System.Runtime.InteropServices;
using System.Text;
namespace Hyperglide.Bar;

internal readonly record struct MonitorArea(nint Handle, RectD Frame, RectD Work, double Scale);

internal static partial class Native
{
    public const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x8000000, WsExAppWindow = 0x40000;
    public const int WmMouseActivate = 0x21, WmActivate = 0x6, WmDisplayChange = 0x7E, WmSettingChange = 0x1A, WmDpiChanged = 0x2E0;
    private static readonly nint TopMost = -1;

    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; public readonly RectD D => new(Left, Top, Right - Left, Bottom - Top); }
    [StructLayout(LayoutKind.Sequential)] public struct Pt { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public uint Type; private readonly uint pad; public int Dx, Dy; public uint Data, Flags, Time; public nint Extra; }
    private delegate bool MonitorProc(nint monitor, nint dc, nint rect, nint data);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetLong(nint h, int index);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetLong(nint h, int index, nint value);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint h, uint affinity);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint h);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint h, out uint pid);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachThreadInput(uint a, uint b, [MarshalAs(UnmanagedType.Bool)] bool attach);
    [LibraryImport("kernel32.dll")] private static partial uint GetCurrentThreadId();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindow(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint h, uint command);
    [LibraryImport("user32.dll")] private static partial uint SendInput(uint count, in MouseInput input, int size);
    [LibraryImport("user32.dll")] public static partial nint GetMessageExtraInfo();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Pt p);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(Pt p, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfo(nint m, ref MonitorInfo info);
    [LibraryImport("shcore.dll")] private static partial int GetDpiForMonitor(nint m, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc proc, nint data);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint h, out Rect r);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SystemParametersInfo(uint action, uint p, out int value, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint h, StringBuilder name, int max);

    public static PointD Cursor => GetCursorPos(out var p) ? new(p.X, p.Y) : PointD.Zero;
    public static RectD WindowRect(nint h) => GetWindowRect(h, out var r) ? r.D : RectD.Zero;
    public static bool ScreenReader => SystemParametersInfo(0x46, 0, out int on, 0) && on != 0;

    public static void Style(nint h, int add, int remove)
    {
        nint old = GetLong(h, -20), next = (old | add) & ~(nint)remove;
        if (old != next) SetLong(h, -20, next);
    }

    /// <summary>Topmost, never activated. Zero-sized windows keep their size.</summary>
    public static void Place(nint h, RectD r) =>
        SetWindowPos(h, TopMost, (int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height), 0x10 | 0x200);
    public static void MoveTo(nint h, double x, double y) => SetWindowPos(h, 0, (int)Math.Round(x), (int)Math.Round(y), 0, 0, 0x10 | 0x1 | 0x4 | 0x200);
    public static void Raise(nint h) => SetWindowPos(h, TopMost, 0, 0, 0, 0, 0x10 | 0x1 | 0x2 | 0x200);

    /// <summary>Out of screenshots and recordings; before Windows 10 2004 the window shows there as black instead.</summary>
    public static bool ExcludeFromCapture(nint h, bool on)
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("HYPERGLIDE_AVATAR_IN_PICTURES") == "1") on = false; // To look at it while working on it.
#endif
        return SetWindowDisplayAffinity(h, on ? 0x11u : 0) || SetWindowDisplayAffinity(h, on ? 1u : 0);
    }

    public static bool IsOwn(nint h) { GetWindowThreadProcessId(h, out uint pid); return pid == Environment.ProcessId; }

    /// <summary>Windows only lets the process with the last input take the foreground. An empty mouse input makes that this
    /// one; joining the front window's input queue is the fallback.</summary>
    public static bool TakeForeground(nint h)
    {
        if (GetForegroundWindow() == h) return true;
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return true;
        SendInput(1, new MouseInput { Extra = SyntheticInput.EventTag }, Marshal.SizeOf<MouseInput>());
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return true;
        uint front = GetWindowThreadProcessId(GetForegroundWindow(), out _), own = GetCurrentThreadId();
        if (front == 0 || front == own || !AttachThreadInput(own, front, true)) return false;
        try { return SetForegroundWindow(h) && GetForegroundWindow() == h; }
        finally { AttachThreadInput(own, front, false); }
    }

    public static bool CanReturnTo(nint h) => h != 0 && IsWindow(h) && IsWindowVisible(h) && !IsIconic(h) && !IsOwn(h);

    /// <summary>The next app's window below h, for when the one the user came from is gone.</summary>
    public static nint NextAppWindow(nint h)
    {
        for (nint w = GetWindow(h, 2); w != 0; w = GetWindow(w, 2))
        {
            if (!CanReturnTo(w) || (GetLong(w, -20) & (WsExToolWindow | WsExNoActivate)) != 0 || WindowRect(w).IsEmpty) continue;
            var name = new StringBuilder(64);
            GetClassName(w, name, 64);
            if (name.ToString() is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return w;
        }
        return 0;
    }

    public static MonitorArea MonitorAt(PointD p) => Describe(MonitorFromPoint(new() { X = (int)p.X, Y = (int)p.Y }, 2));

    public static List<MonitorArea> Monitors()
    {
        var all = new List<MonitorArea>();
        EnumDisplayMonitors(0, 0, (m, _, _, _) => { all.Add(Describe(m)); return true; }, 0);
        return all;
    }

    private static MonitorArea Describe(nint m)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(m, ref info)) return new(m, new(0, 0, 1280, 720), new(0, 0, 1280, 720), 1);
        return new(m, info.Monitor.D, info.Work.D, GetDpiForMonitor(m, 0, out uint x, out _) == 0 && x > 0 ? x / 96.0 : 1);
    }
}
