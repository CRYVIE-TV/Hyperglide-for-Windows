namespace Hyperglide.Core;

internal readonly record struct ElementLine(int Id, string Text);

/// <summary>The element part of a screen.</summary>
internal sealed record ElementSection(string? MenuLine, List<string> LayerHeaders, List<ElementLine> Lines, string? Truncated);

/// <summary>The pieces of one `&lt;screen&gt;` block, so the same screen can be written in full or as a change list against an
/// earlier full one (ScreenListMemory).</summary>
internal sealed class ScreenParts
{
    /// <summary>What isn't in the list and where, so that it isn't taken for missing.</summary>
    internal static string TruncatedNote(ScreenObservation obs)
    {
        static string Count(LeftOutPart p) => string.Join(" and ", new[] { p.Controls > 0 ? $"{p.Controls} controls or rows" : null, p.Texts > 0 ? $"{p.Texts} texts" : null }.OfType<string>());
        var parts = obs.LeftOut.Where(p => p.Controls + p.Texts > 0).Take(4).Select(p => $"{Count(p)} {(p.Place == "elsewhere" ? "elsewhere" : p.Place == "middle" ? "in the middle" : "at the " + p.Place)}").ToList();
        return $"… (list truncated{(parts.Count == 0 ? "" : "; left out: " + string.Join(", ", parts))}; `find \"words\"` looks through all of the window, or scroll)";
    }
    public const string UnavailableNote = "elements: unavailable (this window can't be read; it may run as administrator) — use screenshot coordinates";
    public const string NoneFoundNote = "elements: none found — use a screenshot (`look screenshot`) and click by coordinates";

    private readonly List<string> head;
    /// <summary>Left out of change lists: the full list the change list builds on has it.</summary>
    private readonly string? appNotes;
    private readonly IReadOnlyList<string> learned;
    private readonly string? found;
    public string Time { get; }
    /// <summary>Null when the window can't be read.</summary>
    public ElementSection? Section { get; }
    public string? RunningApps { get; }

    public ScreenParts(ScreenObservation obs)
    {
        Time = ObservationFormatter.TimeString(obs.Timestamp);
        var header = "app: " + ObservationFormatter.Clean(obs.AppName, 60);
        if (!string.IsNullOrEmpty(obs.WindowTitle)) header += $"  window: \"{ObservationFormatter.Clean(obs.WindowTitle, 80)}\"";
        head = [$"<screen time=\"{Time}\">", header, ObservationFormatter.CanvasLine(obs)];
        if (obs.ScreenshotJpeg is not null) head.Add("screenshot: attached (same coordinate space as the canvas)");
        appNotes = AppNotes.Note(obs.AppId) is { } note ? "app notes: " + ObservationFormatter.Clean(note, 300) : null;
        learned = obs.Learned;
        if (obs.Found is { } find)
        {
            var words = ElementFinder.Words(find.Words);
            var here = obs.Elements.Where(e => ElementFinder.Matches(words, e.Label, e.IsSecure ? null : e.Value)).Take(ElementSelection.MostWanted).ToList();
            var sought = ObservationFormatter.Clean(find.Words, 80);
            found = $"found for \"{sought}\": " + (here.Count + find.OutOfView.Count == 0 ? $"nothing in this window has these words{(obs.Whole is null ? " (it could not be read to its end)" : "")}; try another word, or `look screenshot`"
                : string.Join("; ", new[] { here.Count == 0 ? null : string.Join(' ', here.Select(e => "#" + e.Id)), find.OutOfView.Count == 0 ? null : "out of view, scroll to it: " + string.Join(", ", find.OutOfView) }.OfType<string>()));
        }

        if (obs.AccessibilityAvailable)
        {
            var menu = obs.Elements.Where(e => e.IsMenuBarItem).ToList();
            var rest = obs.Elements.Where(e => !e.IsMenuBarItem).ToList();
            // When everything is in one layer (a dialog window), there's nothing behind to tell it from.
            bool showLayer = rest.Any(e => e.Layer is null) || rest.Select(e => e.Layer).Distinct().Count() > 1;
            Section = new(menu.Count == 0 ? null : "menu: " + string.Join("  ", menu.Select(e => $"#{e.Id} {ObservationFormatter.Clean(e.Label, 24)}")),
                ObservationFormatter.LayerHeaders(rest),
                [.. rest.Select(e => new ElementLine(e.Id, ObservationFormatter.Line(e, obs.Canvas, showLayer)))],
                obs.Truncated && rest.Count > 0 ? TruncatedNote(obs) : null);
        }
        if (obs.RunningApps.Count > 0)
            RunningApps = "running apps: " + string.Join(", ", obs.RunningApps.Take(30).Select(a => ObservationFormatter.Clean(a, 60)));
    }

    /// <summary>The element list in full, then the running apps.</summary>
    public List<string> FullBody
    {
        get
        {
            var body = new List<string>();
            if (Section is null) body.Add(UnavailableNote);
            else
            {
                if (Section.MenuLine is not null) body.Add(Section.MenuLine);
                body.AddRange(Section.LayerHeaders);
                if (Section.Lines.Count == 0) body.Add(NoneFoundNote);
                else
                {
                    body.Add("elements:");
                    body.AddRange(Section.Lines.Select(l => l.Text));
                    if (Section.Truncated is { } note) body.Add(note);
                }
            }
            if (RunningApps is not null) body.Add(RunningApps);
            return body;
        }
    }

    public string Assemble(IReadOnlyList<string> body, IReadOnlyList<string> feedback, bool includeAppNotes = true)
    {
        var lines = new List<string>(head);
        if (includeAppNotes && appNotes is not null) lines.Insert(2, appNotes);
        lines.AddRange(body);
        if (found is not null) lines.Add(found);
        if (learned.Count > 0)
        {
            lines.Add("seen here in earlier tasks (information, may be out of date):");
            lines.AddRange(learned.Select(l => "- " + ObservationFormatter.Clean(l, 240)));
        }
        if (feedback.Count > 0)
        {
            lines.Add("results of your last commands:");
            lines.AddRange(feedback.TakeLast(12).Select(f => "- " + ObservationFormatter.Clean(f, 200)));
        }
        lines.Add("</screen>");
        return string.Join('\n', lines);
    }

    public static int JoinedLength(IEnumerable<string> lines) => lines.Sum(l => l.Length + 1);
}
