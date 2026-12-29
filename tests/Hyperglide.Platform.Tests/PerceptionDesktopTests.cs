using System.IO;
using System.Windows.Media.Imaging;
using Hyperglide.Core;
using Xunit.Abstractions;
namespace Hyperglide.Platform.Tests;

[Collection("Desktop"), Trait("Category", "Desktop")]
public sealed class PerceptionDesktopTests(ITestOutputHelper output)
{
    /// <summary>Windows goes on calling a tracker that nobody holds any more, and that ends the whole test run.</summary>
    private static readonly List<ForegroundTracker> Trackers = [];
    private static ForegroundTracker Tracker() { var t = new ForegroundTracker(); lock (Trackers) Trackers.Add(t); return t; }
    private static PerceptionEngine Engine(TestWindow w) => new(new AppSettings(), Tracker()) { WindowForTesting = w.Handle };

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
    public async Task ReadsTheTextsOfAWindowThatDrawsItself()
    {
        using var w = new TestWindow("drawn");
        w.Ask("place 120 120 760 640 top");
        Thread.Sleep(300);
        using var engine = Engine(w);
        var o = await engine.ObserveAsync(false);
        output.WriteLine($"{o.CaptureMilliseconds} ms\n" + ObservationFormatter.Format(o with { RunningApps = [] }));
        var settings = o.Elements.Single(e => e.Label == "Settings");
        Assert.True(settings.IsFromPicture);
        Assert.Equal(["Friends", "Library", "Settings", "Voice chat"], o.Elements.Where(e => e.Label is "Friends" or "Library" or "Settings" or "Voice chat").Select(e => e.Label).Order());
        Assert.True(AgentController.NeedsScreenshot(ScreenshotPolicy.Auto, false, o, 12));
        Assert.True(await engine.LooksSameAsync(settings.Frame));
        var empty = new RectD(o.Elements.Single(e => e.Label == "Library").Frame.X, settings.Frame.Y + 260, 100, 30);
        Assert.True(await engine.LooksSameAsync(empty));
        w.Ask("draw Buy now");
        Thread.Sleep(300);
        Assert.False(await engine.LooksSameAsync(empty));
        Assert.True(await engine.LooksSameAsync(settings.Frame));
        var after = await engine.ObserveAsync(false);
        Assert.NotEqual(o.PictureMark, after.PictureMark);
        Assert.Equal(settings.Id, after.Elements.Single(e => e.Label == "Settings").Id);
        Assert.NotNull(RiskGate.RiskyLabel(after.Elements.Single(e => e.Label == "Buy now")));
        // Without screenshots nothing is read from a picture either.
        using var off = new PerceptionEngine(new AppSettings { ScreenshotPolicy = ScreenshotPolicy.Never }, Tracker()) { WindowForTesting = w.Handle };
        Assert.DoesNotContain((await off.ObserveAsync(false)).Elements, e => e.IsFromPicture);
    }

    [Fact]
    public async Task ReadsAModalDialog()
    {
        using var w = new TestWindow();
        w.Ask("dialog");
        Thread.Sleep(500);
        using var engine = new PerceptionEngine(new AppSettings(), Tracker());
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
        using var engine = new PerceptionEngine(new AppSettings(), Tracker(), capture) { WindowForTesting = w.Handle };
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
