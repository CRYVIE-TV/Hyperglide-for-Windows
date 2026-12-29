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

    /// <summary>A text read from the window's picture: nobody but the text says what is there.</summary>
    public bool IsFromPicture => Subrole == PictureText;
    public const string PictureText = "HGPictureText";
    public bool IsSecure => Role == "AXSecureTextField" || Subrole == "AXSecureTextField";
    public bool IsTextInput => TextInputRoles.Contains(Role) || Subrole == "AXSearchField";
    public static readonly IReadOnlySet<string> TextInputRoles =
        new HashSet<string> { "AXTextField", "AXTextArea", "AXSecureTextField", "AXComboBox", "AXSearchField" };
}

/// <param name="Place">"left", "top", "middle"…</param>
/// <param name="Controls">Rows and headings too.</param>
public sealed record LeftOutPart(string Place, int Controls, int Texts);
/// <param name="Words">What was looked for.</param>
/// <param name="OutOfView">What fits it but is scrolled away, as the model reads it.</param>
public sealed record FindResult(string Words, IReadOnlyList<string> OutOfView);

public sealed record ScreenObservation
{
    public string AppName { get; init; } = "";
    /// <summary>Upstream's bundle id. On Windows: lower-case executable name without extension ("chrome", "explorer"),
    /// or the AUMID's package family name for packaged apps.</summary>
    public string? AppId { get; init; }
    public int Pid { get; init; }
    /// <summary>Its full version, when known.</summary>
    public string? AppVersion { get; init; }
    public nint WindowHandle { get; init; }
    public string? WindowTitle { get; init; }
    public Canvas Canvas { get; init; } = Canvas.Unknown;
    public IReadOnlyList<UIElementInfo> Elements { get; init; } = [];
    public PointD Cursor { get; init; }
    public byte[]? ScreenshotJpeg { get; init; }
    public IReadOnlyList<string> RunningApps { get; init; } = [];
    public bool Truncated { get; init; }
    /// <summary>Which parts of the window have more than the list shows.</summary>
    public IReadOnlyList<LeftOutPart> LeftOut { get; init; } = [];
    /// <summary>The answer to `find`, when that was asked.</summary>
    public FindResult? Found { get; init; }
    /// <summary>Everything in the window, also what didn't fit in the list; without ids and values. Null when it wasn't read to its end. Stays on this PC.</summary>
    public IReadOnlyList<UIElementInfo>? Whole { get; init; }
    /// <summary>False when the front window can't be read (elevated window, or UIA failed).</summary>
    public bool AccessibilityAvailable { get; init; } = true;
    public bool ScreenRecordingAvailable { get; init; } = true;
    /// <summary>The window draws its controls itself, and its texts were read from its picture. A mark of how it looked; null: it wasn't.</summary>
    public int? PictureMark { get; init; }
    public int CaptureMilliseconds { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    /// <summary>What earlier tasks found out about controls on this screen (InterfaceMemory).</summary>
    public IReadOnlyList<string> Learned { get; init; } = [];
    public UIElementInfo? FocusedElement => Elements.FirstOrDefault(e => e.Focused);
}
