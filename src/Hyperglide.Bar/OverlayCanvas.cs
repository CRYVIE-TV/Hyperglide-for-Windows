using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
namespace Hyperglide.Bar;

/// <summary>The overlay's real windows: one transparent click-through window per monitor for the drawings, and small
/// sprites for what moves or pulses. Nothing is on screen, and nothing ticks, while there is nothing to show.</summary>
internal sealed class OverlayCanvas : IOverlayCanvas
{
    private readonly NativeWindow listener;
    private readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(150) }, breath = new() { Interval = Fading };
    /// <summary>The glow stays for a whole task, and its slow breath looks the same at a third of the rate.</summary>
    private static readonly TimeSpan Fading = TimeSpan.FromMilliseconds(16), Breathing = TimeSpan.FromMilliseconds(50);
    private List<MonitorArea> screens = Native.Monitors();
    private readonly List<DrawingWindow> windows = [];
    private readonly List<(Sprite Sprite, PointD At, double Scale, double Began)> ripples = [];
    private readonly List<Sprite> glow = [];
    private ChipWindow? chip;
    private Sprite? badge;
    private double badgeScale, glideBegan, glideSeconds, fadeBegan, fadeSeconds, glowBegan, glowLevel, glowAt;
    private PointD badgeAt, glideFrom, glideTo;
    private bool presentation, ticking, fadingIn, glowOn;

    public OverlayCanvas()
    {
        listener = new("Hyperglide overlay", Native.WsExToolWindow) { Handler = Listen };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            var now = Native.Monitors();
            if (now.SequenceEqual(screens)) return;
            screens = now;
            foreach (var w in windows) w.Close();
            windows.Clear();
            foreach (var g in glow) g.Dispose();
            glow.Clear();
            ScreensChanged?.Invoke();
        };
        breath.Tick += (_, _) => PaintGlow();
    }

    public IReadOnlyList<MonitorArea> Screens => screens;
    public PointD Pointer => Native.Cursor;
    public event Action? ScreensChanged;
    public event Action<Guid>? RemoveClicked;

    private nint? Listen(uint msg, nint w, nint l)
    {
        if (msg is Native.WmDisplayChange or Native.WmDpiChanged or Native.WmSettingChange) { settle.Stop(); settle.Start(); }
        return null;
    }

    public static bool DarkApps => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    // ---- Drawings

    public void Draw(Guid id, OverlayPlan plan, bool animated)
    {
        foreach (var s in screens)
        {
            if (!s.Frame.Intersects(plan.Bounds)) continue;
            var w = windows.Find(x => x.Monitor.Handle == s.Handle);
            if (w is null) windows.Add(w = new(s, !presentation));
            w.Surface.Put(id, plan, presentation, animated && !Look.ReduceMotion);
            w.Sync();
        }
        Raise();
    }
    public void Erase(Guid id, bool animated) { foreach (var w in windows) w.Surface.Remove(id, animated && !Look.ReduceMotion); }

    public void SetPresentation(bool on)
    {
        presentation = on;
        foreach (var w in windows) Native.ExcludeFromCapture(w.Handle, !on);
        if (badge is not null) Native.ExcludeFromCapture(badge.Handle, !on);
    }

    private void Raise()
    {
        if (badge is { Shown: true }) Native.Raise(badge.Handle);
        if (chip is { IsVisible: true }) Native.Raise(chip.Handle);
    }

    public void ShowChip(Guid id, PointD center, double scale)
    {
        chip ??= new(g => RemoveClicked?.Invoke(g));
        chip.Present(id, center, scale);
    }
    public void HideChip(bool animated) => chip?.Dismiss(animated);
    public bool ChipContains(PointD p) => chip is { IsVisible: true } && Native.WindowRect(chip.Handle).Contains(p);

    // ---- The badge and ripples

    public void MoveCursor(PointD to, double seconds, bool appear)
    {
        if (badge is null) { badge = new("Hyperglide pointer"); Native.ExcludeFromCapture(badge.Handle, !presentation); badgeScale = 0; }
        double now = Look.Now;
        (glideFrom, glideTo, glideBegan, glideSeconds) = (appear ? to : badgeAt, to, now, appear ? 0 : seconds);
        if (appear || fadeSeconds > 0) { fadingIn = true; fadeBegan = now; fadeSeconds = Look.ReduceMotion ? 0 : 0.12; }
        PlaceBadge(glideFrom);
        badge.SetOpacity(fadeSeconds > 0 ? 0 : 1);
        badge.Show();
        Tick();
    }

    private void PlaceBadge(PointD at)
    {
        badgeAt = at;
        double s = OverlayLayout.Nearest(screens, at).Scale;
        var corner = new PointD(at.X - OverlayPainter.BadgePad * s, at.Y - OverlayPainter.BadgePad * s);
        if (s == badgeScale) { badge!.MoveTo(corner); return; }
        badgeScale = s;
        var (visual, size) = OverlayPainter.Badge();
        badge!.Paint(visual, size, s, corner);
    }

    public void HideCursor(double seconds)
    {
        if (badge is null) return;
        if (seconds <= 0 || Look.ReduceMotion) { badge.Hide(); fadeSeconds = glideSeconds = 0; return; }
        fadingIn = false;
        (fadeBegan, fadeSeconds) = (Look.Now, seconds);
        Tick();
    }

    public void Ripple(PointD at)
    {
        double s = OverlayLayout.Nearest(screens, at).Scale;
        var sprite = new Sprite("Hyperglide click");
        Native.ExcludeFromCapture(sprite.Handle, !presentation);
        ripples.Add((sprite, new(at.X - OverlayPainter.RippleSize * s / 2, at.Y - OverlayPainter.RippleSize * s / 2), s, Look.Now));
        PaintRipple(ripples[^1], Look.Now);
        sprite.Show();
        Raise();
        Tick();
    }
    private static bool PaintRipple((Sprite Sprite, PointD At, double Scale, double Began) r, double now)
    {
        double p = (now - r.Began) / 0.35;
        if (p >= 1) { r.Sprite.Dispose(); return false; }
        r.Sprite.Paint(OverlayPainter.Ripple(p, Look.ReduceMotion), new(OverlayPainter.RippleSize, OverlayPainter.RippleSize), r.Scale, r.At);
        return true;
    }

    private void Tick() { if (!ticking) { ticking = true; FramePacer.Hold(); CompositionTarget.Rendering += Frame; } }
    private void Frame(object? _, EventArgs __)
    {
        double now = Look.Now;
        bool more = false;
        if (glideSeconds > 0)
        {
            double p = (now - glideBegan) / glideSeconds, e = OverlayPainter.EaseOut(p);
            PlaceBadge(new(glideFrom.X + (glideTo.X - glideFrom.X) * e, glideFrom.Y + (glideTo.Y - glideFrom.Y) * e));
            if (p >= 1) glideSeconds = 0; else more = true;
        }
        if (fadeSeconds > 0)
        {
            double p = OverlayPainter.EaseOut((now - fadeBegan) / fadeSeconds);
            badge?.SetOpacity(fadingIn ? p : 1 - p);
            if (p >= 1) { fadeSeconds = 0; if (!fadingIn) badge?.Hide(); } else more = true;
        }
        ripples.RemoveAll(r => !PaintRipple(r, now));
        if (more || ripples.Count > 0) return;
        ticking = false;
        FramePacer.Release();
        CompositionTarget.Rendering -= Frame;
    }

    // ---- The glow

    public void Glow(bool on, bool animated)
    {
        glowOn = on;
        if (on && glow.Count == 0)
            foreach (var m in screens)
                foreach (var edge in new[] { Dock.Top, Dock.Bottom, Dock.Left, Dock.Right })
                {
                    double s = m.Scale, depth = Math.Ceiling(OverlayPainter.GlowDepth * s);
                    var f = edge switch
                    {
                        Dock.Top => m.Frame with { Height = depth }, Dock.Bottom => m.Frame with { Y = m.Frame.MaxY - depth, Height = depth },
                        Dock.Left => m.Frame with { Width = depth }, _ => m.Frame with { X = m.Frame.MaxX - depth, Width = depth },
                    };
                    var strip = new Sprite("Hyperglide glow");
                    Native.ExcludeFromCapture(strip.Handle, true);
                    strip.SetOpacity(0);
                    var size = new Size(f.Width / s, f.Height / s);
                    strip.Paint(OverlayPainter.GlowEdge(edge, size), size, s, f.Origin);
                    glow.Add(strip);
                }
        if (on) { glowBegan = Look.Now; foreach (var g in glow) g.Show(); }
        if (!animated || Look.ReduceMotion) glowLevel = on ? 1 : 0;
        breath.Interval = Fading;
        breath.Start();
        PaintGlow();
    }

    /// <summary>Fades in and out over 0.25 s and breathes between 1 and 0.45 every 3.6 s.</summary>
    private void PaintGlow()
    {
        double now = Look.Now, step = Math.Clamp(now - glowAt, 0, 0.05) / 0.25;
        glowAt = now;
        glowLevel = Math.Clamp(glowLevel + (glowOn ? step : -step), 0, 1);
        double wave = Look.ReduceMotion ? 1 : 1 - 0.55 * (1 - Math.Cos((now - glowBegan) / 1.8 * Math.PI)) / 2;
        foreach (var g in glow) g.SetOpacity(glowLevel * wave);
        if (glowOn && glowLevel >= 1 && breath.Interval != Breathing) breath.Interval = Breathing;
        if (glowLevel > 0 && !(Look.ReduceMotion && glowLevel >= 1)) return;
        breath.Stop();
        if (glowLevel <= 0) { foreach (var g in glow) g.Dispose(); glow.Clear(); }
    }

    public void Dispose()
    {
        settle.Stop();
        breath.Stop();
        if (ticking) { ticking = false; FramePacer.Release(); CompositionTarget.Rendering -= Frame; }
        foreach (var w in windows) w.Close();
        foreach (var (s, _, _, _) in ripples) s.Dispose();
        foreach (var g in glow) g.Dispose();
        badge?.Dispose();
        chip?.Close();
        listener.Dispose();
    }
}

/// <summary>Holds the drawings of one monitor. Its units are that monitor's; plans stay in virtual-desktop pixels.</summary>
internal sealed class DrawingSurface : FrameworkElement
{
    private sealed record Item(OverlayPlan Plan, bool Presentation, double Began, double? Leaving = null);
    private readonly Dictionary<Guid, Item> items = [];
    private readonly List<Guid> order = [];
    private bool ticking;
    public PointD Origin;
    public event Action? Emptied;
    public bool IsEmpty => items.Count == 0;

    public void Put(Guid id, OverlayPlan plan, bool presentation, bool animated)
    {
        if (!items.ContainsKey(id)) order.Add(id);
        items[id] = new(plan, presentation, animated ? Look.Now : Look.Now - OverlayPainter.Settled);
        InvalidateVisual();
        if (animated) Tick();
    }
    public void Remove(Guid id, bool animated)
    {
        if (!items.TryGetValue(id, out var item)) return;
        if (animated) { items[id] = item with { Leaving = Look.Now }; Tick(); return; }
        items.Remove(id);
        order.Remove(id);
        InvalidateVisual();
        if (IsEmpty) Dispatcher.BeginInvoke(() => { if (IsEmpty) Emptied?.Invoke(); }); // A redraw puts it back at once.
    }

    private void Tick() { if (!ticking) { ticking = true; FramePacer.Hold(); CompositionTarget.Rendering += Frame; } }
    private void Frame(object? _, EventArgs __)
    {
        double now = Look.Now;
        foreach (var id in order.Where(i => items[i].Leaving is { } t && now - t >= 0.15).ToArray()) Remove(id, false);
        InvalidateVisual();
        if (items.Values.Any(i => i.Leaving is not null || now - i.Began < 0.65)) return;
        ticking = false;
        FramePacer.Release();
        CompositionTarget.Rendering -= Frame;
    }

    protected override void OnRender(DrawingContext d)
    {
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX, now = Look.Now;
        bool dark = OverlayCanvas.DarkApps;
        d.PushTransform(new MatrixTransform(1 / s, 0, 0, 1 / s, -Origin.X / s, -Origin.Y / s));
        foreach (var id in order)
        {
            var item = items[id];
            if (item.Leaving is { } t) d.PushOpacity(1 - OverlayPainter.EaseOut((now - t) / 0.15));
            OverlayPainter.Paint(d, item.Plan, item.Presentation, dark, now - item.Began);
            if (item.Leaving is not null) d.Pop();
        }
        d.Pop();
    }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); InvalidateVisual(); }
}

internal sealed class DrawingWindow : Window
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetPropW(nint h, string name, nint value);
    public readonly MonitorArea Monitor;
    public readonly DrawingSurface Surface = new();
    public readonly nint Handle;

    public DrawingWindow(MonitorArea monitor, bool excluded)
    {
        Monitor = monitor;
        (WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost, Focusable) = (WindowStyle.None, ResizeMode.NoResize, true, false, false, true, false);
        (Background, Title, WindowStartupLocation) = (null, "Hyperglide overlay", WindowStartupLocation.Manual);
        (Left, Top, Width, Height) = (-32000, -32000, 100, 100);
        IsHitTestVisible = false;
        Surface.Origin = monitor.Frame.Origin;
        Content = Surface;
        Surface.Emptied += Hide;
        Handle = new WindowInteropHelper(this).EnsureHandle();
        Native.Style(Handle, Sprite.Styles, Native.WsExAppWindow);
        SetPropW(Handle, "NonRudeHWND", 1); // Covering a whole monitor must not push the taskbar behind other windows.
        Native.ExcludeFromCapture(Handle, excluded);
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Fit);
        Fit();
    }
    private void Fit() { Native.Place(Handle, Monitor.Frame); Native.Place(Handle, Monitor.Frame); } // The first one may change the DPI, and with it the size.
    public void Sync()
    {
        if (!IsVisible) { Show(); Native.Style(Handle, Sprite.Styles, Native.WsExAppWindow); }
        Fit();
    }
}

/// <summary>The X that removes one drawing: the only part of the overlay that takes clicks, and never the agent's.</summary>
internal sealed class ChipWindow : Window
{
    private const double Side = 22;
    public readonly nint Handle;
    private Guid target;
    private int generation;

    public ChipWindow(Action<Guid> remove)
    {
        (WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        (Background, Title, WindowStartupLocation, Left, Top, Width, Height) = (Brushes.Transparent, "Hyperglide", WindowStartupLocation.Manual, -32000, -32000, Side, Side);
        Content = Button(() => remove(target));
        Handle = new WindowInteropHelper(this).EnsureHandle();
        Native.Style(Handle, Native.WsExToolWindow | Native.WsExNoActivate, Native.WsExAppWindow);
        Native.ExcludeFromCapture(Handle, true);
        HwndSource.FromHwnd(Handle)!.AddHook(Hook);
    }
    public static FrameworkElement Button(Action action)
    {
        var x = Look.Icon("\uE711", 8, Look.Primary);
        x.FontWeight = FontWeights.Bold;
        return new BarButton(x, action, L10n.Tr("overlay.remove_drawing"), L10n.Tr("overlay.remove_drawing"), radius: 9,
            fill: Look.HighContrast ? SystemColors.WindowBrush : Look.Solid(0xF5242424), hoverFill: Look.HighContrast ? SystemColors.WindowBrush : Look.Solid(0xFF3A3A3A),
            width: 18, height: 18, border: Look.Hairline(0.28));
    }
    private static nint Hook(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == Native.WmMouseActivate) { handled = true; return 3; }
        if (msg is >= 0x200 and <= 0x20E && Native.GetMessageExtraInfo() == SyntheticInput.EventTag) handled = true;
        return 0;
    }
    public void Present(Guid id, PointD center, double scale)
    {
        target = id;
        generation++;
        if (!IsVisible) { Opacity = 0; Show(); Native.Style(Handle, Native.WsExToolWindow | Native.WsExNoActivate, Native.WsExAppWindow); }
        double side = Math.Round(Side * scale);
        var frame = new RectD(center.X - side / 2, center.Y - side / 2, side, side);
        Native.Place(Handle, frame);
        Native.Place(Handle, frame);
        Fade(1, null);
    }
    public void Dismiss(bool animated)
    {
        if (!IsVisible) return;
        int mine = ++generation;
        if (!animated || Look.ReduceMotion) { BeginAnimation(OpacityProperty, null); Hide(); return; }
        Fade(0, () => { if (mine == generation) Hide(); });
    }
    private void Fade(double to, Action? done)
    {
        var a = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromSeconds(Look.ReduceMotion ? 0 : 0.12));
        if (done is not null) a.Completed += (_, _) => done();
        BeginAnimation(OpacityProperty, a);
    }
}
