namespace Hyperglide.Core;

/// <summary>Renders an observation as the compact text block the model reads.</summary>
public static class ObservationFormatter
{
    /// <summary>Short role names keep the element list small.</summary>
    public static string RoleName(string role, string? subrole = null) => subrole switch
    {
        "AXSearchField" => "search",
        "AXSecureTextField" => "password",
        UIElementInfo.PictureText => "picture-text",
        "AXTabButton" => "tab",
        "AXCloseButton" => "close-button",
        "AXMinimizeButton" => "minimize-button",
        "AXFullScreenButton" or "AXZoomButton" => "maximize-button",
        _ => role switch
        {
            "AXTextField" => "field", "AXSecureTextField" => "password", "AXRadioButton" => "radio", "AXPopUpButton" => "popup",
            "AXMenuBarItem" => "menu", "AXStaticText" => "text", "AXIncrementor" or "AXStepper" => "stepper", "AXOutlineRow" => "row",
            "AXDisclosureTriangle" => "disclosure", "AXTabGroup" => "tabs", "AXColorWell" => "color", "AXDateField" => "date",
            "AXScrollArea" => "scroll", "AXWebArea" => "webpage",
            // button, textarea, checkbox, combobox, menubutton, link, menuitem, heading, image, slider, cell, row, tab, …
            _ => Clean((role.Begins("AX") ? role[2..] : role).ToLowerInvariant(), 40),
        },
    };

    /// <summary>One element line, e.g. `#7 field "Search" ="cats" @640,52 520x28 (focused)`. showLayer adds ` (in dialog)` and the
    /// like (left out when nothing is behind the layer, and for menu items in a menu).</summary>
    public static string Line(UIElementInfo e, Canvas canvas, bool showLayer = true)
    {
        var s = new StringBuilder($"#{e.Id} {RoleName(e.Role, e.Subrole)}");
        var label = Clean(e.Label, 70);
        if (label.Length > 0) s.Append($" \"{label}\"");
        if (e.Value is { } value && !e.IsSecure)
        {
            var v = Clean(value, 90);
            if (e.Role is "AXCheckBox" or "AXRadioButton" or "AXSwitch") s.Append(v == "1" ? " (on)" : v == "0" ? " (off)" : "");
            else if (v.Length > 0 && v != label) s.Append($" =\"{v}\"");
        }
        var c = canvas.ToCanvas(e.Frame);
        s.Append($" @{TextTools.R(c.MidX)},{TextTools.R(c.MidY)}");
        if (e.IsTextInput || c.Width >= 160 || c.Height >= 80) s.Append($" {TextTools.R(c.Width)}x{TextTools.R(c.Height)}");
        if (e.Focused) s.Append(" (focused)");
        if (e.Selected) s.Append(" (selected)");
        if (!e.Enabled) s.Append(" (disabled)");
        if (showLayer && e.Layer is { } layer && !(layer == ElementLayer.Menu && e.Role == "AXMenuItem")) s.Append($" (in {LayerName(layer)})");
        return s.ToString();
    }

    private static string LayerName(ElementLayer layer) => layer.ToString().ToLowerInvariant();

    /// <summary>Longest dialog text in the screen header.</summary>
    internal const int LayerHeaderLimit = 120;

    /// <summary>`open dialog: "Delete 3 items? This cannot be undone."` for each distinct sheet, dialog or popover with text (at
    /// most two), so the model reads what the layer asks before its buttons.</summary>
    internal static List<string> LayerHeaders(IEnumerable<UIElementInfo> elements)
    {
        var lines = new List<string>();
        var seen = new HashSet<string>();
        foreach (var e in elements)
        {
            if (e.Layer is not { } layer || layer == ElementLayer.Menu || e.Dialog is not { } text || !seen.Add(text)) continue;
            lines.Add($"open {LayerName(layer)}: \"{Clean(text, LayerHeaderLimit)}\"");
            if (lines.Count == 2) break;
        }
        return lines;
    }

    /// <summary>The full `&lt;screen&gt;` block.</summary>
    public static string Format(ScreenObservation obs, IReadOnlyList<string>? feedback = null)
    {
        var parts = new ScreenParts(obs);
        return parts.Assemble(parts.FullBody, feedback ?? []);
    }

    /// <summary>The `canvas:` line. A canvas cropped to the front window says so, since the screenshot shows only it.</summary>
    internal static string CanvasLine(ScreenObservation obs)
    {
        var cur = obs.Canvas.ToCanvas(obs.Cursor);
        var region = obs.Canvas.Region == CanvasRegion.FrontWindow ? " (the front window; 0,0 is its top-left corner)" : "";
        return $"canvas: {(int)obs.Canvas.Size.Width}x{(int)obs.Canvas.Size.Height}{region}  cursor: {TextTools.R(cur.X)},{TextTools.R(cur.Y)}";
    }

    internal static string TimeString(DateTimeOffset date) => date.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Makes screen text (labels, values, titles, feedback) safe to quote on one line: every line break, control
    /// character and run of spaces becomes a single space, `"` becomes `'`, and a `&lt;` that could open a tag becomes `‹`, so
    /// on-screen text can never look like the end of the screen block or a user message. Invisible characters are dropped, so
    /// "Se\u200Bnd" reads as "Send" to the model and to the risk gate. Truncated to `max` characters.</summary>
    public static string Clean(string s, int max)
    {
        var sb = new StringBuilder(s.Length);
        bool pendingSpace = false;
        var runes = s.EnumerateRunes().ToArray();
        for (int i = 0; i < runes.Length; i++)
        {
            var rune = runes[i];
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator:
                    pendingSpace = sb.Length > 0;
                    continue;
                case UnicodeCategory.Format: continue;
            }
            if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
            if (rune.Value == '"') sb.Append('\'');
            else if (rune.Value == '<' && i + 1 < runes.Length && (runes[i + 1].Value is '/' or '!' or '?' || Rune.IsLetter(runes[i + 1]))) sb.Append('‹');
            else sb.Append(rune.ToString());
        }
        return sb.ToString().Shorten(max);
    }
}

/// <summary>A hash of what an observation shows (app, window, every element's role, label, value, state, layer and rounded
/// frame), to notice that commands changed nothing. Null when the screen has too few elements to tell. Only comparable within
/// one run of the app.</summary>
public static class ScreenFingerprint
{
    public static int? Of(ScreenObservation o)
    {
        if (!o.AccessibilityAvailable || o.Elements.Count < 3) return null;
        var h = new HashCode();
        h.Add(o.AppName);
        h.Add(o.WindowTitle);
        h.Add(o.PictureMark);
        foreach (var e in o.Elements)
        {
            h.Add(e.Role); h.Add(e.Label); h.Add(e.Value); h.Add(e.ValueLength);
            h.Add(e.Focused); h.Add(e.Selected); h.Add(e.Enabled); h.Add(e.Layer);
            h.Add(TextTools.R(e.Frame.X)); h.Add(TextTools.R(e.Frame.Y)); h.Add(TextTools.R(e.Frame.Width)); h.Add(TextTools.R(e.Frame.Height));
        }
        return h.ToHashCode();
    }
}

/// <summary>Whether one perception pass attaches a screenshot, and when it decides, so a pass that only wants a picture of a
/// sparse screen still reads the element tree once.</summary>
public sealed class ScreenshotDecision
{
    private readonly Func<ScreenObservation, bool>? needed;
    private readonly bool always;
    private ScreenshotDecision(bool always, Func<ScreenObservation, bool>? needed) => (this.always, this.needed) = (always, needed);

    public static readonly ScreenshotDecision Never = new(false, null);
    public static readonly ScreenshotDecision Always = new(true, null);
    /// <summary>Attach one when the predicate says the element list isn't enough.</summary>
    public static ScreenshotDecision IfNeeded(Func<ScreenObservation, bool> needsScreenshot) => new(false, needsScreenshot);

    /// <summary>Decided before the tree is walked: true starts the capture alongside the walk. For IfNeeded that happens only
    /// when the tree will certainly come back empty, so the predicate can judge `emptyScreen` now.</summary>
    public bool CaptureAlongsideWalk(bool treeWillBeEmpty, bool recordingAllowed, Func<ScreenObservation> emptyScreen) =>
        recordingAllowed && (always || (needed is not null && treeWillBeEmpty && needed(emptyScreen())));

    /// <summary>Decided after the walk, for an observation built without a screenshot: true to capture one now, for the same
    /// display and canvas.</summary>
    public bool CaptureAfterWalk(ScreenObservation observation, bool cancelled) =>
        needed is not null && observation.ScreenshotJpeg is null && observation.ScreenRecordingAvailable && !cancelled && needed(observation);
}
