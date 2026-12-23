using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;
namespace Hyperglide.Bar;

/// <summary>Colors, type and motion of the bar. Under high contrast everything maps to the user's system colors.</summary>
internal static class Look
{
    public static bool? ReduceMotionOverride, HighContrastOverride;
    /// <summary>Freezes looping animations at this moment (snapshots).</summary>
    public static double? FrozenAt;
    public static bool ReduceMotion => ReduceMotionOverride ?? !(AnimationsChoice ?? SystemParameters.ClientAreaAnimation);
    /// <summary>The user's own choice in Settings; null follows Windows.</summary>
    public static bool? AnimationsChoice;
    public static bool HighContrast => HighContrastOverride ?? SystemParameters.HighContrast;
    public static double Now => FrozenAt ?? System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Only fonts that Windows itself installs: one that comes with a Store app (Cascadia, with Windows Terminal) loses its file when that app is updated, and every text in it then fails.</summary>
    public static readonly FontFamily Ui = new("Segoe UI Variable Text, Segoe UI"), Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
        Mono = new("Consolas, Courier New");
    /// <summary>Near-black: the readable text on the accent.</summary>
    public static readonly Brush OnAccentInk = Solid(0xFF1A0E08);

    public static Brush Primary => HighContrast ? SystemColors.WindowTextBrush : White(0.93);
    public static Brush Secondary => HighContrast ? SystemColors.WindowTextBrush : White(0.64);
    public static Brush Tertiary => HighContrast ? SystemColors.WindowTextBrush : White(0.5);
    public static Brush Accent => HighContrast ? SystemColors.HotTrackBrush : AccentBrush;
    public static Brush AccentFill => HighContrast ? SystemColors.HighlightBrush : AccentBrush;
    public static Brush OnAccent => HighContrast ? SystemColors.HighlightTextBrush : OnAccentInk;
    public static Brush Red => HighContrast ? SystemColors.WindowTextBrush : RedBrush;
    public static Brush Orange => HighContrast ? SystemColors.WindowTextBrush : OrangeBrush;
    private static readonly Brush AccentBrush = Frozen(new SolidColorBrush(Brand.Accent)), RedBrush = Solid(0xFFFF6961), OrangeBrush = Solid(0xFFFFA940);

    private static readonly Dictionary<int, Brush> Whites = [];
    public static Brush White(double opacity)
    {
        int a = (int)Math.Round(opacity * 255);
        if (!Whites.TryGetValue(a, out var b)) Whites[a] = b = Frozen(new SolidColorBrush(Color.FromArgb((byte)a, 255, 255, 255)));
        return b;
    }
    /// <summary>A faint fill; high contrast keeps surfaces plain.</summary>
    public static Brush Fill(double opacity) => HighContrast ? SystemColors.WindowBrush : White(opacity);
    public static Brush Hairline(double opacity) => HighContrast ? SystemColors.WindowTextBrush : White(opacity);
    public static Brush Tint(Brush of, double opacity)
    {
        if (HighContrast) return SystemColors.WindowBrush;
        var c = ((SolidColorBrush)of).Color;
        return Frozen(new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), c.R, c.G, c.B)));
    }
    public static Brush Card(bool hybrid) => HighContrast ? SystemColors.WindowBrush : hybrid
        ? Frozen(new LinearGradientBrush(Gray(0.12), Gray(0.057), new(0, 0), new(1, 1)))
        : Frozen(new LinearGradientBrush(Gray(0.122), Gray(0.078), 90));
    public static Color Gray(double v) => Color.FromRgb((byte)(v * 255), (byte)(v * 255), (byte)(v * 255));
    public static Brush Solid(uint argb) => Frozen(new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)));
    public static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    // ---- Elements

    public static TextBlock Text(string text, double size, Brush brush, FontWeight? weight = null, bool wrap = false, double lineHeight = 0)
    {
        var t = new TextBlock
        {
            Text = text, FontFamily = Ui, FontSize = size, Foreground = brush, FontWeight = weight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        if (lineHeight > 0) { t.LineHeight = lineHeight; t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; }
        return t;
    }

    /// <summary>Text the user can select and copy, with commands in monospace.</summary>
    public static RichTextBox Selectable(string text, double size, Brush brush, double lineHeight, FontWeight? weight = null)
    {
        var box = new RichTextBox
        {
            IsReadOnly = true, IsReadOnlyCaretVisible = false, BorderThickness = default, Background = Brushes.Transparent, Padding = default,
            Foreground = brush, FontFamily = Ui, FontSize = size, FontWeight = weight ?? FontWeights.Normal, IsTabStop = false, FocusVisualStyle = null,
            SelectionBrush = Accent, SelectionOpacity = 0.35, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsDocumentEnabled = false, Margin = new(-5, 0, -5, 0), // FlowDocument's own 5.
            Template = PlainTextTemplate, ContextMenu = null, Cursor = Cursors.IBeam,
        };
        SetText(box, text, size, lineHeight);
        // A wheel over text scrolls what is around it.
        box.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            (VisualTreeHelper.GetParent(box) as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
        };
        return box;
    }

    public static void SetText(RichTextBox box, string text, double size, double lineHeight)
    {
        if (Equals(box.Tag, text)) return;
        box.Tag = text;
        var p = new Paragraph { Margin = default, LineHeight = lineHeight, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
        foreach (var (run, code) in CommandText.Runs(text))
            p.Inlines.Add(code ? new Run(run) { FontFamily = Mono, FontSize = size - 0.5, Background = Fill(0.09) } : new Run(run));
        box.Document = new FlowDocument(p) { PagePadding = default, FontFamily = Ui, FontSize = size };
        AutomationProperties.SetName(box, text);
    }

    private static readonly ControlTemplate PlainTextTemplate = MakePlainTemplate();
    private static ControlTemplate MakePlainTemplate()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(UIElement.FocusableProperty, false);
        var t = new ControlTemplate(typeof(TextBoxBase)) { VisualTree = host };
        t.Seal();
        return t;
    }
    public static ControlTemplate TextTemplate => PlainTextTemplate;

    public static TextBlock Icon(string glyph, double size, Brush brush) => new()
    {
        Text = glyph, FontFamily = Icons, FontSize = size, Foreground = brush, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
    };

    /// <summary>A stroked vector symbol on a 16 × 16 grid, for shapes the icon font lacks.</summary>
    public static Path Stroke(string data, double size, Brush brush, double thickness = 1.4) => new()
    {
        Data = Geometry.Parse(data), Stroke = brush, StrokeThickness = thickness * 16 / size, StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, LayoutTransform = new ScaleTransform(size / 16, size / 16),
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Width = 16, Height = 16,
    };
    public const string TurnArrow = "M3,3 V7 A3,3 0 0 0 6,10 H13 M10,7 L13,10 L10,13", WaveformIcon = "M2,6.5 V9.5 M5,4 V12 M8,1.5 V14.5 M11,4 V12 M14,6.5 V9.5",
        SparkleShape = "M8,1 C8.7,5.2 10.8,7.3 15,8 C10.8,8.7 8.7,10.8 8,15 C7.3,10.8 5.2,8.7 1,8 C5.2,7.3 7.3,5.2 8,1 Z";

    public static Ellipse Dot(double size, Brush fill) => new() { Width = size, Height = size, Fill = fill, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

    public static StackPanel Row(double gap, params UIElement?[] items) => Stack(Orientation.Horizontal, gap, items);
    public static StackPanel Column(double gap, params UIElement?[] items) => Stack(Orientation.Vertical, gap, items);
    private static StackPanel Stack(Orientation o, double gap, UIElement?[] items)
    {
        var p = new StackPanel { Orientation = o };
        foreach (var i in items)
        {
            if (i is null) continue;
            if (p.Children.Count > 0 && gap > 0 && i is FrameworkElement f)
                f.Margin = o == Orientation.Horizontal ? new(f.Margin.Left + gap, f.Margin.Top, f.Margin.Right, f.Margin.Bottom)
                    : new(f.Margin.Left, f.Margin.Top + gap, f.Margin.Right, f.Margin.Bottom);
            p.Children.Add(i);
        }
        return p;
    }

    /// <summary>Middle fills what the trailing part leaves.</summary>
    public static Grid Split(UIElement? leading, UIElement middle, UIElement? trailing)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new());
        g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        if (leading is not null) g.Children.Add(leading);
        Grid.SetColumn(middle, 1);
        g.Children.Add(middle);
        if (trailing is not null) { Grid.SetColumn(trailing, 2); g.Children.Add(trailing); }
        return g;
    }

    public static void Name(DependencyObject e, string name, string? help = null)
    {
        AutomationProperties.SetName(e, name);
        if (!string.IsNullOrEmpty(help)) AutomationProperties.SetHelpText(e, help);
    }

    /// <summary>Tooltips and menus are windows of their own: they follow the bar out of screenshots.</summary>
    public static bool HidePopupsFromCapture = true;
    public static void Tip(FrameworkElement e, string? text)
    {
        if (string.IsNullOrEmpty(text)) { e.ToolTip = null; return; }
        if (e.ToolTip is ToolTip { Content: TextBlock t } && t.Text == text) return;
        var tip = new ToolTip
        {
            Content = Text(text, 12, HighContrast ? SystemColors.InfoTextBrush : White(0.9), wrap: true), MaxWidth = 340, Padding = new(9, 6, 9, 7),
            Background = HighContrast ? SystemColors.InfoBrush : Solid(0xFF2A2A2A), BorderBrush = Hairline(0.14), BorderThickness = new(1), HasDropShadow = false,
        };
        tip.Opened += (_, _) => ExcludePopup(tip);
        e.ToolTip = tip;
        ToolTipService.SetInitialShowDelay(e, 600);
    }
    public static void ExcludePopup(Visual popup)
    {
        if (HidePopupsFromCapture && PresentationSource.FromVisual(popup) is System.Windows.Interop.HwndSource s) Native.ExcludeFromCapture(s.Handle, true);
    }

    // ---- Motion

    public static void Pulse(UIElement e, double from, double to, double seconds)
    {
        if (ReduceMotion || FrozenAt is not null) return;
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Timeline.SetDesiredFrameRate(a, 60);
        e.BeginAnimation(UIElement.OpacityProperty, a);
    }
    public static void Spin(UIElement e, double seconds)
    {
        var r = new RotateTransform();
        e.RenderTransform = r;
        e.RenderTransformOrigin = new(0.5, 0.5);
        if (ReduceMotion || FrozenAt is not null) return;
        var a = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, 60);
        r.BeginAnimation(RotateTransform.AngleProperty, a);
    }
    public static void FadeIn(UIElement e, double seconds)
    {
        if (ReduceMotion || FrozenAt is not null) return;
        FramePacer.For(seconds);
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(seconds)) { FillBehavior = FillBehavior.Stop });
    }
}

/// <summary>A button drawn by its own content: hover and press lighten the fill. A click in an unfocused bar works
/// without taking the keyboard from the user's app.</summary>
internal sealed class BarButton : ButtonBase
{
    private readonly Border face = new();
    private readonly Brush? fill, hoverFill;
    private readonly Action? invoke;

    public BarButton(UIElement content, Action action, string name, string? tip = null, string? help = null, double radius = 13, Brush? fill = null,
        Brush? hoverFill = null, double width = double.NaN, double height = double.NaN, Thickness padding = default, Brush? border = null)
    {
        (this.fill, this.hoverFill) = (fill ?? Brushes.Transparent, hoverFill ?? fill ?? Look.Fill(0.09));
        face.CornerRadius = new(radius);
        face.Background = this.fill;
        face.Padding = padding;
        if (border is not null) { face.BorderBrush = border; face.BorderThickness = new(0.75); }
        Width = width; Height = height;
        VerticalAlignment = VerticalAlignment.Center;
        face.Child = content;
        Content = face;
        Template = Bare;
        Cursor = Cursors.Arrow;
        FocusVisualStyle = Ring;
        Look.Name(this, name, help);
        Look.Tip(this, tip);
        invoke = action;
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.5;
    }
    protected override void OnClick() { base.OnClick(); invoke?.Invoke(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        bool focusable = Focusable;
        if (Window.GetWindow(this) is not { IsActive: true }) Focusable = false;
        base.OnMouseLeftButtonDown(e);
        Focusable = focusable;
    }
    protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); face.Background = hoverFill; }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); face.Background = fill; }
    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e) { base.OnIsPressedChanged(e); face.Opacity = IsPressed ? 0.75 : 1; }
    // Enter belongs to the bar (send, or answer a question); Space presses the focused button.
    protected override void OnKeyDown(KeyEventArgs e) { if (e.Key != Key.Enter) base.OnKeyDown(e); }
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(BarButton b) : System.Windows.Automation.Peers.ButtonBaseAutomationPeer(b), System.Windows.Automation.Provider.IInvokeProvider
    {
        protected override string GetClassNameCore() => "Button";
        protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => System.Windows.Automation.Peers.AutomationControlType.Button;
        public override object? GetPattern(System.Windows.Automation.Peers.PatternInterface p) => p == System.Windows.Automation.Peers.PatternInterface.Invoke ? this : base.GetPattern(p);
        public void Invoke()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            b.Dispatcher.BeginInvoke(DispatcherPriority.Input, b.OnClick);
        }
    }

    private static readonly ControlTemplate Bare = MakeBare();
    private static ControlTemplate MakeBare() { var t = new ControlTemplate(typeof(BarButton)) { VisualTree = new(typeof(ContentPresenter)) }; t.Seal(); return t; }
    private static readonly Style Ring = MakeRing();
    private static Style MakeRing()
    {
        var r = new FrameworkElementFactory(typeof(Rectangle));
        r.SetValue(Shape.StrokeProperty, Look.Accent);
        r.SetValue(Shape.StrokeThicknessProperty, 1.5);
        r.SetValue(Rectangle.RadiusXProperty, 9.0);
        r.SetValue(Rectangle.RadiusYProperty, 9.0);
        r.SetValue(FrameworkElement.MarginProperty, new Thickness(-2));
        var s = new Style(typeof(Control));
        s.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = r }));
        return s;
    }
}

/// <summary>Draws itself frame by frame while visible; under reduced motion ten times a second, enough for new words and the level of the voice.</summary>
internal abstract class FrameElement : FrameworkElement
{
    private readonly double interval;
    private double last;
    private bool running, paced;

    protected FrameElement(double fps)
    {
        interval = 1 / fps;
        Loaded += (_, _) => Update();
        Unloaded += (_, _) => Update();
        IsVisibleChanged += (_, _) => Update();
    }
    protected abstract void Frame(double now);

    private void Update()
    {
        bool run = IsLoaded && IsVisible && Look.FrozenAt is null;
        if (run == running) return;
        running = run;
        if (run) CompositionTarget.Rendering += Tick; else CompositionTarget.Rendering -= Tick;
        if (run && !Look.ReduceMotion) { paced = true; FramePacer.Hold(); }
        else if (paced) { paced = false; FramePacer.Release(); }
    }
    private void Tick(object? _, EventArgs __)
    {
        double now = Look.Now;
        if (now - last < (Look.ReduceMotion ? 0.1 : interval - 0.004)) return;
        last = now;
        Frame(now);
    }
}
