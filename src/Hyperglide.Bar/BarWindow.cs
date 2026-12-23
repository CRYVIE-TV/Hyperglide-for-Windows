using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
namespace Hyperglide.Bar;

/// <summary>The real window: borderless, topmost, layered, out of Alt+Tab and the taskbar, and never activated except by
/// TakeKeyboard. The agent's own keys and clicks never reach it.</summary>
internal sealed class BarWindow : Window, IBarWindow
{
    private readonly CommandPanel panel;
    private readonly BarModel m;
    private readonly BarView view;
    private readonly DispatcherTimer shrink = new() { Interval = TimeSpan.FromSeconds(BarTiming.ShrinkDelay) };
    private readonly nint handle;
    internal nint Handle => handle;
    private MonitorArea monitor;
    private nint cameFrom;
    private InputStamp? current;
    private bool hiding, closed, pressed, dragging, clickThrough;
    private int generation;
    private PointD dragStart;
    private RectD dragFrame;
    private RectD? dragSphere;
    private SphereDock? dock;

    public BarWindow(CommandPanel panel)
    {
        this.panel = panel;
        m = panel.Model;
        (WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        Background = Brushes.Transparent;
        Title = Brand.Name;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (-32000, -32000, 300, 100);
        view = new(panel) { SizeWanted = SizeWanted };
        Content = view;
        handle = new WindowInteropHelper(this).EnsureHandle();
        Native.Style(handle, Native.WsExToolWindow | Native.WsExNoActivate, Native.WsExAppWindow);
        Native.ExcludeFromCapture(handle, true);
        HwndSource.FromHwnd(handle)!.AddHook(WndProc);
        ComponentDispatcher.ThreadFilterMessage += Filter;
        shrink.Tick += (_, _) => { shrink.Stop(); if (IsShown && !dragging) Native.Place(handle, TargetFrame()); };
        Activated += (_, _) => panel.KeyboardMoved(true);
        Deactivated += (_, _) => panel.KeyboardMoved(false);
        view.Card.MouseLeftButtonDown += Press;
        view.Card.MouseMove += Drag;
        view.Card.MouseLeftButtonUp += Release;
        view.Card.LostMouseCapture += (_, _) => { if (dragging) EndDrag(); pressed = false; };
        monitor = Native.MonitorAt(Native.Cursor);
        Limits();
    }

    public bool HasKeyboard => IsActive;
    public bool IsShown => IsVisible && !hiding;
    public RectD Frame => CardIn(Native.WindowRect(handle));
    public InputStamp? CurrentInput => current;
    public bool ScreenReaderRunning => Native.ScreenReader;

    // ---- Input: whose it is and when it happened

    /// <summary>Sees every message just before it is handled. One that isn't input (a screen reader's press arrives through
    /// the dispatcher) clears the current input.</summary>
    private void Filter(ref MSG msg, ref bool handled)
    {
        bool key = msg.message is >= 0x100 and <= 0x109, mouse = msg.message is >= 0x200 and <= 0x20E;
        if (!key && !mouse) { current = null; return; }
        bool synthetic = Native.GetMessageExtraInfo() == SyntheticInput.EventTag;
        if (synthetic && msg.hwnd == handle && msg.message is not (0x101 or 0x105)) { handled = true; return; }
        long now = Environment.TickCount64;
        double at = Math.Min(now, now - unchecked((int)((uint)now - (uint)msg.time))) / 1000.0;
        var mods = Keyboard.Modifiers;
        var kind = InputKind.Other;
        if (msg.message is 0x201 or 0x202) kind = InputKind.Click;
        else if (key)
            kind = (int)msg.wParam switch
            {
                0x0D when mods == ModifierKeys.None && msg.message == 0x100 => InputKind.ReturnKey,
                0x20 when (mods & ~ModifierKeys.Shift) == 0 => InputKind.Space,
                _ => InputKind.OtherKey,
            };
        current = new(kind, at, msg.message is 0x100 or 0x104 && ((long)msg.lParam & 0x40000000) != 0, synthetic);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        Action? action = null;
        if (key == Key.Escape && mods == ModifierKeys.None) action = panel.HandleEscape;
        else if (key == Key.Enter && (mods == ModifierKeys.None || (mods == ModifierKeys.Shift && Keyboard.FocusedElement != view.Input)))
        {
            // Holding Enter never sends twice, and never answers a question that came up meanwhile.
            action = panel.HandleReturn;
            if (e.IsRepeat && m.Surface != BarSurface.Confirming) action = null;
        }
        else if (mods == ModifierKeys.Control)
            action = key switch
            {
                Key.D => panel.ToggleVoiceFromKeyboard,
                Key.OemComma => () => panel.Delegate?.PanelRequestedSettings(),
                Key.K => panel.RequestNewConversation,
                _ => null,
            };
        if (action is null) { e.Handled = key == Key.Enter && mods == ModifierKeys.None; return; }
        e.Handled = true;
        if (!e.IsRepeat || mods != ModifierKeys.Control) action();
    }

    private nint WndProc(nint h, int msg, nint w, nint l, ref bool handled)
    {
        switch (msg)
        {
            case Native.WmMouseActivate:
                Remember();
                handled = true;
                return 3; // MA_NOACTIVATE: a click only acts; clicking the row asks for the keyboard itself.
            case Native.WmDisplayChange or Native.WmDpiChanged:
                Dispatcher.BeginInvoke(DispatcherPriority.Background, ScreensChanged);
                break;
            case Native.WmSettingChange when w == 0x2F: // SPI_SETWORKAREA: the taskbar moved.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, ScreensChanged);
                break;
        }
        return 0;
    }

    private void Remember()
    {
        nint front = Native.GetForegroundWindow();
        if (Native.CanReturnTo(front)) cameFrom = front;
    }

    // ---- Showing

    void IBarWindow.Show()
    {
        if (closed) return; // The app is quitting: Windows Presentation closes the windows before the task is stopped.
        bool wasOnScreen = IsVisible;
        hiding = false;
        generation++;
        if (!wasOnScreen)
        {
            monitor = Native.MonitorAt(panel.Sphere?.Center ?? Native.Cursor);
            Limits();
            view.Refresh(false);
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            base.Show();
            Native.Style(handle, Native.WsExToolWindow | Native.WsExNoActivate, Native.WsExAppWindow);
            // A window on another monitor learns its DPI by moving there, and only then has its real size.
            Native.Place(handle, TargetFrame());
            view.Refresh(false);
        }
        Native.Place(handle, TargetFrame());
        SetClickThroughStyle(clickThrough);
        view.Present(wasOnScreen ? 1 : 0.97, 1, 0.16);
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(Look.ReduceMotion ? 0.1 : 0.16)) { EasingFunction = Look.ReduceMotion ? null : new CubicEase() });
    }

    void IBarWindow.Hide()
    {
        if (!IsShown) return;
        hiding = true;
        // The keyboard goes back now, not after the fade: keys typed meanwhile belong to the user's app.
        ReturnKeyboard();
        SetClickThroughStyle(true);
        int mine = ++generation;
        view.Present(1, 0.98, 0.12);
        var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(Look.ReduceMotion ? 0.1 : 0.12));
        fade.Completed += (_, _) =>
        {
            if (mine != generation || closed) return;
            hiding = false;
            base.Hide();
            panel.WindowGone();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    public void TakeKeyboard()
    {
        if (!IsActive)
        {
            Remember();
            if (!Native.TakeForeground(handle)) return; // Windows refused: the bar stays up and a click works.
        }
        view.Refresh(true);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusField);
    }

    public void FocusField() { if (IsActive) view.FocusField(); }

    public void ReturnKeyboard()
    {
        if (!Native.IsOwn(Native.GetForegroundWindow())) return;
        nint target = Native.CanReturnTo(cameFrom) ? cameFrom : Native.NextAppWindow(handle);
        cameFrom = 0;
        if (target != 0) Native.TakeForeground(target);
        else if (IsActive) Keyboard.ClearFocus();
    }

    public void SetClickThrough(bool on)
    {
        clickThrough = on;
        if (!hiding) SetClickThroughStyle(on);
    }
    private void SetClickThroughStyle(bool on) => Native.Style(handle, on ? Native.WsExTransparent : 0, on ? 0 : Native.WsExTransparent);

    public void SetHiddenFromCapture(bool hidden)
    {
        Native.ExcludeFromCapture(handle, hidden);
        Look.HidePopupsFromCapture = hidden;
    }

    // ---- Geometry

    private void Limits()
    {
        double s = monitor.Scale, height = BarView.MaxCardHeight(monitor.Work.Height / s);
        dock = panel.Sphere is { } sphere ? SphereDock.Next(sphere, monitor.Work, s) : null;
        m.Dock = dock?.Side;
        m.MaxWidth = Math.Max(BarSurfaces.RestingWidth, dock is { } d ? Math.Floor(d.MaxWidth / s) : monitor.Work.Width / s - 2 * BarAnchors.SideInset);
        m.MaxCardHeight = dock is { } b ? Math.Min(height, Math.Floor(b.MaxHeight / s)) : height;
    }

    private RectD Anchored(SizeD size) => dock?.Frame(size) ?? m.DisplayAnchor.Frame(size, monitor.Work, monitor.Scale);

    /// <summary>The window for a card of this size: the shadow's margin lies outside the anchored frame. It is always as
    /// wide as the widest card, because a window that changes width also moves, and its old picture jumps sideways for a
    /// frame. Clicks fall through the empty sides. For the same reason one that grows upward always has its full height.</summary>
    private RectD FrameFor(Size card)
    {
        double s = monitor.Scale, margin = BarView.Shadow * s, width = Math.Max(card.Width, Math.Min(BarSurfaces.ExpandedWidth, m.MaxWidth));
        double height = dock?.Side.Up == true ? Math.Max(card.Height, m.MaxCardHeight) : card.Height;
        return Anchored(new(Math.Ceiling(width * s), Math.Ceiling(height * s))).Inset(-margin, -margin);
    }
    /// <summary>Where the card is inside a window with this frame.</summary>
    private RectD CardIn(RectD window)
    {
        double s = monitor.Scale, margin = BarView.Shadow * s, width = view.ContentSize.Width * s;
        var inner = window.Inset(margin, margin);
        if (m.Dock is { } side)
        {
            double height = Math.Min(inner.Height, view.ContentSize.Height * s);
            return new(side.Left ? inner.MaxX - width : inner.X, side.Up ? inner.MaxY - height : inner.Y, width, height);
        }
        double x = m.DisplayAnchor switch { BarAnchor.Leading => inner.X, BarAnchor.Trailing => inner.MaxX - width, _ => inner.MidX - width / 2 };
        return new(x, inner.Y, width, inner.Height);
    }
    private RectD TargetFrame() => FrameFor(view.ContentSize);

    /// <summary>Grows at once, so the card animates inside; shrinks after it has settled.</summary>
    private void SizeWanted(Size card)
    {
        if (!IsShown || dragging) return;
        var now = Native.WindowRect(handle).Size;
        var target = FrameFor(card);
        var (immediate, later) = BarLayout.Plan(now, target.Size);
        double s = monitor.Scale, margin = 2 * BarView.Shadow * s;
        if (Look.ReduceMotion) { Native.Place(handle, target); return; }
        Native.Place(handle, Anchored(new(immediate.Width - margin, immediate.Height - margin)).Inset(-margin / 2, -margin / 2));
        shrink.Stop();
        if (later) shrink.Start();
    }

    public void Reposition()
    {
        if (!IsShown || dragging) return;
        if (panel.Sphere is { } sphere) monitor = Native.MonitorAt(sphere.Center);
        var before = (m.Dock, m.MaxWidth, m.MaxCardHeight);
        Limits();
        if (m.Dock is not null && before == (m.Dock, m.MaxWidth, m.MaxCardHeight)) { Native.Place(handle, TargetFrame()); return; } // It follows him.
        view.Refresh(false);
        Native.Place(handle, TargetFrame());
    }

    private void ScreensChanged()
    {
        if (closed || dragging) return;
        // A monitor that is gone resolves to the nearest one left.
        monitor = Native.MonitorAt(panel.Sphere?.Center ?? Frame.Center);
        Limits();
        Reposition();
    }

    // ---- Dragging

    private void Press(object? sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Documents.Run) return;
        pressed = view.Card.CaptureMouse();
        dragStart = Native.Cursor;
        dragFrame = Native.WindowRect(handle);
        dragSphere = panel.Sphere;
        e.Handled = true;
    }

    private void Drag(object? sender, MouseEventArgs e)
    {
        if (!pressed) return;
        var at = Native.Cursor;
        if (!dragging && at.DistanceTo(dragStart) <= 3 * monitor.Scale) return;
        dragging = true;
        Native.MoveTo(handle, dragFrame.X + at.X - dragStart.X, dragFrame.Y + at.Y - dragStart.Y);
        if (dragSphere is { } s) panel.OnSphereDragged?.Invoke(new(s.MidX + at.X - dragStart.X, s.MidY + at.Y - dragStart.Y), false);
    }

    private void Release(object? sender, MouseButtonEventArgs e)
    {
        if (!pressed) return;
        bool moved = dragging;
        pressed = false;
        if (moved) EndDrag();
        view.Card.ReleaseMouseCapture();
        if (!moved) panel.RowClicked();
    }

    private void EndDrag()
    {
        dragging = false;
        if (dragSphere is { } s)
        {
            var at = Native.Cursor;
            panel.OnSphereDragged?.Invoke(new(s.MidX + at.X - dragStart.X, s.MidY + at.Y - dragStart.Y), true);
            Reposition();
            return;
        }
        var from = Native.WindowRect(handle);
        var card = CardIn(from);
        monitor = Native.MonitorAt(card.Center);
        Limits();
        panel.DragEnded(BarAnchors.Nearest(card.MidX, monitor.Work));
        view.Refresh(false);
        // The new anchor puts the card elsewhere in the window: start where the card was let go.
        from = new(from.X + card.X - CardIn(from).X, from.Y, from.Width, from.Height);
        var to = TargetFrame();
        if (Look.ReduceMotion) { Native.Place(handle, to); return; }
        FramePacer.For(0.32);
        double began = Look.Now;
        int mine = ++generation;
        void Step(object? _, EventArgs __)
        {
            double p = Math.Min(1, (Look.Now - began) / 0.28), q = 1 - Math.Pow(1 - p, 4);
            if (mine != generation || dragging || closed || p >= 1)
            {
                CompositionTarget.Rendering -= Step;
                if (mine == generation && !dragging && !closed) Native.Place(handle, TargetFrame());
                return;
            }
            Native.Place(handle, to with { X = from.X + (to.X - from.X) * q, Y = from.Y + (to.Y - from.Y) * q });
        }
        CompositionTarget.Rendering += Step;
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        base.OnClosed(e);
    }

    public void Dispose()
    {
        closed = true;
        ComponentDispatcher.ThreadFilterMessage -= Filter;
        shrink.Stop();
        view.Close();
        Close();
    }
}
