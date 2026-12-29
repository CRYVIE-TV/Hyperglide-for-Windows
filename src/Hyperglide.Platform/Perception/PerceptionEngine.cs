using Hyperglide.Core;
namespace Hyperglide.Platform;

/// <summary>Observations of the front window: elements from UI Automation, and a screenshot when one is wanted. Used on the UI thread.</summary>
public sealed class PerceptionEngine : IPerceptionEngine, IDisposable
{
    private sealed record Identity(string Key);

    private readonly AppSettings settings;
    private readonly ForegroundTracker tracker;
    private readonly IScreenCapture capture;
    private readonly WindowReader reader = new();
    private Dictionary<int, ResolvedElement> resolved = [];
    private ElementIDTracker<Identity> ids = new();
    private int issued, published;
    private readonly PictureReader pictures = new();
    /// <summary>The window's picture that the last observation's texts were read from.</summary>
    private (Picture Picture, RectD Area)? seen;

    /// <summary>Tests read their own window, whatever is in front.</summary>
    internal nint? WindowForTesting { get; set; }

    public PerceptionEngine(AppSettings settings, ForegroundTracker tracker) : this(settings, tracker, new ScreenCapture()) { }
    internal PerceptionEngine(AppSettings settings, ForegroundTracker tracker, IScreenCapture capture)
    {
        (this.settings, this.tracker, this.capture) = (settings, tracker, capture);
        tracker.Activated += reader.Prepare;
    }

    public Canvas CurrentCanvas { get; private set; } = Canvas.Unknown;
    public ScreenObservation? LastObservation { get; private set; }
    public string? Wanted { get; set; }
    public ResolvedElement? Resolve(int elementId) => resolved.GetValueOrDefault(elementId);

    /// <summary>Opens the capture stream when screenshots are likely, so the first one is instant.</summary>
    public void NoteTaskStarted()
    {
        if (settings.ScreenshotPolicy != ScreenshotPolicy.Never && DisplayOf((HWND)Target) is { } d) capture.Warm(d);
    }
    public void StopCapture() => capture.Stop();

    public Task<ScreenObservation> ObserveAsync(bool includeScreenshot, bool wholeDisplay = false) =>
        ObserveAsync(includeScreenshot ? ScreenshotDecision.Always : ScreenshotDecision.Never, wholeDisplay);
    public Task<ScreenObservation> ObserveAsync(Func<ScreenObservation, bool> needsScreenshot, bool wholeDisplay = false) =>
        ObserveAsync(ScreenshotDecision.IfNeeded(needsScreenshot), wholeDisplay);

    public async Task<byte[]?> CaptureStillAsync(bool frontWindowOnly, bool png)
    {
        if (!frontWindowOnly) return Display.Pick(Display.All(), null, Win.Cursor) is { } here ? await capture.StillAsync(here, null, png) : null;
        var window = (HWND)Target;
        return window.IsNull || DisplayOf(window) is not { } display ? null : await capture.StillAsync(display, Win.Frame(window), png);
    }

    private nint Target => WindowForTesting ?? tracker.Target;
    private static Display? DisplayOf(HWND window) => Display.Pick(Display.All(), window.IsNull ? null : Win.Frame(window), Win.Cursor);

    public async Task<ScreenObservation?> GlanceAsync()
    {
        var window = (HWND)Target;
        int pid = (int)Win.AppPid(window);
        if (window.IsNull || !Elevation.CanControl((int)Win.Pid(window)) || !Elevation.CanControl(pid)) return null;
        var (app, displays) = (AppIdentity.Of(pid), Display.All());
        if (Display.Pick(displays, Win.Frame(window), Win.Cursor) is not { } display) return null;
        var reading = await reader.ReadAsync(window, display.Frame, displays.Aggregate(display.Frame, (all, d) => all.Union(d.Frame)), CancellationToken.None);
        return new()
        {
            AppName = app?.Name ?? "Unknown", AppId = app?.AppId, AppVersion = app?.Version, Pid = pid, WindowHandle = window, WindowTitle = Roles.Clean(Win.Title(window), 200) is { Length: > 0 } title ? title : null,
            Elements = [.. reading.Elements.Select(e => e.Info)], Truncated = reading.Truncated, Whole = reading.Whole, AccessibilityAvailable = reading.Available,
        };
    }

    private async Task<ScreenObservation> ObserveAsync(ScreenshotDecision decision, bool wholeDisplay)
    {
        long start = Stopwatch.GetTimestamp();
        int sequence = ++issued;
        var find = Wanted;
        var window = (HWND)Target;
        // Keys would land in our own window while the model looks at another one.
        if (WindowForTesting is null && !window.IsNull && tracker.OwnWindowInFront) PInvoke.SetForegroundWindow(window);

        int pid = (int)Win.AppPid(window);
        var app = AppIdentity.Of(pid);
        var frame = window.IsNull ? (RectD?)null : Win.Frame(window);
        var displays = Display.All();
        var display = Display.Pick(displays, frame, Win.Cursor);
        var displayFrame = display?.Frame ?? Canvas.Unknown.DisplayFrame;
        // The secure desktop shows nothing we may read, and neither does an elevated window.
        bool readable = !window.IsNull && Elevation.CanControl((int)Win.Pid(window)) && Elevation.CanControl(pid);

        var displayCanvas = Canvas.FittingLongEdge(displayFrame, settings.ScreenshotWidth);
        var windowCanvas = settings.CropScreenshotsToWindow && !wholeDisplay ? WindowCrop.CanvasFor(frame, displayCanvas) : null;
        var canvas = windowCanvas ?? displayCanvas;

        var observation = new ScreenObservation
        {
            AppName = app?.Name ?? (window.IsNull ? "Windows" : "Unknown"), AppId = app?.AppId, AppVersion = app?.Version, Pid = pid, WindowHandle = window, Canvas = canvas, Cursor = Win.Cursor,
            WindowTitle = Roles.Clean(Win.Title(window), 200) is { Length: > 0 } title ? title : null, RunningApps = RunningApps(app), AccessibilityAvailable = readable,
            ScreenRecordingAvailable = display is not null && !window.IsNull, Timestamp = DateTimeOffset.Now,
        };
        async Task<byte[]?> Shot(Canvas c)
        {
            if (settings.ScreenshotPolicy == ScreenshotPolicy.Never || display is null || window.IsNull) return null;
            var span = PerfTrace.Shared.Begin(PerfStage.PerceptionScreenshot);
            var jpeg = await capture.CaptureAsync(display, displayCanvas, c.Region == CanvasRegion.FrontWindow ? WindowCrop.CropRect(c, displayCanvas) : null);
            PerfTrace.Shared.End(span);
            return settings.ScreenshotPolicy == ScreenshotPolicy.Never ? null : jpeg;
        }

        bool alongside = decision.CaptureAlongsideWalk(!readable, observation.ScreenRecordingAvailable, () => observation);
        var early = alongside ? Shot(canvas) : Task.FromResult<byte[]?>(null);
        var reading = readable ? await reader.ReadAsync(window, displayFrame, displays.Aggregate(displayFrame, (all, d) => all.Union(d.Frame)), CancellationToken.None, find) : new([], false, false);
        var picture = await early;

        var infos = reading.Elements.Select(e => e.Info).ToList();
        var drawn = await ReadPictureAsync(observation with { Elements = infos, Whole = reading.Whole }, reading, display, frame);
        if (drawn is { } texts) infos.AddRange(texts.Texts);
        var chosen = WindowCrop.Choose(displayCanvas, windowCanvas, infos);
        if (chosen != canvas)
        {
            // Something listed lies outside the window, such as a menu over its edge: the whole display.
            canvas = chosen;
            if (picture is not null) picture = await Shot(canvas);
        }
        observation = observation with { Canvas = canvas, Elements = infos, ScreenshotJpeg = picture, Truncated = reading.Truncated, LeftOut = reading.LeftOut, Whole = drawn is null || reading.Whole is null ? reading.Whole : [.. reading.Whole, .. drawn.Value.Texts], PictureMark = drawn is null ? null : PictureReader.Mark(drawn.Value.Picture), Found = find is null ? null : new(find, reading.OutOfView), AccessibilityAvailable = readable && reading.Available };
        if (!alongside && decision.CaptureAfterWalk(observation, false)) observation = observation with { ScreenshotJpeg = await Shot(canvas) };

        // Ids come after the last await, so an overlapping look that published meanwhile is built on, not overwritten.
        var identities = infos.Select((_, i) => i < reading.Elements.Count && reading.Elements[i].Node.Key is { Length: > 0 } key ? new Identity(key) : null).ToList();
        var (stable, next) = ids.Assigning(infos, identities, pid);
        observation = observation with { Elements = stable, CaptureMilliseconds = (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds };
        if (sequence > published)
        {
            (published, ids, LastObservation, CurrentCanvas) = (sequence, next, observation, canvas);
            resolved = stable.Select((e, i) => new ResolvedElement(e, i < reading.Elements.Count ? reading.Elements[i].Node.Native : null, pid)).ToDictionary(e => e.Info.Id);
            seen = drawn is { } d ? (d.Picture, d.Area) : null;
        }
        return observation;
    }

    /// <summary>For a window that lists next to nothing of itself: the texts in its picture. Not when screenshots are off, and not where passwords or money are kept.</summary>
    private async Task<(Picture Picture, RectD Area, List<UIElementInfo> Texts)?> ReadPictureAsync(ScreenObservation screen, WindowReading reading, Display? display, RectD? frame)
    {
        if (settings.ScreenshotPolicy == ScreenshotPolicy.Never || display is null || frame is not { } window || !reading.Available || reading.Truncated) return null;
        if (screen.Elements.Count(e => !e.IsMenuBarItem && e.Subrole is not ("AXCloseButton" or "AXMinimizeButton" or "AXFullScreenButton" or "AXZoomButton")) >= FewestListed || InterfaceMemory.IsPrivate(screen)) return null;
        var shown = window.Intersection(display.Frame);
        var area = new RectD(Math.Ceiling(shown.X), Math.Ceiling(shown.Y), Math.Floor(shown.Width) - 1, Math.Floor(shown.Height) - 1);
        if (area.Width < 60 || area.Height < 40 || await capture.PictureAsync(display, area) is not { } picture || await pictures.ReadAsync(picture) is not { } lines) return null;
        var texts = new List<UIElementInfo>();
        // A short text as a whole says what its buttons are about, as in a dialog.
        lines = [.. lines.Where(l => IsOwn(new(area.X + l.Frame.X, area.Y + l.Frame.Y, l.Frame.Width, l.Frame.Height), screen))];
        var about = string.Join(' ', lines.Select(l => l.Text)) is { Length: <= ElementLayers.DialogTextLimit } all ? Roles.Clean(all) : null;
        foreach (var line in lines)
        {
            var place = new RectD(area.X + line.Frame.X, area.Y + line.Frame.Y, line.Frame.Width, line.Frame.Height);
            if (Roles.Clean(line.Text) is not { Length: > 1 } text || screen.Elements.Any(e => e.Frame.Area < area.Area / 4 && e.Frame.Contains(place.Center))) continue;
            texts.Add(new() { Id = 0, Role = "AXButton", Subrole = UIElementInfo.PictureText, Label = text, Frame = place, Dialog = about });
        }
        return (picture, area, texts);
    }
    private const int FewestListed = 5;

    /// <summary>A see-through window shows what is under it, and another one may lie over it: only what a click would give to this app is its own.</summary>
    private static bool IsOwn(RectD place, ScreenObservation screen)
    {
        var at = PInvoke.WindowFromPoint(new((int)place.MidX, (int)place.MidY));
        return !at.IsNull && (Win.Root(at) == (HWND)screen.WindowHandle || Win.AppPid(Win.Root(at)) == (uint)screen.Pid);
    }

    public async Task<bool?> LooksSameAsync(RectD place)
    {
        if (seen is not { } last) return null;
        var part = place.Intersection(last.Area);
        part = new(Math.Floor(part.X), Math.Floor(part.Y), Math.Floor(part.Width), Math.Floor(part.Height));
        if (part.Width < 4 || part.Height < 4 || Display.All().FirstOrDefault(d => d.Frame.Contains(part)) is not { } display) return null;
        var before = last.Picture.Crop((int)(part.X - last.Area.X), (int)(part.Y - last.Area.Y), (int)part.Width, (int)part.Height);
        return before is not null && await capture.PictureAsync(display, part) is { } now ? PictureReader.LooksSame(before, now) : null;
    }

    /// <summary>Apps with a window the user can switch to, the target first.</summary>
    private static List<string> RunningApps(AppIdentity? target)
    {
        var names = new List<string>();
        if (target is not null) names.Add(target.Name);
        foreach (var h in Win.TopLevel(Win.IsAppWindow))
            if (Win.AppPid(h) is var pid && pid != Win.OwnPid && AppIdentity.Of((int)pid) is { } app && !names.Contains(app.Name)) names.Add(app.Name);
        return names;
    }

    public void Dispose()
    {
        tracker.Activated -= reader.Prepare;
        (capture as IDisposable)?.Dispose();
        reader.Dispose();
    }
}
