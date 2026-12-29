using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using Hyperglide.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
namespace Hyperglide.Platform;

/// <summary>Texts of a window that draws everything itself, read from its picture by Windows on this PC. The picture is only kept in memory, and only until the next look.</summary>
internal sealed class PictureReader
{
    /// <summary>The words of each line, in pixels of the picture. Null when Windows can't read here.</summary>
    internal delegate Task<List<List<(string Text, RectD Frame)>>?> Recognizer(Picture picture);
    private readonly Recognizer recognize;
    private readonly TimeSpan longest;
    /// <summary>It can't be stopped, only no longer waited for: until it ends no other one starts.</summary>
    private (string Hash, Task<List<List<(string Text, RectD Frame)>>?> Read)? running;
    public PictureReader() => (recognize, longest) = (RecognizeAsync, TimeSpan.FromSeconds(2));
    internal PictureReader(Recognizer recognize, TimeSpan longest) => (this.recognize, this.longest) = (recognize, longest);

    /// <param name="Frame">In pixels of the picture.</param>
    internal sealed record Line(string Text, RectD Frame);
    /// <summary>Smaller pictures are read at twice their size: the reader misses the small letters of buttons.</summary>
    private const int MostPixels = 2_500_000, MostLines = 120;
    private readonly Lazy<OcrEngine?> engine = new(() =>
    {
        try { return OcrEngine.TryCreateFromUserProfileLanguages(); }
        catch (Exception e) when (e is COMException or InvalidCastException or TypeLoadException or UnauthorizedAccessException) { return null; }
    });
    private (string Hash, IReadOnlyList<Line> Lines)? last;

    /// <summary>Null when Windows can't read here (no language installed, or it failed).</summary>
    public async Task<IReadOnlyList<Line>?> ReadAsync(Picture picture)
    {
        var hash = Hash(picture);
        if (last is { } known && known.Hash == hash) return known.Lines;
        if (running is { Read.IsCompleted: false } busy && busy.Hash != hash) return null;
        try
        {
            if (running is not { } same || same.Hash != hash) running = same = (hash, Task.Run(() => recognize(picture)));
            var words = await same.Read.WaitAsync(longest);
            running = null;
            if (words is null) return null;
            var lines = words.SelectMany(Split).Take(MostLines).ToList();
            last = (hash, lines);
            return lines;
        }
        catch (TimeoutException) { return null; }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidCastException) { running = null; return null; }
    }

    private async Task<List<List<(string Text, RectD Frame)>>?> RecognizeAsync(Picture picture)
    {
        if (engine.Value is not { } reader || Math.Max(picture.Width, picture.Height) > OcrEngine.MaxImageDimension) return null;
        int by = picture.Width * picture.Height <= MostPixels && Math.Max(picture.Width, picture.Height) * 2 <= OcrEngine.MaxImageDimension ? 2 : 1;
        var large = by == 1 ? picture : picture.Doubled();
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(large.Bgra.AsBuffer(), BitmapPixelFormat.Bgra8, large.Width, large.Height, BitmapAlphaMode.Ignore);
        var result = await reader.RecognizeAsync(bitmap);
        return [.. result.Lines.Select(l => l.Words.Select(w => (w.Text, new RectD(w.BoundingRect.X / by, w.BoundingRect.Y / by, w.BoundingRect.Width / by, w.BoundingRect.Height / by))).ToList())];
    }

    /// <summary>The reader puts everything at one height in one line. Buttons side by side are apart by more than words are.</summary>
    internal static IEnumerable<Line> Split(List<(string Text, RectD Frame)> words)
    {
        var part = new List<(string Text, RectD Frame)>();
        foreach (var word in words)
        {
            if (part.Count > 0 && word.Frame.MinX - part[^1].Frame.MaxX > Math.Max(part[^1].Frame.Height, word.Frame.Height) * 0.9)
            {
                yield return Join(part);
                part = [];
            }
            part.Add(word);
        }
        if (part.Count > 0) yield return Join(part);
        static Line Join(List<(string Text, RectD Frame)> p) => new(string.Join(' ', p.Select(w => w.Text)), p.Aggregate(p[0].Frame, (all, w) => all.Union(w.Frame)));
    }

    private static string Hash(Picture p) => $"{p.Width}x{p.Height}:{Convert.ToHexString(SHA256.HashData(p.Bgra))}";

    /// <summary>How the picture looks from afar: another number after a visible change.</summary>
    public static int Mark(Picture p)
    {
        var h = new HashCode();
        foreach (var v in Shades(p, 48, 32)) h.Add(v / 24);
        return h.ToHashCode();
    }

    /// <summary>Whether a place still shows the same. Brighter or darker as a whole (the mouse is over it) is the same.</summary>
    public static bool LooksSame(Picture before, Picture after)
    {
        if (before.Width != after.Width || before.Height != after.Height) return false;
        var (a, b) = (Shades(before, 32, 16), Shades(after, 32, 16));
        double meanA = a.Average(x => x), meanB = b.Average(x => x), contrast = a.Average(x => Math.Abs(x - meanA));
        return Math.Abs(meanA - meanB) <= 48 && a.Zip(b, (x, y) => Math.Abs(x - meanA - (y - meanB))).Average() <= Math.Max(3, contrast * 0.25);
    }

    private static unsafe int[] Shades(Picture p, int width, int height)
    {
        (width, height) = (Math.Min(width, p.Width), Math.Min(height, p.Height));
        fixed (byte* source = p.Bgra)
        {
            var small = Picture.Scale(source, p.Width * 4, p.Width, p.Height, new(0, 0, p.Width, p.Height), width, height).Bgra;
            return [.. Enumerable.Range(0, width * height).Select(i => (small[i * 4] + small[i * 4 + 1] * 2 + small[i * 4 + 2]) / 4)];
        }
    }
}
