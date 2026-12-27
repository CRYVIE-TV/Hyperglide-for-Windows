using System.Windows.Media;
namespace Hyperglide.Bar.Tests;

internal sealed class TestCanvas : IOverlayCanvas
{
    public List<MonitorArea> Areas = [new(1, new(0, 0, 1200, 900), new(0, 0, 1200, 860), 1)];
    public readonly Dictionary<Guid, OverlayPlan> Drawn = [];
    public PointD At = new(600, 700);
    public (Guid Id, PointD Center)? Chip;
    public PointD? Cursor;
    public bool Glowing, Presentation;
    public int Ripples;
    public IReadOnlyList<MonitorArea> Screens => Areas;
    public PointD Pointer => At;
    public event Action? ScreensChanged;
    public event Action<Guid>? RemoveClicked;
    public void ChangeScreens() => ScreensChanged?.Invoke();
    public void ClickChip() => RemoveClicked?.Invoke(Chip!.Value.Id);
    public void Draw(Guid id, OverlayPlan plan, bool animated) => Drawn[id] = plan;
    public void Erase(Guid id, bool animated) => Drawn.Remove(id);
    public void SetPresentation(bool on) => Presentation = on;
    public void ShowChip(Guid id, PointD center, double scale) => Chip = (id, center);
    public void HideChip(bool animated) => Chip = null;
    public bool ChipContains(PointD p) => Chip is { } c && c.Center.DistanceTo(p) <= 11;
    public void MoveCursor(PointD to, double seconds, bool appear) => Cursor = to;
    public void HideCursor(double fade) => Cursor = null;
    public void Ripple(PointD at) => Ripples++;
    public void Glow(bool on, bool animated) => Glowing = on;
    public void Dispose() { }
}

public class OverlayTests : IDisposable
{
    private readonly AppSettings settings = new();
    private readonly StudioMode studio;
    private readonly ManualClock clock = new();
    private readonly TestCanvas canvas = new();
    private readonly Overlay overlay;
    public OverlayTests() { studio = new(settings); overlay = new(settings, studio, clock, canvas); }
    public void Dispose() { overlay.Dispose(); GC.SuppressFinalize(this); }

    private static ResolvedAnnotation Mark(AnnotationKind kind, RectD? rect, string? label, int? id = null, bool fallback = false) => new(kind, rect, ValueList<PointD>.Empty, label, null, id, fallback);
    private Guid Box(double x = 400, string? label = "Target") => overlay.ShowAnnotation(Mark(AnnotationKind.Box, new(x, 300, 80, 40), label));

    // ---- Dismissal

    [Fact]
    public void DrawingsExpireAfterTheTaskUnlessKeptOrAnotherStarts()
    {
        Box();
        overlay.TaskEnded();
        clock.Advance(7.9);
        Assert.True(overlay.HasAnnotations);
        clock.Advance(0.2);
        Assert.False(overlay.HasAnnotations);
        Assert.Empty(canvas.Drawn);
        Box();
        overlay.TaskEnded();
        overlay.SetWorking(true);
        clock.Advance(20);
        Assert.True(overlay.HasAnnotations);
        overlay.TaskEnded();
        settings.KeepAnnotations = true;
        clock.Advance(20);
        Assert.True(overlay.HasAnnotations);
        overlay.TaskEnded();
        clock.Advance(20);
        Assert.True(overlay.HasAnnotations);
    }

    [Fact]
    public void OnlyRealMovementPastSixPixelsDismisses()
    {
        Box();
        Box(700);
        foreach (var (dx, dy) in new[] { (2, 1), (-2, -1), (3, -2), (-3, 3), (4, 2) }) overlay.UserPointerMoved(new(600 + dx, 700 + dy));
        Assert.Equal(2, canvas.Drawn.Count);
        overlay.UserPointerMoved(new(612, 700));
        Assert.False(overlay.HasAnnotations);
        canvas.At = new(612, 700);
        Box();
        overlay.UserPointerMoved(new(615, 700));
        Assert.True(overlay.HasAnnotations);
        overlay.UserPointerMoved(new(632, 700));
        Assert.False(overlay.HasAnnotations);
    }

    [Fact]
    public void TheDistanceScalesWithTheMonitor()
    {
        canvas.Areas = [new(1, new(-2400, -500, 2400, 1800), new(-2400, -500, 2400, 1720), 2)];
        canvas.At = new(-1000, 100);
        Box(-2000);
        overlay.UserPointerMoved(new(-989, 100));
        Assert.True(overlay.HasAnnotations);
        overlay.UserPointerMoved(new(-987, 100));
        Assert.False(overlay.HasAnnotations);
    }

    [Fact]
    public void TheAgentsMovesOnlyMoveTheOrigin()
    {
        Box();
        overlay.AgentPointerMoved(new(100, 100));
        overlay.UserPointerMoved(new(102, 98));
        Assert.True(overlay.HasAnnotations);
        overlay.UserPointerMoved(new(115, 100));
        Assert.False(overlay.HasAnnotations);
    }

    [Fact]
    public void WithoutDismissalTheRemoveButtonAppearsAfterADwell()
    {
        settings.DismissOnMouseMove = false;
        var id = Box();
        overlay.UserPointerMoved(new(100, 100));
        overlay.UserPointerMoved(new(440, 320));
        Assert.Null(canvas.Chip);
        clock.Advance(0.13);
        Assert.Equal(id, canvas.Chip?.Id);
        canvas.At = new(100, 700);
        overlay.UserPointerMoved(canvas.At);
        clock.Advance(0.2);
        Assert.NotNull(canvas.Chip);
        clock.Advance(0.1);
        Assert.Null(canvas.Chip);
        overlay.UserPointerMoved(new(440, 320));
        clock.Advance(0.13);
        canvas.ClickChip();
        Assert.False(overlay.HasAnnotations);
        Assert.Null(canvas.Chip);
    }

    [Fact]
    public void TheRemoveButtonStaysAwayFromTheAgentAndFromPresentations()
    {
        settings.DismissOnMouseMove = false;
        Box();
        overlay.UserPointerMoved(new(440, 320));
        clock.Advance(0.13);
        overlay.MoveAgentCursor(new(440, 320), TimeSpan.FromMilliseconds(100));
        Assert.Null(canvas.Chip);
        overlay.UserPointerMoved(new(441, 320));
        clock.Advance(0.3);
        Assert.Null(canvas.Chip);
        clock.Advance(0.5);
        overlay.UserPointerMoved(new(440, 320));
        clock.Advance(0.13);
        Assert.NotNull(canvas.Chip);
        studio.IsManual = true;
        Assert.Null(canvas.Chip);
        overlay.UserPointerMoved(new(440, 320));
        clock.Advance(1);
        Assert.Null(canvas.Chip);
        Assert.True(overlay.HasAnnotations);
    }

    [Fact]
    public void TogglingDismissalInFlightReanchors()
    {
        settings.DismissOnMouseMove = false;
        Box();
        overlay.UserPointerMoved(new(100, 100));
        canvas.At = new(100, 100);
        settings.DismissOnMouseMove = true;
        overlay.UserPointerMoved(new(102, 98));
        Assert.True(overlay.HasAnnotations);
        overlay.UserPointerMoved(new(120, 100));
        Assert.False(overlay.HasAnnotations);
    }

    // ---- Agent pointer, glow, presentation

    [Fact]
    public void TheBadgeHidesAfterThreeSecondsAndAnnouncesItsTarget()
    {
        PointD? announced = null;
        void Heard(PointD p, double s) => announced = p;
        AgentPointer.WillMove += Heard;
        overlay.MoveAgentCursor(new(50, 60), TimeSpan.Zero);
        AgentPointer.WillMove -= Heard;
        Assert.Equal(new PointD(50, 60), announced);
        Assert.Equal(new PointD(50, 60), canvas.Cursor);
        clock.Advance(3.1);
        Assert.Null(canvas.Cursor);
        overlay.ShowClickRipple(new(5, 5));
        Assert.Equal(1, canvas.Ripples);
    }

    [Fact]
    public void PresentationHidesTheGlowAndMakesDrawingsCapturable()
    {
        overlay.SetWorking(true);
        Assert.True(canvas.Glowing);
        Assert.True(overlay.ExcludedFromCapture);
        studio.IsRecording = true;
        Assert.False(canvas.Glowing);
        Assert.True(canvas.Presentation);
        Assert.False(overlay.ExcludedFromCapture);
        studio.IsRecording = false;
        Assert.True(canvas.Glowing);
        overlay.SetWorking(false);
        Assert.False(canvas.Glowing);
    }

    // ---- Layout

    [Fact]
    public void ARedrawOfTheSameTargetKeepsTheModelsWords()
    {
        var target = new RectD(300, 240, 120, 44);
        var id = overlay.ShowAnnotation(Mark(AnnotationKind.Circle, target, "Wyślij teraz", 8, true));
        Assert.Equal(id, overlay.ShowAnnotation(Mark(AnnotationKind.Arrow, target, "Tutaj wyślesz projekt", 8)));
        Assert.Equal(id, overlay.ShowAnnotation(Mark(AnnotationKind.Highlight, target with { X = 302 }, "Ten obszar", null, true)));
        Assert.Equal("Tutaj wyślesz projekt", overlay.PlanOf(id)!.Label!.Text);
        Assert.Equal(AnnotationKind.Highlight, overlay.PlanOf(id)!.Kind);
        overlay.ShowAnnotation(Mark(AnnotationKind.Box, target, "Sprawdź", 8));
        Assert.Equal("Sprawdź", Assert.Single(canvas.Drawn).Value.Label!.Text);
    }

    [Fact]
    public void NeighborLabelsStaySeparate()
    {
        var a = new RectD(320, 235, 42, 36);
        var left = overlay.ShowAnnotation(Mark(AnnotationKind.Circle, a, "Ustawienia dźwięku"));
        var right = overlay.ShowAnnotation(Mark(AnnotationKind.Box, a with { X = 370 }, "Wybierz głos"));
        foreach (bool on in new[] { false, true })
        {
            studio.IsManual = on;
            canvas.ChangeScreens();
            Assert.Equal(2, canvas.Drawn.Count);
            Assert.False(overlay.PlanOf(left)!.Label!.Frame.Intersects(overlay.PlanOf(right)!.Label!.Frame));
        }
    }

    [Fact]
    public void StepNumbersFollowTheOrderOfTargets()
    {
        Guid Add(double x, string label, AnnotationKind kind = AnnotationKind.Box) => overlay.ShowAnnotation(Mark(kind, new(x, 200, 70, 24), label));
        var first = Add(410, "Model");
        var note = Add(100, "Opis", AnnotationKind.Note);
        Assert.Null(overlay.PlanOf(first)!.Step);
        var second = Add(290, "Krok 2: Poziom", AnnotationKind.Highlight);
        var third = Add(540, "3. Wyślij", AnnotationKind.Arrow);
        Assert.Equal([1, 2, 3], overlay.Plans.Select(p => p.Step).OfType<int>());
        Assert.Null(overlay.PlanOf(note)!.Step);
        Assert.Equal(("Poziom", "Wyślij"), (overlay.PlanOf(second)!.Label!.Text, overlay.PlanOf(third)!.Label!.Text));
        Assert.Equal(second, Add(290, "Wysoki", AnnotationKind.Circle));
        Assert.Equal(2, overlay.PlanOf(second)!.Step);
        overlay.RemoveAnnotation(second);
        Assert.Equal(2, overlay.PlanOf(third)!.Step);
        overlay.RemoveAnnotation(third);
        Assert.Null(overlay.PlanOf(first)!.Step);
    }

    [Fact]
    public void LabelsStayOnTheirMonitorAtItsScale()
    {
        MonitorArea[] two = [new(1, new(0, 0, 1920, 1080), new(0, 0, 1920, 1032), 1), new(2, new(-2880, -400, 2880, 1800), new(-2880, -400, 2880, 1728), 1.5)];
        foreach (var kind in Enum.GetValues<AnnotationKind>())
            foreach (var corner in new RectD[] { new(-2880, -400, 60, 30), new(-61, -400, 60, 30), new(-2880, 1290, 60, 30), new(-61, 1290, 60, 30) })
            {
                var plan = OverlayLayout.Plan(new(kind, corner, ValueList.Create([corner.Origin, corner.Center]), "Bardzo długa etykieta przy krawędzi", null, null), two, default)!;
                Assert.Equal(1.5, plan.Scale);
                foreach (var p in plan.Parts.Where(p => p is PlanPart.Pill or PlanPart.Bubble)) Assert.True(two[1].Work.Contains(p.Bounds), $"{kind} {corner} {p.Bounds}");
            }
        Assert.Equal(1, OverlayLayout.Nearest(two, new(0, 0)).Handle);
        Assert.Equal(2, OverlayLayout.Nearest(two, new(-1, 0)).Handle);
        Assert.Equal(1, OverlayLayout.Nearest(two, new(5000, 5000)).Handle);
    }

    [Fact]
    public void NothingToAnchorToDrawsNothing()
    {
        Assert.Null(OverlayLayout.Plan(Mark(AnnotationKind.Circle, null, "x"), canvas.Areas, default));
        Assert.Null(OverlayLayout.Plan(Mark(AnnotationKind.Note, new(1, 1, 5, 5), " "), canvas.Areas, default));
        overlay.ShowAnnotation(Mark(AnnotationKind.Circle, null, "x"));
        Assert.False(overlay.HasAnnotations);
    }

    [Fact]
    public void PresentationArrowsClearTheirLabels()
    {
        foreach (bool on in new[] { false, true })
        {
            var plan = OverlayLayout.Plan(Mark(AnnotationKind.Arrow, new(600, 500, 80, 30), "Kliknij"), canvas.Areas, default, on)!;
            var stroke = plan.Parts.OfType<PlanPart.Stroke>().Single();
            Assert.False(OverlayLayout.FromRect(stroke.Path.Bounds).Intersects(plan.Label!.Frame));
            Assert.Equal(on ? 3.5 : 2.6, stroke.Width);
        }
    }

    [Fact]
    public void HitTesting()
    {
        static OverlayPlan P(AnnotationKind k, params PlanPart[] parts) => new(k, null, parts, Brand.Accent, new(0, 0, 100, 100), 1);
        var note = P(AnnotationKind.Note, new PlanPart.Bubble("Hi", new(100, 100, 200, 60)));
        Assert.True(OverlayLayout.Hit(note, new(150, 130)));
        Assert.False(OverlayLayout.Hit(note, new(99, 130)));
        var circle = P(AnnotationKind.Circle, new PlanPart.Stroke(new EllipseGeometry(new(100, 100, 100, 40)), 3, true));
        Assert.True(OverlayLayout.Hit(circle, new(94, 96)));
        Assert.False(OverlayLayout.Hit(circle, new(90, 120)));
        var arrow = P(AnnotationKind.Arrow, new PlanPart.Stroke(new LineGeometry(new(0, 0), new(100, 100)), 3, true));
        Assert.True(OverlayLayout.Hit(arrow, new(50, 52)));
        Assert.False(OverlayLayout.Hit(arrow, new(90, 10)));
    }

    [Fact]
    public void TheRemoveButtonStaysOnScreen()
    {
        var work = new RectD(0, 25, 1440, 850);
        static OverlayPlan At(double x, double y) => new(AnnotationKind.Note, null, [], Brand.Accent, new(x, y, 100, 50), 1);
        Assert.Equal(new PointD(202, 302), OverlayLayout.ChipCenter(At(200, 300), work));
        Assert.Equal(new PointD(15, 40), OverlayLayout.ChipCenter(At(-20, 0), work));
    }

    [Fact]
    public void TextOnColorsIsLegibleAndLinesDrawOnFully()
    {
        Assert.Equal(Colors.White, OverlayLayout.Legible(Color.FromRgb(20, 40, 120)));
        Assert.NotEqual(Colors.White, OverlayLayout.Legible(Color.FromRgb(255, 200, 60)));
        Assert.NotEqual(Colors.White, OverlayLayout.Legible(Brand.Accent));
        // Every stroke, open ones included, must have something to show halfway.
        foreach (var kind in new[] { AnnotationKind.Circle, AnnotationKind.Arrow, AnnotationKind.Path })
        {
            var a = new ResolvedAnnotation(kind, new(600, 500, 80, 30), ValueList.Create<PointD>([new(1, 1), new(200, 90)]), null, null, null);
            var path = OverlayLayout.Plan(a, canvas.Areas, default)!.Parts.OfType<PlanPart.Stroke>().Single().Path;
            Assert.False(OverlayPainter.Trim(path, 0.5).IsEmpty());
            Assert.False(OverlayPainter.Trim(path, 0.5).Bounds.IsEmpty);
            Assert.Same(path, OverlayPainter.Trim(path, 1));
        }
    }
}

public class TrayTests : IDisposable
{
    private readonly AppSettings settings = new();
    private readonly List<string> log = [];
    private bool canStop, talking;
    public TrayTests() => L10n.SetSelection(InterfaceLanguage.Polish);
    public void Dispose() { L10n.SetSelection(InterfaceLanguage.System); GC.SuppressFinalize(this); }
    private TrayActions Actions()
    {
        Action Log(string s) => () => log.Add(s);
        return new(Log("bar"), Log("stop"), Log("talk"), Log("new"), Log("shelf"), Log("settings"), Log("setup"), Log("quit"), () => canStop, () => talking);
    }

    [Fact]
    public void TheMenuHasEverythingAndRunsIt()
    {
        var bar = new BarPreferences();
        var studio = new StudioMode(settings, bar);
        bool login = false;
        List<TrayItem> Build(bool busy = false) => TrayMenu.Build(Actions(), settings, studio, bar, new(() => log.Add("clear"), () => login, v => login = v, () => log.Add("licenses")), busy);
        var menu = Build();
        Assert.Equal(["Otwórz Hyperglide", "Rozpocznij rozmowę", "Półka Hyperglide", "Zatrzymaj zadanie", "Nowy wątek", "Reaguj na słowo „Jarvis”", "Wycisz mikrofon Jarvisa", null, "Tryb prezentacji", "Dźwięki push-to-talk", "Wyczyść adnotacje", null,
            "Wygląd paska", "Uruchamiaj z systemem Windows", "Ustawienia…", "Konfiguracja i uprawnienia…", "Licencje", null, "Zakończ Hyperglide"], menu.Select(i => i.Title?.Split('\t')[0]));
        Assert.EndsWith("\t" + settings.HotKey(ShortcutRole.Glide)!.DisplayName, menu[0].Title);
        TrayItem Find(string title, bool busy = false) => Build(busy).SelectMany(i => i.Items ?? [i]).First(i => i.Title?.StartsWith(title) == true);
        Assert.False(Find("Zatrzymaj").Enabled);
        Assert.True(Find("Zatrzymaj", true).Enabled);
        Assert.False(Find("Nowy wątek", true).Enabled);
        canStop = talking = true;
        Assert.True(Find("Zatrzymaj").Enabled);
        Find("Zakończ rozmowę").Run!();
        Find("Reaguj").Run!();
        Assert.True(settings.WakeWord && Find("Reaguj").Checked);
        Find("Wycisz").Run!();
        Assert.True(settings.MicrophoneMuted && Find("Wycisz").Checked && Find("Wycisz").Title!.EndsWith("\tCtrl+Alt+J"));
        Find("Wycisz").Run!();
        Assert.False(settings.MicrophoneMuted);
        Find("Tryb prezentacji").Run!();
        Assert.True(settings.PresentationMode && Find("Tryb prezentacji").Checked);
        Find("Klasyczny").Run!();
        Assert.True(!bar.HybridBar && Find("Klasyczny").Checked && !Find("Hybrydowy").Checked);
        Find("Uruchamiaj").Run!();
        Assert.True(login && Find("Uruchamiaj").Checked);
        Assert.Equal(["talk"], log);
    }

    [Fact]
    public void OptionalEntriesAreLeftOut()
    {
        var menu = TrayMenu.Build(Actions(), settings, null, null, new(), false);
        Assert.Equal(12, menu.Count);
        Assert.DoesNotContain(menu.Zip(menu.Skip(1)), p => p.First.Title is null && p.Second.Title is null);
    }

    [Fact]
    public void TextFitsTheShellsBuffers()
    {
        Assert.Equal("a b", TrayMenu.Fit("a\r\nb", 63));
        var cut = TrayMenu.Fit(string.Concat(Enumerable.Repeat("🙂", 100)), 64);
        Assert.True(cut.Length <= 64 && cut.EndsWith('…') && !char.IsHighSurrogate(cut[^2]));
        Assert.Equal("Hyperglide pracuje", TrayMenu.Tip(true, true));
        Assert.Equal("Hyperglide pracuje · Mikrofon wyciszony", TrayMenu.Tip(true, true, true));
    }

    [Fact]
    public void TheIconFileHasEverySize()
    {
        Ui.Run(() =>
        {
            var path = Path.Combine(Path.GetTempPath(), $"hyperglide-{Guid.NewGuid():N}.ico");
            try
            {
                AppIcon.Write(path);
                using var file = File.OpenRead(path);
                var frames = System.Windows.Media.Imaging.BitmapDecoder.Create(file, default, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames;
                Assert.Equal(AppIcon.Sizes, frames.Select(f => f.PixelWidth).Order());
                Assert.NotEqual(Pixels(AppIcon.Tray(16, false, false)), Pixels(AppIcon.Tray(16, false, true)));
                Assert.NotEqual(Pixels(AppIcon.Tray(16, false, false)), Pixels(AppIcon.Tray(16, true, false)));
                Assert.NotEqual(Pixels(AppIcon.Tray(16, true, false)), Pixels(AppIcon.Tray(16, true, false, true)));
            }
            finally { File.Delete(path); }
        });
        static byte[] Pixels(System.Windows.Media.Imaging.BitmapSource b) { var p = new byte[b.PixelWidth * b.PixelHeight * 4]; b.CopyPixels(p, b.PixelWidth * 4, 0); return p; }
    }
}
