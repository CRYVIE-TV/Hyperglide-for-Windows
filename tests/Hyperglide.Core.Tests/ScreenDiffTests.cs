namespace Hyperglide.Core.Tests;

public class ElementIDTrackerTests
{
    private readonly ElementIDTracker<string> tracker = new();
    private static UIElementInfo El(string label, double x, double y = 10, string role = "AXButton") => Element(0, label, role, new(x, y, 40, 20));
    private int[] Assign(UIElementInfo[] elements, string[]? identities = null, int pid = 1) => [.. tracker.Assign(elements, identities ?? [], pid).Select(e => e.Id)];

    [Fact]
    public void IdsAreKeptAndNeverReused()
    {
        Assert.Equal([1, 2, 3], Assign([El("A", 0), El("B", 50), El("C", 100)]));
        Assert.Equal(4, tracker.NextId);
        Assert.Equal([3, 1, 2], Assign([El("C", 100), El("A", 0), El("B", 50)]));
        Assert.Equal([1, 3, 4], Assign([El("A", 0), El("C", 100), El("D", 150)])); // D must not become #2.
        Assert.Equal([1, 5, 3, 4], Assign([El("A", 0), El("B", 50), El("C", 100), El("D", 150)]));
    }

    [Fact]
    public void TheSameNativeElementKeepsItsId()
    {
        Assign([El("Play", 0), El("Next", 50)], ["play", "next"]);
        Assert.Equal([1, 2], Assign([El("Pause", 0), El("Next", 50)], ["play", "next"]));
        Assert.Equal([3, 2], Assign([El("Pause", 0, role: "AXTextField"), El("Next", 50)], ["play", "next"])); // Another kind of element.
    }

    [Fact]
    public void ACustomComparerDecidesWhatTheSameElementIs()
    {
        var runtimeIds = new ElementIDTracker<string>(StringComparer.OrdinalIgnoreCase);
        runtimeIds.Assign([El("A", 0), El("Other", 90)], ["X", "Y"], 1);
        Assert.Equal(1, runtimeIds.Assign([El("B", 500), El("Other", 90)], ["x", "y"], 1)[0].Id);
    }

    [Fact]
    public void MovedAndSameLabelledElements()
    {
        Assign([El("Inbox", 0, 100), El("Sent", 0, 130)]);
        Assert.Equal([1, 2], Assign([El("Inbox", 0, 400), El("Sent", 0, 430)]));
        tracker.Reset();
        Assign([El("Reply", 0, 100), El("Reply", 0, 200)]);
        Assert.Equal([2, 3, 1], Assign([El("Reply", 0, 205), El("Reply", 0, 600), El("Reply", 0, 105)]));
    }

    [Fact]
    public void AnotherAppOrScreenStartsOver()
    {
        Assign([El("A", 0), El("B", 50), El("C", 100)]);
        Assert.Equal([1, 2], Assign([El("A", 0), El("X", 50)], pid: 2));
        Assert.Equal([1, 2], Assign([El("New", 0), El("Other", 50)], pid: 2));
    }

    [Fact]
    public void AssigningWithoutKeepingLeavesTheTrackerAlone()
    {
        Assign([El("A", 0)]);
        var preview = tracker.Assigning([El("A", 0), El("B", 50)], [], 1);
        Assert.Equal([1, 2], preview.Elements.Select(e => e.Id));
        Assert.Equal(2, tracker.NextId);
        Assert.Equal(3, preview.Tracker.NextId);
    }

    [Fact]
    public void IdsStayUniqueThroughManyChangingLooks()
    {
        var random = new Random(7);
        var labels = Enumerable.Range(0, 25).Select(i => $"L{i % 7}").ToList();
        for (int look = 0; look < 60; look++)
        {
            if (random.Next(2) == 0) labels.RemoveAt(0);
            labels.Add($"L{random.Next(9)}");
            var ids = Assign([.. labels.Select((l, i) => El(l, random.Next(3), i * 25))]);
            Assert.Equal(ids.Length, ids.Distinct().Count());
            Assert.All(ids, id => Assert.InRange(id, 1, tracker.NextId - 1));
        }
    }

    [Fact]
    public void MenuBarItemsAreMatchedApartFromTheWindow()
    {
        var menu = El("File", 0, role: "AXMenuBarItem") with { IsMenuBarItem = true };
        Assert.Equal([1, 2], Assign([menu, El("File", 0)]));
        Assert.Equal([2, 1], Assign([El("File", 0), menu]));
    }
}

public class ScreenListMemoryTests
{
    private readonly ScreenListMemory memory = new();
    private static UIElementInfo Button(int id, string? label = null) => Element(id, label ?? $"Button {id}", frame: new(20, id * 30, 80, 20));
    private static List<UIElementInfo> Buttons(int count = 30) => [.. Enumerable.Range(1, count).Select(i => Button(i))];
    private static ScreenObservation Obs(IReadOnlyList<UIElementInfo>? elements = null, string window = "Inbox", int pid = 7, Canvas? canvas = null, string[]? apps = null, string? appId = null) => new()
    {
        AppName = "Mail", AppId = appId, Pid = pid, WindowTitle = window, Canvas = canvas ?? Plain, Elements = elements ?? Buttons(), RunningApps = apps ?? ["Mail", "Edge"], Timestamp = DateTimeOffset.UnixEpoch,
    };
    private static Dictionary<int, string> FullLines(ScreenObservation o) => new ScreenParts(o).Section!.Lines.ToDictionary(l => l.Id, l => l.Text);
    private static readonly UIElementInfo Sheet = Element(41, "Delete", frame: new(500, 400, 80, 20)) with { Layer = ElementLayer.Dialog, Dialog = "Delete 3 items?" };

    [Fact]
    public void TheFirstScreenGoesOutInFullAndAnUnchangedOneSaysSo()
    {
        var first = memory.Render(Obs());
        Assert.Equal(FullScreenReason.NoBase, first.FullReason);
        Assert.Equal(ObservationFormatter.Format(Obs()), first.Text);
        var second = memory.Render(Obs(), ["clicked #3"]);
        Assert.True(second.IsChangeList);
        Assert.Contains("elements: same as the full list at", second.Text);
        Assert.DoesNotContain("#3 button", second.Text);
        Assert.DoesNotContain("running apps:", second.Text);
        Assert.Contains("results of your last commands:\n- clicked #3", second.Text);
        Assert.EndsWith("</screen>", second.Text);
        memory.Reset();
        Assert.Equal(FullScreenReason.NoBase, memory.Render(Obs()).FullReason);
    }

    [Fact]
    public void ChangesRebuildTheScreen()
    {
        memory.Render(Obs());
        var elements = Buttons();
        elements[4] = Button(5) with { Enabled = false };
        elements.RemoveAt(9);
        elements.Add(Element(31, "New", frame: new(20, 700, 80, 20)));
        var text = memory.Render(Obs(elements)).Text;
        Assert.Contains("changed:\n#5 button \"Button 5\" @60,160 (disabled)", text);
        Assert.Contains("added:\n#31 button \"New\" @60,710", text);
        Assert.Contains("removed: #10", text);
        Assert.DoesNotContain("#6 button", text);
        Assert.Equal(FullLines(Obs(elements)), ScreenListMemory.Apply(text, memory.Base!));
        // The next change list builds on the full list too, not on this one.
        elements[0] = Button(1, "First");
        text = memory.Render(Obs(elements)).Text;
        Assert.Contains("#5 button", text);
        Assert.Equal(FullLines(Obs(elements)), ScreenListMemory.Apply(text, memory.Base!));
        Assert.Equal(2, memory.Base!.ChangeListsSent);
    }

    [Fact]
    public void WhenTheFullListGoesOut()
    {
        memory.Render(Obs());
        Assert.Equal(FullScreenReason.OtherScreen, memory.Render(Obs(window: "Drafts")).FullReason);
        Assert.Equal(FullScreenReason.OtherScreen, memory.Render(Obs(window: "Drafts", pid: 8)).FullReason);
        Assert.Equal(FullScreenReason.OtherScreen, memory.Render(Obs(canvas: new(new(0, 0, 1280, 800), new(1024, 640)))).FullReason);
        memory.Render(Obs());
        Assert.Equal(FullScreenReason.Requested, memory.Render(Obs(), forceFull: true).FullReason);
        Assert.Equal(FullScreenReason.BaseNotVisible, memory.Render(Obs(), baseVisible: false).FullReason);
        for (int i = 0; i < ScreenListMemory.MaxChangeListsPerBase; i++) Assert.True(memory.Render(Obs()).IsChangeList);
        Assert.Equal(FullScreenReason.Refresh, memory.Render(Obs()).FullReason);
        var renamed = Buttons().Select(b => b.Id <= 20 ? b with { Label = $"Renamed {b.Id}" } : b).ToList();
        Assert.Equal(FullScreenReason.TooManyChanges, memory.Render(Obs(renamed)).FullReason);
        Assert.True(memory.Render(Obs(renamed)).IsChangeList);
        Assert.Equal(FullScreenReason.NoElementList, memory.Render(Obs() with { AccessibilityAvailable = false }).FullReason);
        Assert.Null(memory.Base);
        Assert.Equal(FullScreenReason.NoBase, memory.Render(Obs([])).FullReason);
        Assert.Null(memory.Base); // An empty list is nothing to build on.
    }

    [Fact]
    public void MenuDialogsAndRunningAppsAreRepeatedOnlyWhenTheyChange()
    {
        List<UIElementInfo> elements = [Element(40, "File", "AXMenuBarItem") with { IsMenuBarItem = true }, .. Buttons()];
        memory.Render(Obs(elements));
        var opened = memory.Render(Obs([elements[0] with { Label = "Plik" }, .. elements.Skip(1), Sheet], apps: ["Mail", "Edge", "Notes"])).Text;
        Assert.Contains("menu: #40 Plik", opened);
        Assert.Contains("open dialog: \"Delete 3 items?\"", opened);
        Assert.Contains("running apps: Mail, Edge, Notes", opened);
        Assert.DoesNotContain("no sheet, dialog", memory.Render(Obs(elements)).Text);
        Assert.Contains("menu: (none now)", memory.Render(Obs(elements[1..])).Text);
        memory.Reset();
        memory.Render(Obs([.. Buttons(), Sheet]));
        var closed = memory.Render(Obs()).Text;
        Assert.Contains("no sheet, dialog or popover is open now", closed);
        Assert.Contains("removed: #41", closed);
    }

    [Fact]
    public void AppNotesTruncationAndSize()
    {
        Assert.Contains("app notes:", memory.Render(Obs(appId: "outlook")).Text);
        Assert.DoesNotContain("app notes:", memory.Render(Obs(appId: "outlook")).Text);
        Assert.Contains("list truncated", memory.Render(Obs() with { Truncated = true }).Text);
        memory.Reset();
        var big = Buttons(120);
        int full = memory.Render(Obs(big)).Text.Length;
        big[3] = big[3] with { Value = "typed" };
        Assert.True(memory.Render(Obs(big)).Text.Length * 5 < full);
    }
}

public class WindowCropTests
{
    private static readonly Canvas Display = Canvas.FittingLongEdge(new(0, 0, 1512, 982), 1280);
    private static Canvas Crop(RectD window, Canvas? display = null) => Assert.NotNull(WindowCrop.CanvasFor(window, display ?? Display));

    [Fact]
    public void AWindowCanvasKeepsTheScaleAndMapsBackExactly()
    {
        var window = new RectD(301.3, 120.7, 800, 600);
        var cropped = Crop(window);
        Assert.Equal(CanvasRegion.FrontWindow, cropped.Region);
        Assert.Equal(Display.Scale, cropped.Scale, 9);
        Assert.Equal(Math.Round(cropped.Size.Width), cropped.Size.Width);
        Assert.True(cropped.DisplayFrame.Inset(-0.01, -0.01).Contains(window));
        var crop = WindowCrop.CropRect(cropped, Display);
        Assert.Equal(cropped.Size, crop.Size);
        foreach (var p in new PointD[] { new(0, 0), new(123.5, 77), new(cropped.Size.Width, cropped.Size.Height) })
        {
            PointD viaCrop = cropped.ToScreen(p), viaDisplay = Display.ToScreen(new PointD(p.X + crop.X, p.Y + crop.Y));
            Assert.Equal(viaDisplay.X, viaCrop.X, 6);
            Assert.Equal(viaDisplay.Y, viaCrop.Y, 6);
        }
    }

    [Fact]
    public void SecondDisplayAndClipping()
    {
        var second = Canvas.FittingLongEdge(new(1512, -200, 2560, 1440), 1280);
        var corner = Crop(new(1600, -100, 1000, 700), second).ToScreen(PointD.Zero);
        Assert.InRange(corner.X, 1599, 1600);
        Assert.InRange(corner.Y, -101, -99);
        var clipped = Crop(new(-300, 200, 900, 600));
        Assert.Equal(0, clipped.ToScreen(PointD.Zero).X, 6);
        Assert.True(clipped.Size.Width <= Math.Ceiling(600 * Display.Scale));
    }

    [Fact]
    public void NoCropWhenItWouldNotHelp()
    {
        Assert.Null(WindowCrop.CanvasFor(null, Display));
        foreach (var window in new RectD[] { new(0, 25, 1512, 957), new(100, 100, 200, 150), new(3000, 100, 800, 600) }) Assert.Null(WindowCrop.CanvasFor(window, Display));
        Assert.Null(WindowCrop.CanvasFor(new(100, 100, 600, 400), Crop(new(100, 100, 800, 600))));
    }

    [Fact]
    public void ElementsOutsideTheWindowKeepTheWholeDisplay()
    {
        var cropped = Crop(new(100, 100, 800, 600));
        UIElementInfo inside = Element(1, "OK", frame: new(120, 120, 40, 20)), menuBar = Element(2, "File", "AXMenuBarItem", new(40, 0, 30, 24)) with { IsMenuBarItem = true }, over = Element(3, "Copy", "AXMenuItem", new(880, 300, 120, 20));
        Assert.Equal(cropped, WindowCrop.Choose(Display, cropped, [inside, menuBar]));
        Assert.Equal(Display, WindowCrop.Choose(Display, cropped, [inside, over]));
        Assert.Equal(Display, WindowCrop.Choose(Display, null, [inside]));
        Assert.Contains("(the front window; 0,0 is its top-left corner)  cursor: ", ObservationFormatter.Format(new() { AppName = "Notes", Canvas = cropped }));
        Assert.Contains("canvas: 1280x831  cursor:", ObservationFormatter.Format(new() { AppName = "Notes", Canvas = Display }));
    }
}
