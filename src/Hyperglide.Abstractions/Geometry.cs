namespace Hyperglide;

// COORDINATES: "screen" coordinates everywhere are PHYSICAL PIXELS of the Windows virtual desktop
// (origin = top-left of the primary monitor, y down, may be negative). The process is PerMonitorV2
// DPI aware, so SendInput, UI Automation and capture all agree. Only WPF drawing converts to DIPs.

public readonly record struct PointD(double X, double Y)
{
    public static readonly PointD Zero = new(0, 0);
    public double DistanceTo(PointD o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
}

public readonly record struct SizeD(double Width, double Height);

public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public static readonly RectD Zero = new(0, 0, 0, 0);
    public double MinX => X; public double MinY => Y;
    public double MaxX => X + Width; public double MaxY => Y + Height;
    public double MidX => X + Width / 2; public double MidY => Y + Height / 2;
    public PointD Center => new(MidX, MidY);
    public PointD Origin => new(X, Y);
    public SizeD Size => new(Width, Height);
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public double Area => IsEmpty ? 0 : Width * Height;
    public bool Contains(PointD p) => p.X >= MinX && p.X < MaxX && p.Y >= MinY && p.Y < MaxY;
    public bool Contains(RectD r) => r.MinX >= MinX && r.MaxX <= MaxX && r.MinY >= MinY && r.MaxY <= MaxY;
    public bool Intersects(RectD r) => !Intersection(r).IsEmpty;
    /// <summary>Empty (Zero) when the rectangles do not overlap.</summary>
    public RectD Intersection(RectD r)
    {
        double x = Math.Max(MinX, r.MinX), y = Math.Max(MinY, r.MinY);
        double w = Math.Min(MaxX, r.MaxX) - x, h = Math.Min(MaxY, r.MaxY) - y;
        return w <= 0 || h <= 0 ? Zero : new(x, y, w, h);
    }
    public RectD Union(RectD r)
    {
        double x = Math.Min(MinX, r.MinX), y = Math.Min(MinY, r.MinY);
        return new(x, y, Math.Max(MaxX, r.MaxX) - x, Math.Max(MaxY, r.MaxY) - y);
    }
    /// <summary>Positive values shrink, negative values grow.</summary>
    public RectD Inset(double dx, double dy) => new(X + dx, Y + dy, Width - 2 * dx, Height - 2 * dy);
}

public enum CanvasRegion { Display, FrontWindow }

/// <summary>The coordinate space the model works in (see upstream Geometry.swift).</summary>
public readonly record struct Canvas(RectD DisplayFrame, SizeD Size, CanvasRegion Region = CanvasRegion.Display)
{
    public static readonly Canvas Unknown = new(new(0, 0, 1440, 900), new(1280, 800));

    public static Canvas FittingWidth(RectD display, int maxWidth)
    {
        double width = Math.Max(1, Math.Min(maxWidth, Round(display.Width)));
        double scale = display.Width > 0 ? width / display.Width : 1;
        return new(display, new(width, Math.Max(1, Round(display.Height * scale))));
    }

    public static Canvas FittingLongEdge(RectD display, int maxLongEdge)
    {
        if (!(display.Height > display.Width && display.Height > 0)) return FittingWidth(display, maxLongEdge);
        double height = Math.Max(1, Math.Min(maxLongEdge, Round(display.Height)));
        return FittingWidth(display, (int)Math.Max(1, Round(display.Width * height / display.Height)));
    }

    /// <summary>Canvas pixels per screen pixel.</summary>
    public double Scale => DisplayFrame.Width > 0 ? Size.Width / DisplayFrame.Width : 1;
    public PointD ToCanvas(PointD p) => new((p.X - DisplayFrame.MinX) * Scale, (p.Y - DisplayFrame.MinY) * Scale);
    public PointD ToScreen(PointD p) => new(DisplayFrame.MinX + p.X / Scale, DisplayFrame.MinY + p.Y / Scale);
    public RectD ToCanvas(RectD r) { var o = ToCanvas(r.Origin); return new(o.X, o.Y, r.Width * Scale, r.Height * Scale); }
    public RectD ToScreen(RectD r) { var o = ToScreen(r.Origin); return new(o.X, o.Y, r.Width / Scale, r.Height / Scale); }
    public bool ContainsCanvasPoint(PointD p) => p.X >= -1 && p.Y >= -1 && p.X <= Size.Width + 1 && p.Y <= Size.Height + 1;
    private static double Round(double v) => Math.Round(v, MidpointRounding.AwayFromZero);
}
