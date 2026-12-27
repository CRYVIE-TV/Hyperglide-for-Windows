using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;
namespace Hyperglide.Bar;

/// <summary>A part of the bar, rebuilt only when what it is made of changes; live values update in place, so the caret,
/// focus, hover and scrolling survive.</summary>
internal sealed class Region : Decorator
{
    private object? key;
    private Action? live;
    public void Show(object? next, Func<(UIElement Content, Action? Live)> build)
    {
        if (!Equals(key, next))
        {
            key = next;
            live = null;
            Child = null;
            if (next is not null) (Child, live) = build();
            Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        }
        live?.Invoke();
    }
    public void Reset() { key = null; live = null; Child = null; }
}

/// <summary>Grows with its content up to a height, fades the edges with more to read, and can stay at the newest item.</summary>
internal sealed class FadingScroll : Grid
{
    private readonly ScrollViewer scroll;
    private readonly Border thumb = new() { Width = 3, CornerRadius = new(1.5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 0, 5, 0), IsHitTestVisible = false };
    private readonly double fade;
    public bool Pinned { get; set; }

    public FadingScroll(UIElement content, double maxHeight, double fade, bool pinned)
    {
        this.fade = fade;
        Pinned = pinned;
        MaxHeight = maxHeight;
        scroll = new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, PanningMode = PanningMode.VerticalOnly };
        thumb.Background = Look.Hairline(0.3);
        Children.Add(scroll);
        Children.Add(thumb);
        scroll.ScrollChanged += (_, e) =>
        {
            if (Pinned && e.ExtentHeightChange != 0) scroll.ScrollToEnd();
            else if (e.VerticalChange != 0 && e.ExtentHeightChange == 0) Pinned = pinned && scroll.VerticalOffset >= scroll.ScrollableHeight - 2;
            Update();
        };
        scroll.Loaded += (_, _) => { if (Pinned) scroll.ScrollToEnd(); Update(); };
    }

    public void SettleForSnapshot() { if (Pinned) scroll.ScrollToEnd(); UpdateLayout(); Update(); UpdateLayout(); }

    private void Update()
    {
        double view = scroll.ViewportHeight, extent = scroll.ExtentHeight, at = scroll.VerticalOffset;
        if (extent <= view + 0.5 || view <= 0) { scroll.OpacityMask = null; thumb.Visibility = Visibility.Collapsed; return; }
        thumb.Visibility = Visibility.Visible;
        thumb.Height = Math.Max(24, view * view / extent);
        thumb.Margin = new(0, at / (extent - view) * (view - thumb.Height), 5, 0);
        double f = Math.Min(0.4, fade / view);
        var stops = new GradientStopCollection { new(at > 0.5 ? Colors.Transparent : Colors.Black, 0), new(Colors.Black, f), new(Colors.Black, 1 - f), new(at < extent - view - 0.5 ? Colors.Transparent : Colors.Black, 1) };
        scroll.OpacityMask = Look.HighContrast ? null : Look.Frozen(new LinearGradientBrush(stops, 90));
    }
}

/// <summary>The bar's content: a 220 pt resting capsule that grows into a card. Every row shares one grid: a 16 pt glyph
/// column at x 14, then the text column at x 40.</summary>
internal sealed class BarView : Grid
{
    public const double RestingHeight = 36, RowHeight = 44, SteeringTopHeight = 40, Shadow = 22;
    private const double Lead = 14, GlyphWidth = 16, TextX = 40, ControlTrailing = 8, SheetTrailing = 18, ButtonTrailing = 12, Gap = 8, SheetBottom = 14,
        SheetGap = 12, NameWidth = 72, ReplyMax = 220, ConfirmMax = 240, HistoryMax = 320, MaxHeightFraction = 0.6;

    private readonly CommandPanel panel;
    private readonly BarModel m;
    private readonly Border shadow = new(), card = new();
    private readonly StackPanel stack = new() { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Region header = new(), top = new(), confirm = new(), field = new(), toolbar = new(), dial = new(), check = new(), hint = new(), sheet = new();
    private readonly ScaleTransform present = new(1, 1);
    private readonly TextBox input;
    private readonly HashSet<Guid> closedTurns = [];
    private readonly DispatcherTimer elapsedTimer, dwell;
    private Action? elapsed;
    private bool typing, scheduled;
    private FrameworkElement? modelPill;
    private Size settled;

    /// <summary>The size changed: from, to (device-independent, without the shadow margin).</summary>
    public Action<Size>? SizeWanted { get; set; }
    public TextBox Input => input;
    public Size ContentSize => settled;
    public Border Card => card;

    public BarView(CommandPanel panel)
    {
        this.panel = panel;
        m = panel.Model;
        Focusable = true;
        FocusVisualStyle = null;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale); // ClearType fringes on a transparent window.
        input = new()
        {
            FontFamily = Look.Ui, FontSize = 15, BorderThickness = default, Background = Brushes.Transparent, Padding = default, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            CaretBrush = Look.Accent, SelectionBrush = Look.Accent, SelectionOpacity = 0.35, VerticalContentAlignment = VerticalAlignment.Center, MaxHeight = 108, FocusVisualStyle = null,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Template = Look.TextTemplate, SpellCheck = { IsEnabled = false }, ContextMenu = null, UndoLimit = 100, MaxLength = 20_000, Margin = new(-2, 0, 0, 0),
        };
        input.TextChanged += (_, _) =>
        {
            if (typing) return;
            m.Input = input.Text;
            panel.TextEdited();
            Schedule();
        };
        input.PreviewMouseLeftButtonDown += (_, _) => { if (!panel.IsFocused) panel.FocusInput(); };

        foreach (var r in (Region[])[header, top, confirm, field, toolbar, dial, check, hint, sheet]) { r.Visibility = Visibility.Collapsed; stack.Children.Add(r); }
        shadow.IsHitTestVisible = false;
        shadow.Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 5, Direction = 270, Color = Colors.Black, Opacity = 0.5, RenderingBias = RenderingBias.Performance };
        shadow.Background = Look.Solid(0xFF101010);
        card.Child = stack;
        card.VerticalAlignment = shadow.VerticalAlignment = VerticalAlignment.Top;
        card.SizeChanged += (_, _) => ClipCard();
        card.RenderTransform = shadow.RenderTransform = present;
        Margin = new(Shadow);
        Children.Add(shadow);
        Children.Add(card);
        Look.Name(this, L10n.Tr("bar.a11y.window"));

        elapsedTimer = new() { Interval = TimeSpan.FromSeconds(0.25) };
        elapsedTimer.Tick += (_, _) => elapsed?.Invoke();
        dwell = new() { Interval = TimeSpan.FromSeconds(BarTiming.HoverDwell) };
        dwell.Tick += (_, _) => { dwell.Stop(); m.IsHovered = card.IsMouseOver && panel.HoverAllowed; };
        card.MouseEnter += (_, _) => dwell.Start();
        card.MouseMove += (_, _) => { if (!m.IsHovered && !dwell.IsEnabled) dwell.Start(); };
        card.MouseLeave += (_, _) => { dwell.Stop(); m.IsHovered = false; };
        m.Changed += Schedule;
        L10n.Changed += Rebuild;
        SystemParameters.StaticPropertyChanged += SystemChanged;
    }

    public void Close()
    {
        m.Changed -= Schedule;
        L10n.Changed -= Rebuild;
        SystemParameters.StaticPropertyChanged -= SystemChanged;
        elapsedTimer.Stop();
        dwell.Stop();
    }

    private void SystemChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(SystemParameters.HighContrast)) Rebuild(); }

    private void Rebuild()
    {
        foreach (Region r in stack.Children) r.Reset();
        input.CaretBrush = input.SelectionBrush = Look.Accent;
        Look.Name(this, L10n.Tr("bar.a11y.window"));
        Schedule();
    }

    /// <summary>One pass after everything that changed in this turn.</summary>
    public void Schedule()
    {
        if (scheduled) return;
        scheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () => { if (scheduled) Refresh(true); });
    }

    // ---- The pass

    public void Refresh(bool animate)
    {
        scheduled = false;
        var s = m.Surface;
        bool hybrid = m.UsesHybridCard, listening = m.IsListening;
        // The hybrid card keeps its composer controls while listening and after an answer.
        bool voice = hybrid && s is (BarSurface.Listening or BarSurface.Finished);
        elapsed = null;

        header.Show(hybrid && m.LatestReply is { } r ? (r.Id, m.ShowsHistory, m.LatestQuestion?.Id, m.ShowsHistory ? m.ShownMessages.Count : 0, m.Phase.IsBusy)
            : m.NewThreadNotice && s != BarSurface.Resting ? "notice" : null, () => hybrid && m.LatestReply is not null ? HybridHeader() : (Notice(), null));

        object? row = voice ? null : s switch
        {
            BarSurface.Resting => ("resting", m.HybridBar, m.NewThreadNotice, m.SetupHint is not null && m.CheckingModelId is null, m.MicrophoneMuted),
            BarSurface.Listening => m.IsPushToTalkSession ? "pill" : "dictation",
            BarSurface.Transcribing => "transcribing",
            BarSurface.Clip => ("clip", m.ClipStatus?.Stage),
            BarSurface.Error when m.PanelIsKey => null,
            BarSurface.Typing or BarSurface.Conversation => null,
            _ => ("status", s, m.Phase.Kind, m.CompactTask, m.Outcome, m.LatestReply is not null, m.Phase.IsBusy, m.MicrophoneMuted),
        };
        top.Show(row, () => s switch
        {
            BarSurface.Resting => Resting(),
            BarSurface.Listening => m.IsPushToTalkSession ? (Pill(), null) : Dictation(),
            BarSurface.Transcribing => Transcribing(),
            BarSurface.Clip => Clip_(),
            _ => Status(),
        });

        confirm.Show(s == BarSurface.Confirming ? (m.ConfirmationId, m.PanelIsKey, m.ConfirmationPrivateInCapture, m.MaxCardHeight) : null, Confirm);

        bool first = s is BarSurface.Typing or BarSurface.Conversation or BarSurface.Error;
        bool hasField = s is BarSurface.Typing or BarSurface.Conversation or BarSurface.Steering || (m.PanelIsKey && s is (BarSurface.Error or BarSurface.Confirming));
        bool tools = m.ShowsComposerToolbar;
        // One field for every surface: rebuilding its row would drop the caret.
        field.Show(hasField ? (first ? s == BarSurface.Error ? 2 : 1 : 0, tools, listening, !tools && m.MicrophoneMuted) : null, () => FieldRow(first, s == BarSurface.Error, !tools));

        toolbar.Show(tools || voice ? (hybrid, voice && listening, m.EffortOptions.Count > 0, tools, m.MicrophoneMuted) : null, () => Toolbar(hybrid, voice && listening));
        dial.Show((tools || voice) && m.ShowsEffortDial && m.EffortOptions.Count > 0 ? m.ModelId : null, Dial);
        check.Show(m.ShowsModelCheck ? m.CheckingModelId : null, () => (Checking(m.CheckingModelId!), null));

        bool hintFits = m.CheckingModelId is null && m.SetupHint is not null && !m.Phase.IsBusy && !listening && m.Confirmation is null && m.ClipStatus is null;
        bool noteFits = m.ShowsMemoryNote && (hybrid || s is BarSurface.Typing or BarSurface.Finished or BarSurface.Conversation);
        hint.Show(noteFits ? ("memory", m.MemoryNote, m.MemoryUndo) : hintFits && (hybrid || s is BarSurface.Typing or BarSurface.Finished or BarSurface.Conversation) && !(s == BarSurface.Finished && !hybrid && m.LatestReply is null && !m.SheetIsVisible)
            ? (m.SetupHint, m.SetupHintActionTitle) : null, () => (noteFits ? Hint(m.MemoryNote!, L10n.Tr("bar.memory.undo"), m.MemoryUndo, false) : Hint(m.SetupHint!, m.SetupHintActionTitle, m.SetupHintAction), null));

        object? below = hybrid || !m.SheetIsVisible ? null
            : m.ShowsHistory ? ("history", m.ShownMessages.Count, m.ShownMessages.LastOrDefault()?.Id, m.RetryInstruction, m.CheckingModelId is null, m.Phase.IsBusy)
            : s switch
            {
                BarSurface.Error => ("error", m.NewestError?.Id, m.RetryInstruction, m.CheckingModelId is null, m.SetupHint, m.SetupHintActionTitle),
                BarSurface.Listening or BarSurface.Transcribing => ("voice", m.VoiceReply?.Id, m.IsPushToTalkSession),
                BarSurface.Working or BarSurface.Steering or BarSurface.Finished when m.LatestReply is not null => ("reply", m.LatestReply?.Id),
                _ => null,
            };
        sheet.Show(below, () => m.ShowsHistory ? History() : s switch
        {
            BarSurface.Error => (ErrorBody(m.NewestError!), null),
            BarSurface.Listening or BarSurface.Transcribing => VoiceReply(m.VoiceReply!),
            _ => Reply(() => m.LatestReply, 0, SheetBottom),
        });

        if (elapsed is null || !m.IsOnScreen) elapsedTimer.Stop(); else elapsedTimer.Start();
        LayoutCard(animate, hybrid);
        KeepFocus();
    }

    /// <summary>The keyboard stays inside the bar as rows come and go.</summary>
    private void KeepFocus()
    {
        if (!panel.IsFocused || Window.GetWindow(this) is not { IsActive: true } w) return;
        if (Keyboard.FocusedElement is Visual v && v != w && v != this && v.IsDescendantOf(this)) return;
        if (Keyboard.FocusedElement is MenuItem) return;
        FocusField();
    }

    public void FocusField()
    {
        if (input.IsVisible) { if (!input.IsKeyboardFocused) { input.Focus(); input.CaretIndex = input.Text.Length; } }
        else Focus();
    }

    private void LayoutCard(bool animate, bool hybrid)
    {
        bool pill = m.Surface == BarSurface.Listening && m.IsPushToTalkSession;
        double radius = pill && m.VoiceReply is null ? 27 : m.Surface == BarSurface.Resting ? RestingHeight / 2 : hybrid ? 24 : 22, width = m.Width;
        card.Background = Look.Card(hybrid);
        // Beside the sphere it is lit by him.
        card.BorderBrush = m.Dock is null ? Look.Hairline(0.13) : Look.Tint(Look.Accent, 0.55);
        var glow = m.Dock is null ? (Color: Colors.Black, Depth: 5.0, Opacity: 0.5) : (Brand.Accent, 0, 0.42);
        if (shadow.Effect is DropShadowEffect e && (e.Color, e.ShadowDepth) != (glow.Color, glow.Depth)) (e.Color, e.ShadowDepth, e.Opacity) = glow;
        bool up = m.Dock?.Up == true;
        card.VerticalAlignment = shadow.VerticalAlignment = up ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        card.BorderThickness = new(1);
        card.CornerRadius = shadow.CornerRadius = new(radius);
        var align = m.Dock is { } dock ? dock.Left ? HorizontalAlignment.Right : HorizontalAlignment.Left : m.DisplayAnchor switch { BarAnchor.Leading => HorizontalAlignment.Left, BarAnchor.Trailing => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
        card.HorizontalAlignment = shadow.HorizontalAlignment = align;
        card.RenderTransformOrigin = shadow.RenderTransformOrigin = new(align switch { HorizontalAlignment.Left => 0, HorizontalAlignment.Right => 1, _ => 0.5 }, up ? 1 : 0);
        shadow.Visibility = Look.HighContrast ? Visibility.Collapsed : Visibility.Visible;
        stack.Width = width - 2;
        stack.Margin = default;
        stack.InvalidateMeasure();
        stack.Measure(new(width - 2, double.PositiveInfinity));
        double height = Math.Min(Math.Ceiling(Math.Max(stack.DesiredSize.Height + 2, m.VoiceSize?.Height ?? (m.Surface == BarSurface.Resting ? RestingHeight : RowHeight))), Math.Max(RowHeight, m.MaxCardHeight));
        var next = new Size(width, height);
        var from = new Size(double.IsNaN(card.Width) ? width : card.ActualWidth, double.IsNaN(card.Height) ? height : card.ActualHeight);
        bool changed = next != settled;
        settled = next;
        if (!animate || Look.ReduceMotion || Look.FrozenAt is not null || from.Width <= 0 || !IsVisible) Set(next);
        else if (changed)
        {
            FramePacer.For(0.36);
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            foreach (var b in (Border[])[card, shadow])
            {
                b.BeginAnimation(WidthProperty, new DoubleAnimation(from.Width, next.Width, TimeSpan.FromSeconds(0.32)) { EasingFunction = ease });
                b.BeginAnimation(HeightProperty, new DoubleAnimation(from.Height, next.Height, TimeSpan.FromSeconds(0.32)) { EasingFunction = ease });
            }
        }
        if (changed) SizeWanted?.Invoke(next);

        void Set(Size size)
        {
            foreach (var b in (Border[])[card, shadow])
            {
                b.BeginAnimation(WidthProperty, null);
                b.BeginAnimation(HeightProperty, null);
                (b.Width, b.Height) = (size.Width, size.Height);
            }
        }
    }

    private void ClipCard()
    {
        double r = Math.Max(0, card.CornerRadius.TopLeft - 1);
        stack.Clip = null;
        // The stack keeps its final width while the card is still growing into it, so clip in the card's own space.
        var clip = new RectangleGeometry(new(0, 0, card.ActualWidth, card.ActualHeight), r + 1, r + 1);
        card.Clip = clip;
    }

    public void Present(double from, double to, double seconds)
    {
        if (Look.ReduceMotion) { present.BeginAnimation(ScaleTransform.ScaleXProperty, null); present.BeginAnimation(ScaleTransform.ScaleYProperty, null); return; }
        FramePacer.For(seconds + 0.04);
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { EasingFunction = new CubicEase { EasingMode = to >= 1 ? EasingMode.EaseOut : EasingMode.EaseIn } };
        present.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        present.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    public static double MaxCardHeight(double workHeight) => Math.Floor(workHeight * MaxHeightFraction);

    // ---- Rows

    private enum GlyphKind { None, Ember, Breathing, Ring, Arc, Hand, Check, Stopped, Error, Pause, Info, Record }

    private static FrameworkElement Glyph(GlyphKind kind)
    {
        FrameworkElement e;
        switch (kind)
        {
            case GlyphKind.None: return new Border();
            case GlyphKind.Breathing: e = Look.Dot(7, Look.Accent); Look.Pulse(e, 1, 0.35, 1.4); break;
            case GlyphKind.Ring: e = new Ellipse { Width = 8, Height = 8, Stroke = Look.Accent, StrokeThickness = 1.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; break;
            case GlyphKind.Arc:
                e = new Path
                {
                    Data = Geometry.Parse(Look.ReduceMotion ? "M6,0.75 A5.25,5.25 0 1 1 5.99,0.75" : "M6,0.75 A5.25,5.25 0 1 1 0.75,6"), Width = 12, Height = 12, Stroke = Look.Accent, StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = Look.ReduceMotion ? 0.5 : 1,
                };
                Look.Spin(e, 0.9);
                break;
            case GlyphKind.Hand: e = Look.Icon("\uEA18", 14, Look.Accent); break;
            case GlyphKind.Check: e = Badge("M3.6,7.2 L6,9.5 L10.4,4.8", Look.Accent, Look.OnAccent); break;
            case GlyphKind.Error: e = Badge("M7,3.6 V7.6 M7,10.2 V10.3", Look.Red, Look.HighContrast ? SystemColors.WindowBrush : Look.OnAccentInk); break;
            case GlyphKind.Stopped: e = new Border { Width = 16, Height = 16, CornerRadius = new(8), Background = Look.Fill(0.12), Child = new Border { Width = 6, Height = 6, CornerRadius = new(1), Background = Look.Secondary } }; break;
            case GlyphKind.Pause: e = Look.Icon("\uE769", 11, Look.Secondary); break;
            case GlyphKind.Info: e = Look.Icon("\uE946", 13, Look.Tertiary); break;
            case GlyphKind.Record: e = new Grid { Width = 13, Height = 13, Children = { new Ellipse { Stroke = Look.Red, StrokeThickness = 1.4 }, Look.Dot(7, Look.Red) } }; break;
            default: e = Look.Dot(7, Look.Accent); break;
        }
        Look.Name(e, L10n.Tr("bar.glyph." + kind switch
        {
            GlyphKind.Breathing => "thinking", GlyphKind.Arc => "working", GlyphKind.Hand => "confirm", GlyphKind.Check => "done", GlyphKind.Stopped => "stopped",
            GlyphKind.Error => "error", GlyphKind.Pause => "paused", GlyphKind.Info => "hint", GlyphKind.Record => "recording", _ => "ready",
        }));
        return e;
    }

    private static Grid Badge(string mark, Brush fill, Brush ink) => new()
    {
        Width = 14, Height = 14,
        Children = { new Ellipse { Fill = fill }, new Path { Data = Geometry.Parse(mark), Stroke = ink, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = 14, Height = 14 } },
    };

    /// <summary>Glyph column (the minimize X while hovered), text column, trailing controls.</summary>
    private (Grid Row, Action Live) Row(double height, GlyphKind glyph, UIElement text, UIElement? trailing, bool minimizes, double right = ControlTrailing)
    {
        var g = Glyph(glyph);
        var x = minimizes ? Minimize() : null;
        var column = new Grid { Width = GlyphWidth, Margin = new(Lead - 1, 0, TextX - Lead - GlyphWidth, 0), Children = { g } };
        if (x is not null) column.Children.Add(x);
        var row = Look.Split(column, text, trailing);
        row.MinHeight = height;
        row.Margin = new(0, 0, right - 1, 0);
        if (trailing is FrameworkElement f) f.Margin = new(Gap, 0, 0, 0);
        return (row, () =>
        {
            if (x is null) return;
            bool on = m.IsHovered;
            // Kept in the tree, so a keyboard or a screen reader can always reach it.
            if (on && x.Opacity == 0) Look.FadeIn(x, 0.12);
            x.Opacity = on ? 1 : 0;
            g.Visibility = on ? Visibility.Hidden : Visibility.Visible;
        });
    }

    private BarButton Minimize() => new(Look.Icon("\uE711", 7.5, Look.Primary), panel.Hide, L10n.Tr("bar.minimize.a11y"),
        m.HotKeyName.Length == 0 ? L10n.Tr("bar.minimize.help") : L10n.Format("bar.minimize.help_key", m.HotKeyName), radius: 8, fill: Look.Fill(0.12), hoverFill: Look.Fill(0.2), width: 16, height: 16);

    private (UIElement, Action?) Resting()
    {
        bool muted = m.MicrophoneMuted && !m.NewThreadNotice, plain = m.HybridBar || m.NewThreadNotice || muted;
        var text = Look.Text(muted ? L10n.Tr("bar.mute.resting") : m.NewThreadNotice ? L10n.Tr("bar.resting.new_thread") : m.HybridBar ? L10n.Tr("bar.resting.talk_or_type") : Brand.Name, plain ? 13 : 12, muted ? Look.Red : Look.Secondary, plain ? FontWeights.Medium : FontWeights.SemiBold);
        UIElement mic = m.HybridBar && !m.MicrophoneMuted ? Disc("\uE720", 25, L10n.Tr("bar.resting.talk_title"), L10n.Format("bar.resting.talk_hint", m.PauseText), panel.ToggleVoice) : Mic(24);
        var (row, live) = Row(RestingHeight - 2, m.NewThreadNotice ? GlyphKind.Check : m.SetupHint is not null && m.CheckingModelId is null ? GlyphKind.Ring : GlyphKind.Ember, text, Look.Row(m.MicrophoneMuted ? 5 : 2, Settings(), MuteWhileOn(24), mic), true, 6);
        Look.Tip(text, m.HotKeyName.Length == 0 ? Brand.Name : $"{Brand.Name} ({m.HotKeyName})");
        return (row, live);
    }

    private BarButton Pill()
    {
        var b = new BarButton(new LevelBars(panel.Meter, pill: true), panel.ToggleVoice, L10n.Tr("voice_pill.a11y_label"), L10n.Tr("voice_pill.help"), L10n.Tr("voice_pill.a11y_hint"),
            radius: 27, hoverFill: Brushes.Transparent, height: VoicePillShape.Size.Height - 2) { HorizontalAlignment = HorizontalAlignment.Stretch };
        return b;
    }

    private (UIElement, Action?) Dictation()
    {
        var glyph = new GlyphView(m, panel.Meter, hybrid: false);
        var stop = StopTalking(glyph);
        stop.HorizontalAlignment = HorizontalAlignment.Right;
        stop.VerticalAlignment = VerticalAlignment.Bottom;
        stop.Margin = new(0, 0, 13, 20);
        Look.Name(glyph, L10n.Tr("dictation.a11y_text_label"));
        return (new Grid { Height = BarModel.DictationSize.Height - 2, Children = { glyph, stop } }, glyph.Sync);
    }

    /// <summary>Calls the app once per take, however often it is pressed.</summary>
    private BarButton StopTalking(GlyphView glyph)
    {
        BarButton? b = null;
        var square = new Border { Width = 11, Height = 11, CornerRadius = new(2.5), Background = Look.Primary };
        b = new BarButton(square, () =>
        {
            if (!glyph.Engine.Finish(Look.Now)) return;
            square.Child = null;
            ((Border)square.Parent).Child = Look.Row(3, Look.Dot(3.5, Look.Primary), Look.Dot(3.5, Look.Primary), Look.Dot(3.5, Look.Primary));
            ((FrameworkElement)((Border)b!.Content).Child).HorizontalAlignment = HorizontalAlignment.Center;
            b!.IsEnabled = false;
            Look.Name(b, L10n.Tr("dictation.a11y_finishing"));
            panel.ToggleVoice();
        }, L10n.Tr("dictation.stop_a11y"), L10n.Tr("dictation.stop_help"), L10n.Tr("dictation.stop_hint"), radius: 20.5, fill: Look.HighContrast ? SystemColors.WindowBrush : Look.Solid(0xFF2C2C2C),
            hoverFill: Look.HighContrast ? SystemColors.WindowBrush : Look.Solid(0xFF3A3A3A), width: 41, height: 41, border: Look.Hairline(0.08));
        return b;
    }

    private (UIElement, Action?) Transcribing()
    {
        var text = Look.Text("", 15, Look.Primary);
        var (row, live) = Row(RowHeight - 2, GlyphKind.Ember, text, Dots(8), true, 14);
        return (row, () =>
        {
            var preview = m.SettlingTranscript ?? "";
            text.Text = preview.Length == 0 ? L10n.Tr("bar.transcribing") : Tail(preview, text);
            text.Foreground = preview.Length == 0 ? Look.Secondary : Look.White(0.66);
            live();
        });
    }

    /// <summary>Keeps the newest words when the line is too long.</summary>
    private string Tail(string text, TextBlock on, double reserve = 130)
    {
        double max = m.Width - TextX - reserve;
        var typeface = new Typeface(on.FontFamily, on.FontStyle, on.FontWeight, on.FontStretch);
        double Width(string s) => new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, on.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
        if (Width(text) <= max) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi) { int mid = (lo + hi) / 2; if (Width("…" + text[mid..]) <= max) hi = mid; else lo = mid + 1; }
        return "…" + text[lo..].TrimStart();
    }

    private static StackPanel Dots(double right)
    {
        var p = Look.Row(5, Look.Dot(4, Look.Accent), Look.Dot(4, Look.Accent), Look.Dot(4, Look.Accent));
        for (int i = 0; i < 3; i++)
        {
            p.Children[i].Opacity = 0.45 + 0.2 * i;
            Look.Pulse(p.Children[i], 0.35 + 0.2 * i, 1 - 0.15 * i, 0.5 + 0.12 * i);
        }
        Look.Name(p, L10n.Tr("bar.transcribing.sending_a11y"));
        return p;
    }

    private (UIElement, Action?) Clip_()
    {
        bool recording = m.ClipStatus?.Stage == ClipStage.Recording;
        TextBlock title = Look.Text("", 14, Look.Primary, FontWeights.Medium), detail = Look.Text("", 11, Look.Secondary);
        (TextBlock Text, Action Live)? time = recording ? Elapsed(() => m.ClipStatus?.StartedAt, () => L10n.Tr("bar.clip.max_duration"), () => false) : null;
        var cancel = new BarButton(Look.Icon("\uE711", 10, Look.Secondary), () => panel.Delegate?.PanelCancelledVoice(), L10n.Tr("bar.clip.cancel_a11y"), L10n.Tr("bar.clip.cancel_help"), radius: 12, width: 24, height: 24);
        var text = Look.Column(0, title, detail);
        text.VerticalAlignment = VerticalAlignment.Center;
        var (row, _) = Row(RowHeight - 2, recording ? GlyphKind.Record : GlyphKind.Breathing, text, Look.Row(Gap, recording ? time!.Value.Text : m.ClipStatus?.Stage == ClipStage.Analyzing ? Dots(0) : null, cancel), false, 12);
        return (row, () => { title.Text = m.ClipStatus?.Title ?? "Astra"; detail.Text = m.ClipStatus?.Detail ?? ""; time?.Live(); });
    }

    private (UIElement, Action?) Status()
    {
        bool steering = m.Surface == BarSurface.Steering, compact = m.CompactTask, busy = m.Phase.IsBusy && m.Surface != BarSurface.Confirming;
        var glyph = m.Surface switch
        {
            BarSurface.Confirming => GlyphKind.Hand,
            BarSurface.Error => GlyphKind.Error,
            BarSurface.Finished => m.Outcome == BarOutcome.Stopped ? GlyphKind.Stopped : GlyphKind.Check,
            _ => m.Phase.Kind switch { AgentPhaseKind.Acting => GlyphKind.Arc, AgentPhaseKind.Paused => GlyphKind.Pause, _ => GlyphKind.Breathing },
        };
        var text = Look.Text("", steering || compact ? 13 : 13.5, Look.Primary);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        (TextBlock Text, Action Live)? time = null;
        UIElement? trailing = null;
        if (busy || (m.Phase.IsBusy && m.Surface == BarSurface.Confirming))
        {
            time = Elapsed(() => m.TaskStartedAt, () => m.LatencyText, () => m.EscapeArmed);
            var stop = compact ? Disc(null, 28, L10n.Tr("bar.status.stop_task"), L10n.Tr("bar.status.stop_task_hint"), panel.Stop)
                : new BarButton(Look.Row(6, new Border { Width = 8, Height = 8, CornerRadius = new(1.5), Background = Look.Red, VerticalAlignment = VerticalAlignment.Center }, Look.Text(L10n.Tr("bar.stop.button"), 12.5, Look.Red, FontWeights.SemiBold)),
                    panel.Stop, L10n.Tr("bar.stop.a11y"), L10n.Tr("bar.stop.help"), radius: 14, fill: Look.Tint(Look.Red, 0.18), hoverFill: Look.Tint(Look.Red, 0.28), height: 28, padding: new(11, 0, 11, 1), border: Look.HighContrast ? Look.Primary : null);
            trailing = Look.Row(compact ? 9 : Gap, time.Value.Text, m.MicrophoneMuted && !steering ? Mic(26) : null, stop);
        }
        else if (m.Surface == BarSurface.Finished) trailing = Look.Row(4, m.LatestReply is null ? null : Copy(() => m.LatestReply?.Text), Settings(), MuteWhileOn(26), m.MicrophoneMuted ? Muted() : Mic(26));
        else if (m.MicrophoneMuted) trailing = Mic(26);
        var (row, live) = Row((steering ? SteeringTopHeight : RowHeight) - 2, glyph, text, trailing, m.Surface != BarSurface.Confirming);
        return (row, () =>
        {
            var (words, strong) = compact ? (m.TaskLabel, false) : m.Headline;
            if (text.Text != words && text.Text.Length > 0) Look.FadeIn(text, 0.18);
            text.Text = words;
            text.Foreground = strong && !steering || compact ? Look.Primary : Look.Secondary;
            text.FontWeight = strong && !steering ? FontWeights.Medium : FontWeights.Normal;
            Look.Tip(text, m.Surface is BarSurface.Working or BarSurface.Steering ? m.Messages.LastOrDefault(x => x is { Role: MessageRole.User, IsSteer: false })?.Text : m.LatencyText);
            if (time is { } t) { t.Live(); if (compact) t.Text.Visibility = m.EscapeArmed ? Visibility.Collapsed : Visibility.Visible; }
            live();
        });
    }

    private (TextBlock Text, Action Live) Elapsed(Func<double?> since, Func<string?> tip, Func<bool> armed)
    {
        var t = Look.Text("", 11.5, Look.Tertiary);
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        void Tick()
        {
            t.Text = armed() ? L10n.Tr("bar.elapsed.escape_armed") : since() is { } s ? BarTiming.ElapsedText(panel.Clock.Now - s) : "";
            t.Foreground = armed() ? Look.Secondary : Look.Tertiary;
        }
        return (t, () => { Tick(); elapsed = Tick; Look.Tip(t, tip()); });
    }

    private (UIElement, Action?) FieldRow(bool first, bool error, bool showsMic)
    {
        (input.Parent as Panel)?.Children.Remove(input);
        var placeholder = Look.Text("", 15, Look.Tertiary);
        placeholder.IsHitTestVisible = false;
        var heard = Look.Text("", 15, Look.Primary);
        var slot = new Grid { Margin = new(0, 10, 0, 11), VerticalAlignment = VerticalAlignment.Center, Children = { placeholder, input, heard } };
        bool listening = m.IsListening;
        var mic = !showsMic ? null : listening
            ? new BarButton(new LevelBars(panel.Meter, pill: false), panel.ToggleVoice, L10n.Tr("bar.waveform.stop_a11y"), L10n.Tr("bar.waveform.stop_help"), radius: 14, fill: Look.Tint(Look.Accent, 0.14), hoverFill: Look.Tint(Look.Accent, 0.22), width: 88, height: 28)
            : Mic(28);
        var (row, live) = Row(RowHeight - 2, first ? error ? GlyphKind.Error : GlyphKind.Ember : GlyphKind.None, slot, mic, first);
        return (row, () =>
        {
            string prompt = L10n.Tr(m.Surface switch
            {
                BarSurface.Confirming => "bar.prompt.confirm_steer",
                BarSurface.Steering => "bar.prompt.steer",
                BarSurface.Conversation => "bar.prompt.followup",
                BarSurface.Typing when m.UsesHybridCard && !m.MicrophoneMuted => "bar.prompt.talk_or_type",
                _ => "bar.prompt.what_to_do",
            });
            Look.Name(input, prompt);
            input.Foreground = Look.Primary;
            if (input.Text != m.Input) { typing = true; input.Text = m.Input; input.CaretIndex = input.Text.Length; typing = false; }
            input.Visibility = listening ? Visibility.Collapsed : Visibility.Visible;
            placeholder.Text = prompt;
            placeholder.Visibility = !listening && m.Input.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            heard.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
            if (listening)
            {
                heard.Text = m.LiveTranscript is { } words ? Tail(words, heard) : L10n.Tr(m.IsPushToTalkSession ? "bar.field.ptt_steer" : "bar.field.talk_continue");
                heard.Foreground = m.LiveTranscript is null ? Look.Secondary : Look.Primary;
            }
            live();
        });
    }

    // ---- Controls

    private static BarButton IconButton(string icon, double size, Action action, string name, string tip, double diameter = 26) =>
        new(Look.Icon(icon, size, Look.Secondary), action, name, tip, radius: diameter / 2, width: diameter, height: diameter);

    private static BarButton Shelf(Action action, string name, string tip) =>
        new(Look.Stroke("M4.5,2 H11.5 V13.5 L8,10.6 L4.5,13.5 Z", 14, Look.Secondary, 1.2), action, name, tip, radius: 13, width: 26, height: 26);

    private BarButton Settings() => IconButton("\uE713", 14, () => panel.Delegate?.PanelRequestedSettings(), L10n.Tr("bar.toolbar.settings_a11y"), L10n.Tr("bar.toolbar.settings_help"));

    private string MuteTip(string key) => L10n.Tr(key) + (m.MuteKeyName.Length == 0 ? "" : $" ({m.MuteKeyName})");
    /// <summary>Mutes the microphone for Hyperglide alone. Null while it is muted: then a red one stands where talking would begin.</summary>
    private BarButton? MuteWhileOn(double diameter) => m.MicrophoneMuted ? null : IconButton("\uEC54", 14, panel.ToggleMute, L10n.Tr("bar.mute.a11y"), MuteTip("bar.mute.help"), diameter);
    /// <summary>Says in red and in words that he can't hear, and takes it back.</summary>
    private BarButton Muted(double? diameter = null)
    {
        var icon = Look.Icon("\uF781", 13, Look.Red);
        double height = diameter ?? 26;
        return new(diameter is null ? Look.Row(6, icon, Look.Text(L10n.Tr("bar.mute.label"), 12, Look.Red, FontWeights.SemiBold)) : icon, panel.ToggleMute, L10n.Tr("bar.mute.off_a11y"), MuteTip("bar.mute.off_help"),
            radius: height / 2, fill: Look.Tint(Look.Red, 0.18), hoverFill: Look.Tint(Look.Red, 0.28), width: diameter ?? double.NaN, height: height, padding: diameter is null ? new(10, 0, 10, 1) : default, border: Look.HighContrast ? Look.Primary : null);
    }

    private BarButton Mic(double diameter)
    {
        if (m.MicrophoneMuted) return Muted(diameter);
        var key = m.PushToTalk ? m.HotKeyName : "";
        return IconButton("\uE720", 14, panel.ToggleVoice, L10n.Tr("bar.mic.a11y"), L10n.Tr("bar.mic.help_base") + (key.Length == 0 ? "" : L10n.Format("bar.mic.help_ptt", key)), diameter);
    }

    /// <summary>A white disc with a dark glyph; a null icon is the stop square.</summary>
    private static BarButton Disc(string? icon, double size, string name, string tip, Action action)
    {
        var ink = Look.HighContrast ? Look.OnAccent : Look.Solid(0xFF101010);
        var fill = Look.HighContrast ? Look.AccentFill : Look.Solid(0xFFF5F5F5);
        UIElement glyph = icon is null ? new Border { Width = Math.Round(size * 0.32), Height = Math.Round(size * 0.32), CornerRadius = new(1.5), Background = ink } : Look.Icon(icon, size * 0.5, ink);
        return new(glyph, action, name, tip, radius: size / 2, fill: fill, hoverFill: Look.HighContrast ? fill : Brushes.White, width: size, height: size);
    }

    private static BarButton TextButton(string title, bool prominent, Action action, string? key = null, string? help = null, string? tip = null)
    {
        var ink = prominent ? Look.OnAccent : Look.Primary;
        var label = Look.Text(title, 13, ink, prominent ? FontWeights.SemiBold : FontWeights.Medium);
        var hintKey = key is null ? null : Look.Text(key, 11, ink);
        if (hintKey is not null) hintKey.Opacity = Look.HighContrast ? 1 : 0.65;
        return new(Look.Row(7, label, hintKey), action, title, tip, help, radius: 8, fill: prominent ? Look.AccentFill : Look.Fill(0.09), hoverFill: prominent ? Look.HighContrast ? Look.AccentFill : Look.Solid(0xFFFF7F45) : Look.Fill(0.15),
            height: 28, padding: new(12, 0, 12, 1), border: Look.HighContrast ? Look.Primary : null);
    }

    private static BarButton Copy(Func<string?> text)
    {
        var icon = Look.Icon("\uE8C8", 13, Look.Secondary);
        BarButton? b = null;
        b = new(icon, () =>
        {
            if (text() is not { Length: > 0 } words) return;
            try { Clipboard.SetDataObject(words, true); }
            catch (System.Runtime.InteropServices.ExternalException) { return; } // Another app holds the clipboard: no check mark.
            icon.Text = "\uE73E";
            Look.Name(b!, L10n.Tr("bar.copy_reply.copied"));
            var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            back.Tick += (_, _) => { back.Stop(); icon.Text = "\uE8C8"; Look.Name(b!, L10n.Tr("bar.copy_reply.help")); };
            back.Start();
        }, L10n.Tr("bar.copy_reply.help"), L10n.Tr("bar.copy_reply.help"), radius: 13, width: 26, height: 26);
        return b;
    }

    private BarButton NewThread(bool disabled)
    {
        var b = new BarButton(Look.Row(5, Look.Icon("\uE70F", 11.5, Look.Secondary), Look.Text(L10n.Tr("bar.resting.new_thread"), 12, Look.Secondary, FontWeights.Medium)), panel.RequestNewConversation,
            L10n.Tr("bar.toolbar.new_thread_a11y"), L10n.Tr(disabled ? "bar.toolbar.new_thread_busy_help" : "bar.toolbar.new_thread_help"), radius: 13, height: 26, padding: new(8, 0, 8, 1)) { IsEnabled = !disabled };
        ToolTipService.SetShowOnDisabled(b, true);
        return b;
    }

    // ---- Composer toolbar

    private (UIElement, Action?) Toolbar(bool hybrid, bool listening)
    {
        var name = Look.Text("", 12, Look.Secondary, FontWeights.Medium);
        name.MaxWidth = hybrid ? 124 : 150;
        var spark = new Path { Data = Geometry.Parse(Look.SparkleShape), Fill = Look.Accent, Width = 16, Height = 16, LayoutTransform = new ScaleTransform(0.75, 0.75), VerticalAlignment = VerticalAlignment.Center };
        var model = PillButton(Look.Row(6, spark, name, Look.Icon("\uE70D", 7.5, Look.Tertiary)), OpenModelMenu, hybrid);
        modelPill = model;

        BarButton? effort = null;
        TextBlock? level = null;
        if (m.EffortOptions.Count > 0)
        {
            level = Look.Text("", 12, Look.Secondary, FontWeights.Medium);
            effort = PillButton(new Border { Child = level }, () => { if (!panel.IsFocused) panel.FocusInput(); m.ShowsEffortDial = !m.ShowsEffortDial; }, hybrid);
        }

        var shelf = m.ShowsComposerToolbar || !hybrid ? Shelf(() => panel.Delegate?.PanelRequestedShelf(), L10n.Tr("bar.composer.notes_a11y"), L10n.Tr("menu.notes")) : null;
        var send = new BarButton(Look.Icon("\uE74A", 11.5, Look.OnAccent), panel.HandleReturn, L10n.Tr("bar.composer.send_a11y"), L10n.Tr("bar.toolbar.send_help"), L10n.Tr("bar.composer.send_hint"),
            radius: hybrid ? 17 : 13, fill: Look.AccentFill, hoverFill: Look.HighContrast ? Look.AccentFill : Look.Solid(0xFFFF7F45), width: hybrid ? 34 : 26, height: hybrid ? 34 : 26);

        GlyphView? glyph = listening ? new(m, panel.Meter, hybrid: true) : null;
        FrameworkElement talk;
        StackPanel? shortcut = null;
        if (m.MicrophoneMuted) talk = Muted();
        else if (hybrid)
        {
            shortcut = Look.Row(6, Look.Icon("\uE8BD", 13, Look.Tertiary), Keycap(L10n.Tr("bar.key.conversation")));
            shortcut.Margin = new(4, 0, 2, 0);
            talk = Disc(listening ? null : "\uE720", 34, L10n.Tr(listening ? "bar.hybrid.disc.stop_a11y" : "bar.hybrid.disc.start_a11y"),
                listening ? L10n.Tr("bar.hybrid.disc.stop_hint") : L10n.Format("bar.hybrid.disc.start_hint", m.PauseText), () =>
                {
                    if (glyph is null || glyph.Engine.Finish(Look.Now)) panel.ToggleVoice();
                });
        }
        else
            talk = new BarButton(Look.Row(6, Look.Icon("\uE720", 13, Look.Primary), Look.Text(L10n.Tr("bar.toolbar.talk_label"), 12, Look.Primary, FontWeights.Medium), Look.Text(L10n.Tr("bar.key.conversation"), 11, Look.Tertiary)), panel.ToggleVoice,
                L10n.Tr("bar.hybrid.disc.start_a11y"), L10n.Format("bar.composer.talk_help_simple", m.PauseText), radius: 13, fill: Look.Fill(0.08), hoverFill: Look.Fill(0.14), height: 26, padding: new(9, 0, 9, 1), border: Look.HighContrast ? Look.Primary : null);

        var controls = Look.Split(Look.Row(hybrid ? 2 : 6, model, effort), new Border(), Look.Row(6, Settings(), shelf, MuteWhileOn(26), shortcut, talk, send));
        controls.Height = hybrid ? 52 : 36;
        controls.Margin = hybrid ? new(13, 0, 15, 4) : new(TextX - 9, 0, ControlTrailing - 1, 6);
        Look.Name(controls, L10n.Tr("bar.composer.task_options_a11y"));
        FrameworkElement content = controls;
        if (glyph is not null)
        {
            controls.VerticalAlignment = VerticalAlignment.Bottom;
            Look.Tip(glyph, L10n.Format("dictation.hybrid_help", m.PauseText));
            content = new Grid { Children = { glyph, controls } };
        }
        return (content, () =>
        {
            bool none = m.ModelId.Length == 0;
            var label = none ? L10n.Tr("bar.model.choose_ai") : BarComposer.ModelLabel(panel.Catalog.DisplayName(m.ModelId));
            name.Text = label;
            Look.Name(model, L10n.Format("bar.toolbar.model_a11y", label), L10n.Tr("bar.composer.model_hint"));
            Look.Tip(model, none ? L10n.Tr("bar.model.choose_ai.detail") : m.ModelSections.SelectMany(x => x.Choices).FirstOrDefault(c => c.Id == m.ModelId)?.Detail ?? L10n.Tr("bar.toolbar.model_change_help"));
            if (effort is not null && level is not null)
            {
                string title = panel.Catalog.EffortLabel(m.Effort);
                int lit = 1 + (int)(EffortScale.Position(EffortScale.ResolvedIndex(m.Effort, m.EffortOptions), m.EffortOptions.Count) * 3);
                (level.Parent as Panel)?.Children.Remove(level);
                level.Text = title;
                level.Margin = default;
                if (((Border)effort.Content).Child is Border b)
                {
                    b.Child = null;
                    b.Child = Look.Row(6, EffortDial.Strength(lit), listening ? null : level, Look.Icon(m.ShowsEffortDial ? "\uE70E" : "\uE70D", 7.5, Look.Tertiary));
                }
                Look.Name(effort, L10n.Format("bar.toolbar.effort_a11y", title), L10n.Tr("bar.composer.effort_hint"));
                Look.Tip(effort, L10n.Format("bar.composer.effort_help", title, panel.Catalog.EffortDetail(m.Effort).TrimEnd('.')));
            }
            bool typed = m.ShowsComposerToolbar && m.CanSend;
            if (shortcut is not null) shortcut.Visibility = m.ShowsComposerToolbar && !m.CanSend ? Visibility.Visible : Visibility.Collapsed;
            send.Visibility = !hybrid || typed ? Visibility.Visible : Visibility.Collapsed;
            send.IsEnabled = m.CanSend && m.CheckingModelId is null;
            glyph?.Sync();
        });
    }

    private static BarButton PillButton(UIElement content, Action action, bool minimal) => new(content, action, "", radius: 13, fill: minimal ? Brushes.Transparent : Look.Fill(0.08), hoverFill: Look.Fill(0.14),
        height: 26, padding: new(minimal ? 7 : 9, 0, minimal ? 7 : 10, 1), border: minimal && !Look.HighContrast ? null : Look.Hairline(0.12));

    private static Border Keycap(string key) => new()
    {
        Child = Look.Text(key, 10.5, Look.Secondary, FontWeights.Medium), CornerRadius = new(5), Padding = new(6, 1, 6, 3), Background = Look.Fill(0.07), BorderBrush = Look.Hairline(0.13), BorderThickness = new(0.75), VerticalAlignment = VerticalAlignment.Center,
    };

    private (UIElement, Action?) Dial()
    {
        var d = new EffortDial(m.EffortOptions, m.Effort, panel.Catalog, panel.SelectEffort);
        return (d, () => d.Sync(m.EffortOptions, m.Effort));
    }

    private void OpenModelMenu()
    {
        // The menu closes on a click elsewhere only while this app has the keyboard.
        if (!panel.IsFocused) panel.FocusInput();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (modelPill is not { IsVisible: true }) return;
            var menu = ModelMenu();
            menu.PlacementTarget = modelPill;
            menu.Closed += (_, _) => panel.RefocusAfterMenu();
            menu.IsOpen = true;
        });
    }

    internal ContextMenu ModelMenu()
    {
        var menu = BarMenu.Create();
        void Item(string title, Action action, bool enabled = true) => menu.Items.Add(BarMenu.Item(title, action, enabled: enabled));
        if (m.ModelId.Length == 0) { Item(L10n.Tr("bar.hint.choose_ai"), () => panel.Delegate?.PanelRequestedAISetup(SettingsAITarget.Overview)); menu.Items.Add(BarMenu.Line()); }
        foreach (var section in m.ModelSections)
        {
            menu.Items.Add(BarMenu.Caption(section.Title));
            if (section.Choices.Count == 0)
            {
                var item = BarMenu.Item(L10n.Tr("provider.center.action.configure"), () => panel.Delegate?.PanelRequestedAISetup(SettingsAITarget.Provider(section.Id)));
                Look.Name(item, $"{section.Title}, {L10n.Tr("provider.center.action.configure")}");
                menu.Items.Add(item);
            }
            foreach (var c in section.Choices) menu.Items.Add(BarMenu.Item(c.Name, () => panel.SelectModel(c.Id), c.Id == m.ModelId, tip: c.Detail));
        }
        if (m.ModelSections.Count > 0) menu.Items.Add(BarMenu.Line());
        Item(L10n.Tr("bar.menu.add_provider"), () => panel.Delegate?.PanelRequestedAISetup(SettingsAITarget.Catalog));
        Item(L10n.Tr("bar.menu.manage_connections"), () => panel.Delegate?.PanelRequestedAISetup(SettingsAITarget.Connections));
        menu.Items.Add(BarMenu.Line());
        Item(L10n.Tr("bar.resting.new_thread"), panel.RequestNewConversation, !m.Phase.IsBusy);
        Item(L10n.Tr("bar.error.settings"), () => panel.Delegate?.PanelRequestedSettings());
        return menu;
    }

    // ---- Cards

    private static UIElement Notice() => new Border
    {
        Padding = new(Lead - 1, 0, Lead, 0), Height = 30,
        Child = Look.Row(8, Glyph(GlyphKind.Check), Look.Text(L10n.Tr("bar.resting.new_thread"), 12, Look.Secondary, FontWeights.Medium)),
    };

    private UIElement Checking(string id)
    {
        var spin = Glyph(GlyphKind.Arc);
        var cancel = TextButton(L10n.Tr("provider.key.cancel"), false, panel.CancelCheck, help: L10n.Format("bar.model.cancel_a11y_hint", panel.Catalog.DisplayName(id)));
        var row = Look.Split(new Border { Width = GlyphWidth, Margin = new(Lead - 1, 0, TextX - Lead - GlyphWidth, 0), Child = spin }, Look.Text(L10n.Tr("settings.claude.checking"), 12.5, Look.Secondary, FontWeights.Medium), cancel);
        row.Margin = new(0, 4, ButtonTrailing - 1, SheetBottom);
        return row;
    }

    private UIElement Hint(string text, string? actionTitle, Action? action, bool isSetup = true)
    {
        var words = Look.Selectable(text, 12.5, Look.Secondary, 18);
        var icon = Glyph(GlyphKind.Info);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new(0, 2, 0, 0);
        var row = Look.Split(new Border { Width = GlyphWidth, Margin = new(Lead - 1, 0, TextX - Lead - GlyphWidth, 0), Child = icon }, new Border { Child = words }, null);
        row.Margin = new(0, 2, SheetTrailing, 0);
        var column = Look.Column(10, row, actionTitle is null || action is null ? null : Buttons(TextButton(actionTitle, isSetup, action, help: isSetup ? L10n.Tr("bar.hint.choose_ai.a11y_hint") : null)));
        column.Margin = new(0, 0, 0, SheetBottom);
        return column;
    }

    private static StackPanel Buttons(params UIElement?[] items)
    {
        var p = Look.Row(Gap, items);
        p.HorizontalAlignment = HorizontalAlignment.Right;
        p.Margin = new(TextX, 0, ButtonTrailing - 1, 0);
        return p;
    }

    private static (UIElement, Action?) Reply(Func<BarMessage?> message, double topMargin, double bottom)
    {
        var text = Look.Selectable("", 15, Look.Primary, 22);
        text.Margin = new(SheetTrailing - 6, 0, SheetTrailing - 5, 0);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        var scroll = new FadingScroll(text, ReplyMax, 16, false) { Margin = new(0, topMargin, 0, bottom) };
        return (scroll, () => { if (message() is { } x) Look.SetText(text, x.DisplayText, 15, 22); });
    }

    private (UIElement, Action?) VoiceReply(BarMessage message)
    {
        bool error = message.Role == MessageRole.Error;
        var title = Look.Split(null, Look.Text(message.SourceTitle, 12, error ? Look.Red : Look.Accent, FontWeights.SemiBold), Copy(() => m.VoiceReply?.Text));
        title.Margin = new(SheetTrailing, 0, 12, 0);
        title.Height = 34;
        var (body, live) = Reply(() => m.VoiceReply, 0, SheetBottom);
        return (new Border { Child = Look.Column(0, title, body), BorderBrush = Look.Hairline(0.09), BorderThickness = new(0, 1, 0, 0) }, live);
    }

    private (UIElement, Action?) Confirm()
    {
        var id = m.ConfirmationId ?? Guid.Empty;
        var badges = new WrapPanel { Margin = new(0, 1, 0, 0) };
        badges.Children.Add(Badge("\uEA18", L10n.Tr("bar.confirm.one_time_badge"), Look.Accent));
        if (m.ConfirmationPrivateInCapture) badges.Children.Add(Badge("\uED1A", L10n.Tr("bar.confirm.private_badge"), Look.Orange));

        double chrome = 200 + (m.PanelIsKey ? RowHeight : 0), max = double.IsFinite(m.MaxCardHeight) ? Math.Clamp(m.MaxCardHeight - chrome, 88, ConfirmMax) : ConfirmMax;
        var question = Look.Selectable("", 14.5, Look.Primary, 21);
        // Verbatim: a command in a question must look exactly like what will run.
        question.Document = new(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(m.Confirmation ?? "")) { Margin = default, LineHeight = 21 }) { PagePadding = default, FontFamily = Look.Ui, FontSize = 14.5 };
        question.Margin = new(6, 9, 6, 10);
        Look.Name(question, m.Confirmation ?? "");
        AutomationProperties.SetLiveSetting(question, AutomationLiveSetting.Assertive);
        var box = new Border { CornerRadius = new(10), Background = Look.Fill(0.05), BorderBrush = Look.Hairline(0.12), BorderThickness = new(0.75), Child = new FadingScroll(question, max, 12, false) };
        var scope = Look.Text(L10n.Format("bar.confirm.scope_note", ((int)CommandPanel.ConfirmTimeout).ToString()), 11.5, Look.Secondary, wrap: true);

        var refused = new Border
        {
            CornerRadius = new(8), Background = Look.Tint(Look.Orange, 0.14), BorderBrush = Look.HighContrast ? Look.Primary : Look.Tint(Look.Orange, 0.4), BorderThickness = new(0.75), Padding = new(10, 7, 10, 8),
            Child = Look.Split(new Border { Child = Look.Icon("\uE7BA", 13, Look.Orange), Margin = new(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Top }, Look.Text(L10n.Tr("bar.confirm.attempt_refused"), 11.5, Look.Primary, FontWeights.Medium, wrap: true), null),
        };
        AutomationProperties.SetLiveSetting(refused, AutomationLiveSetting.Assertive);
        var hears = Look.Row(7, Look.Icon("\uE720", 13, Look.Accent), Look.Text(L10n.Tr("bar.confirm.hears"), 12.5, Look.Primary, FontWeights.Medium, wrap: true));
        AutomationProperties.SetAutomationId(hears, "confirm.hears");
        var body = Look.Column(9, badges, box, hears, scope, refused);
        body.Margin = new(TextX - 1, 0, SheetTrailing, 0);
        BarButton no = TextButton(L10n.Tr("bar.confirm.cancel"), false, () => panel.AnswerConfirmation(id, false), m.PanelIsKey ? L10n.Tr("bar.key.esc") : null, L10n.Tr("bar.confirm.cancel_hint")), yes = null!, yesKey = null!;
        yes = TextButton(L10n.Tr("bar.confirm.continue"), true, () => panel.AnswerConfirmation(id, true), null, L10n.Tr("bar.confirm.continue_hint"));
        yesKey = TextButton(L10n.Tr("bar.confirm.continue"), true, () => panel.AnswerConfirmation(id, true), L10n.Tr("bar.key.enter"), L10n.Tr("bar.confirm.continue_hint"));
        var all = Look.Column(11, body, Buttons(no, yes, yesKey));
        yesKey.Margin = yes.Margin;
        all.Margin = new(0, 0, 0, m.PanelIsKey ? 4 : SheetBottom);
        Look.Name(all, L10n.Tr("bar.headline.confirm"));
        return (all, () =>
        {
            hears.Visibility = m.ConfirmationHearsAnswer ? Visibility.Visible : Visibility.Collapsed;
            refused.Visibility = m.ConfirmationAttemptRefused ? Visibility.Visible : Visibility.Collapsed;
            bool key = m.PanelIsKey && m.Input.Length == 0;
            yes.Visibility = key ? Visibility.Collapsed : Visibility.Visible;
            yesKey.Visibility = key ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private static Border Badge(string icon, string text, Brush color) => new()
    {
        CornerRadius = new(10), Padding = new(8, 2, 9, 3), Margin = new(0, 0, 6, 4), Background = Look.Tint(color, 0.15), BorderBrush = Look.HighContrast ? Look.Primary : Look.Tint(color, 0.38), BorderThickness = new(0.75),
        Child = Look.Row(5, Look.Icon(icon, 10.5, color), Look.Text(text, 11, color, FontWeights.SemiBold)),
    };

    private UIElement ErrorButtons(bool repairable)
    {
        // A hint about this very problem replaces the general Settings button.
        bool repair = repairable && m.CheckingModelId is null && m.SetupHintAction is not null && m.SetupHintActionTitle is not null && m.NewestError?.Text == m.SetupHint?.Trim();
        var settings = TextButton(repair ? m.SetupHintActionTitle! : L10n.Tr("bar.error.settings"), false, repair ? m.SetupHintAction! : () => panel.Delegate?.PanelRequestedSettings());
        BarButton? retry = null;
        if (m.RetryInstruction is { } instruction)
            retry = TextButton(L10n.Tr("bar.error.try_again"), true, panel.Retry, tip: L10n.Format("bar.error.try_again_help", instruction.Length > 60 ? instruction[..59] + "…" : instruction));
        if (retry is not null) retry.IsEnabled = m.CheckingModelId is null;
        return Buttons(settings, retry);
    }

    private UIElement ErrorBody(BarMessage message)
    {
        var text = Look.Selectable(message.Text, 13.5, Look.Primary, 19);
        text.Margin = new(TextX - 6, 0, SheetTrailing - 5, 0);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Assertive);
        var column = Look.Column(13, new FadingScroll(text, ReplyMax, 16, false), ErrorButtons(true));
        column.Margin = new(0, m.PanelIsKey ? 4 : 0, 0, SheetBottom);
        return column;
    }

    // ---- History

    private (UIElement, Action?) History()
    {
        var head = Look.Split(null, Look.Text(L10n.Tr("bar.history.title"), 12, Look.Secondary, FontWeights.Medium), NewThread(m.Phase.IsBusy));
        head.Margin = new(SheetTrailing, 0, 10, 4);
        var list = new StackPanel();
        RichTextBox? last = null;
        BarMessage? before = null;
        var shown = m.ShownMessages;
        foreach (var x in shown)
        {
            bool user = x.Role == MessageRole.User, error = x.Role == MessageRole.Error;
            double size = x.Role == MessageRole.Agent ? 14 : 13, line = x.Role == MessageRole.Agent ? 20 : 18.5;
            last = Look.Selectable(x.DisplayText, size, user ? Look.Secondary : Look.Primary, line, user ? FontWeights.Medium : null);
            var who = Look.Text(user ? L10n.Tr(x.IsSteer ? "bar.message.you_steer" : "bar.message.you") : x.SourceTitle, 12, user ? Look.Secondary : error ? Look.Red : Look.Accent, FontWeights.SemiBold, wrap: true);
            who.Width = NameWidth;
            who.Margin = new(0, size == 14 ? 2 : 1, 10, 0);
            who.VerticalAlignment = VerticalAlignment.Top;
            var row = Look.Split(who, Look.Column(SheetGap, last, x.Id == m.NewestError?.Id ? ErrorButtons(false) : null), null);
            if (row.Children[1] is StackPanel { Children: [_, FrameworkElement actions] }) actions.Margin = new(0, SheetGap, 0, 0);
            row.Margin = new(SheetTrailing, before is null ? 0 : before.Role == MessageRole.User && !user ? 7 : SheetGap, SheetTrailing, 0);
            list.Children.Add(row);
            before = x;
        }
        var column = Look.Column(0, head, new FadingScroll(list, HistoryMax, 20, true));
        column.Margin = new(0, 2, 0, 16);
        return (column, () => { if (last is not null && m.ShownMessages.LastOrDefault() is { } x) Look.SetText(last, x.DisplayText, x.Role == MessageRole.Agent ? 14 : 13, x.Role == MessageRole.Agent ? 20 : 18.5); });
    }

    private (UIElement, Action?) HybridHeader()
    {
        bool expanded = m.ShowsHistory;
        double available = Math.Max(38, m.MaxCardHeight - (m.IsListening ? 170 : 104) - 72);
        var icon = expanded ? (FrameworkElement)Look.Icon("\uE81C", 13, Look.Secondary) : Look.Stroke(Look.TurnArrow, 14, Look.Secondary);
        var x = Minimize();
        var glyph = new Grid { Width = GlyphWidth, Margin = new(0, 0, 8, 0), Children = { icon, x } };
        var title = Look.Text("", 13, Look.Secondary);
        var toggle = new BarButton(expanded ? Look.Row(6, Look.Text(L10n.Tr("bar.hybrid.collapse"), 12, Look.Secondary, FontWeights.Medium), Look.Icon("\uE70E", 8, Look.Secondary))
                : Look.Row(6, Look.Icon("\uE81C", 12, Look.Secondary), Look.Text(L10n.Tr("bar.history.title"), 12, Look.Secondary, FontWeights.Medium)), () => m.HistoryExpanded = !m.HistoryExpanded,
            L10n.Tr(expanded ? "bar.hybrid.collapse_a11y" : "bar.hybrid.expand_a11y"), radius: 13, height: 26, padding: new(8, 0, 8, 1));
        var head = Look.Split(glyph, title, Look.Row(2, Copy(() => m.LatestReply?.Text), NewThread(m.Phase.IsBusy), toggle));
        head.Margin = new(19, 11, 12, 7);

        var (body, live) = expanded ? Turns(Math.Min(available, HistoryMax)) : Answer(() => m.LatestReply, Math.Min(available, ReplyMax));
        var line = new Border { Height = 1, Background = Look.Hairline(0.09), Margin = new(20, 14, 20, 0) };
        return (Look.Column(0, head, body, line), () =>
        {
            title.Text = expanded ? L10n.Tr("bar.history.title") : m.LatestQuestion?.Text.ReplaceLineEndings(" ") ?? m.LatestReply?.SourceTitle ?? "";
            Look.Tip(title, title.Text);
            x.Opacity = m.IsHovered ? 1 : 0;
            icon.Visibility = m.IsHovered ? Visibility.Hidden : Visibility.Visible;
            live?.Invoke();
        });
    }

    private static (UIElement, Action?) Answer(Func<BarMessage?> message, double max)
    {
        var body = new Decorator { Margin = new(20, 0, 20, 0) };
        string? shown = null;
        RichTextBox? text = null;
        return (new FadingScroll(body, max, 12, false), () =>
        {
            if (message()?.DisplayText is not { } next || next == shown) return;
            shown = next;
            if (HybridTurn.Steps(next) is { } steps) { text = null; body.Child = Steps(steps); }
            else if (text is not null) Look.SetText(text, next, 15, 22);
            else body.Child = text = Plain(next);
        });
    }

    private static RichTextBox Plain(string text)
    {
        var t = Look.Selectable(text, 15, Look.Primary, 22);
        AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Polite);
        return t;
    }

    private static StackPanel Steps(IReadOnlyList<string> steps) => Look.Column(6, [.. steps.Select((s, i) =>
    {
        var number = new Border
        {
            Width = 19, Height = 19, CornerRadius = new(9.5), Background = Look.Tint(Look.Accent, 0.14), BorderBrush = Look.HighContrast ? Look.Primary : Look.Tint(Look.Accent, 0.32), BorderThickness = new(0.75), VerticalAlignment = VerticalAlignment.Top,
            Margin = new(0, 2, 10, 0), Child = Look.Text((i + 1).ToString(), 10.5, Look.Accent, FontWeights.SemiBold),
        };
        ((TextBlock)number.Child).HorizontalAlignment = HorizontalAlignment.Center;
        ((TextBlock)number.Child).Margin = new(0, 0, 0, 1);
        return (UIElement)Look.Split(number, Look.Selectable(s, 15, Look.Primary, 22), null);
    })]);

    private (UIElement, Action?) Turns(double max)
    {
        var turns = HybridTurn.Group(m.ShownMessages);
        var list = new StackPanel { Margin = new(20, 0, 20, 0) };
        FadingScroll? scroll = null;
        Action? live = null;
        for (int i = 0; i < turns.Count; i++)
        {
            var turn = turns[i];
            if (i == turns.Count - 1)
            {
                if (turn.Question is { } q)
                {
                    var asked = Look.Selectable(q.Text, 13, Look.Primary, 18.5);
                    asked.Margin = new(7, 6, 7, 8);
                    // A RichTextBox takes all the width it gets: size the bubble to its words.
                    double natural = new FormattedText(q.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Look.Ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 13, Brushes.Black, 1).Width;
                    list.Children.Add(new Border { Child = asked, Background = Look.Fill(0.08), CornerRadius = new(14), HorizontalAlignment = HorizontalAlignment.Right, Width = Math.Min(natural + 32, BarSurfaces.HybridWidth - 70), Margin = new(0, 0, 0, 10) });
                }
                var (body, update) = Answer(() => m.LatestReply, double.PositiveInfinity);
                ((Decorator)((ScrollViewer)((FadingScroll)body).Children[0]).Content).Margin = default;
                list.Children.Add(body);
                live = update;
                continue;
            }
            bool open = !closedTurns.Contains(turn.Message.Id), error = turn.Message.Role == MessageRole.Error;
            var prefix = turn.Question is null || error ? turn.Message.SourceTitle + " · " : "";
            var answer = Look.Selectable(prefix + turn.Message.DisplayText, 13, error ? Look.Red : Look.HighContrast ? Look.Primary : Look.White(0.8), 19);
            answer.Margin = new(turn.Question is null ? -5 : 17, turn.Question is null ? 0 : 5, -5, 0);
            answer.Visibility = open || turn.Question is null ? Visibility.Visible : Visibility.Collapsed;
            if (turn.Question is { } question)
            {
                var chevron = Look.Icon(open ? "\uE70E" : "\uE70D", 8, Look.Secondary);
                var arrow = Look.Stroke(Look.TurnArrow, 13, Look.Secondary);
                arrow.Margin = new(0, 2, 9, 0);
                arrow.VerticalAlignment = VerticalAlignment.Top;
                chevron.Margin = new(8, 0, 0, 0);
                BarButton? b = null;
                b = new(Look.Split(arrow, Look.Text(question.Text, 13, Look.Secondary, wrap: true), chevron), () =>
                {
                    bool show = answer.Visibility != Visibility.Visible;
                    if (show) closedTurns.Remove(turn.Message.Id); else closedTurns.Add(turn.Message.Id);
                    answer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    chevron.Text = show ? "\uE70E" : "\uE70D";
                    scroll!.Pinned = false;
                    AutomationProperties.SetItemStatus(b!, L10n.Tr(show ? "bar.hybrid.turn_expanded" : "bar.hybrid.turn_collapsed"));
                    Schedule();
                }, question.Text, radius: 6, hoverFill: Brushes.Transparent) { HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetItemStatus(b, L10n.Tr(open ? "bar.hybrid.turn_expanded" : "bar.hybrid.turn_collapsed"));
                list.Children.Add(b);
            }
            list.Children.Add(answer);
            list.Children.Add(new Border { Height = 1, Background = Look.Hairline(0.08), Margin = new(0, 11, 0, 11) });
        }
        scroll = new(list, max, 12, true);
        return (scroll, live);
    }
}
