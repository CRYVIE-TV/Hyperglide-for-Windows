namespace Hyperglide.Core;

/// <summary>How the focused element relates to the target element.</summary>
public enum FocusRelation
{
    /// <summary>The very same element.</summary>
    Same,
    /// <summary>The focus sits inside the target, a few parents down (the inner text field of a combo box).</summary>
    Inside,
    /// <summary>The focus is on an element a few parents above the target: a combo box around the inner field, but also a web
    /// dialog or page that kept the focus when the field inside it didn't take it.</summary>
    Around,
    /// <summary>A known element that is neither.</summary>
    Different,
    /// <summary>No focused element could be read.</summary>
    Unknown,
}

public enum FocusDecisionKind { Proceed, Wait, Refuse }
/// <summary>Message: feedback for the model, only with Refuse.</summary>
public sealed record FocusDecision(FocusDecisionKind Kind, string? Message = null)
{
    public static readonly FocusDecision Proceed = new(FocusDecisionKind.Proceed), Wait = new(FocusDecisionKind.Wait);
}

/// <summary>Decides whether `set` may select all and type: the keyboard focus must be on the target. `set` clicks the target,
/// presses Ctrl+A and types. If the click lands on a label, padding or a page still loading, focus stays where it was (often a
/// document), and Ctrl+A plus typing replaces the whole document.</summary>
public static class SetFocusCheck
{
    /// <summary>Interactive roles that never take text. Everything else passes the preflight, including date fields, table cells
    /// and unknown roles, because those can be valid targets.</summary>
    internal static readonly HashSet<string> NonTextRoles =
    [
        "AXButton", "AXLink", "AXCheckBox", "AXRadioButton", "AXPopUpButton", "AXMenuButton", "AXMenuItem", "AXMenuBarItem", "AXTab", "AXSwitch",
        "AXToggle", "AXDisclosureTriangle", "AXSlider", "AXIncrementor", "AXStepper", "AXColorWell", "AXStaticText", "AXImage",
    ];

    /// <summary>Focus on one of these after a click means the click missed the field: Ctrl+A would select the whole page, list or
    /// document, and typed letters could fire a web page's shortcuts.</summary>
    internal static readonly HashSet<string> ContainerRoles = ["AXWebArea", "AXList", "AXOutline", "AXTable", "AXBrowser", "AXScrollArea"];

    /// <summary>Windows, menus and the like: they may hold the focus, but typed text never ends up in them.</summary>
    private static readonly HashSet<string> FrameRoles =
    [
        "AXWindow", "AXSheet", "AXDialog", "AXApplication", "AXMenu", "AXMenuBar", "AXToolbar", "AXTabGroup", "AXRadioGroup", "AXSplitGroup", "AXHeading",
    ];

    /// <summary>Whether an element with this role clearly takes no text. False for everything that might.</summary>
    public static bool NeverTakesText(string role) => NonTextRoles.Contains(role) || ContainerRoles.Contains(role) || FrameRoles.Contains(role);

    /// <summary>A refusal when element #id has a role that never takes text, checked before anything moves; else null.</summary>
    public static string? Preflight(string? targetRole, int id) =>
        targetRole is not null && NonTextRoles.Contains(targetRole) ? $"#{id} is {WithArticle(targetRole)}, not a text field; nothing was typed" : null;

    /// <summary>Whether the focus reading shows the target has the keyboard: the same element; an element inside it that isn't a
    /// whole page, list or scroll area, or a control that never takes text; or a text field around it (a combo box).</summary>
    public static bool FocusLanded(string? focusedRole, FocusRelation relation) => relation switch
    {
        FocusRelation.Same => true,
        FocusRelation.Inside => focusedRole is null || !(ContainerRoles.Contains(focusedRole) || NonTextRoles.Contains(focusedRole)),
        FocusRelation.Around => focusedRole is not null && UIElementInfo.TextInputRoles.Contains(focusedRole),
        _ => false,
    };

    /// <summary>The decision after clicking the target, for one focus reading. Element targets: the focus must have landed; another
    /// element waits until the deadline (Chrome briefly reports the page as focused right after a click), then refuses; an unknown
    /// focus proceeds, because some apps report none at all. Point targets: there is no element to compare with, so only a focused
    /// page, list, scroll area or non-text control waits and then refuses.</summary>
    public static FocusDecision Decide(bool targetIsElement, string? focusedRole, FocusRelation relation, bool deadlinePassed, string targetName)
    {
        bool blocked = targetIsElement ? relation != FocusRelation.Unknown && !FocusLanded(focusedRole, relation)
            : focusedRole is not null && (ContainerRoles.Contains(focusedRole) || NonTextRoles.Contains(focusedRole));
        if (!blocked) return FocusDecision.Proceed;
        if (!deadlinePassed) return FocusDecision.Wait;
        // `set` would click and check again; `type` after a `click` is the way past a check that can't see this app's focus.
        return new(FocusDecisionKind.Refuse, $"{targetName} did not take keyboard focus (focus is in {(focusedRole is null ? "another element" : WithArticle(focusedRole))}); "
            + "nothing was typed. Look again, or click it and use type");
    }

    private static string WithArticle(string role)
    {
        var name = role == "AXStaticText" ? "label" : ObservationFormatter.RoleName(role);
        return (name.Length > 0 && "aeiou".Contains(name[0]) ? "an " : "a ") + name;
    }
}

/// <summary>Decides whether Ctrl+L put the focus in the browser's address bar, so a URL plus Return can be typed there. Anything
/// else means the page opens in a new tab instead: a duplicate tab is better than typing a URL into a page.</summary>
public static class AddressBarCheck
{
    public static readonly IReadOnlySet<string> Roles = new HashSet<string> { "AXTextField", "AXComboBox" };

    /// <summary>inWebArea is null when the parent walk couldn't finish; that counts as "maybe inside a page".</summary>
    public static bool Accepts(string? role, bool? inWebArea, bool pidMatches) => role is not null && Roles.Contains(role) && pidMatches && inWebArea == false;
}
