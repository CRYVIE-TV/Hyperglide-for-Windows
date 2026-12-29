using System.Windows.Media;
using Hyperglide.Core;
namespace Hyperglide.Platform;

public sealed partial class ActionExecutor
{
    /// <summary>Where an action lands. Element is null for a point.</summary>
    private sealed record Resolved(PointD Point, ResolvedElement? Element) { public object? Native => Element?.NativeElement; }

    private static int? IdOf(Target? t) => (t as Target.Element)?.Id;

    /// <summary>For a click or `set`. A button that reads disabled gets a moment to turn enabled: the text just typed may enable it a frame later.</summary>
    private async Task<Resolved> ResolveEnabledAsync(Target target, CancellationToken cancel)
    {
        string? refusal = null;
        var resolved = await ElementCheck.UntilEnabledAsync(async () =>
        {
            try { return await ResolveAsync(target, true, cancel); }
            catch (DisabledException e) { refusal = e.Message; return null; }
        }, cancel: cancel);
        cancel.ThrowIfCancellationRequested();
        return resolved ?? throw new FailedException(refusal ?? "the target is disabled; look again");
    }

    private async Task<Resolved> ResolveAsync(Target target, bool requireEnabled, CancellationToken cancel)
    {
        if (target is Target.Point p)
        {
            var at = resolver.CurrentCanvas.ToScreen(p.Position);
            return access.Screens.Any(s => s.Contains(at)) ? new(at, null) : throw new FailedException($"{target.ShortDescription} is outside the screen");
        }
        int id = ((Target.Element)target).Id;
        if (resolver.Resolve(id) is not { } element || await FrameOfAsync(element, cancel) is not { } frame) throw new FailedException(Gone(id));
        var point = VisiblePoint(frame) ?? throw new FailedException($"#{id} is off screen; scroll it into view or look again");
        await VerifyElementAsync(element, id, point, requireEnabled, cancel);
        return new(point, element);
    }

    private static string Gone(int id) => $"#{id} is no longer on screen; look again";

    /// <summary>Refuses an element that is no longer what the model saw (another kind, or a "Cancel" that became "Delete": the risk gate judged the old label), is
    /// disabled, or is covered: the click would land on something else. Reads that fail are no refusals, except when a question depends on them.</summary>
    private async Task VerifyElementAsync(ResolvedElement element, int id, PointD point, bool requireEnabled, CancellationToken cancel)
    {
        if (element.NativeElement is not { } native) return;
        var info = element.Info;
        if (await Now(access.IdentityAsync(native), cancel) is { } live)
        {
            if (requireEnabled && ElementCheck.DisabledRefusal(live.Role ?? info.Role, live.Enabled, id, live.Label ?? info.Label) is { } refusal) throw new DisabledException(refusal);
            if (!string.IsNullOrEmpty(live.Role) && info.Role.Length > 0 && !ElementCheck.IsSameKind(info.Role, live.Role)) throw new FailedException($"#{id} changed since you looked (it is now a different kind of element); look again");
            if (live.Label is { } label && ElementCheck.LabelChangeMatters(info.Role, info.Label, label))
                throw new FailedException($"#{id} changed from “{info.Label.TruncatedForDisplay(30)}” to “{label.TruncatedForDisplay(30)}”; look again");
        }
        else if (settings.ConfirmEveryChange || RiskGate.RiskyLabel(info) is not null) throw Unverifiable;

        var over = await Now(access.CoverageAsync(point, native), cancel);
        switch (over.Kind)
        {
            case CoverageKind.App: throw new FailedException($"#{id} is covered by {over.Name}; look again");
            case CoverageKind.Window: throw new FailedException($"#{id} is covered by {(over.Name is { } title ? $"the window “{title.TruncatedForDisplay(30)}”" : "another window")}; look again");
            case CoverageKind.Dialog: throw new FailedException($"#{id} is behind an open dialog; use the dialog's buttons or close it, then look again");
        }
    }

    /// <summary>The live frame, or the observed one when it can't be read; null when the element is gone.</summary>
    private async Task<RectD?> FrameOfAsync(ResolvedElement element, CancellationToken cancel)
    {
        var frame = element.Info.Frame;
        if (element.NativeElement is { } native)
            switch (await Now(access.FrameAsync(native), cancel))
            {
                case { State: FrameState.Known } live: frame = live.Frame; break;
                case { State: FrameState.Gone }: return null;
            }
        return frame.Width > 0 && frame.Height > 0 ? frame : null;
    }

    /// <summary>The center if it is on a monitor, else the center of the largest visible part.</summary>
    private PointD? VisiblePoint(RectD frame)
    {
        var screens = access.Screens;
        if (screens.Any(s => s.Contains(frame.Center))) return frame.Center;
        var best = screens.Select(s => s.Intersection(frame)).Where(r => r.Width >= 1 && r.Height >= 1).OrderByDescending(r => r.Area).FirstOrDefault();
        return best.Area > 0 ? best.Center : null;
    }

    // ---- Descriptions

    /// <summary>“Send”, `button #12` (no label), `#12` (unknown) or `640,412`.</summary>
    private string Phrase(Target target)
    {
        if (target is not Target.Element { Id: var id } || resolver.Resolve(id)?.Info is not { } info) return target.ShortDescription;
        return info.Label.Trim() is { Length: > 0 } label ? $"“{label.TruncatedForDisplay(32)}”" : L10n.Format("executor.target.unnamed", ObservationFormatter.RoleName(info.Role, info.Subrole), id);
    }

    private static string ClickVerb(AgentAction.Click c) => L10n.Tr("executor.activity." + (c.Button switch
    {
        MouseButton.Right => "right_click", MouseButton.Middle => "middle_click",
        _ => c.Count switch { 2 => "double_click", >= 3 => "triple_click", _ => "click" },
    }));

    private static string ScrollDescription(int dx, int dy) => dy != 0 ? L10n.Format(dy > 0 ? "executor.activity.scroll_down" : "executor.activity.scroll_up", Math.Abs(dy))
        : L10n.Format(dx > 0 ? "executor.activity.scroll_right" : "executor.activity.scroll_left", Math.Abs(dx));

    // ---- Drawings

    private async Task<ResolvedAnnotation> ResolveAnnotationAsync(Annotation a, CancellationToken cancel)
    {
        var canvas = resolver.CurrentCanvas;
        RectD? rect = null;
        UIElementInfo? control = null;
        if (a.Rect is { } box) rect = canvas.ToScreen(new RectD(Math.Min(box.X, box.MaxX), Math.Min(box.Y, box.MaxY), Math.Abs(box.Width), Math.Abs(box.Height)));
        else if (a.Target is Target.Element { Id: var id })
        {
            if (resolver.Resolve(id) is not { } element || await FrameOfAsync(element, cancel) is not { } frame) throw new FailedException(Gone(id));
            (rect, control) = (frame, element.Info);
        }
        else if (a.Target is Target.Point p)
        {
            var at = canvas.ToScreen(p.Position);
            rect = new(at.X - PointRadius, at.Y - PointRadius, PointRadius * 2, PointRadius * 2);
        }
        var label = a.Label?.Trim();
        bool missing = string.IsNullOrEmpty(label);
        return new(a.Kind, rect, [.. (a.Points ?? []).Select(canvas.ToScreen)], missing ? Caption(a.Kind, control) : label, ColorOf(a.Color), control?.Id, missing);
    }

    /// <summary>Short control names only, never the contents of a field or a document.</summary>
    internal static string? Caption(AnnotationKind kind, UIElementInfo? control)
    {
        if (kind is AnnotationKind.Note or AnnotationKind.Path) return null;
        if (control is not null)
        {
            if (control.IsSecure || control.IsTextInput) return L10n.Tr("overlay.caption.text_field");
            var name = Roles.Clean(control.Label, 200);
            if (control.Role is "AXButton" or "AXPopUpButton" or "AXMenuItem" or "AXMenuBarItem" or "AXCheckBox" or "AXRadioButton" or "AXSwitch" or "AXSlider" or "AXTab"
                && name.Length is > 0 and <= 48 && !name.Contains('@') && !name.Contains("://")) return name;
        }
        return L10n.Tr(kind is AnnotationKind.Box or AnnotationKind.Highlight ? "overlay.caption.this_area" : "overlay.caption.here");
    }

    /// <summary>A color name, #RRGGBB or #RGB; null (the overlay's own color) for anything else.</summary>
    internal static Color? ColorOf(string? text)
    {
        var name = text?.Trim().ToLowerInvariant();
        uint? rgb = name switch
        {
            "red" => 0xFF3B30, "orange" => 0xFF9500, "yellow" => 0xFFCC00, "green" => 0x34C759, "blue" => 0x007AFF, "purple" => 0xAF52DE, "pink" => 0xFF2D55, "white" => 0xFFFFFF, "black" => 0,
            "gray" or "grey" => 0x8E8E93, "cyan" => 0x32ADE6, "teal" => 0x30B0C7, "indigo" => 0x5856D6, "brown" => 0xA2845E, "mint" => 0x00C7BE,
            ['#', _, _, _] => Hex(string.Concat(name.Skip(1).Select(c => $"{c}{c}"))), ['#', _, _, _, _, _, _] => Hex(name[1..]), _ => null,
        };
        return rgb is { } v ? Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v) : null;
        static uint? Hex(string s) => s.All(char.IsAsciiHexDigit) ? Convert.ToUInt32(s, 16) : null;
    }
}
