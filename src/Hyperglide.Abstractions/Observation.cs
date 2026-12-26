namespace Hyperglide;

/// <summary>A surface on top of a window. Text form (in menu / popover / sheet / dialog) is lower case. On Windows an
/// owned modal dialog window is Dialog; an in-window modal (ContentDialog, ARIA dialog) is Dialog too; Sheet is unused
/// by perception but still understood.</summary>
public enum ElementLayer { Menu, Popover, Sheet, Dialog }

/// <summary>One UI element. ROLES KEEP UPSTREAM'S AX NAMES ("AXButton", "AXTextField", "AXSecureTextField", …):
/// perception maps UI Automation control types to them, so all pure logic ports unchanged. The model only sees the
/// short names from ObservationFormatter.RoleName.</summary>
public sealed record UIElementInfo
{
    public required int Id { get; init; }
    public required string Role { get; init; }
    public string? Subrole { get; init; }
    public string Label { get; init; } = "";
    /// <summary>Null for password fields.</summary>
    public string? Value { get; init; }
    /// <summary>Physical screen pixels.</summary>
    public RectD Frame { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Focused { get; init; }
    public bool Selected { get; init; }
    public bool IsMenuBarItem { get; init; }
    public ElementLayer? Layer { get; init; }
    /// <summary>Text of the dialog the element is in, at most 200 characters.</summary>
    public string? Dialog { get; init; }
    public int? ValueLength { get; init; }
    /// <summary>The app's own name for the control; "" when it gives none.</summary>
    public string AutomationId { get; init; } = "";
    /// <summary>The host of the web page the element is in, "" when that isn't known. Null outside of pages. Never the address.</summary>
    public string? Page { get; init; }

    public bool IsSecure => Role == "AXSecureTextField" || Subrole == "AXSecureTextField";
    public bool IsTextInput => TextInputRoles.Contains(Role) || Subrole == "AXSearchField";
    public static readonly IReadOnlySet<string> TextInputRoles =
        new HashSet<string> { "AXTextField", "AXTextArea", "AXSecureTextField", "AXComboBox", "AXSearchField" };
}

public sealed record ScreenObservation
{
    public string AppName { get; init; } = "";
    /// <summary>Upstream's bundle id. On Windows: lower-case executable name without extension ("chrome", "explorer"),
    /// or the AUMID's package family name for packaged apps.</summary>
    public string? AppId { get; init; }
    public int Pid { get; init; }
    /// <summary>The first two parts of its version, when known.</summary>
    public string? AppVersion { get; init; }
    public nint WindowHandle { get; init; }
    public string? WindowTitle { get; init; }
    public Canvas Canvas { get; init; } = Canvas.Unknown;
    public IReadOnlyList<UIElementInfo> Elements { get; init; } = [];
    public PointD Cursor { get; init; }
    public byte[]? ScreenshotJpeg { get; init; }
    public IReadOnlyList<string> RunningApps { get; init; } = [];
    public bool Truncated { get; init; }
    /// <summary>False when the front window can't be read (elevated window, or UIA failed).</summary>
    public bool AccessibilityAvailable { get; init; } = true;
    public bool ScreenRecordingAvailable { get; init; } = true;
    public int CaptureMilliseconds { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    /// <summary>What earlier tasks found out about controls on this screen (InterfaceMemory).</summary>
    public IReadOnlyList<string> Learned { get; init; } = [];
    public UIElementInfo? FocusedElement => Elements.FirstOrDefault(e => e.Focused);
}
