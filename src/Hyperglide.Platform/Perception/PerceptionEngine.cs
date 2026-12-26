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

    private async Task<ScreenObservation> ObserveAsync(ScreenshotDecision decision, bool wholeDisplay)
    {
        long start = Stopwatch.GetTimestamp();
        int sequence = ++issued;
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
        var reading = readable ? await reader.ReadAsync(window, displayFrame, displays.Aggregate(displayFrame, (all, d) => all.Union(d.Frame)), CancellationToken.None) : new([], false, false);
        var picture = await early;

        var infos = reading.Elements.Select(e => e.Info).ToList();
        var chosen = WindowCrop.Choose(displayCanvas, windowCanvas, infos);
        if (chosen != canvas)
        {
            // Something listed lies outside the window, such as a menu over its edge: the whole display.
            canvas = chosen;
            if (picture is not null) picture = await Shot(canvas);
        }
        observation = observation with { Canvas = canvas, Elements = infos, ScreenshotJpeg = picture, Truncated = reading.Truncated, AccessibilityAvailable = readable && reading.Available };
        if (!alongside && decision.CaptureAfterWalk(observation, false)) observation = observation with { ScreenshotJpeg = await Shot(canvas) };

        // Ids come after the last await, so an overlapping look that published meanwhile is built on, not overwritten.
        var identities = reading.Elements.Select(e => e.Node.Key.Length > 0 ? new Identity(e.Node.Key) : null).ToList();
        var (stable, next) = ids.Assigning(infos, identities, pid);
        observation = observation with { Elements = stable, CaptureMilliseconds = (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds };
        if (sequence > published)
        {
            (published, ids, LastObservation, CurrentCanvas) = (sequence, next, observation, canvas);
            resolved = stable.Zip(reading.Elements).ToDictionary(p => p.First.Id, p => new ResolvedElement(p.First, p.Second.Node.Native, pid));
        }
        return observation;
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
