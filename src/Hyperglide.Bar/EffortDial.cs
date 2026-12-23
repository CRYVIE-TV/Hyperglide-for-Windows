using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace Hyperglide.Bar;

public static class EffortScale
{
    public const double Width = 304, TrackHeight = 28, KnobDiameter = 34, SliderHeight = 38;

    public static int Clamp(int index, int count) => count > 0 ? Math.Clamp(index, 0, count - 1) : 0;

    public static int ResolvedIndex(string selected, IReadOnlyList<string> options)
    {
        for (int i = 0; i < options.Count; i++) if (options[i] == selected) return i;
        for (int i = 0; i < options.Count; i++) if (options[i].Trim().Equals(selected.Trim(), StringComparison.OrdinalIgnoreCase)) return i;
        return 0;
    }

    public static double Position(int index, int count) => count > 1 ? (double)Clamp(index, count) / (count - 1) : 0.5;
    private static double Safe(double p) => double.IsFinite(p) ? Math.Clamp(p, 0, 1) : 0;
    public static int NearestIndex(double position, int count) =>
        count > 1 ? Clamp((int)Math.Round(Safe(position) * (count - 1), MidpointRounding.AwayFromZero), count) : 0;
    public static double DragPosition(double x, double trackWidth, double knob = KnobDiameter) =>
        trackWidth - knob is > 0 and var span && double.IsFinite(x) ? Math.Clamp((x - knob / 2) / span, 0, 1) : 0;
    public static double KnobCenterX(double position, double trackWidth, double knob = KnobDiameter) => knob / 2 + Safe(position) * Math.Max(0, trackWidth - knob);
    public static double[] TickPositions(int count, double trackWidth, double knob = KnobDiameter) =>
        [.. Enumerable.Range(0, Math.Max(0, count)).Select(i => KnobCenterX(Position(i, count), trackWidth, knob))];
    public static bool IsIntense(string option, int index, int count) =>
        option.Trim().ToLowerInvariant() is "ultra" or "persistent" || (count >= 5 && index == count - 1);
}

/// <summary>Drag preview that commits once, on release, plus keyboard and screen reader steps.</summary>
public sealed class EffortSession(IReadOnlyList<string> options, string selected)
{
    public int CommittedIndex { get; private set; } = EffortScale.ResolvedIndex(selected, options);
    public int PreviewIndex { get; private set; } = EffortScale.ResolvedIndex(selected, options);
    public double? DragPosition { get; private set; }
    public bool IsDragging { get; private set; }

    public void SyncExternal(IReadOnlyList<string> options, string selected)
    {
        if (!IsDragging) CommittedIndex = PreviewIndex = EffortScale.ResolvedIndex(selected, options);
    }
    public void UpdateDrag(double x, double trackWidth, IReadOnlyList<string> options)
    {
        IsDragging = true;
        double p = EffortScale.DragPosition(x, trackWidth);
        DragPosition = options.Count <= 1 ? 0.5 : p;
        PreviewIndex = EffortScale.NearestIndex(p, options.Count);
    }
    /// <summary>The level to store, or null when nothing changed.</summary>
    public string? EndDrag(double x, double trackWidth, IReadOnlyList<string> options, string selected)
    {
        IsDragging = false;
        return Jump(EffortScale.NearestIndex(EffortScale.DragPosition(x, trackWidth), options.Count), options, selected);
    }
    public void CancelDrag() { IsDragging = false; DragPosition = null; PreviewIndex = CommittedIndex; }
    public string? Step(int delta, IReadOnlyList<string> options, string selected) =>
        Jump(EffortScale.Clamp(PreviewIndex + delta, options.Count), options, selected);
    public string? Jump(int index, IReadOnlyList<string> options, string selected)
    {
        DragPosition = null;
        if (options.Count == 0) return null;
        int target = PreviewIndex = EffortScale.Clamp(index, options.Count);
        if (target == CommittedIndex && options[target] == selected) return null;
        CommittedIndex = target;
        return options[target];
    }
}

/// <summary>The reasoning level slider under the composer.</summary>
internal sealed class EffortDial : StackPanel
{
    private readonly IModelCatalog catalog;
    private readonly Action<string> commit;
    private readonly TextBlock label, hint, detail;
    private readonly Border hintPill;
    private readonly StackPanel bars;
    private readonly Slider slider;
    private IReadOnlyList<string> options;
    private string selected;
    private EffortSession session;

    public EffortDial(IReadOnlyList<string> options, string selected, IModelCatalog catalog, Action<string> commit)
    {
        (this.options, this.selected, this.catalog, this.commit) = (options, selected, catalog, commit);
        session = new(options, selected);
        Width = EffortScale.Width - 32;
        Margin = new(16, 10, 16, 14);
        HorizontalAlignment = HorizontalAlignment.Center;
        label = Look.Text("", 13.5, Look.Primary, FontWeights.SemiBold);
        hint = Look.Text("", 11, Look.Tertiary, FontWeights.Medium);
        hintPill = new() { Child = hint, CornerRadius = new(9), Padding = new(7, 2, 7, 3) };
        bars = Strength(1);
        slider = new(this);
        detail = Look.Text("", 11.5, Look.Secondary, wrap: true);
        detail.MinHeight = 32;
        detail.VerticalAlignment = VerticalAlignment.Top;
        detail.Margin = new(0, 5, 0, 0);
        Children.Add(new Border { Height = 20, Child = Look.Split(bars, new Border { Child = label, Margin = new(7, 0, 8, 0) }, hintPill) });
        Children.Add(new Border { Child = slider, Margin = new(0, 9, 0, 7) });
        Children.Add(Look.Split(Look.Text(L10n.Tr("effort.dial.faster"), 10.5, Look.Tertiary, FontWeights.Medium), new Border(),
            Look.Text(L10n.Tr("effort.dial.smarter"), 10.5, Look.Tertiary, FontWeights.Medium)));
        Children.Add(detail);
        Refresh();
    }

    public static StackPanel Strength(int lit, double scale = 1)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 4; i++)
            p.Children.Add(new Border { Width = 2 * scale, Height = (3 + i * 2.4) * scale, CornerRadius = new(scale), Margin = new(i == 0 ? 0 : 1.5 * scale, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom, Background = Look.HighContrast ? (i < lit ? SystemColors.WindowTextBrush : SystemColors.GrayTextBrush) : Look.White(i < lit ? 0.8 : 0.24) });
        return p;
    }

    public void Sync(IReadOnlyList<string> options, string selected)
    {
        (this.options, this.selected) = (options, selected);
        session.SyncExternal(options, selected);
        Refresh();
    }

    private int Index => EffortScale.Clamp(session.PreviewIndex, options.Count);
    private string Active => options.Count == 0 ? "" : options[Index];
    private bool Intense => EffortScale.IsIntense(Active, Index, options.Count);

    private void Refresh()
    {
        label.Text = catalog.EffortLabel(Active);
        detail.Text = catalog.EffortDetail(Active);
        bool intense = Intense;
        label.Foreground = intense && !Look.HighContrast ? WarmText : Look.Primary;
        hint.Text = intense ? L10n.Tr("effort.dial.higher_usage")
            : options.Count < 2 ? ""
            : slider.IsMouseOver || session.IsDragging ? L10n.Tr("effort.dial.faster_smarter")
            : L10n.Format("effort.dial.step_of", Index + 1, options.Count);
        hint.Foreground = intense ? (Look.HighContrast ? Look.Primary : WarmText) : Look.Tertiary;
        hintPill.Background = intense ? Look.Tint(Look.Accent, 0.18) : null;
        for (int i = 0; i < 4; i++) ((Border)bars.Children[i]).Background = Look.HighContrast ? Look.Primary
            : i < 1 + (int)(EffortScale.Position(Index, options.Count) * 3) ? Look.Accent : Look.White(0.24);
        slider.InvalidateVisual();
    }

    private void Commit(string? level)
    {
        if (level is not null)
        {
            selected = level;
            if (Intense) slider.Burst();
            commit(level);
        }
        Refresh();
    }

    private static readonly Brush WarmText = Look.Frozen(new LinearGradientBrush(Color.FromRgb(255, 184, 71), Color.FromRgb(255, 138, 77), 0)),
        Fill = Look.Frozen(new LinearGradientBrush(Color.FromRgb(230, 89, 31), Brand.Accent, 0)),
        IntenseFill = Look.Frozen(new LinearGradientBrush(new GradientStopCollection([new(Color.FromRgb(217, 77, 20), 0), new(Brand.Accent, 0.5), new(Color.FromRgb(255, 153, 46), 1)]), 0));

    private sealed class Slider : FrameElement
    {
        private readonly EffortDial dial;
        private double shown = double.NaN, burstAt = double.NegativeInfinity, drawnAt;

        public Slider(EffortDial dial) : base(60)
        {
            this.dial = dial;
            Height = EffortScale.SliderHeight;
            Focusable = true;
            FocusVisualStyle = null;
            Look.Name(this, L10n.Tr("effort.dial.a11y_label"), L10n.Tr("effort.dial.a11y_hint"));
            MouseEnter += (_, _) => dial.Refresh();
            MouseLeave += (_, _) => dial.Refresh();
            GotKeyboardFocus += (_, _) => InvalidateVisual();
            LostKeyboardFocus += (_, _) => InvalidateVisual();
        }
        public void Burst() => burstAt = Look.Now;
        protected override void Frame(double now) => InvalidateVisual();
        protected override Size MeasureOverride(Size s) => new(double.IsInfinity(s.Width) ? 272 : s.Width, EffortScale.SliderHeight);

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (Window.GetWindow(this) is { IsActive: true }) Focus();
            CaptureMouse();
            Drag(e);
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Drag(e); }
        private void Drag(MouseEventArgs e)
        {
            e.Handled = true;
            dial.session.UpdateDrag(e.GetPosition(this).X, ActualWidth, dial.options);
            shown = dial.session.DragPosition ?? shown;
            dial.Refresh();
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) return;
            e.Handled = true;
            var level = dial.session.EndDrag(e.GetPosition(this).X, ActualWidth, dial.options, dial.selected);
            ReleaseMouseCapture();
            dial.Commit(level);
        }
        protected override void OnLostMouseCapture(MouseEventArgs e) { if (dial.session.IsDragging) { dial.session.CancelDrag(); dial.Refresh(); } }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            var (o, s) = (dial.options, dial.selected);
            string? level;
            switch (e.Key)
            {
                case Key.Left or Key.Down: level = dial.session.Step(-1, o, s); break;
                case Key.Right or Key.Up: level = dial.session.Step(1, o, s); break;
                case Key.Home: level = dial.session.Jump(0, o, s); break;
                case Key.End: level = dial.session.Jump(o.Count - 1, o, s); break;
                default: return;
            }
            e.Handled = true;
            dial.Commit(level);
        }

        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = EffortScale.SliderHeight, th = EffortScale.TrackHeight, top = (h - th) / 2, now = Look.Now;
            var options = dial.options;
            if (w <= 0 || options.Count == 0) return;
            double target = dial.session.DragPosition ?? EffortScale.Position(dial.Index, options.Count);
            // Ease the knob to its stop; a drag follows the pointer exactly.
            shown = double.IsNaN(shown) || Look.ReduceMotion || Look.FrozenAt is not null || dial.session.IsDragging || Math.Abs(target - shown) < 0.003
                ? target : shown + (target - shown) * (1 - Math.Exp(-14.3 * Math.Clamp(now - drawnAt, 0, 0.05)));
            drawnAt = now;
            double cx = EffortScale.KnobCenterX(shown, w), fill = Math.Min(w, cx + EffortScale.KnobDiameter / 2);
            var track = new Rect(0, top, w, th);
            d.DrawRectangle(Brushes.Transparent, null, new(0, 0, w, h));
            d.DrawRoundedRectangle(Look.Fill(0.12), new Pen(Look.Hairline(0.14), Look.HighContrast ? 1 : 0.5), track, th / 2, th / 2);
            d.PushClip(new RectangleGeometry(new(0, top, fill, th), th / 2, th / 2));
            d.DrawRectangle(Look.HighContrast ? Look.AccentFill : dial.Intense ? IntenseFill : Fill, null, new(0, top, fill, th));
            if (!Look.HighContrast) Sparkles(d, w, top, now);
            d.Pop();
            foreach (var x in EffortScale.TickPositions(options.Count, w))
                d.DrawEllipse(Look.White(x <= fill - 4 ? 0.45 : 0.3), null, new(x, h / 2), 2.5, 2.5);
            double age = now - burstAt;
            if (age is >= 0 and < 0.28 && !Look.ReduceMotion)
            {
                double p = age / 0.28;
                d.PushOpacity(Math.Pow(1 - p, 1.5));
                for (int i = 0; i < 12; i++)
                {
                    double a = i / 12.0 * Math.PI * 2, r = EffortScale.KnobDiameter / 2 + (26 + i * 7 % 5 * 4) * p, size = 2 * (1 - p * 0.35);
                    d.DrawEllipse(i % 3 == 0 ? Look.Orange : Look.Accent, null, new(cx + Math.Cos(a) * r, h / 2 + Math.Sin(a) * r - p * 4), size, size);
                }
                d.Pop();
            }
            double k = EffortScale.KnobDiameter / 2 * (dial.session.IsDragging && !Look.ReduceMotion ? 1.05 : 1);
            for (int i = 3; i > 0; i--) d.DrawEllipse(Look.Solid(0x16000000), null, new(cx, h / 2 + 1), k + i, k + i);
            d.DrawEllipse(Look.HighContrast ? SystemColors.WindowTextBrush : Brushes.White, null, new(cx, h / 2), k, k);
            if (IsKeyboardFocused) d.DrawRoundedRectangle(null, new Pen(Look.Accent, 2), new(-3, top - 3, w + 6, th + 6), th / 2 + 3, th / 2 + 3);
        }

        /// <summary>Soft sparks that drift to the left inside the filled part.</summary>
        private void Sparkles(DrawingContext d, double w, double top, double now)
        {
            static double Fract(double v) => v - Math.Floor(v);
            bool still = Look.ReduceMotion;
            double t = still ? 0 : now, wrap = w + 10, gain = dial.Intense ? 0.72 : 0.54, floor = dial.Intense ? 0.1 : 0.06;
            for (int i = 1, n = Math.Max(6, (int)Math.Round(w / 22)); i <= n; i++)
            {
                double a = Fract(Math.Sin(i * 12.9898) * 43758.5453), b = Fract(Math.Sin(i * 78.233) * 24634.6345), c = Fract(Math.Sin(i * 37.719) * 15973.317);
                double x = ((a * w - t * (72 + c * 46)) % wrap + wrap) % wrap - 5, r = 0.85 + c * 0.85;
                double wave = 0.5 + 0.5 * Math.Sin(still ? a * Math.PI * 6 : t * (2.4 + b * 4.2) + a * Math.PI * 2);
                d.DrawEllipse(Look.White(floor + gain * wave * wave), null, new(x, top + 5 + b * (EffortScale.TrackHeight - 10)), r, r);
            }
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
        private sealed class Peer(Slider s) : FrameworkElementAutomationPeer(s), IRangeValueProvider, IValueProvider
        {
            private EffortDial Dial => s.dial;
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
            protected override string GetClassNameCore() => "Slider";
            public override object? GetPattern(PatternInterface p) => p is PatternInterface.RangeValue or PatternInterface.Value ? this : base.GetPattern(p);
            public bool IsReadOnly => false;
            public double Value => Dial.Index;
            public double Minimum => 0;
            public double Maximum => Math.Max(0, Dial.options.Count - 1);
            public double SmallChange => 1;
            public double LargeChange => 1;
            public void SetValue(double v) => Dial.Commit(Dial.session.Jump((int)Math.Round(v), Dial.options, Dial.selected));
            string IValueProvider.Value => Dial.catalog.EffortLabel(Dial.Active) + " — " + Dial.catalog.EffortDetail(Dial.Active);
            void IValueProvider.SetValue(string value)
            {
                int i = Dial.options.ToList().FindIndex(o => o == value || Dial.catalog.EffortLabel(o) == value);
                if (i < 0) throw new ArgumentException(value);
                SetValue(i);
            }
        }
    }
}
