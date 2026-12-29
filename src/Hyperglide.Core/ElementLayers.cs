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
