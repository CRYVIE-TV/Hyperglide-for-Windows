using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
namespace Hyperglide.Bar;

/// <summary>Live words over the glyph mound. The hybrid variant sits inside the composer: no card of its own, a small
/// waveform before the words, as tall as its lines.</summary>
internal sealed class GlyphView : FrameElement
{
    private const int Levels = 16;
    private static readonly Color Grain = Look.Gray(0.957);
    private static readonly Brush[] Inks = [.. Enumerable.Range(1, Levels).Select(i =>
        Look.Frozen<Brush>(new SolidColorBrush(Color.FromArgb((byte)(255 * i / Levels), Grain.R, Grain.G, Grain.B))))];
    private static readonly GlyphTypeface? Mono = FindMono();
    private static readonly ushort[] GlyphIds = Mono is null ? [] : [.. GlyphMound.Alphabet.Select(c => Mono.CharacterToGlyphMap.TryGetValue(c, out var g) ? g : (ushort)0)];
    private static readonly Typeface TextFace = new(Look.Ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private readonly BarModel model;
    private readonly VoiceMeter meter;
    private readonly bool hybrid;
    private readonly VisualCollection visuals;
    private readonly DrawingVisual mound = new(), words = new();
    /// <summary>A word coming into focus is a layer of its own, because only a layer can be blurred.</summary>
    private readonly List<DrawingVisual> blurred = [];
    private readonly List<(ushort Glyph, Point At)>[] cells = [.. Enumerable.Range(0, Levels).Select(_ => new List<(ushort, Point)>())];
    private readonly LevelGlide glide = new();
    private IReadOnlyList<double> levels = [];
    private double height;

    public GlyphEngine Engine { get; } = new(t => t == " " ? Text("a a", Brushes.Black).Width - Text("aa", Brushes.Black).Width : Math.Ceiling(Text(t, Brushes.Black).Width));

    public GlyphView(BarModel model, VoiceMeter meter, bool hybrid) : base(60)
    {
        (this.model, this.meter, this.hybrid) = (model, meter, hybrid);
        visuals = new(this) { mound, words };
        // One layer: RenderTargetBitmap and the compositor both blur it once per frame.
        mound.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 9, Color = Grain, Opacity = 0.75, RenderingBias = RenderingBias.Performance };
        Look.Name(this, L10n.Tr("dictation.a11y_text_label"));
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        height = LineHeight(1);
        SnapsToDevicePixels = true;
    }

    private double LineHeight(int lines) => hybrid ? 108 + (Math.Clamp(lines, 1, GlyphStyle.MaxLines) - 1) * GlyphStyle.LineHeight : BarModel.DictationSize.Height;
    private double Inset => hybrid ? 46 : 0;
    protected override int VisualChildrenCount => visuals.Count;
    protected override Visual GetVisualChild(int index) => visuals[index];
    protected override Size MeasureOverride(Size s) => new(hybrid && !double.IsInfinity(s.Width) ? s.Width : BarModel.DictationSize.Width, height);
    protected override Size ArrangeOverride(Size s) { Draw(Look.Now, s); return s; }
    protected override void Frame(double now) => Draw(now, RenderSize);

    /// <summary>The height follows the lines right away, so the window grows before the words land.</summary>
    public void Sync()
    {
        double now = Look.Now;
        Engine.Sync(model.LiveTranscript ?? "", now);
        double next = LineHeight(Engine.Layout.LineCount);
        if (next != height) { height = next; InvalidateMeasure(); }
        else if (Look.FrozenAt is not null) InvalidateArrange();
    }

    private static FormattedText Text(string text, Brush brush, double size = GlyphStyle.FontSize) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TextFace, size, brush, 1);

    private static GlyphTypeface? FindMono()
    {
        foreach (var family in (string[])["Cascadia Mono", "Consolas", "Courier New"])
            if (new Typeface(new(family), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal).TryGetGlyphTypeface(out var g)) return g;
        return null;
    }

    private void Draw(double now, Size size)
    {
        if (size.Width <= 0) return;
        Engine.Sync(model.LiveTranscript ?? "", now);
        bool still = Look.ReduceMotion, contrast = Look.HighContrast;
        double started = Engine.StartedAt ?? now, t = now - started;
        levels = still || Look.FrozenAt is not null ? meter.History : glide.At(meter.History, now);
        using (var d = mound.RenderOpen())
            if (!contrast) DrawMound(d, now, t, started, size, still);

        var f = GlyphStyle.TextFrame;
        using (var d = words.RenderOpen())
        {
            DrawStatus(d, now, t, size, still);
            if (hybrid)
            {
                var bars = BarWaveform.Heights(levels);
                for (int i = 0; i < bars.Length; i++) d.DrawRoundedRectangle(Look.Accent, null, new(20 + i * 2.85, 25 - bars[i] * 0.37, 1.8, bars[i] * 0.74), 0.9, 0.9);
            }
            d.PushTransform(new TranslateTransform(Inset, 0));
            d.PushClip(new RectangleGeometry(new(f.X - 4, f.Y - 3, f.Width + 8, f.Height + 6)));
            double placeholder = GlyphWordLook.PlaceholderOpacity(Engine.Words, now, still);
            if (placeholder > 0.01)
            {
                d.PushOpacity(placeholder);
                var p = Text(hybrid ? L10n.Format("dictation.hybrid_prompt", model.PauseText) : L10n.Tr("dictation.placeholder"), contrast ? Look.Primary : Look.White(0.56));
                p.MaxTextWidth = f.Width;
                p.MaxLineCount = 1;
                p.Trimming = TextTrimming.CharacterEllipsis;
                d.DrawText(p, new(f.X, f.Y + (GlyphStyle.LineHeight - p.Height) / 2));
                d.Pop();
            }
            int layer = 0;
            for (int i = 0; i < Engine.Words.Count; i++)
            {
                if (Engine.WordRect(i, now, still) is not { } r) continue;
                var look = GlyphWordLook.At(Engine.Words[i], now, still);
                // Earlier text continues above the window: its top line fades to say so.
                double fade = Engine.Layout.HiddenLines > 0 ? GlyphMath.Smooth((r.MinY - f.MinY + GlyphStyle.LineHeight * 0.6) / (GlyphStyle.LineHeight * 1.2)) : 1, opacity = look.Opacity * fade;
                if (opacity <= 0.01) continue;
                var text = Text(Engine.Words[i].Text, contrast ? Look.Primary : Look.White(0.9));
                var at = new Point(r.MinX, r.MinY + (GlyphStyle.LineHeight - text.Height) / 2);
                if (look.Blur > 0.3) Blur(layer++, text, at, look.Blur, opacity);
                else
                {
                    d.PushOpacity(opacity);
                    d.DrawText(text, at);
                    d.Pop();
                }
                if (hybrid && i == Engine.Words.Count - 1 && look.Opacity > 0.9) d.DrawRectangle(Look.Accent, null, new(r.MaxX + 2, r.MidY - 8, 1.5, 16));
            }
            for (int i = layer; i < blurred.Count; i++) blurred[i].RenderOpen().Close();
            d.Pop();
            d.Pop();
        }
    }

    private void Blur(int layer, FormattedText text, Point at, double radius, double opacity)
    {
        if (layer == blurred.Count)
        {
            var v = new DrawingVisual { Effect = new BlurEffect { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance } };
            blurred.Add(v);
            visuals.Add(v);
        }
        var visual = blurred[layer];
        ((BlurEffect)visual.Effect).Radius = radius * 1.6;
        visual.Opacity = opacity;
        using var d = visual.RenderOpen();
        d.DrawText(text, new(at.X + Inset, at.Y));
    }

    private void DrawMound(DrawingContext d, double now, double t, double started, Size size, bool still)
    {
        double env = GlyphMound.Envelope(t, now - Engine.FinishedAt, GlyphMound.Speech(levels)), w = hybrid ? Math.Min(282, size.Width) : size.Width, dx = (size.Width - w) / 2;
        foreach (var level in cells) level.Clear();
        if (Mono is not null)
        {
            const double em = 7.8;
            GlyphMound.ForEachCell(new(w, size.Height), t, hybrid ? env * 0.74 : env, still, levels, c =>
            {
                ushort g = GlyphIds[c.Glyph];
                cells[Math.Clamp((int)(c.Alpha * Levels), 1, Levels) - 1].Add((g, new(c.X + dx - Mono.AdvanceWidths[g] * em / 2, -(c.Y + em * 0.33))));
            });
            for (int i = 0; i < Levels; i++)
                if (cells[i] is { Count: > 0 } level)
                    d.DrawGlyphRun(Inks[i], new(Mono, 0, false, em, 1, [.. level.Select(c => c.Glyph)], new(0, 0), new double[level.Count],
                        [.. level.Select(c => c.At)], null, null, null, null, null));
        }
        if (still) return;
        for (int i = 0; i < Engine.Words.Count; i++)
        {
            var word = Engine.Words[i];
            if (!word.Flies || now < word.Arrival || now >= word.Arrival + GlyphSparks.Lifetime || Engine.WordRect(i, now, false) is not { } target) continue;
            GlyphSparks.ForEachSpark(word, target with { X = target.X + Inset }, new(size.Width, size.Height), now, started, s =>
            {
                Brush Ink(double a) => Inks[Math.Clamp((int)(a * Levels), 1, Levels) - 1];
                if (s.Tail is { } tail) d.DrawLine(new Pen(Ink(0.25 * s.Alpha), s.Size * 0.7), new(tail.X, tail.Y), new(s.Head.X, s.Head.Y));
                d.DrawRectangle(Ink(s.Alpha), null, new(s.Head.X - s.Size / 2, s.Head.Y - s.Size / 2, s.Size, s.Size));
            });
        }
    }

    private void DrawStatus(DrawingContext d, double now, double t, Size size, bool still)
    {
        // Solid while listening, a slow pulse while the last words are being transcribed.
        double pulse = Engine.FinishedAt is not { } at ? 1 : still ? 0.6 : 0.3 + 0.7 * (0.5 + 0.5 * Math.Cos((now - at) * 2 * Math.PI / 1.1));
        var clock = Text(BarTiming.ElapsedText(Engine.FinishedAt is { } end ? end - (now - t) : t), Look.HighContrast ? Look.Primary : Look.White(0.56), 11);
        double x = size.Width - 19 - clock.Width, mid = 15 + GlyphStyle.LineHeight / 2;
        d.DrawText(clock, new(x, mid - clock.Height / 2));
        d.PushOpacity(pulse);
        d.DrawEllipse(hybrid || Look.HighContrast ? Look.Accent : Inks[^1], null, new(x - 7.5, mid), 2.5, 2.5);
        d.Pop();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    private sealed class Peer(GlyphView v) : FrameworkElementAutomationPeer(v), System.Windows.Automation.Provider.IValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        public override object? GetPattern(PatternInterface p) => p == PatternInterface.Value ? this : base.GetPattern(p);
        public bool IsReadOnly => true;
        public string Value => v.model.LiveTranscript ?? L10n.Tr("dictation.a11y_listening_value");
        public void SetValue(string value) => throw new InvalidOperationException();
    }
}

/// <summary>Bars driven by the meter's recent levels: 13 accent bars, or the push-to-talk pill's 21 with a dot. They are
/// data, so reduced motion keeps them.</summary>
internal sealed class LevelBars : FrameElement
{
    private static readonly Brush Ink = Look.Solid(0xFFFFFAE3);
    private readonly VoiceMeter meter;
    private readonly bool pill;
    private readonly LevelGlide glide = new();
    public LevelBars(VoiceMeter meter, bool pill) : base(60)
    {
        (this.meter, this.pill) = (meter, pill);
        Width = pill ? 21 * 5 - 2.5 + 13 : 13 * 5 - 2.5;
        Height = pill ? 36 : 20;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
        Loaded += (_, _) => meter.Changed += InvalidateVisual;
        Unloaded += (_, _) => meter.Changed -= InvalidateVisual;
    }
    protected override void Frame(double now) { if (!Look.ReduceMotion) InvalidateVisual(); }
    protected override void OnRender(DrawingContext d)
    {
        var ink = Look.HighContrast ? Look.Primary : pill ? Ink : Look.Accent;
        var levels = Look.ReduceMotion || Look.FrozenAt is not null ? meter.History : glide.At(meter.History, Look.Now);
        var heights = pill ? VoicePillShape.Heights(levels) : BarWaveform.Heights(levels);
        double mid = Height / 2;
        for (int i = 0; i < heights.Length; i++) d.DrawRoundedRectangle(ink, null, new(i * 5, mid - heights[i] / 2, 2.5, heights[i]), 1.25, 1.25);
        if (!pill) return;
        double x = Width - 3.5;
        d.PushOpacity(0.10 + meter.Level * 0.2);
        d.DrawEllipse(ink, null, new(x, mid), 6.5, 6.5);
        d.Pop();
        d.DrawEllipse(ink, null, new(x, mid), 3.5, 3.5);
    }
}
