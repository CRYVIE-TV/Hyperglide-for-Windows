using System.ComponentModel;
namespace Hyperglide.Bar;

/// <summary>What the overlay puts on the screen. The decisions are in Overlay; tests replace this.</summary>
internal interface IOverlayCanvas : IDisposable
{
    IReadOnlyList<MonitorArea> Screens { get; }
    PointD Pointer { get; }
    event Action? ScreensChanged;
    event Action<Guid>? RemoveClicked;
    void Draw(Guid id, OverlayPlan plan, bool animated);
    void Erase(Guid id, bool animated);
    /// <summary>Drawings made after this use the new style and capture rule; existing ones are drawn again by the caller.</summary>
    void SetPresentation(bool on);
    void ShowChip(Guid id, PointD center, double scale);
    void HideChip(bool animated);
    bool ChipContains(PointD p);
    void MoveCursor(PointD to, double seconds, bool appear);
    void HideCursor(double fadeSeconds);
    void Ripple(PointD at);
    void Glow(bool on, bool animated);
}

/// <summary>Drawings, the agent's cursor badge, click ripples and the working glow, above every app and click-through.
/// Drawings that mark the same target replace each other, labelled ones are numbered from the second on, and moving the
/// real pointer or 8 s after the task clears them, as the settings say.</summary>
public sealed class Overlay : IOverlayPresenting, IDisposable
{
    private const double ExpirySeconds = 8, CursorSeconds = 3, ChipDwell = 0.12, ChipLinger = 0.25, ChipPause = 0.6, DismissDistance = 6;
    private readonly AppSettings settings;
    private readonly StudioMode studio;
    private readonly IBarClock clock;
    private readonly IOverlayCanvas canvas;
    private readonly List<Guid> order = [];
    private readonly Dictionary<Guid, ResolvedAnnotation> annotations = [];
    private readonly Dictionary<Guid, OverlayPlan> plans = [];
    private PointD? anchor;
    private IDisposable? expiry, chipShow, chipHide, cursorHide;
    private Guid? hovered, chip;
    private double chipQuietUntil;
    private bool presenting, working, glowing, cursorShown, dismissOnMove;

    public Overlay(AppSettings settings, StudioMode studio) : this(settings, studio, SystemBarClock.Shared, new OverlayCanvas()) { }

    internal Overlay(AppSettings settings, StudioMode studio, IBarClock clock, IOverlayCanvas canvas)
    {
        (this.settings, this.studio, this.clock, this.canvas) = (settings, studio, clock, canvas);
        presenting = studio.IsActive;
        dismissOnMove = settings.DismissOnMouseMove;
        canvas.SetPresentation(presenting);
        canvas.ScreensChanged += Rebuild;
        canvas.RemoveClicked += RemoveAnnotation;
        studio.Changed += StudioChanged;
        settings.PropertyChanged += SettingChanged;
    }

    public bool HasAnnotations => order.Count > 0;
    /// <summary>Screenshots and recordings leave the overlay out, so the model never reads its own drawings, except in presentation mode.</summary>
    public bool ExcludedFromCapture => !presenting;
    internal IEnumerable<OverlayPlan> Plans => order.Where(plans.ContainsKey).Select(id => plans[id]);
    internal OverlayPlan? PlanOf(Guid id) => plans.GetValueOrDefault(id);
    internal bool ChipShown => chip is not null;
    internal bool IsGlowing => glowing;

    // ---- Drawings

    public Guid ShowAnnotation(ResolvedAnnotation incoming)
    {
        Guid? replaced = null;
        foreach (var o in order) if (annotations[o].MarksSameTarget(incoming)) replaced = o;
        var id = replaced ?? Guid.NewGuid();
        // The model's own words outlive a redraw that only has a fallback caption.
        if (replaced is not null && annotations[id] is { UsesFallbackLabel: false, Label: { } said } && (incoming.UsesFallbackLabel || incoming.Label is null))
            incoming = incoming with { Label = said, UsesFallbackLabel = false };
        var before = Steps();
        List<Guid> steps = incoming.IsStep && replaced is null ? [.. before, id] : before;
        if (MakePlan(incoming, id, steps) is not { } plan) return id;
        if (replaced is null) order.Add(id);
        else { HideChip(false); canvas.Erase(id, false); }
        annotations[id] = incoming;
        plans[id] = plan;
        if (dismissOnMove) anchor = canvas.Pointer;
        if (steps.Count == 2 && before.Count == 1) Redraw(); // The first one gets its number now.
        else canvas.Draw(id, plan, replaced is null);
        return id;
    }

    private List<Guid> Steps() => [.. order.Where(id => annotations[id].IsStep)];

    private OverlayPlan? MakePlan(ResolvedAnnotation a, Guid id, List<Guid> steps)
    {
        var occupied = order.Where(o => o != id && plans.ContainsKey(o)).Select(o => plans[o].Bounds).ToArray();
        int at = steps.IndexOf(id);
        return OverlayLayout.Plan(a, canvas.Screens, canvas.Pointer, presenting, occupied, steps.Count > 1 && at >= 0 ? at + 1 : null);
    }

    private void Redraw()
    {
        plans.Clear();
        var steps = Steps();
        foreach (var id in order)
        {
            canvas.Erase(id, false);
            if (MakePlan(annotations[id], id, steps) is not { } plan) continue;
            plans[id] = plan;
            canvas.Draw(id, plan, false);
        }
    }

    public void RemoveAnnotation(Guid id)
    {
        if (!annotations.Remove(id)) return;
        order.Remove(id);
        plans.Remove(id);
        HideChip(true);
        canvas.Erase(id, true);
        if (order.Count == 0) { anchor = null; Expire(false); }
        else Redraw();
    }

    public void ClearAnnotations()
    {
        Expire(false);
        foreach (var id in order) canvas.Erase(id, true);
        order.Clear(); annotations.Clear(); plans.Clear();
        anchor = null;
        HideChip(true);
    }

    public void TaskEnded() => Expire(!settings.KeepAnnotations);

    private void Expire(bool on)
    {
        expiry?.Dispose();
        expiry = on && order.Count > 0 ? clock.After(ExpirySeconds, ClearAnnotations) : null;
    }

    // ---- The real pointer

    public void AgentPointerMoved(PointD point) { if (dismissOnMove && order.Count > 0) anchor = point; }

    public void UserPointerMoved(PointD point)
    {
        if (order.Count == 0) return;
        if (!dismissOnMove) { Hover(point); return; }
        if (anchor is not { } from) { anchor = point; return; }
        if (point.DistanceTo(from) > DismissDistance * OverlayLayout.Nearest(canvas.Screens, point).Scale) ClearAnnotations();
    }

    private void Hover(PointD at)
    {
        if (presenting || clock.Now < chipQuietUntil) return;
        if (chip is not null && canvas.ChipContains(at)) { KeepChip(); return; }
        Guid? hit = null;
        foreach (var id in order) if (plans.TryGetValue(id, out var p) && OverlayLayout.Hit(p, at)) hit = id; // The newest is on top.
        if (hit is not { } target)
        {
            hovered = null;
            chipShow?.Dispose();
            if (chip is not null) chipHide ??= clock.After(ChipLinger, () => { chipHide = null; if (!canvas.ChipContains(canvas.Pointer)) HideChip(true); });
            return;
        }
        KeepChip();
        if (chip == target || hovered == target) return;
        hovered = target;
        chipShow?.Dispose();
        chipShow = clock.After(ChipDwell, () =>
        {
            if (presenting || dismissOnMove || hovered != target || clock.Now < chipQuietUntil || !plans.TryGetValue(target, out var plan)) return;
            chip = target;
            canvas.ShowChip(target, OverlayLayout.ChipCenter(plan, OverlayLayout.Nearest(canvas.Screens, plan.Bounds.Origin).Work), plan.Scale);
        });
    }

    private void KeepChip() { chipHide?.Dispose(); chipHide = null; }
    private void HideChip(bool animated)
    {
        chipShow?.Dispose();
        KeepChip();
        hovered = null;
        if (chip is null) return;
        chip = null;
        canvas.HideChip(animated);
    }

    // ---- The agent's pointer

    public void MoveAgentCursor(PointD point, TimeSpan duration)
    {
        double seconds = Math.Max(0, duration.TotalSeconds);
        // Before the pointer moves and clicks: the bar steps out of the way, and so does the remove button.
        AgentPointer.Announce(point, seconds);
        chipQuietUntil = clock.Now + seconds + ChipPause;
        HideChip(true);
        if (Look.ReduceMotion) seconds = 0;
        canvas.MoveCursor(point, seconds, !cursorShown);
        cursorShown = true;
        cursorHide?.Dispose();
        cursorHide = clock.After(seconds + CursorSeconds, () => { cursorShown = false; canvas.HideCursor(0.2); });
    }

    public void ShowClickRipple(PointD point) => canvas.Ripple(point);

    public void HideAgentCursor()
    {
        cursorHide?.Dispose();
        cursorShown = false;
        canvas.HideCursor(0);
    }

    // ---- Work, presentation, settings, screens

    public void SetWorking(bool on)
    {
        if (on) Expire(false); // A new task keeps what is drawn.
        working = on;
        SyncGlow(true);
    }

    private void SyncGlow(bool animated)
    {
        bool on = working && !presenting;
        if (on == glowing) return;
        glowing = on;
        canvas.Glow(on, animated);
    }

    private void StudioChanged()
    {
        if (presenting == studio.IsActive) return;
        presenting = studio.IsActive;
        if (presenting) HideChip(false);
        canvas.SetPresentation(presenting);
        Redraw();
        SyncGlow(!presenting);
    }

    private void SettingChanged(object? _, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.KeepAnnotations) && settings.KeepAnnotations) Expire(false);
        else if (e.PropertyName == nameof(AppSettings.DismissOnMouseMove) && dismissOnMove != settings.DismissOnMouseMove)
        {
            dismissOnMove = settings.DismissOnMouseMove;
            if (dismissOnMove) HideChip(true);
            anchor = dismissOnMove && order.Count > 0 ? canvas.Pointer : null;
        }
    }

    private void Rebuild()
    {
        HideChip(false);
        HideAgentCursor(); // It comes back with the next move; its old place means nothing on the new layout.
        Redraw();
        if (glowing) canvas.Glow(true, false);
    }

    public void Dispose()
    {
        studio.Changed -= StudioChanged;
        settings.PropertyChanged -= SettingChanged;
        foreach (var t in new[] { expiry, chipShow, chipHide, cursorHide }) t?.Dispose();
        canvas.Dispose();
    }
}
