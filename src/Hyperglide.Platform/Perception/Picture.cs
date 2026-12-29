using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Hyperglide.Platform;

/// <summary>Uncompressed BGRA picture, rows packed.</summary>
internal sealed record Picture(int Width, int Height, byte[] Bgra)
{
    public const int JpegQuality = 55;

    /// <summary>Averages the source pixels each output pixel covers. `source` (4 bytes a pixel, or 8 of half floats with a
    /// tone table) has its own stride; `crop` is in source pixels.</summary>
    public static unsafe Picture Scale(byte* source, int stride, int sourceWidth, int sourceHeight, RectD crop, int width, int height, byte[]? tones = null)
    {
        var result = new byte[width * height * 4];
        double stepX = crop.Width / width, stepY = crop.Height / height;
        var x0 = new int[width];
        var x1 = new int[width];
        for (int x = 0; x < width; x++) (x0[x], x1[x]) = Span(crop.X, stepX, x, sourceWidth);
        nint address = (nint)source;
        Parallel.For(0, height, y =>
        {
            var (y0, y1) = Span(crop.Y, stepY, y, sourceHeight);
            int o = y * width * 4;
            for (int x = 0; x < width; x++, o += 4)
            {
                int b = 0, g = 0, r = 0, n = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    byte* row = (byte*)address + (nint)sy * stride;
                    if (tones is null)
                        for (int sx = x0[x]; sx < x1[x]; sx++) { byte* p = row + sx * 4; b += p[0]; g += p[1]; r += p[2]; n++; }
                    else
                        for (int sx = x0[x]; sx < x1[x]; sx++) { ushort* p = (ushort*)(row + sx * 8); r += tones[p[0]]; g += tones[p[1]]; b += tones[p[2]]; n++; }
                }
                int half = n / 2;
                result[o] = (byte)((b + half) / n);
                result[o + 1] = (byte)((g + half) / n);
                result[o + 2] = (byte)((r + half) / n);
                result[o + 3] = 255;
            }
        });
        return new(width, height, result);

        static (int, int) Span(double origin, double step, int i, int limit)
        {
            int a = Math.Clamp((int)Math.Round(origin + i * step), 0, limit - 1);
            return (a, Math.Clamp((int)Math.Round(origin + (i + 1) * step), a + 1, limit));
        }
    }

    /// <summary>Twice the size, blended between the pixels.</summary>
    public Picture Doubled()
    {
        int w = Width * 2, h = Height * 2;
        var result = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            int y0 = y / 2, y1 = Math.Min(y0 + (y & 1), Height - 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = x / 2, x1 = Math.Min(x0 + (x & 1), Width - 1), o = (y * w + x) * 4;
                for (int c = 0; c < 4; c++) result[o + c] = (byte)((Bgra[(y0 * Width + x0) * 4 + c] + Bgra[(y0 * Width + x1) * 4 + c] + Bgra[(y1 * Width + x0) * 4 + c] + Bgra[(y1 * Width + x1) * 4 + c] + 2) / 4);
            }
        });
        return new(w, h, result);
    }

    /// <summary>A whole-pixel rectangle cut out, or null when it isn't fully inside.</summary>
    public Picture? Crop(int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || width <= 0 || height <= 0 || x + width > Width || y + height > Height) return null;
        var result = new byte[width * height * 4];
        for (int row = 0; row < height; row++) Buffer.BlockCopy(Bgra, ((y + row) * Width + x) * 4, result, row * width * 4, width * 4);
        return new(width, height, result);
    }

    public byte[] Encode(bool png = false)
    {
        var bitmap = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, Bgra, Width * 4);
        BitmapEncoder encoder = png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
