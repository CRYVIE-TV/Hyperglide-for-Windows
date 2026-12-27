using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace Hyperglide.Bar.Demo;

/// <summary>The overlay's drawings over an invented app window, and the icons. Rendered in memory.</summary>
internal static class OverlaySnapshots
{
    private static ResolvedAnnotation A(AnnotationKind kind, RectD? rect, string? label, string? hex = null, params PointD[] points) =>
        new(kind, rect, points.ToValueList(), label, hex is null ? null : (Color)ColorConverter.ConvertFromString(hex), null);

    public static void Run()
    {
        foreach (var scale in new[] { 1.0, 1.5 })
            foreach (bool presentation in new[] { false, true })
                foreach (bool dark in new[] { false, true })
                {
                    var screen = new MonitorArea(1, new(0, 0, 1000 * scale, 640 * scale), new(0, 0, 1000 * scale, 600 * scale), scale);
                    ResolvedAnnotation[] all =
                    [
                        A(AnnotationKind.Circle, R(80, 90, 90, 32), "Otwórz menu Plik"),
                        A(AnnotationKind.Box, R(320, 90, 130, 34), "Krok 2: Wybierz „Zapisz jako…”", "#2D9CFF"),
                        A(AnnotationKind.Highlight, R(80, 260, 260, 40), "Wpisz nazwę", "#FFC83D"),
                        A(AnnotationKind.Arrow, R(700, 330, 110, 34), "Na koniec kliknij Zapisz", "#35C46A"),
                        A(AnnotationKind.Note, R(520, 90, 110, 34), "Plik trafi do folderu Dokumenty.\nMożesz zmienić miejsce zapisu po lewej stronie okna."),
                        A(AnnotationKind.Path, null, "Ta część", "#FF5C8A", [.. Enumerable.Range(0, 40).Select(i => new PointD((90 + i * 6) * scale, (450 + 24 * Math.Sin(i / 4.0)) * scale))]),
                        A(AnnotationKind.Note, null, "Zapisywanie dokumentu"),
                    ];
                    RectD R(double x, double y, double w, double h) => new(x * scale, y * scale, w * scale, h * scale);
                    var settings = new AppSettings { PresentationMode = presentation };
                    var canvas = new StillCanvas(screen);
                    using var overlay = new Overlay(settings, new(settings), new StillClock(), canvas);
                    foreach (var a in all) overlay.ShowAnnotation(a);
                    Render($"overlay{(presentation ? "-presentation" : "")}{(dark ? "-dark" : "")}", scale, 1000, 640, d =>
                    {
                        App(d, dark);
                        d.PushTransform(new ScaleTransform(1 / scale, 1 / scale));
                        foreach (var plan in overlay.Plans) OverlayPainter.Paint(d, plan, presentation, dark);
                        d.Pop();
                        var (badge, _) = OverlayPainter.Badge();
                        d.PushTransform(new TranslateTransform(560, 470)); d.DrawDrawing(badge.Drawing); d.Pop();
                        d.PushTransform(new TranslateTransform(480, 450)); d.DrawDrawing(OverlayPainter.Ripple(0.35, false).Drawing); d.Pop();
                        if (!presentation)
                            foreach (var (edge, x, y, w, h) in new[] { (Dock.Top, 0.0, 0.0, 1000.0, 14.0), (Dock.Bottom, 0, 626, 1000, 14), (Dock.Left, 0, 0, 14, 640), (Dock.Right, 986, 0, 14, 640) })
                            { d.PushTransform(new TranslateTransform(x, y)); d.DrawDrawing(OverlayPainter.GlowEdge(edge, new(w, h)).Drawing); d.Pop(); }
                    });
                }
        Snapshots.Save("overlay-drawing-on", Visual(d =>
        {
            var screen = new MonitorArea(1, new(0, 0, 600, 200), new(0, 0, 600, 200), 1);
            var plans = new[] { A(AnnotationKind.Circle, new(60, 70, 90, 40), "Tutaj"), A(AnnotationKind.Arrow, new(420, 130, 90, 30), "Kliknij") };
            foreach (var a in plans) OverlayPainter.Paint(d, OverlayLayout.Plan(a, [screen], default)!, false, false, 0.13);
        }), new(600, 200));
        var chip = ChipWindow.Button(() => { });
        chip.Measure(new(22, 22)); chip.Arrange(new(0, 0, 22, 22)); chip.UpdateLayout();
        Snapshots.Save("overlay-chip", chip, new(22, 22));
        Icons();
        Menu();
    }

    private static void Icons()
    {
        foreach (int n in AppIcon.Sizes) Save($"icon-{n}", AppIcon.Image(n));
        Render("icons", 1, 900, 420, d =>
        {
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)), null, new(0, 0, 450, 420));
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C)), null, new(450, 0, 450, 420));
            for (int side = 0; side < 2; side++)
            {
                double x = 20 + side * 450;
                d.DrawImage(AppIcon.Image(256), new(x, 20, 256, 256));
                double y = 20;
                foreach (int n in new[] { 64, 48, 32, 24, 20, 16 }) { d.DrawImage(AppIcon.Image(n), new(x + 280, y, n, n)); y += n + 12; }
                double t = x;
                foreach (int n in new[] { 16, 20, 24, 32 })
                    foreach (bool busy in new[] { false, true }) { d.DrawImage(AppIcon.Tray(n, busy, side == 0), new(t, 310, n, n)); t += n + 12; }
            }
        });
        // Small icons enlarged pixel by pixel.
        Render("icons-zoomed", 1, 900, 300, d =>
        {
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C)), null, new(0, 0, 900, 150));
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)), null, new(0, 150, 900, 150));
            for (int row = 0; row < 2; row++)
            {
                double x = 10;
                foreach (var image in new[] { AppIcon.Tray(16, false, row == 1), AppIcon.Tray(16, true, row == 1), AppIcon.Tray(24, false, row == 1), AppIcon.Tray(24, true, row == 1), AppIcon.Tray(16, false, row == 1, true), AppIcon.Tray(24, false, row == 1, true), AppIcon.Tray(24, true, row == 1, true), AppIcon.Image(16), AppIcon.Image(24) })
                {
                    var g = new DrawingGroup();
                    RenderOptions.SetBitmapScalingMode(g, BitmapScalingMode.NearestNeighbor);
                    g.Children.Add(new ImageDrawing(image, new(x, 10 + row * 150, 130, 130)));
                    d.DrawDrawing(g);
                    x += 145;
                }
            }
        });
    }

    private static void Menu()
    {
        var settings = new AppSettings { Model = "sonnet", AiActivationState = AIActivationState.Activated };
        var panel = new CommandPanel(settings, new FakeCatalog(settings), new(settings), new(), new StillClock(), p => new OffscreenBarWindow(p));
        var menu = new BarView(panel).ModelMenu();
        // Without an open popup the items are measured in a plain panel with the same template.
        menu.Measure(new(420, 700)); menu.Arrange(new(menu.DesiredSize)); menu.UpdateLayout();
        Snapshots.Save("menu-models", menu, menu.DesiredSize);
    }

    /// <summary>An invented document window, so labels sit on something like a real app.</summary>
    private static void App(DrawingContext d, bool dark)
    {
        Brush G(byte v) => new SolidColorBrush(Color.FromRgb(v, v, v));
        d.DrawRectangle(G(dark ? (byte)32 : (byte)243), null, new(0, 0, 1000, 640));
        d.DrawRectangle(G(dark ? (byte)43 : (byte)255), null, new(40, 150, 920, 440));
        foreach (var (x, y, w, h) in new[] { (80, 90, 90, 32), (200, 90, 90, 32), (320, 90, 130, 34), (520, 90, 110, 34), (80, 260, 260, 40), (700, 330, 110, 34) })
            d.DrawRoundedRectangle(G(dark ? (byte)58 : (byte)228), null, new(x, y, w, h), 5, 5);
        for (int i = 0; i < 6; i++) d.DrawRectangle(G(dark ? (byte)70 : (byte)215), null, new(380, 200 + i * 26, 250 - i % 3 * 40, 8));
    }

    private static DrawingVisual Visual(Action<DrawingContext> draw) { var v = new DrawingVisual(); using (var d = v.RenderOpen()) draw(d); return v; }
    private static void Render(string name, double scale, double w, double h, Action<DrawingContext> draw) => Snapshots.SaveAt(name, Visual(draw), new(w, h), scale, false);
    private static void Save(string name, System.Windows.Media.Imaging.BitmapSource image) => Snapshots.Write(name, image);

    private sealed class StillCanvas(MonitorArea screen) : IOverlayCanvas
    {
        public IReadOnlyList<MonitorArea> Screens => [screen];
        public PointD Pointer => default;
        public event Action? ScreensChanged { add { } remove { } }
        public event Action<Guid>? RemoveClicked { add { } remove { } }
        public void Draw(Guid id, OverlayPlan plan, bool animated) { }
        public void Erase(Guid id, bool animated) { }
        public void SetPresentation(bool on) { }
        public void ShowChip(Guid id, PointD center, double scale) { }
        public void HideChip(bool animated) { }
        public bool ChipContains(PointD p) => false;
        public void MoveCursor(PointD to, double seconds, bool appear) { }
        public void HideCursor(double fadeSeconds) { }
        public void Ripple(PointD at) { }
        public void Glow(bool on, bool animated) { }
        public void Dispose() { }
    }
}
