using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
namespace Hyperglide.Settings.UI;

internal static partial class WindowTools
{
    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    private const int UseImmersiveDarkMode = 20, CaptionColor = 35;

    /// <summary>A dark title bar in the window's own color, and no white flash before the first frame.</summary>
    public static void MakeDark(this Window w)
    {
        w.Background = Ui.Brush("Canvas");
        w.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(w).Handle;
            int on = 1;
            _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref on, sizeof(int));
            var c = ((SolidColorBrush)Ui.Brush("Sidebar")).Color;
            int color = c.R | c.G << 8 | c.B << 16;
            _ = DwmSetWindowAttribute(handle, CaptionColor, ref color, sizeof(int));
            if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } t) t.BackgroundColor = ((SolidColorBrush)Ui.Brush("Canvas")).Color;
        };
    }

    /// <summary>A new window fits the screen it opens on.</summary>
    public static void FitToScreen(this Window w)
    {
        var area = SystemParameters.WorkArea;
        w.Width = Math.Min(w.Width, area.Width);
        w.Height = Math.Min(w.Height, area.Height);
    }
    /// <summary>Whether enough of a remembered place is still on some monitor to grab the title bar.</summary>
    public static bool IsOnScreen(Rect r) => Rect.Intersect(new Rect(r.X, r.Y, r.Width, 40),
        new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)) is { IsEmpty: false, Width: > 120, Height: > 20 };

    public static void Bring(this Window w)
    {
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Show();
        w.Activate();
    }
}

/// <summary>Many changes in one go make one refresh.</summary>
internal sealed class Refresher(Dispatcher dispatcher, Action refresh)
{
    private bool waiting;
    public bool IsStopped { get; set; }
    public void Request()
    {
        if (waiting || IsStopped) return;
        waiting = true;
        dispatcher.BeginInvoke(DispatcherPriority.DataBind, Now);
    }
    public void Now() { waiting = false; if (!IsStopped) refresh(); }
}
