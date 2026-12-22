namespace Hyperglide.Bar.Tests;

public class GlyphTests
{
    private static GlyphEngine Engine() => new(s => s.Length * 8.0);
    private static string Words(int n) => string.Join(' ', Enumerable.Range(0, n).Select(i => $"w{i:000}"));
    private static readonly double[] Loud = [0.7, 0.65, 0.6, 0.5, 0.45, 0.4, 0.3];

    [Fact]
    public void TokensSplitOnOrdinaryWhitespaceOnly()
    {
        Assert.Equal(["Ala", "ma", "kota"], GlyphTranscript.Tokens("  Ala\tma\nkota  "));
        Assert.Equal(["Klient\u00A01", "dzwoni"], GlyphTranscript.Tokens("Klient\u00A01 dzwoni"));
        Assert.Empty(GlyphTranscript.Tokens(""));
    }

    [Fact]
    public void AppendedWordsFlyInOneAfterAnotherAndKeepEarlierIds()
    {
        var t = new GlyphTranscript();
        Assert.True(t.Ingest("a", 10, true));
        var first = t.Words[0];
        Assert.True(first.Flies);
        Assert.False(t.Ingest("a", 10.5, true));
        t.Ingest("a b c d e f g", 11, true);
        Assert.Same(first, t.Words[0]);
        Assert.All(t.Words.Skip(1), w => Assert.True(w.Flies));
        var arrivals = t.Words.Skip(1).Select(w => w.Arrival).ToArray();
        Assert.Equal(arrivals.Order(), arrivals);
        Assert.Equal(11, arrivals[0], 9);
        Assert.True(arrivals[^1] - arrivals[0] <= GlyphStyle.BurstSpan + 1e-9);
        Assert.Equal(7, t.Words.Select(w => w.Id).Distinct().Count());
    }

    [Fact]
    public void CorrectionsReResolveInPlaceWithoutFlight()
    {
        var t = new GlyphTranscript();
        t.Ingest("a b c d e f g", 1, true);
        var before = t.Words;
        t.Ingest("a b x d e f g", 5, true);
        Assert.Equal(before.Take(2), t.Words.Take(2));
        Assert.Equal(before.Skip(3), t.Words.Skip(3));
        Assert.False(t.Words[2].Flies);
        Assert.Equal(5, t.Words[2].Arrival);
        t.Ingest("a b x d e f gee whiz", 6, true);
        Assert.Equal([("gee", false), ("whiz", true)], t.Words.TakeLast(2).Select(w => (w.Text, w.Flies)));
        t.Ingest("a b", 7, true);
        Assert.Equal(["a", "b"], t.Words.Select(w => w.Text));
        t.Ingest("", 8, true);
        Assert.Empty(t.Words);
    }

    [Fact]
    public void TextAlreadyThereIsShownAtOnce()
    {
        var e = Engine();
        e.Sync("już było", 50);
        Assert.Equal(50, e.StartedAt);
        Assert.All(e.Words, w => { Assert.False(w.Flies); Assert.Equal(new(1, 0), GlyphWordLook.At(w, 50, false)); });
        Assert.Equal(0, GlyphWordLook.PlaceholderOpacity(e.Words, 50, false));
    }

    [Fact]
    public void NewWordLandsThenSharpens()
    {
        var word = new GlyphWord(1, "hej", 10, true);
        Assert.Equal(0, GlyphWordLook.At(word, 10.3, false).Opacity);
        var mid = GlyphWordLook.At(word, 10.8, false);
        Assert.InRange(mid.Opacity, 0.301, 0.999);
        Assert.True(mid.Blur > 0);
        Assert.Equal(new(1, 0), GlyphWordLook.At(word, 11.3, false));
        Assert.Equal(new(1, 0), GlyphWordLook.At(word, 10, true));
        var fix = new GlyphWord(2, "plik", 10, false);
        Assert.True(GlyphWordLook.At(fix, 10, false).Opacity > 0.3);
        Assert.Equal(new(1, 0), GlyphWordLook.At(fix, 10.4, false));
    }

    [Fact]
    public void PlaceholderShowsUntilTheFirstWordLands()
    {
        var e = Engine();
        e.Sync("", 100);
        Assert.Equal(1, GlyphWordLook.PlaceholderOpacity(e.Words, 100, false));
        e.Sync("hej", 101);
        Assert.Equal(1, GlyphWordLook.PlaceholderOpacity(e.Words, 101, false));
        Assert.Equal(0, GlyphWordLook.PlaceholderOpacity(e.Words, 102.2, false));
        Assert.Equal(0, GlyphWordLook.PlaceholderOpacity(e.Words, 101, true));
        e.Sync("", 103);
        Assert.Equal(1, GlyphWordLook.PlaceholderOpacity(e.Words, 103, false));
    }

    [Fact]
    public void GreedyWrapAndTheNewestLinesStay()
    {
        var l = GlyphLayout.Make(Enumerable.Repeat(32.0, 9).ToArray(), 8, 330);
        Assert.Equal(2, l.LineCount);
        Assert.Equal((0, 280, 32), l.Slots[7]);
        Assert.Equal((1, 0, 32), l.Slots[8]);
        Assert.Equal(2, GlyphLayout.Make([500, 10], 8, 330).LineCount);
        Assert.Equal(0, GlyphLayout.Make([], 8, 330).LineCount);

        var e = Engine();
        e.Sync("", 0);
        e.Sync(Words(32), 1);
        Assert.Equal((4, 0), (e.Layout.LineCount, e.Layout.HiddenLines));
        e.Sync(Words(40), 2);
        Assert.Equal(1, e.Layout.HiddenLines);
        Assert.Equal(0, e.Scroll(2, false), 3);
        Assert.InRange(e.Scroll(2.14, false), 0.001, GlyphStyle.LineHeight - 0.001);
        Assert.Equal(GlyphStyle.LineHeight, e.Scroll(2.5, false), 3);
        Assert.Equal(GlyphStyle.LineHeight, e.Scroll(2, true));
        Assert.Null(e.WordRect(0, 2.5, false));
        Assert.Equal(new RectD(298, 15 + 3 * GlyphStyle.LineHeight, 32, GlyphStyle.LineHeight), e.WordRect(39, 2.5, false));
        Assert.Null(e.WordRect(40, 2.5, false));
    }

    [Fact]
    public void LongDictationKeepsOnlyTheReadableTail()
    {
        var e = Engine();
        e.Sync("", 0);
        e.Sync(Words(400), 1);
        var visible = Enumerable.Range(0, 400).Where(i => e.WordRect(i, 5, false) is not null).ToArray();
        Assert.Equal(32, visible.Length);
        Assert.Equal(399, visible[^1]);
    }

    [Fact]
    public void ADoublePressFinishesOnce()
    {
        var e = Engine();
        e.Sync("", 10);
        Assert.True(e.Finish(20));
        Assert.False(e.Finish(21));
        Assert.Equal(20, e.FinishedAt);
    }

    [Fact]
    public void SpeechFollowsTheMeterAndIgnoresRoomNoise()
    {
        Assert.Equal(0, GlyphMound.Speech([]));
        Assert.Equal(0, GlyphMound.Speech([0.1, 0.1, 0.1]));
        Assert.Equal(1, GlyphMound.Speech([1, 1]));
        Assert.True(GlyphMound.Speech([0, 0.9]) > 0.8);
        Assert.Equal(0, GlyphMound.Speech([double.NaN, double.PositiveInfinity]));
    }

    [Fact]
    public void EnvelopeRisesSwellsAndSettles()
    {
        Assert.Equal(0, GlyphMound.Envelope(0, null, 1));
        Assert.Equal(0.24, GlyphMound.Envelope(2, null, 0), 9);
        Assert.Equal(1, GlyphMound.Envelope(2, null, 1), 9);
        Assert.Equal(0.24, GlyphMound.Envelope(3, 1, 1), 9);
        Assert.InRange(GlyphMound.Envelope(3, 0.3, 1), 0.241, 0.999);
    }

    private static List<GlyphMound.Cell> Cells(double t, double env, bool still, double[] history)
    {
        var all = new List<GlyphMound.Cell>();
        GlyphMound.ForEachCell(BarModel.DictationSize, t, env, still, history, all.Add);
        return all;
    }

    [Fact]
    public void MoundGrowsWithTheVoiceAndStaysInTheCard()
    {
        var quiet = Cells(3, 0.24, false, []);
        var loud = Cells(3, 1, false, Loud);
        Assert.NotEmpty(quiet);
        Assert.True(loud.Count > quiet.Count * 2);
        Assert.Empty(Cells(3, 0, false, Loud));
        Assert.All(loud, c =>
        {
            Assert.InRange(c.X, 0, 440);
            Assert.InRange(c.Y, 40, 136);
            Assert.InRange(c.Alpha, 0.0001, 1);
            Assert.InRange(c.Glyph, 0, GlyphMound.Alphabet.Length - 1);
        });
        Assert.Equal(loud, Cells(3, 1, false, Loud));
        Assert.NotEqual(loud, Cells(3.2, 1, false, Loud));
        Assert.Equal(Cells(2, 1, true, Loud), Cells(5.37, 1, true, Loud)); // Reduced motion holds it still.
    }

    [Fact]
    public void DenserGlyphsInTheCore()
    {
        for (int c = 0; c < 20; c++)
        {
            Assert.Contains(GlyphMound.Alphabet[GlyphMound.Glyph(0.9, c, 1, 1, false)], "*#%&8$BMW@");
            Assert.Contains(GlyphMound.Alphabet[GlyphMound.Glyph(0.05, c, 1, 1, false)], ".,:;~-=+'");
        }
    }

    [Fact]
    public void SparksStreamFromTheMoundIntoTheNewWord()
    {
        var word = new GlyphWord(3, "klientowi", 10, true);
        var target = new RectD(60, 34.5, 70, GlyphStyle.LineHeight);
        List<GlyphSparks.Spark> At(GlyphWord w, double now) { var s = new List<GlyphSparks.Spark>(); GlyphSparks.ForEachSpark(w, target, BarModel.DictationSize, now, 8, s.Add); return s; }
        Assert.Empty(At(word, 9.99));
        var early = At(word, 10.32);
        Assert.NotEmpty(early);
        Assert.All(early, s => Assert.True(new RectD(-6, -6, 452, 148).Contains(s.Head)));
        Assert.Contains(early, s => s.Tail is not null);
        Assert.Contains(early, s => s.Head.Y > target.MaxY + 10);
        var landed = Enumerable.Range(0, 71).SelectMany(i => At(word, 10 + i * 0.02)).Where(s => s.Tail is null && s.Alpha < 0.949).ToArray();
        Assert.NotEmpty(landed);
        Assert.All(landed, s => Assert.True(target.Inset(-1.5, -1.5).Contains(s.Head)));
        Assert.Empty(At(word, 10 + GlyphSparks.Lifetime + 0.01));
        Assert.Empty(At(word with { Flies = false }, 10.3));
        Assert.True(GlyphSparks.Count(new string('x', 40)) <= 30);
    }
}
