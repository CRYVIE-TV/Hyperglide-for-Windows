namespace Hyperglide.Bar;

/// <summary>On which side of the sphere the panel is: it hugs the sphere, and grows away from it and up or down.</summary>
public readonly record struct DockSide(bool Left, bool Up);

/// <summary>The panel's place beside the sphere. One edge stays where it is whatever the panel's size, so that nothing jumps while it
/// grows. Pixels of the screen.</summary>
public readonly record struct SphereDock(DockSide Side, double X, double Y, double MaxWidth, double MaxHeight)
{
    /// <summary>What is seen of the sphere, as a share of its square from the middle.</summary>
    private const double Seen = 0.44;
    private const double Gap = 6, Inset = 8, Beside = 30, LeastHeight = 240;

    public RectD Frame(SizeD size) => new(Side.Left ? X - size.Width : X, Side.Up ? Y - size.Height : Y, size.Width, size.Height);

    /// <param name="sphere">The square the sphere is drawn in.</param>
    /// <param name="work">The free area of its screen.</param>
    public static SphereDock Next(RectD sphere, RectD work, double scale)
    {
        double wide = BarSurfaces.ExpandedWidth * scale, reach = Seen * sphere.Width + Gap * scale, inset = Inset * scale;
        double least = work.MinX + inset, most = work.MaxX - inset, top = work.MinY + inset, bottom = work.MaxY - inset;
        var c = sphere.Center;
        double toLeft = c.X - reach - least, toRight = most - c.X - reach, above = c.Y - reach - top, below = bottom - c.Y - reach;
        bool left = toLeft > toRight, up = c.Y > work.MidY;
        if (Math.Max(toLeft, toRight) < wide && Math.Max(above, below) >= LeastHeight * scale)
        {
            // Too narrow beside him: over or under him.
            up = above > below;
            left = c.X > work.MidX;
            double x = left ? Math.Min(most, Math.Max(c.X + wide / 2, least + wide)) : Math.Max(least, Math.Min(c.X - wide / 2, most - wide));
            return new(new(left, up), x, up ? c.Y - reach : c.Y + reach, most - least, up ? above : below);
        }
        double y = up ? Math.Clamp(c.Y + Beside * scale, top, bottom) : Math.Clamp(c.Y - Beside * scale, top, bottom);
        return new(new(left, up), left ? c.X - reach : c.X + reach, y, Math.Max(toLeft, toRight), up ? y - top : bottom - y);
    }
}
