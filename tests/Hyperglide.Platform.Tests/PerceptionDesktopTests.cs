using System.IO;
using System.Windows.Media.Imaging;
using Hyperglide.Core;
using Xunit.Abstractions;
namespace Hyperglide.Platform.Tests;

[Collection("Desktop"), Trait("Category", "Desktop")]
public sealed class PerceptionDesktopTests(ITestOutputHelper output)
{
    private static PerceptionEngine Engine(TestWindow w) => new(new AppSettings(), new ForegroundTracker()) { WindowForTesting = w.Handle };

    [Fact]
    public async Task ReadsAForm()
    {
        using var w = new TestWindow();
        using var engine = Engine(w);
        for (int i = 0; i < 5; i++) output.WriteLine($"look {i}: {(await engine.ObserveAsync(false)).CaptureMilliseconds} ms");
        var o = engine.LastObservation!;
        output.WriteLine(ObservationFormatter.Format(o with { RunningApps = [] }));
        UIElementInfo One(string label) => o.Elements.First(e => e.Label == label);
        Assert.Equal("Hyperglide Test Window", o.WindowTitle);
        Assert.Equal(w.Pid, o.Pid);
        Assert.Equal(("AXTextField", "AXTextArea"), (One("Full name").Role, One("Notes").Role));
        Assert.True(One("Password").IsSecure);
        Assert.Null(One("Password").Value);
        Assert.Equal(("AXCheckBox", "1"), (One("Send copies").Role, One("Send copies").Value));
        Assert.False(One("Not now").Enabled);
        Assert.Equal(("AXPopUpButton", "Green"), (One("Color").Role, One("Color").Value));
        Assert.Equal("40", One("Volume").Value);
        Assert.True(One("File").IsMenuBarItem);
        Assert.Contains(o.Elements, e => e.Label == "Row 1");
        Assert.DoesNotContain(o.Elements, e => e.Label is "Row 60" or "Paragraph 40");
        int save = One("Save").Id;
        Assert.Equal(save, (await engine.ObserveAsync(false)).Elements.First(e => e.Label == "Save").Id);
        Assert.NotNull(engine.Resolve(save)?.NativeElement);
    }

    [Fact]
    public async Task ReadsAWebPageWithADialog()
    {
        using var w = new TestWindow("web");
        using var engine = Engine(w);
        for (int i = 0; i < 5; i++) output.WriteLine($"look {i}: {(await engine.ObserveAsync(false)).CaptureMilliseconds} ms");
        var o = engine.LastObservation!;
        output.WriteLine(ObservationFormatter.Format(o with { RunningApps = [] }));
        UIElementInfo One(string label) => o.Elements.First(e => e.Label == label);
        Assert.Equal(ElementLayer.Dialog, One("Pay").Layer);
        Assert.Contains("120", One("Pay").Dialog);
        Assert.Equal("AXSwitch", One("Dark mode").Role);
        Assert.Equal("1", One("Dark mode").Value);
        Assert.Equal("AXHeading", One("Big shop").Role);
        Assert.True(o.Elements.First(e => e is { Label: "Card", Role: not "AXStaticText" }).IsSecure);
        Assert.DoesNotContain(o.Elements, e => (e.Value ?? "").Contains("hunter2"));
        Assert.Contains(o.Elements, e => e is { Label: "Product 1", Role: "AXLink" });
        Assert.DoesNotContain(o.Elements, e => e.Label == "Product 599");
    }

    [Fact]
    public async Task ReadsAModalDialog()
    {
        using var w = new TestWindow();
        w.Ask("dialog");
        Thread.Sleep(500);
        using var engine = new PerceptionEngine(new AppSettings(), new ForegroundTracker());
        engine.WindowForTesting = Win.TopLevel(h => Win.Pid(h) == w.Pid && Win.Title(h) == "Delete file?").First();
        var o = await engine.ObserveAsync(false);
        output.WriteLine(ObservationFormatter.Format(o with { RunningApps = [] }));
        var delete = o.Elements.First(e => e.Label == "Delete");
        Assert.Equal(ElementLayer.Dialog, delete.Layer);
        Assert.Contains("report.docx", delete.Dialog);
    }

    [Fact]
    public async Task AHungAppDoesNotStallTheLook()
    {
        using var w = new TestWindow();
        using var engine = Engine(w);
        await engine.ObserveAsync(false);
        w.Ask("hang 4000");
        var o = await engine.ObserveAsync(false);
        output.WriteLine($"{o.CaptureMilliseconds} ms");
        Assert.True(o.CaptureMilliseconds < 1500);
        Assert.False(o.AccessibilityAvailable);
        w.Ask("log");
    }

    // The pictures stay in memory: only the colors of the test window are looked at.
    [Theory, InlineData(false, false), InlineData(true, false), InlineData(false, true)]
    public async Task CapturesTheWindowInTrueColors(bool still, bool fallback)
    {
        using var w = new TestWindow("color");
        if (!w.BringToFront()) { output.WriteLine("SKIPPED: the test window did not come to the front"); return; }
        using var capture = new ScreenCapture { OnlyFallback = fallback };
        using var engine = new PerceptionEngine(new AppSettings(), new ForegroundTracker(), capture) { WindowForTesting = w.Handle };
        byte[]? jpeg = null;
        for (int i = 0; i < 5; i++)
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            jpeg = still ? await engine.CaptureStillAsync(true, true) : (await engine.ObserveAsync(true)).ScreenshotJpeg;
            output.WriteLine($"{System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds:F0} ms, fallback {capture.LastUsedFallback}, {jpeg?.Length} bytes");
        }
        Assert.NotNull(jpeg);
        Assert.Equal(fallback, capture.LastUsedFallback);
        var bitmap = new FormatConvertedBitmap(BitmapFrame.Create(new MemoryStream(jpeg!)), System.Windows.Media.PixelFormats.Bgr24, null, 0);
        int[][] expected = [[255, 255, 255], [255, 0, 0], [0, 255, 0], [0, 0, 255], [128, 128, 128]];
        for (int i = 0; i < 5; i++)
        {
            var p = new byte[3];
            bitmap.CopyPixels(new((int)(bitmap.PixelWidth * (i + 0.5) / 5), bitmap.PixelHeight * 6 / 10, 1, 1), p, 3, 0);
            output.WriteLine($"{p[2]},{p[1]},{p[0]}");
            for (int c = 0; c < 3; c++) Assert.InRange(p[2 - c], expected[i][c] - 12, expected[i][c] + 12);
        }
    }
}
