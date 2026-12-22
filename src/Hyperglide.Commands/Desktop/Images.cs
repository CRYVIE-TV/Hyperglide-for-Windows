using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Hyperglide.Commands;

/// <summary>Bounded image conversions. Everything returned is frozen or plain bytes, so any thread may call them.</summary>
internal static class Images
{
    public const int MaxSide = 8192, MaxPixels = 16_000_000;

    private static BitmapDecoder? Decoder(byte[] data, BitmapCacheOption cache)
    {
        try { return data.Length == 0 ? null : BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.IgnoreColorProfile | (cache == BitmapCacheOption.None ? BitmapCreateOptions.DelayCreation : 0), cache); }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or OverflowException or IOException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>The size without decoding the pixels, or null when the data is unreadable or beyond the limits.</summary>
    public static (int Width, int Height)? Size(byte[] data, int maxBytes = NoteArchive.MaxImageBytes)
    {
        if (data.Length > maxBytes || Decoder(data, BitmapCacheOption.None) is not { Frames.Count: > 0 } decoder) return null;
        int w = decoder.Frames[0].PixelWidth, h = decoder.Frames[0].PixelHeight;
        return w > 0 && h > 0 && w <= MaxSide && h <= MaxSide && w <= MaxPixels / h ? (w, h) : null;
    }

    public static BitmapSource? Decode(byte[] data)
    {
        try
        {
            if (Decoder(data, BitmapCacheOption.OnLoad) is not { Frames.Count: > 0 } decoder) return null;
            var frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException or OverflowException or System.Runtime.InteropServices.COMException) { return null; }
    }

    private static byte[] Encode(BitmapEncoder encoder, BitmapSource image)
    {
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>PNG of an archived image, or null when it or the result is beyond the limits.</summary>
    public static byte[]? Png(byte[] data, int maxOutputBytes = NoteArchive.MaxImageBytes)
    {
        if (Size(data) is null || Decode(data) is not { } image) return null;
        var png = Encode(new PngBitmapEncoder(), image);
        return png.Length <= maxOutputBytes ? png : null;
    }

    public static ClipboardItem? DibItem(byte[] data) =>
        // A DIB is a BMP file without its 14 byte header. BGR, because many apps read the alpha of a 32-bit DIB as black.
        Decode(data) is { } image ? new(ClipboardFormats.Dib, Encode(new BmpBitmapEncoder(), new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0))[14..]) : null;

    /// <summary>A DIB from the clipboard as a BMP file.</summary>
    public static byte[]? FromDib(byte[] dib)
    {
        if (dib.Length < 40) return null;
        int header = BitConverter.ToInt32(dib, 0), bits = BitConverter.ToInt16(dib, 14), compression = BitConverter.ToInt32(dib, 16), used = BitConverter.ToInt32(dib, 32);
        if (header is < 40 or > 200 || used is < 0 or > 256) return null;
        int palette = bits <= 8 ? (used > 0 ? used : 1 << bits) * 4 : used * 4;
        int offset = 14 + header + palette + (compression == 3 && header == 40 ? 12 : 0);
        var file = new byte[14 + dib.Length];
        file[0] = (byte)'B'; file[1] = (byte)'M';
        BitConverter.TryWriteBytes(file.AsSpan(2), file.Length);
        BitConverter.TryWriteBytes(file.AsSpan(10), offset);
        dib.CopyTo(file, 14);
        return file;
    }

    /// <summary>A JPEG no longer than maxSide on either side, on white where the image is transparent.</summary>
    public static byte[]? Jpeg(byte[] data, int maxSide)
    {
        if (Decode(data) is not { } image) return null;
        double scale = Math.Min(1, (double)maxSide / Math.Max(image.PixelWidth, image.PixelHeight));
        int w = Math.Max(1, (int)Math.Round(image.PixelWidth * scale)), h = Math.Max(1, (int)Math.Round(image.PixelHeight * scale));
        // A 32-bit DIB often carries an alpha channel of zeros: then nothing in it is meant to be transparent.
        var source = image.Format == PixelFormats.Bgr32 || image.Format == PixelFormats.Bgr24 ? image : Flattened(image);
        BitmapSource result = scale < 1 ? new TransformedBitmap(source, new ScaleTransform((double)w / image.PixelWidth, (double)h / image.PixelHeight)) : source;
        return Encode(new JpegBitmapEncoder { QualityLevel = 88 }, result);
    }

    private static BitmapSource Flattened(BitmapSource image)
    {
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        bool transparent = true;
        for (int i = 3; i < pixels.Length && transparent; i += 4) transparent = pixels[i] == 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int a = transparent ? 255 : pixels[i + 3];
            for (int c = 0; c < 3; c++) pixels[i + c] = (byte)(255 + (pixels[i + c] - 255) * a / 255);
        }
        return BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
    }
}
