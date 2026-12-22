using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
namespace Hyperglide.Bar;

/// <summary>One part of a drawing, in physical virtual-desktop pixels.</summary>
internal abstract record PlanPart(RectD Bounds)
{
    public sealed record Stroke(Geometry Path, double Width, bool DrawOn) : PlanPart(OverlayLayout.Around(Path, Width));
    public sealed record Fill(Geometry Path, double Alpha, double Width) : PlanPart(OverlayLayout.Around(Path, Width));
    /// <summary>A single-line label in a capsule.</summary>
    public sealed record Pill(string Text, RectD Frame) : PlanPart(Frame);
    /// <summary>A wrapped note.</summary>
    public sealed record Bubble(string Text, RectD Frame) : PlanPart(Frame);
}

/// <summary>A drawing laid out for the monitor it is on. Scale turns the style's sizes into that monitor's pixels.</summary>
internal sealed record OverlayPlan(AnnotationKind Kind, int? Step, IReadOnlyList<PlanPart> Parts, Color Color, RectD Bounds, double Scale)
{
    public PlanPart.Pill? Label => Parts.OfType<PlanPart.Pill>().FirstOrDefault();
}

/// <summary>Sizes at 100%.</summary>
internal sealed record DrawingStyle(double LabelSize, double NoteSize, double PadX, double PadY, double Line, double BoxLine, double FillAlpha,
    double FillLine, double ArrowHead, double ArrowGap, double Halo, double HaloAlpha, double PillBorderAlpha, double PillBorder, double PillShadow,
    double PillGap, double NoteBorder, double NoteShadow, double NoteShadowRadius)
{
    public static readonly DrawingStyle Normal = new(12.5, 14, 8, 4, 2.6, 2.2, 0.2, 1.2, 14, 7, 2, 0.2, 0.18, 0.5, 0, 6, 0.5, 0.22, 12);
    /// <summary>Bolder, so drawings survive video compression.</summary>
    public static readonly DrawingStyle Presentation = new(13.5, 15, 10, 5, 3.5, 3, 0.24, 1.6, 16, 10, 2.5, 0.38, 0.24, 0.75, 0.28, 8, 0.75, 0.3, 14);
    public static DrawingStyle For(bool presentation) => presentation ? Presentation : Normal;
    public static double Marker(int? step) => step is { } n ? Math.Max(17, 7 + n.ToString(CultureInfo.InvariantCulture).Length * 7) : 6;
}

/// <summary>Where drawings and their labels go. Pure: monitors come in, geometry goes out.</summary>
internal static partial class OverlayLayout
{
    private const double LabelMax = 260, NoteMax = 320, Margin = 8;
    public const double NotePadX = 12, NotePadY = 9;

    /// <summary>Null when there is nothing to anchor to.</summary>
    public static OverlayPlan? Plan(ResolvedAnnotation a, IReadOnlyList<MonitorArea> screens, PointD pointer, bool presentation = false,
        IReadOnlyList<RectD>? avoiding = null, int? step = null)
    {
        var anchorPoint = a.Rect?.Center ?? (a.Points.Count > 0 ? a.Points[0] : pointer);
        var monitor = Nearest(screens, anchorPoint);
        return new Layout(DrawingStyle.For(presentation), monitor, avoiding ?? [], step).Plan(a);
    }

    public static MonitorArea Nearest(IReadOnlyList<MonitorArea> screens, PointD p) =>
        screens.Count == 0 ? new(0, new(0, 0, 1280, 720), new(0, 0, 1280, 720), 1) : screens.MinBy(s => Distance(s.Frame, p));
    private static double Distance(RectD r, PointD p) =>
        Math.Sqrt(Math.Pow(Math.Max(Math.Max(r.MinX - p.X, 0), p.X - (r.MaxX - 1)), 2) + Math.Pow(Math.Max(Math.Max(r.MinY - p.Y, 0), p.Y - (r.MaxY - 1)), 2));

    public static RectD Around(Geometry g, double width) => FromRect(g.Bounds).Inset(-2 * width, -2 * width);
    public static RectD FromRect(Rect r) => r.IsEmpty ? RectD.Zero : new(r.X, r.Y, r.Width, r.Height);
    public static Rect ToRect(RectD r) => new(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));
    private static Point P(double x, double y) => new(x, y);

    /// <summary>Keeps a frame inside the work area less a margin, at its own size where possible.</summary>
    public static RectD Clamp(RectD f, RectD screen, double scale)
    {
        var b = screen.Inset(Margin * scale, Margin * scale);
        if (b.IsEmpty) return f;
        return f with
        {
            X = Math.Min(Math.Max(f.X, b.MinX), Math.Max(b.MinX, b.MaxX - f.Width)),
            Y = Math.Min(Math.Max(f.Y, b.MinY), Math.Max(b.MinY, b.MaxY - f.Height)),
        };
    }

    public static FormattedText Text(string s, double size, FontWeight weight, Brush brush, double lineHeight = 0)
    {
        var t = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Look.Ui, FontStyles.Normal, weight, FontStretches.Normal), size, brush, 1)
        { Trimming = TextTrimming.CharacterEllipsis };
        if (lineHeight > 0) t.LineHeight = lineHeight;
        return t;
    }

    public static SizeD PillSize(string text, DrawingStyle style, int? step, double s)
    {
        var t = Text(text, style.LabelSize * s, FontWeights.SemiBold, Brushes.White);
        return new(Math.Ceiling(Math.Min(t.WidthIncludingTrailingWhitespace + 2 * s, LabelMax * s) + (style.PadX * 2 + DrawingStyle.Marker(step) + 6) * s),
            Math.Ceiling(t.Height + style.PadY * 2 * s));
    }
    public static FormattedText NoteText(string text, DrawingStyle style, Brush brush, double s, double width = NoteMax - 2 * NotePadX)
    {
        var t = Text(text, style.NoteSize * s, FontWeights.Normal, brush, Math.Round(style.NoteSize * 1.4 * s));
        t.MaxTextWidth = width * s;
        return t;
    }

    /// <summary>The number already shows the step, so "Krok 2:", "Step 2." and "2." in front of the label go.</summary>
    [GeneratedRegex(@"^(?:krok\s+|step\s+)?\d{1,3}[.):]\s+(?=\S)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StepPrefix();

    private sealed class Layout(DrawingStyle style, MonitorArea monitor, IReadOnlyList<RectD> occupied, int? step)
    {
        private readonly double s = monitor.Scale;
        private readonly RectD screen = monitor.Work, usable = monitor.Work.Inset(Margin * monitor.Scale, Margin * monitor.Scale);

        public OverlayPlan? Plan(ResolvedAnnotation a)
        {
            var text = a.Label?.Trim() is { Length: > 0 } t ? t : null;
            var label = text?.ReplaceLineEndings(" ");
            if (step is not null && label is not null) label = StepPrefix().Replace(label, "");
            RectD? anchor = a.Rect ?? (a.Points.Count > 0 ? new RectD(a.Points[0].X - 20 * s, a.Points[0].Y - 20 * s, 40 * s, 40 * s) : null);
            var parts = new List<PlanPart>();
            switch (a.Kind)
            {
                case AnnotationKind.Circle when anchor is { } r:
                    var oval = r.Inset(-8 * s, -8 * s);
                    parts.Add(new PlanPart.Stroke(Look.Frozen(new EllipseGeometry(ToRect(oval))), style.Line * s, true));
                    AddLabel(oval);
                    break;
                case AnnotationKind.Box when anchor is { } r:
                    var box = r.Inset(-4 * s, -4 * s);
                    parts.Add(new PlanPart.Stroke(Corners(box), style.BoxLine * s, false));
                    AddLabel(box);
                    break;
                case AnnotationKind.Highlight when anchor is { } r:
                    var area = r.Inset(-3 * s, -3 * s);
                    parts.Add(new PlanPart.Fill(Look.Frozen(new RectangleGeometry(ToRect(area), 5 * s, 5 * s)), style.FillAlpha, style.FillLine * s));
                    AddLabel(area);
                    break;
                case AnnotationKind.Arrow when anchor is { } r:
                    Arrow(r, label, parts);
                    break;
                case AnnotationKind.Note when text is not null:
                    parts.Add(new PlanPart.Bubble(text, Note(text, a.Rect)));
                    break;
                case AnnotationKind.Path when a.Points.Count >= 2:
                    var path = new StreamGeometry();
                    using (var c = path.Open())
                    {
                        c.BeginFigure(P(a.Points[0].X, a.Points[0].Y), true, false);
                        c.PolyLineTo([.. a.Points.Skip(1).Select(p => P(p.X, p.Y))], true, true);
                    }
                    parts.Add(new PlanPart.Stroke(Look.Frozen(path), style.Line * s, true));
                    if (label is not null)
                    {
                        var size = PillSize(label, style, step, s);
                        var last = a.Points[^1];
                        parts.Add(new PlanPart.Pill(label, Clamp(new(last.X + 10 * s, last.Y + 8 * s, size.Width, size.Height), screen, s)));
                    }
                    break;
                case AnnotationKind.Path when anchor is { } r: // A single point is still visible, as a small circle.
                    parts.Add(new PlanPart.Stroke(Look.Frozen(new EllipseGeometry(ToRect(r.Inset(-4 * s, -4 * s)))), style.Line * s, true));
                    break;
            }
            if (parts.Count == 0) return null;
            return new(a.Kind, step, parts, a.Color ?? Brand.Accent, parts.Select(p => p.Bounds).Aggregate((x, y) => x.Union(y)), s);

            void AddLabel(RectD shape) { if (label is not null) parts.Add(new PlanPart.Pill(label, BesideShape(shape, label))); }
        }

        private Geometry Corners(RectD b)
        {
            double arm = Math.Min(20 * s, Math.Min(b.Width, b.Height) * 0.38), radius = Math.Min(9 * s, arm * 0.65);
            var g = new StreamGeometry();
            using (var c = g.Open())
                foreach (var (x, dx) in new[] { (b.MinX, 1), (b.MaxX, -1) })
                    foreach (var (y, dy) in new[] { (b.MinY, 1), (b.MaxY, -1) })
                    {
                        c.BeginFigure(P(x + dx * arm, y), true, false);
                        c.LineTo(P(x + dx * radius, y), true, true);
                        c.QuadraticBezierTo(P(x, y), P(x, y + dy * radius), true, true);
                        c.LineTo(P(x, y + dy * arm), true, true);
                    }
            return Look.Frozen(g);
        }

        /// <summary>Below, above, right or left of the shape, whichever is free; a taken place is first left by sliding along the edge.</summary>
        private RectD BesideShape(RectD shape, string text)
        {
            var size = PillSize(text, style, step, s);
            double gap = style.PillGap * s, x = shape.MidX - size.Width / 2, y = shape.MidY - size.Height / 2;
            RectD At(double px, double py) => new(px, py, size.Width, size.Height);
            RectD[] frames = [At(x, shape.MaxY + gap), At(x, shape.MinY - gap - size.Height), At(shape.MaxX + gap, y), At(shape.MinX - gap - size.Width, y)];
            for (int i = 0; i < 4; i++) frames[i] = Clamp(frames[i], screen, s);
            var clear = frames.Where(f => !f.Intersects(shape)).ToArray();
            foreach (var f in clear)
            {
                if (!Taken(f, out var other)) return f;
                if (f.MaxY >= shape.MinY && f.MinY <= shape.MaxY) continue;
                foreach (double dx in new[] { other.MaxX + gap - f.MinX, other.MinX - gap - f.MaxX })
                {
                    var moved = f with { X = f.X + dx };
                    if (moved.MinX < shape.MidX && moved.MaxX > shape.MidX && usable.Contains(moved) && !Taken(moved, out _)) return moved;
                }
            }
            // Wide captions can use up all four sides of a tight pair.
            var near = occupied.Where(o => o.MinX < frames[0].MaxX && o.MaxX > frames[0].MinX).ToArray();
            if (near.Length > 0)
                foreach (double py in new[] { Math.Min(near.Min(o => o.MinY), shape.MinY) - gap - size.Height, Math.Max(near.Max(o => o.MaxY), shape.MaxY) + gap })
                    if (usable.Contains(At(frames[0].MinX, py))) return At(frames[0].MinX, py);
            return clear.Length > 0 ? clear[0] : frames[0];
        }

        private bool Taken(RectD f, out RectD by)
        {
            foreach (var o in occupied) if (o.Intersects(f)) { by = o; return true; }
            by = default;
            return false;
        }

        private static readonly (double X, double Y)[] Directions =
            [(-0.62, -0.78), (0.62, -0.78), (-0.62, 0.78), (0.62, 0.78), (-1, 0), (1, 0), (0, -1), (0, 1)];

        /// <summary>From the first direction with room; the tip stops just short of the edge and the label sits at the tail.</summary>
        private void Arrow(RectD r, string? label, List<PlanPart> parts)
        {
            var size = label is null ? default : PillSize(label, style, step, s);
            (PointD Tip, PointD Tail, RectD? Label) Lay((double X, double Y) d)
            {
                double Reach(double w, double h) => Math.Min(d.X == 0 ? double.PositiveInfinity : w / Math.Abs(d.X), d.Y == 0 ? double.PositiveInfinity : h / Math.Abs(d.Y));
                double edge = Reach(Math.Max(r.Width / 2, 1), Math.Max(r.Height / 2, 1)) + 6 * s;
                PointD tip = new(r.MidX + d.X * edge, r.MidY + d.Y * edge), tail = new(tip.X + d.X * 84 * s, tip.Y + d.Y * 84 * s);
                if (label is null) return (tip, tail, null);
                double reach = Reach(size.Width / 2, size.Height / 2) + style.ArrowGap * s;
                return (tip, tail, new RectD(tail.X + d.X * reach - size.Width / 2, tail.Y + d.Y * reach - size.Height / 2, size.Width, size.Height));
            }
            var fitting = Directions.Select(Lay).Where(c => usable.Contains(c.Tail) && (c.Label is not { } l || usable.Contains(l))).ToArray();
            var free = fitting.Where(c => !occupied.Any(o => (c.Label is { } l && l.Intersects(o)) || o.Contains(c.Tail))).ToArray();
            var (tip, tail, frame) = free.Length > 0 ? free[0] : fitting.Length > 0 ? fitting[0] : Lay(Directions[0]);

            double dx = tip.X - tail.X, dy = tip.Y - tail.Y;
            var bend = P(tail.X + dx / 2 + dy * 0.18, tail.Y + dy / 2 - dx * 0.18);
            double angle = Math.Atan2(bend.Y - tip.Y, bend.X - tip.X), head = style.ArrowHead * s, spread = Math.PI * 28 / 180;
            var g = new StreamGeometry();
            using (var c = g.Open()) // Filled figures only because WPF drops unfilled ones when it flattens a path; nothing fills them.
            {
                c.BeginFigure(P(tail.X, tail.Y), true, false);
                c.QuadraticBezierTo(bend, P(tip.X, tip.Y), true, true);
                foreach (double side in new[] { angle + spread, angle - spread })
                {
                    c.BeginFigure(P(tip.X, tip.Y), true, false);
                    c.LineTo(P(tip.X + Math.Cos(side) * head, tip.Y + Math.Sin(side) * head), true, true);
                }
            }
            parts.Add(new PlanPart.Stroke(Look.Frozen(g), style.Line * s, true));
            if (label is not null && frame is { } f) parts.Add(new PlanPart.Pill(label, Clamp(f, screen, s)));
        }

        /// <summary>Right, left, below or above the target; without one, near the top centre.</summary>
        private RectD Note(string text, RectD? target)
        {
            var t = NoteText(text, style, Brushes.Black, s);
            double w = Math.Ceiling(t.WidthIncludingTrailingWhitespace + (2 * NotePadX + 1) * s);
            double h = Math.Ceiling(Math.Min(t.Height + 2 * NotePadY * s, Math.Max(80 * s, screen.Height * 0.6)));
            if (target is not { } r) return Clamp(new(screen.MidX - w / 2, screen.MinY + 24 * s, w, h), screen, s);
            double gap = 12 * s;
            RectD[] all =
            [
                new(r.MaxX + gap, r.MidY - h / 2, w, h), new(r.MinX - gap - w, r.MidY - h / 2, w, h),
                new(r.MidX - w / 2, r.MaxY + gap, w, h), new(r.MidX - w / 2, r.MinY - gap - h, w, h),
            ];
            for (int i = 0; i < 4; i++)
                if (i < 2 ? all[i].MinX >= usable.MinX && all[i].MaxX <= usable.MaxX : all[i].MinY >= usable.MinY && all[i].MaxY <= usable.MaxY)
                    return Clamp(all[i], screen, s);
            return Clamp(all[0], screen, s);
        }
    }

    /// <summary>On a label or note; within 8 px of a shape; within 9 px of an arrow's or path's line (all at 100%).</summary>
    public static bool Hit(OverlayPlan plan, PointD at)
    {
        foreach (var part in plan.Parts)
        {
            var g = part switch { PlanPart.Stroke x => x.Path, PlanPart.Fill x => x.Path, _ => null };
            if (g is null) { if (part.Bounds.Contains(at)) return true; }
            else if (plan.Kind is AnnotationKind.Arrow or AnnotationKind.Path)
            {
                var pen = new Pen(Brushes.Black, 18 * plan.Scale) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                if (g.StrokeContains(pen, P(at.X, at.Y))) return true;
            }
            else if (FromRect(g.Bounds).Inset(-8 * plan.Scale, -8 * plan.Scale).Contains(at)) return true;
        }
        return false;
    }

    /// <summary>Center of the remove button: the drawing's upper-left corner, with the whole button on screen.</summary>
    public static PointD ChipCenter(OverlayPlan plan, RectD work)
    {
        double s = plan.Scale, room = 15 * s, x = plan.Bounds.MinX + 2 * s, y = plan.Bounds.MinY + 2 * s;
        if (work.Width >= 2 * room) x = Math.Clamp(x, work.MinX + room, work.MaxX - room);
        if (work.Height >= 2 * room) y = Math.Clamp(y, work.MinY + room, work.MaxY - room);
        return new(x, y);
    }

    /// <summary>Near-black or white, whichever contrasts more (WCAG relative luminance).</summary>
    public static Color Legible(Color on)
    {
        static double L(byte v) { double c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        double l = 0.2126 * L(on.R) + 0.7152 * L(on.G) + 0.0722 * L(on.B);
        return (l + 0.05) / 0.05 > 1.05 / (l + 0.05) ? Look.Gray(0.07) : Colors.White;
    }

    public static double DrawOnSeconds(RectD bounds, double scale) => Math.Clamp((bounds.Width + bounds.Height) / scale / 1800, 0.25, 0.6);
}
