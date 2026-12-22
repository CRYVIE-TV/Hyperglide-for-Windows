namespace Hyperglide.Core;

/// <summary>Recognizes layers (menus, popovers, dialogs) and gathers the text of a dialog. Pure; perception calls it while it
/// walks the element tree.</summary>
public static class ElementLayers
{
    /// <summary>The layer an element with this role and subrole opens, or null for an ordinary container.</summary>
    public static ElementLayer? Layer(string role, string? subrole) => role switch
    {
        "AXMenu" => ElementLayer.Menu,
        "AXPopover" => ElementLayer.Popover,
        "AXSheet" => ElementLayer.Sheet,
        "AXDialog" or "AXSystemDialog" => ElementLayer.Dialog,
        _ => subrole is "AXDialog" or "AXSystemDialog" or "AXApplicationDialog" or "AXApplicationAlertDialog" ? ElementLayer.Dialog : null,
    };

    /// <summary>The layer of an element met while walking the tree. A dialog window counts only while it is the focused
    /// window: an unfocused one, such as a progress window beside the one being used, is not on top and gets no keys.</summary>
    public static ElementLayer? Layer(string role, string? subrole, bool isFocusedWindow)
    {
        var layer = Layer(role, subrole);
        return layer == ElementLayer.Dialog && role == "AXWindow" && !isFocusedWindow ? null : layer;
    }

    /// <summary>Longest dialog text attached to an element.</summary>
    public const int DialogTextLimit = 200;

    /// <summary>The text of a dialog: its title, then its texts in reading order, whitespace collapsed, repeats dropped, capped.
    /// Null when there is no text. The caller never passes text from under a password field.</summary>
    public static string? DialogText(string? title, IEnumerable<string> texts, int limit = DialogTextLimit)
    {
        var parts = new List<string>();
        var seen = new HashSet<string>();
        int length = 0;
        foreach (var raw in texts.Prepend(title ?? ""))
        {
            var text = raw.CollapseSpaces();
            if (text.Length == 0 || !seen.Add(text.ToLowerInvariant())) continue;
            parts.Add(text);
            length += text.Length + 1;
            if (length > limit) break;
        }
        return parts.Count == 0 ? null : string.Join(' ', parts).Shorten(limit);
    }
}

public enum ElementTier { Interactive, Structure, Text }

/// <summary>One candidate for the element list. Same label and rounded frame: a duplicate, listed once.</summary>
public readonly record struct ElementEntry(bool Layered, bool Focused, ElementTier Tier, string Label, RectD Frame);

/// <summary>Picks which elements fit the observation's element cap, in priority order: layer elements first (a dialog's buttons
/// must not be cut for a long page behind it), then everything else; within each, the focused element, then controls, then
/// structure (rows, headings), then a limited number of texts.</summary>
public static class ElementSelection
{
    /// <summary>Chosen: indices into the entries, in their original order. Truncated: something was left out for lack of room.</summary>
    public sealed record Selection(IReadOnlyList<int> Chosen, bool Truncated);

    /// <param name="budget">Room left in the list.</param>
    /// <param name="layerBudget">Of that room, how much layer elements may take before the rest gets a turn. Layer elements past
    /// it still compete with the rest for what is left.</param>
    /// <param name="maxTexts">Most static texts, focused ones aside.</param>
    public static Selection Choose(IReadOnlyList<ElementEntry> entries, int budget, int layerBudget, int maxTexts)
    {
        var chosen = new bool[entries.Count];
        var dedupe = new HashSet<(string, int, int, int, int)>();
        int texts = 0, used = 0;

        // False when it stopped for lack of room (or of text slots) with entries left.
        bool Fill(int limit, bool layeredOnly)
        {
            for (int pass = 0; pass < 4; pass++)
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (chosen[i] || (layeredOnly && !e.Layered) || !(pass == 0 ? e.Focused : (int)e.Tier == pass - 1)) continue;
                    if (used >= limit || (e.Tier == ElementTier.Text && !e.Focused && texts >= maxTexts)) return false;
                    if (!dedupe.Add((e.Label.ToLowerInvariant(), TextTools.R(e.Frame.X), TextTools.R(e.Frame.Y), TextTools.R(e.Frame.Width), TextTools.R(e.Frame.Height)))) continue;
                    chosen[i] = true;
                    used++;
                    if (e.Tier == ElementTier.Text) texts++;
                }
            return true;
        }

        budget = Math.Max(0, budget);
        Fill(Math.Min(budget, Math.Max(0, layerBudget)), true);
        bool truncated = !Fill(budget, false);
        return new([.. Enumerable.Range(0, entries.Count).Where(i => chosen[i])], truncated);
    }
}

/// <summary>Checks a command's element ids against the screen the model was shown, the moment its line is parsed. Disabled
/// elements are not refused here: in `set #5 "hi"` then `click #7`, Send (#7) is often disabled until the text is typed.</summary>
public static class ElementTargetCheck
{
    /// <summary>What is wrong with the action's targets on `screen`, or null.</summary>
    public static string? Problem(AgentAction action, ScreenObservation? screen)
    {
        if (screen is null || !action.TouchesUI) return null;
        foreach (var id in ElementIds(action))
            if (screen.Elements.All(e => e.Id != id)) return $"no #{id} in the latest screen; use only listed ids";
        return null;
    }

    public static IEnumerable<int> ElementIds(AgentAction action)
    {
        Target?[] targets = action switch
        {
            AgentAction.Click c => [c.Target],
            AgentAction.Move m => [m.Target],
            AgentAction.Set s => [s.Target],
            AgentAction.Drag d => [d.From, d.To],
            AgentAction.Scroll s => [s.Target],
            _ => [],
        };
        return targets.OfType<Target.Element>().Select(t => t.Id);
    }
}
