namespace Hyperglide.Core;

/// <summary>Smaller screenshots for a task inside one window: the canvas is cropped to the front window. The cropped canvas keeps
/// the display canvas's scale and sits on whole pixels of it, so its picture is exactly a rectangle cut out of the display picture.
/// Used only when it saves a real share of the picture and every listed element (menu bar aside) lies inside the window: an open
/// menu or popup that hangs over the window's edge would be cut off.</summary>
public static class WindowCrop
{
    /// <summary>The crop must leave out at least this share of the display canvas's pixels.</summary>
    public const double MinSavedFraction = 0.25;
    /// <summary>Smaller windows (in canvas pixels) are not cropped to: too little context around a tiny window.</summary>
    public static readonly SizeD MinimumSize = new(320, 200);

    /// <summary>The canvas for `window` (screen pixels) inside `display` (a whole-display canvas), or null when there is no window,
    /// it is off the display, too small, or covers so much that cropping saves little.</summary>
    public static Canvas? CanvasFor(RectD? window, Canvas display)
    {
        if (display.Region != CanvasRegion.Display || window is not { } w || PixelRect(w, display) is not { } pixels) return null;
        if (pixels.Width < MinimumSize.Width || pixels.Height < MinimumSize.Height) return null;
        double all = display.Size.Width * display.Size.Height;
        if (all <= 0 || pixels.Area > all * (1 - MinSavedFraction)) return null;
        double scale = display.Scale;
        return new(new(display.DisplayFrame.X + pixels.X / scale, display.DisplayFrame.Y + pixels.Y / scale, pixels.Width / scale, pixels.Height / scale),
            pixels.Size, CanvasRegion.FrontWindow);
    }

    /// <summary>The whole-pixel rectangle of the display canvas that covers `window` (clipped to the display), or null when it is not
    /// on it. Edges round outward, so the window is never cut.</summary>
    public static RectD? PixelRect(RectD window, Canvas display)
    {
        var visible = window.Intersection(display.DisplayFrame);
        if (visible.Width < 1 || visible.Height < 1) return null;
        double scale = display.Scale;
        double minX = Math.Max(0, Math.Floor((visible.MinX - display.DisplayFrame.MinX) * scale));
        double minY = Math.Max(0, Math.Floor((visible.MinY - display.DisplayFrame.MinY) * scale));
        double maxX = Math.Min(display.Size.Width, Math.Ceiling((visible.MaxX - display.DisplayFrame.MinX) * scale));
        double maxY = Math.Min(display.Size.Height, Math.Ceiling((visible.MaxY - display.DisplayFrame.MinY) * scale));
        return maxX > minX && maxY > minY ? new(minX, minY, maxX - minX, maxY - minY) : null;
    }

    /// <summary>Where a cropped canvas lies in the display canvas's picture, in that picture's pixels: the rectangle to cut out of a
    /// frame captured at display.Size.</summary>
    public static RectD CropRect(Canvas window, Canvas display)
    {
        var origin = display.ToCanvas(window.DisplayFrame.Origin);
        return new(TextTools.R(origin.X), TextTools.R(origin.Y), window.Size.Width, window.Size.Height);
    }

    /// <summary>True when every element but the menu bar's has its center inside `canvas` (1 px of slack).</summary>
    public static bool Covers(IEnumerable<UIElementInfo> elements, Canvas canvas)
    {
        var region = canvas.DisplayFrame.Inset(-1, -1);
        return elements.All(e => e.IsMenuBarItem || region.Contains(e.Frame.Center));
    }

    /// <summary>The canvas for one look: the window crop when there is one and it shows every element, else the display canvas.</summary>
    public static Canvas Choose(Canvas display, Canvas? window, IEnumerable<UIElementInfo> elements) =>
        window is { } w && Covers(elements, w) ? w : display;
}
