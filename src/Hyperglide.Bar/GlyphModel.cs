namespace Hyperglide.Bar;

// The logic behind the dictation card: which words are new, where they sit, how they appear, and the glyph mound and its
// sparks. Pure functions of the real transcript, the real microphone level and the clock, so a frame can be redrawn exactly.

public static class GlyphStyle
{
    /// <summary>The live words: clear of the time (top right) and the stop button (bottom right).</summary>
    public static readonly RectD TextFrame = new(18, 15, 440 - 18 - 92, 78);
    public const double FontSize = 14, LineHeight = 19.5, Flight = 0.62, Resolve = 0.5, BurstStagger = 0.09, BurstSpan = 0.45,
        Correction = 0.3, ScrollDuration = 0.28;
    public const int MaxLines = 4;
    /// <summary>Arrival of words that were already there when the card appeared: fully shown, no flight.</summary>
    public const double Settled = -1_000_000;
}

public static class GlyphMath
{
    public static double Clamp01(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);
    public static double Smooth(double v) { double x = Clamp01(v); return x * x * (3 - 2 * x); }
    /// <summary>Stable hash noise in [0, 1): the same inputs always give the same grain.</summary>
    public static double Noise(double a, double b, double c)
    {
        double s = Math.Sin(a * 12.9898 + b * 78.233 + c * 37.719) * 43758.5453;
        return s - Math.Floor(s);
    }
}

/// <summary>Id is stable while the word survives recognizer updates. Appended words fly in from the mound; corrections
/// only re-resolve in place.</summary>
public sealed record GlyphWord(int Id, string Text, double Arrival, bool Flies);

/// <summary>The recognized words, diffed against each new live transcript.</summary>
public sealed class GlyphTranscript
{
    private int nextId;
    public IReadOnlyList<GlyphWord> Words { get; private set; } = [];

    /// <summary>Ordinary whitespace only, so a no-break space keeps two words together.</summary>
    public static string[] Tokens(string text) => text.Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Words kept at the start and the end stay as they are. In between, as many as were replaced are corrections
    /// and the rest are appended and fly in.</summary>
    public bool Ingest(string text, double now, bool animated)
    {
        var next = Tokens(text);
        var old = Words.Select(w => w.Text).ToArray();
        if (next.SequenceEqual(old)) return false;
        int shared = Math.Min(old.Length, next.Length), prefix = 0, suffix = 0;
        while (prefix < shared && old[prefix] == next[prefix]) prefix++;
        while (suffix < shared - prefix && old[^(1 + suffix)] == next[^(1 + suffix)]) suffix++;
        int middle = next.Length - prefix - suffix, corrected = Math.Min(old.Length - prefix - suffix, middle), appended = middle - corrected;
        double stagger = appended > 1 ? Math.Min(GlyphStyle.BurstStagger, GlyphStyle.BurstSpan / (appended - 1)) : 0;
        var words = Words.Take(prefix).ToList();
        for (int k = 0; k < middle; k++)
        {
            bool flies = animated && k >= corrected;
            words.Add(new(nextId++, next[prefix + k], animated ? now + (flies ? (k - corrected) * stagger : 0) : GlyphStyle.Settled, flies));
        }
        words.AddRange(Words.Skip(Words.Count - suffix));
        Words = words;
        return true;
    }
}

public readonly record struct GlyphWordLook(double Opacity, double Blur)
{
    public static GlyphWordLook At(GlyphWord word, double now, bool reduceMotion)
    {
        if (reduceMotion) return new(1, 0);
        if (word.Flies)
        {
            double p = GlyphMath.Clamp01((now - word.Arrival - GlyphStyle.Flight + 0.1) / GlyphStyle.Resolve), s = GlyphMath.Smooth(p);
            return p <= 0 ? new(0, 7) : new(0.3 + 0.7 * s, 7 * (1 - s));
        }
        double q = GlyphMath.Smooth((now - word.Arrival) / GlyphStyle.Correction);
        return new(0.35 + 0.65 * q, 4 * (1 - q));
    }

    /// <summary>"Listening…" shows while nothing was heard and fades as the first word lands.</summary>
    public static double PlaceholderOpacity(IReadOnlyList<GlyphWord> words, double now, bool reduceMotion)
    {
        if (words.Count == 0) return 1;
        if (reduceMotion) return 0;
        var first = words.MinBy(w => w.Arrival)!;
        return 1 - GlyphMath.Smooth((now - first.Arrival - (first.Flies ? GlyphStyle.Flight : 0) + 0.1) / 0.3);
    }
}

/// <summary>Greedy word wrap at fixed word widths.</summary>
public sealed record GlyphLayout(IReadOnlyList<(int Line, double X, double Width)> Slots, int LineCount)
{
    public static readonly GlyphLayout Empty = new([], 0);
    public static GlyphLayout Make(IReadOnlyList<double> widths, double space, double width)
    {
        var slots = new List<(int, double, double)>(widths.Count);
        int line = 0;
        double x = 0;
        foreach (var w in widths)
        {
            if (x > 0 && x + w > width) { line++; x = 0; }
            slots.Add((line, x, w));
            x += w + space;
        }
        return new(slots, widths.Count == 0 ? 0 : line + 1);
    }
    /// <summary>Lines scrolled out above so the newest stay readable.</summary>
    public int HiddenLines => Math.Max(0, LineCount - GlyphStyle.MaxLines);
}

/// <summary>One dictation: words, layout, the scroll to the newest lines, the clock.</summary>
public sealed class GlyphEngine(Func<string, double> measure)
{
    private readonly GlyphTranscript transcript = new();
    private readonly Dictionary<string, double> widths = [];
    private string? lastText;
    private double scrollFrom, scrollTo, scrollAt = GlyphStyle.Settled;

    public IReadOnlyList<GlyphWord> Words => transcript.Words;
    public GlyphLayout Layout { get; private set; } = GlyphLayout.Empty;
    public double? StartedAt { get; private set; }
    public double? FinishedAt { get; private set; }

    /// <summary>Text already there on the first call is shown at once: only words heard while the card is up fly in.</summary>
    public void Sync(string text, double now)
    {
        StartedAt ??= now;
        if (text == lastText) return;
        bool animated = lastText is not null;
        lastText = text;
        if (!transcript.Ingest(text, now, animated)) return;
        Layout = GlyphLayout.Make([.. Words.Select(w => Width(w.Text))], Width(" "), GlyphStyle.TextFrame.Width);
        double target = Layout.HiddenLines * GlyphStyle.LineHeight;
        if (target == scrollTo) return;
        scrollFrom = Scroll(now, false);
        scrollTo = target;
        scrollAt = animated ? now : GlyphStyle.Settled;
    }

    public double Scroll(double now, bool reduceMotion) => reduceMotion ? scrollTo
        : scrollFrom + (scrollTo - scrollFrom) * GlyphMath.Smooth((now - scrollAt) / GlyphStyle.ScrollDuration);

    /// <summary>False for a repeated press.</summary>
    public bool Finish(double now)
    {
        if (FinishedAt is not null) return false;
        FinishedAt = now;
        return true;
    }

    /// <summary>A word's line box on the card, or null when it is scrolled out.</summary>
    public RectD? WordRect(int index, double now, bool reduceMotion)
    {
        if (index < 0 || index >= Layout.Slots.Count) return null;
        var (line, x, w) = Layout.Slots[index];
        var f = GlyphStyle.TextFrame;
        double y = f.MinY + line * GlyphStyle.LineHeight - Scroll(now, reduceMotion);
        return y > f.MinY - GlyphStyle.LineHeight * 0.5 && y < f.MaxY - GlyphStyle.LineHeight * 0.5 ? new(f.MinX + x, y, w, GlyphStyle.LineHeight) : null;
    }

    private double Width(string text) => widths.TryGetValue(text, out var w) ? w : widths[text] = measure(text);
}

/// <summary>The glowing pile of monospace glyphs. Its height follows the real microphone level: a low shimmer in silence,
/// a full mound while speaking.</summary>
public static class GlyphMound
{
    public const double Column = 5, Row = 7.6, Peak = 62;
    public const int Rows = 12;
    /// <summary>By level, densest last: punctuation at the edge, letters on the flanks, a heavy core.</summary>
    public static readonly string[] Tiers = [".,:;~-=+'", "()/|1?ijltfrxvnuc", "JUYXCLQ0Zmwqpdbkhao", "*#%&8$BMW@"];
    public static readonly string Alphabet = string.Concat(Tiers);
    private static readonly int[] TierStart = [0, Tiers[0].Length, Tiers[0].Length + Tiers[1].Length, Tiers[0].Length + Tiers[1].Length + Tiers[2].Length];

    public readonly record struct Cell(double X, double Y, int Glyph, double Alpha);

    /// <summary>Speech in 0…1 from the meter (newest first). Recent peaks are held briefly so syllables don't flicker.</summary>
    public static double Speech(IReadOnlyList<double> history)
    {
        double held = 0;
        for (int age = 0; age < Math.Min(4, history.Count); age++)
            if (double.IsFinite(history[age])) held = Math.Max(held, history[age] * Math.Pow(0.86, age));
        return Math.Sqrt(GlyphMath.Clamp01((held - 0.12) / 0.55));
    }

    /// <summary>Rise over the first second, swell with speech, settle to a low shimmer once finished.</summary>
    public static double Envelope(double elapsed, double? sinceFinish, double speech) =>
        GlyphMath.Smooth((elapsed - 0.05) / 1.0) * (0.24 + 0.76 * speech * (1 - GlyphMath.Smooth((sinceFinish ?? -1) / 0.6)));

    public static double Centre(double width, double t, bool still) =>
        still ? width * 0.52 : width * (0.52 + 0.035 * Math.Sin(t * 0.9) + 0.02 * Math.Sin(t * 2.3 + 1));

    /// <summary>Height at x as a fraction of Peak, before the envelope. Older speech lifts the side humps, so the outline
    /// echoes the last second of the voice.</summary>
    public static double Shape(double x, double w, double t, bool still, IReadOnlyList<double> history)
    {
        double Sample(int i) => i < history.Count && double.IsFinite(history[i]) ? GlyphMath.Clamp01(history[i]) : 0;
        static double Bell(double v) => Math.Exp(-v * v);
        double c = Centre(w, t, still), dx = Math.Abs(x - c) / (w * 0.33), tri = dx < 1 ? Math.Pow(1 - dx, 1.15) : 0, gau = Bell((x - c) / (w * 0.15));
        double so = still ? w * 0.08 : w * 0.1 * Math.Sin(t * 1.3 + 1), sec = 0.3 * (0.45 + 0.55 * Sample(2)) * Bell((x - c - so) / (w * 0.06));
        double so2 = -w * 0.14 * Math.Sin(t * 0.7 + 2), third = still ? 0 : 0.22 * Sample(5) * Bell((x - c - so2) / (w * 0.05));
        double texture = still ? 1 : 0.92 + 0.08 * Math.Sin(t * 11.3 + x * 0.035);
        return (0.6 * tri + 0.4 * gau + sec + third) / 1.05 * texture;
    }

    /// <summary>Every glyph of one frame. still (reduced motion) freezes the flicker, the wander and the loose grains.</summary>
    public static void ForEachCell(SizeD size, double t, double env, bool still, IReadOnlyList<double> history, Action<Cell> visit)
    {
        if (!(env > 0.005)) return;
        double w = size.Width, baseline = size.Height - 6, c = Centre(w, t, still), frame = Math.Floor(t * 12);
        int cols = (int)((w - 8) / Column);
        double x0 = (w - cols * Column) / 2;
        for (int ci = 0; ci < cols; ci++)
        {
            double x = x0 + (ci + 0.5) * Column, hp = env * Peak * Shape(x, w, t, still, history), glow = env * Math.Exp(-Math.Pow((x - c) / (w * 0.33), 8));
            for (int r = 0; r < Rows; r++)
            {
                double yc = (r + 0.5) * Row, d = hp - yc, lv = d > 0 ? GlyphMath.Clamp01(d / (30 * Math.Max(0.45, env)) + 0.3) : -1, alpha;
                if (r == 0 && glow > 0.2) lv = Math.Max(lv, 0.18 + 0.3 * glow);
                if (lv < 0)
                {
                    // A few loose grains float just above the surface.
                    if (d < -14 || still || Math.Abs(x - c) > w * 0.34 || GlyphMath.Noise(ci * Rows + r, Math.Floor(t * 9), 3) > 0.1 * env) continue;
                    lv = 0.05;
                    alpha = 0.32 * env;
                }
                else
                {
                    double n = still ? 0.7 : GlyphMath.Noise(ci, r, frame);
                    if (r > 0 && n < 0.1 * (1 - lv)) continue;
                    lv = GlyphMath.Clamp01(lv * (0.75 + 0.4 * n));
                    alpha = (0.22 + 0.78 * lv) * Math.Min(1, env * 3);
                }
                visit(new(x, baseline - yc + 2, Glyph(lv, ci, r, t, still), alpha));
            }
        }
    }

    /// <summary>Each cell re-rolls about 12 times a second on its own beat, so the pile reads as loose grains.</summary>
    public static int Glyph(double level, int ci, int r, double t, bool still)
    {
        int tier = level < 0.12 ? 0 : level < 0.38 ? 1 : level < 0.62 ? 2 : 3;
        double beat = still ? 0 : Math.Floor(t * 12 + GlyphMath.Noise(ci, r, 5));
        return TierStart[tier] + Math.Min((int)(GlyphMath.Noise(ci, r + 0.5, beat) * Tiers[tier].Length), Tiers[tier].Length - 1);
    }
}

/// <summary>Grains that peel off the mound and stream to a newly recognized word; each a pure function of the word.</summary>
public static class GlyphSparks
{
    /// <summary>Seconds after arrival until the word's last spark has faded.</summary>
    public const double Lifetime = 0.3 + 0.64 * 1.45;
    public readonly record struct Spark(PointD Head, PointD? Tail, double Size, double Alpha);
    public static int Count(string word) => Math.Min(30, 14 + 2 * word.Length);

    public static void ForEachSpark(GlyphWord word, RectD target, SizeD size, double now, double startedAt, Action<Spark> visit)
    {
        if (!word.Flies || now < word.Arrival || now >= word.Arrival + Lifetime) return;
        double baseline = size.Height - 6;
        for (int k = 0; k < Count(word.Text); k++)
        {
            double N(double salt) => GlyphMath.Noise(word.Id, k, salt);
            double born = word.Arrival + 0.3 * N(1), u = (now - born) / (0.42 + 0.22 * N(2));
            if (u is < 0 or > 1.45) continue;
            double bornT = born - startedAt, sx = GlyphMound.Centre(size.Width, bornT, false) + (N(3) - 0.5) * size.Width * 0.13;
            double sy = baseline - 0.5 * GlyphMound.Peak * GlyphMound.Shape(sx, size.Width, bornT, false, []) + 4;
            double x1 = target.MinX + N(4) * target.Width, y1 = target.MidY + (N(5) - 0.5) * target.Height * 0.7;
            double kx = (sx + x1) / 2 + (N(6) - 0.3) * 50, ky = Math.Min(sy, y1) - 6 - N(7) * 26;
            PointD At(double v)
            {
                double q = v < 0.5 ? 4 * v * v * v : 1 - Math.Pow(-2 * v + 2, 3) / 2, a = 1 - q;
                return new(a * a * sx + 2 * a * q * kx + q * q * x1, a * a * sy + 2 * a * q * ky + q * q * y1);
            }
            var head = At(Math.Min(1, u));
            double fade = u <= 1 ? 1 : 1 - (u - 1) / 0.45;
            if (u > 1)
            {
                // Landed: a fading, trembling speck over the word.
                double beat = Math.Floor(now * 30);
                head = new(head.X + (GlyphMath.Noise(word.Id, k, beat) - 0.5) * 1.6, head.Y + (GlyphMath.Noise(word.Id, k + 0.5, beat) - 0.5) * 1.6);
            }
            visit(new(head, u is > 0.04 and < 1 ? At(Math.Max(0, u - 0.07)) : null, 1.5 + 1.1 * N(8), 0.95 * fade));
        }
    }
}
