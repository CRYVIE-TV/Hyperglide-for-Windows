using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Hyperglide.Bar;

/// <summary>The product's icons, drawn from vectors: a gliding pointer for the app, a waveform for the idle tray.</summary>
public static class AppIcon
{
    public static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
    private static readonly Geometry Pointer = Look.Frozen(Geometry.Parse("M0,0 L0,17 L4.6,13 L7.6,19.6 L10.2,18.5 L7.2,12 L13,12 Z"));

    /// <summary>A picture of the app icon, for windows and the About page.</summary>
    public static BitmapSource Image(int pixels) => Render(pixels, d => DrawApp(d, pixels));

    private static void DrawApp(DrawingContext d, double n)
    {
        bool small = n <= 24;
        double inset = small ? 0 : n * 0.045, side = n - 2 * inset, radius = side * 0.235;
        var tile = new Rect(inset, inset, side, side);
        d.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x34, 0x30, 0x2E), Color.FromRgb(0x10, 0x0F, 0x0F), 90), null, tile, radius, radius);
        if (!small)
        {
            // Warm light from the pointer, and a thin bevel that separates the tile from dark backgrounds.
            var glow = new RadialGradientBrush(Color.FromArgb(0x5C, 0xFF, 0x6B, 0x29), Color.FromArgb(0, 0xFF, 0x6B, 0x29)) { Center = new(0.56, 0.55), GradientOrigin = new(0.56, 0.55), RadiusX = 0.56, RadiusY = 0.56 };
            d.DrawRoundedRectangle(glow, null, tile, radius, radius);
            double line = Math.Max(1, n / 128);
            d.DrawRoundedRectangle(null, new Pen(new LinearGradientBrush(Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0x10, 255, 255, 255), 90), line),
                new(tile.X + line / 2, tile.Y + line / 2, tile.Width - line, tile.Height - line), radius - line / 2, radius - line / 2);
        }
        double scale = n * (small ? 0.8 : 0.56) / 19.6;
        double x = n * (small ? 0.27 : 0.405), y = n * (small ? 0.1 : 0.235);
        if (!small)
            foreach (var (top, from, to, a) in new[] { (0.36, 0.17, 0.335, 0.95), (0.50, 0.115, 0.335, 0.6), (0.64, 0.20, 0.335, 0.32) })
                d.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb((byte)(a * 255), 0xFF, 0x8A, 0x4C)), n * 0.045) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                    new(n * from, n * top), new(n * to, n * top));
        d.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
        var ember = new LinearGradientBrush(Color.FromRgb(0xFF, 0x8E, 0x4A), Color.FromRgb(0xFF, 0x5A, 0x14), 90);
        d.DrawGeometry(ember, new Pen(ember, small ? 0.8 : 1.6) { LineJoin = PenLineJoin.Round }, Pointer);
        d.Pop();
    }

    /// <summary>The tray's icon in the taskbar's text color; a moving pointer in the accent while a task runs.</summary>
    internal static BitmapSource Tray(int pixels, bool busy, bool lightTaskbar, bool muted = false) => Render(pixels, d =>
    {
        DrawTray(d, pixels, busy, lightTaskbar);
        if (!muted) return;
        double u = pixels / 16.0;
        var red = new SolidColorBrush(lightTaskbar ? Color.FromRgb(0xC4, 0x1E, 0x1E) : Color.FromRgb(0xFF, 0x4D, 0x4D));
        d.DrawLine(new Pen(red, 2.6 * u) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new(2 * u, 14 * u), new(14 * u, 2 * u));
    });
    private static void DrawTray(DrawingContext d, int pixels, bool busy, bool lightTaskbar)
    {
        double s = pixels / 16.0;
        var ink = new SolidColorBrush(lightTaskbar ? Color.FromRgb(0x1C, 0x1C, 0x1C) : Colors.White);
        if (!busy)
        {
            // Whole pixels keep the bars crisp at every scale.
            double w = Math.Max(2, Math.Round(2 * s)), gap = Math.Max(1, Math.Round(s)), x = Math.Floor((pixels - 5 * w - 4 * gap) / 2);
            foreach (double h in new[] { 4.0, 9, 14, 9, 4 })
            {
                double tall = Math.Round(h * s / 2) * 2, y = Math.Floor((pixels - tall) / 2);
                d.DrawRoundedRectangle(ink, null, new(x, y, w, tall), w / 2, w / 2);
                x += w + gap;
            }
            return;
        }
        // The brand orange is too pale for a white taskbar.
        var accent = new SolidColorBrush(lightTaskbar ? Color.FromRgb(0xD9, 0x4A, 0x0A) : Brand.Accent);
        d.PushTransform(new MatrixTransform(0.72 * s, 0, 0, 0.72 * s, 5.6 * s, 0.9 * s));
        d.DrawGeometry(accent, new Pen(accent, 0.9) { LineJoin = PenLineJoin.Round }, Pointer);
        d.Pop();
        var pen = new Pen(ink, 1.5 * s) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        d.DrawLine(pen, new(1.8 * s, 4.5 * s), new(3.4 * s, 4.5 * s));
        d.DrawLine(pen, new(1.1 * s, 8 * s), new(3.4 * s, 8 * s));
        d.DrawLine(pen, new(2.2 * s, 11.5 * s), new(3.4 * s, 11.5 * s));
    }

    private static BitmapSource Render(int pixels, Action<DrawingContext> draw)
    {
        var v = new DrawingVisual();
        using (var d = v.RenderOpen()) draw(d);
        var b = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        return Look.Frozen(new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0));
    }

    /// <summary>Writes the .ico: bitmaps up to 48 pixels for old readers, PNG above.</summary>
    public static void Write(string path)
    {
        var images = Sizes.Select(n => n <= 48 ? Dib(Image(n)) : Png(Image(n))).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)Sizes.Length);
        int offset = 6 + 16 * Sizes.Length;
        for (int i = 0; i < Sizes.Length; i++)
        {
            byte side = (byte)(Sizes[i] == 256 ? 0 : Sizes[i]);
            w.Write(side); w.Write(side); w.Write((short)0); w.Write((short)1); w.Write((short)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var image in images) w.Write(image);
    }
    private static byte[] Png(BitmapSource b)
    {
        var s = new MemoryStream();
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(b) } }.Save(s);
        return s.ToArray();
    }
    /// <summary>Bottom-up 32-bit pixels with an empty mask: alpha decides.</summary>
    private static byte[] Dib(BitmapSource b)
    {
        int n = b.PixelWidth, stride = n * 4, mask = (n + 31) / 32 * 4 * n;
        var pixels = new byte[stride * n];
        b.CopyPixels(pixels, stride, 0);
        var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        w.Write(40); w.Write(n); w.Write(2 * n); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(pixels.Length + mask);
        w.Write(new byte[16]);
        for (int y = n - 1; y >= 0; y--) w.Write(pixels, y * stride, stride);
        w.Write(new byte[mask]);
        return s.ToArray();
    }
}
