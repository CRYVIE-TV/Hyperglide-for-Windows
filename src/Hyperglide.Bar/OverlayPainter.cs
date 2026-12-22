using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace Hyperglide.Bar;

/// <summary>Draws plans in their own (physical) coordinates. Seconds run from the moment a drawing appeared.</summary>
internal static class OverlayPainter
{
    public const double Settled = 10;

    public static void Paint(DrawingContext d, OverlayPlan plan, bool presentation, bool dark, double seconds = Settled)
    {
        var style = DrawingStyle.For(presentation);
        double s = plan.Scale;
        d.PushOpacity(EaseOut(seconds / 0.12));
        foreach (var part in plan.Parts)
            switch (part)
            {
                case PlanPart.Stroke line:
                    var path = line.DrawOn ? Trim(line.Path, EaseOut(seconds / OverlayLayout.DrawOnSeconds(line.Bounds, s))) : line.Path;
                    // A faint dark edge keeps the color readable on any background.
                    d.DrawGeometry(null, Round(Color.FromScRgb((float)style.HaloAlpha, 0, 0, 0), line.Width + style.Halo * s), path);
                    d.DrawGeometry(null, Round(plan.Color, line.Width), path);
                    break;
                case PlanPart.Fill fill:
                    d.DrawGeometry(Brush(plan.Color, fill.Alpha), Round(WithAlpha(plan.Color, 0.65), fill.Width), fill.Path);
                    break;
                case PlanPart.Pill pill:
                    d.PushOpacity(EaseOut((seconds - 0.12) / 0.15));
                    Pill(d, pill, plan, style);
                    d.Pop();
                    break;
                case PlanPart.Bubble note:
                    Note(d, note, style, s, dark);
                    break;
            }
        d.Pop();
    }

    private static void Pill(DrawingContext d, PlanPart.Pill pill, OverlayPlan plan, DrawingStyle style)
    {
        double s = plan.Scale, marker = DrawingStyle.Marker(plan.Step) * s, dot = (plan.Step is null ? 6 : 17) * s;
        var f = pill.Frame;
        if (style.PillShadow > 0) Shadow(d, f, f.Height / 2, 4 * s, 2 * s, style.PillShadow);
        d.DrawRoundedRectangle(Brush(Look.Gray(0.09), 0.97), new Pen(Brush(Colors.White, style.PillBorderAlpha), style.PillBorder * s), OverlayLayout.ToRect(f), f.Height / 2, f.Height / 2);
        var spot = new Rect(f.X + style.PadX * s, f.MidY - dot / 2, marker, dot);
        d.DrawRoundedRectangle(Brush(plan.Color, 1), null, spot, dot / 2, dot / 2);
        if (plan.Step is { } step)
        {
            var n = OverlayLayout.Text(step.ToString(CultureInfo.InvariantCulture), 11.5 * s, FontWeights.Bold, Brush(OverlayLayout.Legible(plan.Color), 1));
            d.DrawText(n, new(spot.X + (spot.Width - n.Width) / 2, f.MidY - n.Height / 2));
        }
        var t = OverlayLayout.Text(pill.Text, style.LabelSize * s, FontWeights.SemiBold, Brushes.White);
        double x = spot.Right + 6 * s;
        t.MaxTextWidth = Math.Max(1, f.MaxX - style.PadX * s - x + 1);
        t.MaxLineCount = 1;
        d.DrawText(t, new(x, f.MidY - t.Height / 2));
    }

    private static void Note(DrawingContext d, PlanPart.Bubble note, DrawingStyle style, double s, bool dark)
    {
        var f = note.Frame;
        Brush fill = dark ? Brush(Look.Gray(0.11), 0.95) : Brush(Look.Gray(0.97), 0.97), ink = dark ? Brushes.White : Brush(Colors.Black, 0.85),
            edge = dark ? Brush(Colors.White, 0.14) : Brush(Colors.Black, 0.12);
        if (Look.HighContrast) (fill, ink, edge) = (SystemColors.WindowBrush, SystemColors.WindowTextBrush, SystemColors.WindowTextBrush);
        else Shadow(d, f, 12 * s, style.NoteShadowRadius * s, 4 * s, style.NoteShadow);
        d.DrawRoundedRectangle(fill, new Pen(edge, style.NoteBorder * s), OverlayLayout.ToRect(f), 12 * s, 12 * s);
        var t = OverlayLayout.NoteText(note.Text, style, ink, s, f.Width / s - 2 * OverlayLayout.NotePadX + 0.5);
        t.MaxTextHeight = Math.Max(1, f.Height - OverlayLayout.NotePadY * s);
        d.DrawText(t, new(f.X + OverlayLayout.NotePadX * s, f.MidY - t.Height / 2));
    }

    /// <summary>A soft shadow from stacked outlines; bitmap effects would redraw the whole monitor.</summary>
    public static void Shadow(DrawingContext d, RectD f, double radius, double blur, double drop, double opacity)
    {
        const int layers = 10;
        for (int i = 0; i < layers; i++)
        {
            double grow = blur * (1 - 2.0 * i / layers);
            d.DrawRoundedRectangle(Brush(Colors.Black, opacity / layers * 1.6 * (i + 1) / layers), null,
                OverlayLayout.ToRect(new RectD(f.X, f.Y + drop, f.Width, f.Height).Inset(-grow, -grow)), radius + grow, radius + grow);
        }
    }

    /// <summary>The first part of a path by length, across its figures.</summary>
    public static Geometry Trim(Geometry g, double part)
    {
        if (part >= 1) return g;
        var lines = g.GetFlattenedPathGeometry(0.1, ToleranceType.Absolute).Figures.Select(f =>
        {
            var points = new List<Point> { f.StartPoint };
            foreach (var seg in f.Segments)
                if (seg is PolyLineSegment many) points.AddRange(many.Points); else if (seg is LineSegment one) points.Add(one.Point);
            if (f.IsClosed) points.Add(f.StartPoint);
            return points;
        }).ToArray();
        double left = Math.Max(0, part) * lines.Sum(l => Enumerable.Range(1, l.Count - 1).Sum(i => (l[i] - l[i - 1]).Length));
        var cut = new StreamGeometry();
        using (var c = cut.Open())
            foreach (var l in lines)
            {
                if (left <= 0) break;
                c.BeginFigure(l[0], true, false);
                for (int i = 1; i < l.Count && left > 0; i++)
                {
                    var step = l[i] - l[i - 1];
                    c.LineTo(step.Length <= left ? l[i] : l[i - 1] + step * (left / step.Length), true, true);
                    left -= step.Length;
                }
            }
        return Look.Frozen(cut);
    }

    // ---- The agent's badge, ripples and the glow, in device-independent units

    /// <summary>Room around the badge for its edge and shadow: the pointer's tip is here.</summary>
    public const double BadgePad = 4;
    public static (DrawingVisual Visual, Size Size) Badge()
    {
        var text = OverlayLayout.Text(Brand.Name, 12.5, FontWeights.SemiBold, Brush(OverlayLayout.Legible(Brand.Accent), 1));
        var pill = new Rect(13, 18, Math.Ceiling(text.Width) + 18, Math.Ceiling(text.Height) + 6);
        var v = new DrawingVisual();
        using (var d = v.RenderOpen())
        {
            d.PushTransform(new TranslateTransform(BadgePad, BadgePad));
            var arrow = Geometry.Parse("M0,0 L0,17 L4.6,13 L7.6,19.6 L10.2,18.5 L7.2,12 L13,12 Z");
            d.PushTransform(new TranslateTransform(0, 1));
            d.DrawGeometry(Brush(Colors.Black, 0.12), Round(Color.FromArgb(36, 0, 0, 0), 4), arrow);
            d.Pop();
            Shadow(d, OverlayLayout.FromRect(pill), pill.Height / 2, 2.5, 1, 0.25);
            d.DrawGeometry(Brush(Brand.Accent, 1), Round(Colors.White, 1.25), arrow);
            d.DrawRoundedRectangle(Brush(Brand.Accent, 1), new Pen(Brush(Colors.White, 0.85), 1), pill, pill.Height / 2, pill.Height / 2);
            d.DrawText(text, new(pill.X + (pill.Width - text.Width) / 2, pill.Y + (pill.Height - text.Height) / 2));
        }
        return (v, new(pill.Right + 2 * BadgePad, pill.Bottom + 2 * BadgePad));
    }

    public const double RippleSize = 44;
    public static DrawingVisual Ripple(double progress, bool still)
    {
        double p = EaseOut(progress), r = (RippleSize / 2 - 1.5) * (still ? 1 : 0.3 + 0.7 * p);
        var v = new DrawingVisual();
        using var d = v.RenderOpen();
        d.PushOpacity(0.9 * (1 - p));
        d.DrawEllipse(new SolidColorBrush(Brand.AccentSoft), new Pen(Brush(Brand.Accent, 1), 2), new(RippleSize / 2, RippleSize / 2), r, r);
        return v;
    }

    public const double GlowDepth = 14;
    /// <summary>One edge: accent at the screen's border, clear 14 units inside.</summary>
    public static DrawingVisual GlowEdge(Dock edge, Size size)
    {
        var (from, to) = edge switch
        {
            Dock.Left => (new Point(0, 0), new Point(1, 0)), Dock.Right => (new(1, 0), new(0, 0)),
            Dock.Top => (new(0, 0), new(0, 1)), _ => (new Point(0, 1), new Point(0, 0)),
        };
        var v = new DrawingVisual();
        using var d = v.RenderOpen();
        d.DrawRectangle(new LinearGradientBrush(WithAlpha(Brand.Accent, 0.5), WithAlpha(Brand.Accent, 0), from, to), null, new(size));
        return v;
    }

    public static double EaseOut(double p) { p = Math.Clamp(p, 0, 1); return 1 - (1 - p) * (1 - p); }
    public static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Round(a * 255), c.R, c.G, c.B);
    private static Brush Brush(Color c, double a) => Look.Frozen(new SolidColorBrush(WithAlpha(c, a)));
    private static Pen Round(Color c, double width) => Look.Frozen(new Pen(Look.Frozen(new SolidColorBrush(c)), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
}
