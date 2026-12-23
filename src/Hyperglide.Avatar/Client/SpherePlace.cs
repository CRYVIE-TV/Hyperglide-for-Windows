using System.Runtime.InteropServices;
namespace Hyperglide.Avatar;

/// <summary>Where the sphere is on which screen. Both programs reckon it here, so a panel knows its place beside him also while he is away.
/// Everything in pixels of the screen.</summary>
public static unsafe partial class SpherePlace
{
    public const int DefaultSide = 300;
    /// <summary>What is seen of him, and the part that takes a click, as shares of the window's side from its middle.</summary>
    public const double Seen = 0.44, Clickable = 0.35;
    private const double Margin = 12;

    public sealed record Screen(string Name, int Left, int Top, int Right, int Bottom, double Scale, bool IsMain);

    /// <summary>The square he is drawn in, for what the settings say. Null: no screen.</summary>
    public static RectD? Now(int side, double? x, double? y, string? screen) => Find(Screens(), screen) is { } s && Side(s, side) is var pixels && Corner(s, pixels, x, y, false) is var at
        ? new(at.X, at.Y, pixels, pixels) : null;

    public static Screen? Find(IReadOnlyList<Screen> all, string? name) => all.FirstOrDefault(s => s.Name == name) ?? all.FirstOrDefault(s => s.IsMain) ?? all.FirstOrDefault();

    public static int Side(Screen s, int? side) => Math.Min((int)Math.Round(Math.Clamp(side ?? DefaultSide, 120, 900) * s.Scale), Math.Min(s.Bottom - s.Top, s.Right - s.Left));

    /// <summary>The upper left corner of the window; aside: mirrored to the other half of the screen.</summary>
    public static (int X, int Y) Corner(Screen s, int side, double? x, double? y, bool aside)
    {
        double margin = Margin * s.Scale;
        double middleX = x is { } px ? s.Left + px * (s.Right - s.Left) : s.Right - margin - side / 2.0;
        double middleY = y is { } py ? s.Top + py * (s.Bottom - s.Top) : s.Bottom - margin - side / 2.0;
        if (aside)
        {
            double mirrored = s.Left + s.Right - middleX;
            // In the middle of the screen the other half is the same place.
            middleX = Math.Abs(mirrored - middleX) > side ? mirrored : s.Left + margin + side / 2.0;
        }
        return ((int)Math.Round(Math.Clamp(middleX - side / 2.0, s.Left, Math.Max(s.Left, s.Right - side))), (int)Math.Round(Math.Clamp(middleY - side / 2.0, s.Top, Math.Max(s.Top, s.Bottom - side))));
    }

    /// <summary>The screen under a point, or the nearest, and the point as shares of it.</summary>
    public static (string Screen, double X, double Y)? Share(IReadOnlyList<Screen> all, double x, double y)
    {
        double Away(Screen s) => Math.Max(0, Math.Max(s.Left - x, x - s.Right + 1)) + Math.Max(0, Math.Max(s.Top - y, y - s.Bottom + 1));
        return all.MinBy(Away) is { } s
            ? (s.Name, Math.Round(Math.Clamp((x - s.Left) / (s.Right - s.Left), 0, 1), 4), Math.Round(Math.Clamp((y - s.Top) / (s.Bottom - s.Top), 0, 1), 4)) : null;
    }

    /// <summary>The free area of each screen, without the taskbar.</summary>
    public static IReadOnlyList<Screen> Screens()
    {
        var all = new List<Screen>();
        MonitorProcedure add = (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
            if (GetMonitorInfoW(monitor, &info) == 0) return 1;
            uint dpi = 96;
            _ = GetDpiForMonitor(monitor, 0, out dpi, out _);
            all.Add(new(new string(info.Name), info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom, dpi / 96.0, (info.Flags & 1) != 0));
            return 1;
        };
        EnumDisplayMonitors(0, 0, Marshal.GetFunctionPointerForDelegate(add), 0);
        GC.KeepAlive(add);
        return all;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int MonitorProcedure(nint monitor, nint dc, nint rect, nint data);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; public fixed char Name[32]; }
    [LibraryImport("user32")] private static partial int EnumDisplayMonitors(nint dc, nint clip, nint each, nint data);
    [LibraryImport("user32")] private static partial int GetMonitorInfoW(nint monitor, MonitorInfo* info);
    [LibraryImport("shcore")] private static partial int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
}
