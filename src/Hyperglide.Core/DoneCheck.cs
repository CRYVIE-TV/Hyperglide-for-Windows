namespace Hyperglide.Core;

/// <summary>Decides whether a `done` written in the same turn as UI commands can be trusted: the screen must have changed after
/// a click or Return, and an app the batch opened (as its last UI command) must be in front. Only the element tree is compared,
/// so screens it can't describe well (too few elements, a cut short list, coordinate clicks on canvases) are never refused.
/// Known limit: "before" is the screen at the start of the turn, not right before the last command.</summary>
public static class DoneCheck
{
    /// <summary>Whether Refusal could refuse at all, so a done turn without a click, Return or app `open` finishes without
    /// another look. `focused`: the focused element of the screen the batch acted on.</summary>
    public static bool NeedsCheck(AgentAction? lastUIAction, string? openedApp, UIElementInfo? focused = null) =>
        IsCommitting(lastUIAction, focused) || (openedApp is not null && IsAppName(openedApp));

    /// <summary>Why the done should not be accepted yet, or null when nothing speaks against it.</summary>
    /// <param name="before">Fingerprint of the screen the turn acted on.</param>
    /// <param name="openedApp">Target of the batch's last `open`, when no UI command came after it.</param>
    /// <param name="openedPid">Process of the app that `open` brought forward, when known: it settles the app check whatever
    /// its localized name; otherwise the name is compared.</param>
    /// <param name="sparseThreshold">Screens with fewer elements (menu bar excluded) are never called unchanged.</param>
    public static string? Refusal(AgentAction? lastUIAction, int? before, ScreenObservation after, string? openedApp,
        int? openedPid = null, UIElementInfo? focused = null, int sparseThreshold = 12)
    {
        if (openedApp is not null && IsAppName(openedApp) && after.AppName.Length > 0
            && !(openedPid is { } pid && pid != 0 && pid == after.Pid) && !SameApp(openedApp, after.AppName, after.AppId))
            return $"“{openedApp}” is not in front ({after.AppName} is)";
        if (lastUIAction is null || !IsCommitting(lastUIAction, focused) || before is null || after.Truncated
            || after.Elements.Count(e => !e.IsMenuBarItem) < sparseThreshold || ScreenFingerprint.Of(after) != before) return null;
        return $"the screen didn't change after “{lastUIAction.ShortDescription()}”";
    }

    /// <summary>A click on a listed element, or a key press that includes Return: the commands that usually commit something
    /// visible. With focus in a text area a plain (or Shift) Return types a newline, so it doesn't count; Ctrl+Enter does.</summary>
    internal static bool IsCommitting(AgentAction? action, UIElementInfo? focused = null) => action switch
    {
        AgentAction.Click { Target: Target.Element } => true,
        AgentAction.Key k => k.Combos.Any(c => c.IsReturn() && !(focused?.Role == "AXTextArea" && (c.Modifiers & ~KeyModifiers.Shift) == 0)),
        _ => false,
    };

    /// <summary>Whether an `open` target names an app (not a URL, path, file or domain).</summary>
    internal static bool IsAppName(string target)
    {
        var name = Normalized(target);
        return name.Length > 0 && !name.Begins("~") && name.IndexOfAny([':', '/', '\\', '.']) < 0;
    }

    /// <summary>Lenient app-name match: case-insensitive, ".exe" ignored, either name inside the other ("Chrome" is "Google
    /// Chrome"). File Explorer in front also counts: opening a folder or a file's app often leaves it there. On a Windows in
    /// another language the front app's name is localized ("Kalkulator" for `open "Calculator"`), so its AppId counts too.</summary>
    internal static bool SameApp(string opened, string front, string? appId = null)
    {
        string a = Normalized(opened), b = Normalized(front);
        if (a.Length == 0 || b.Length == 0 || a.Has(b) || b.Has(a)) return true;
        var id = appId?.ToLowerInvariant();
        if (id == "explorer" || KnownApps.NamesOf("explorer").Contains(b)) return true;
        if (id is null) return false;
        if (KnownApps.EnglishNames.TryGetValue(a, out var ids) && ids.Any(id.Has)) return true;
        var compact = string.Concat(a.Where(c => !char.IsWhiteSpace(c)));
        // A package family name: "Microsoft.WindowsCalculator_8wekyb3d8bbwe".
        return compact.Length >= 3 && id.Split('_')[0].Split('.')[^1].Has(compact);
    }

    private static string Normalized(string name)
    {
        var n = name.Trim().Trim('"', '\'', '“', '”', '„', '‘', '’').Trim().ToLowerInvariant();
        foreach (var suffix in new[] { ".exe", ".lnk", ".app" }) if (n.Ends(suffix)) return n[..^4];
        return n;
    }
}
