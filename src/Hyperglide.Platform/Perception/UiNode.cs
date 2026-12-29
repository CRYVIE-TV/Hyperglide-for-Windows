namespace Hyperglide.Platform;

/// <summary>One UI Automation element as perception sees it: already in upstream's AX roles, with everything read in one round trip.</summary>
internal sealed record UiNode
{
    public string Role { get; init; } = "AXUnknown";
    public string? Subrole { get; init; }
    public string Name { get; init; } = "";
    public string Help { get; init; } = "";
    /// <summary>Null for password fields.</summary>
    public string? Value { get; init; }
    /// <summary>The value before it was cut.</summary>
    public string? FullValue { get; init; }
    public int? ValueLength { get; init; }
    public string AutomationId { get; init; } = "";
    /// <summary>Of a web page: its host. The address itself isn't kept.</summary>
    public string? Host { get; init; }
    public string ClassName { get; init; } = "";
    public string Framework { get; init; } = "";
    public RectD Frame { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Focused { get; init; }
    public bool Selected { get; init; }
    public bool ReadOnly { get; init; }
    public bool Expanded { get; init; }
    /// <summary>The app calls it a document. That may be a text to write in, or a whole window full of controls.</summary>
    public bool IsDocument { get; init; }
    /// <summary>Same element, same key.</summary>
    public string Key { get; init; } = "";
    public object? Native { get; init; }
    /// <summary>May throw UiaTimeoutException.</summary>
    public Func<IReadOnlyList<UiNode>> Children { get; init; } = static () => [];

    public RectD? UsableFrame => Frame.Width >= 1 && Frame.Height >= 1 ? Frame : null;
}

internal sealed class UiaTimeoutException(Exception inner) : Exception("The app did not answer in time.", inner);

/// <summary>A document is judged by what is in it, not by the program it belongs to: with several controls inside it is a part of the window, and what is in it has to be listed.</summary>
internal static class DocumentArea
{
    private const int Enough = 3, MostNodes = 600;
    // A link, a picture or a row of a table is part of a text.
    private static bool IsControl(UiNode n) => n.Role is "AXButton" or "AXTextField" or "AXTextArea" or "AXSecureTextField" or "AXCheckBox" or "AXRadioButton" or "AXPopUpButton" or "AXComboBox" or "AXMenuButton" or "AXTab" or "AXSlider" or "AXSwitch";

    /// <summary>Null when the time was up, or the app stopped answering, before it was certain.</summary>
    public static bool? HoldsControls(UiNode document, Func<bool> outOfTime)
    {
        var queue = new Queue<UiNode>([document]);
        int controls = 0;
        try
        {
            for (int visits = 0; visits < MostNodes && queue.TryDequeue(out var n); visits++)
                if (outOfTime()) return null;
                else foreach (var child in n.Children())
                {
                    if (IsControl(child) && ++controls >= Enough) return true;
                    queue.Enqueue(child);
                }
        }
        catch (UiaTimeoutException) { return null; }
        return false;
    }
}

/// <summary>Role tables and text cleanup, from upstream's PerceptionAX.</summary>
internal static class Roles
{
    private static readonly HashSet<string> Interactive =
    [
        "AXButton", "AXTextField", "AXTextArea", "AXSecureTextField", "AXSearchField", "AXCheckBox", "AXRadioButton", "AXPopUpButton", "AXComboBox", "AXMenuButton",
        "AXLink", "AXMenuItem", "AXMenuBarItem", "AXSlider", "AXIncrementor", "AXStepper", "AXDisclosureTriangle", "AXTab", "AXColorWell", "AXDateField", "AXTimeField", "AXSwitch", "AXToggle",
    ];
    private static readonly HashSet<string> InteractiveSubroles = ["AXTabButton", "AXSearchField", "AXSecureTextField", "AXSwitch", "AXToggle"];
    public static readonly HashSet<string> WithValue =
    [
        "AXTextField", "AXTextArea", "AXSearchField", "AXComboBox", "AXDateField", "AXTimeField", "AXCheckBox", "AXRadioButton", "AXSwitch", "AXToggle", "AXSlider", "AXIncrementor", "AXStepper", "AXPopUpButton",
    ];
    public static readonly HashSet<string> LabelFromChildren = ["AXButton", "AXLink", "AXMenuButton", "AXCheckBox", "AXRadioButton", "AXDisclosureTriangle", "AXTab", "AXSwitch", "AXMenuItem", "AXMenuBarItem"];
    /// <summary>Their children duplicate them or are decoration.</summary>
    public static readonly HashSet<string> Leaf =
    [
        "AXButton", "AXLink", "AXCheckBox", "AXRadioButton", "AXTextField", "AXSecureTextField", "AXTextArea", "AXSearchField", "AXSlider", "AXIncrementor", "AXStepper", "AXColorWell",
        "AXDateField", "AXTimeField", "AXSwitch", "AXToggle", "AXDisclosureTriangle", "AXTab", "AXStaticText", "AXImage", "AXScrollBar", "AXValueIndicator", "AXSplitter", "AXProgressIndicator", "AXHelpTag",
    ];
    /// <summary>Viewports: what lies outside is scrolled out of view.</summary>
    public static readonly HashSet<string> Clipping = ["AXScrollArea", "AXWebArea", "AXList", "AXTable", "AXOutline"];
    public static readonly HashSet<string> Floating = ["AXWindow", "AXSheet", "AXMenu", "AXPopover"];

    public static bool IsInteractive(string role, string? subrole) => Interactive.Contains(role) || (subrole is not null && InteractiveSubroles.Contains(subrole));

    public const int ValueLimit = 200;

    /// <summary>At most `limit` UTF-16 units, cut at a character boundary.</summary>
    public static string Cut(string s, int limit)
    {
        if (s.Length <= limit) return s;
        int end = 0;
        for (var e = System.Globalization.StringInfo.GetTextElementEnumerator(s); e.MoveNext() && e.ElementIndex <= limit;) end = e.ElementIndex;
        return s[..end];
    }

    /// <summary>Single spaces, no invisible or private-use characters (icon fonts), at most `max` characters.</summary>
    public static string Clean(string? text, int max = 160)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var result = new StringBuilder();
        bool space = false;
        int count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || rune.Value == 0xFFFC) { space = result.Length > 0; continue; }
            if (Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse
                or System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.OtherNotAssigned) continue;
            if (count >= max) { result.Append('…'); break; }
            if (space) { result.Append(' '); space = false; count++; }
            result.Append(rune.ToString());
            count++;
        }
        return result.ToString();
    }

    public static bool IsMeaningful(string text) => text.EnumerateRunes().Any(Rune.IsLetterOrDigit);

    /// <summary>`text` only repeats (part of) an ancestor's label.</summary>
    public static bool Repeats(string text, string label) => label.Length > 0
        && (text.Equals(label, StringComparison.OrdinalIgnoreCase) || (text.Length >= 3 && label.Length <= 240 && label.Contains(text, StringComparison.OrdinalIgnoreCase)));
}
