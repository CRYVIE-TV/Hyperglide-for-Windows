using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;
namespace Hyperglide.Commands;

/// <summary>The app in front. Hyperglide's own windows never count: while one of them has the keyboard, the last other window in
/// front is meant and HasKeyboard is false. AppId is the lower-case exe name.</summary>
public sealed record FrontApp(int Pid, nint Window, string AppId, string Name, string WindowClass = "", bool HasKeyboard = true)
{
    // Where a pasted line break may run a command.
    private static readonly HashSet<string> Terminals =
    [
        "windowsterminal", "windowsterminalpreview", "wt", "conhost", "openconsole", "cmd", "powershell", "pwsh", "bash", "wsl", "ubuntu", "mintty",
        "alacritty", "wezterm-gui", "wezterm", "kitty", "ghostty", "hyper", "tabby", "warp", "rio", "waveterm", "putty", "conemu", "conemu64",
        "conemuc64", "cmder", "fluentterminal.app", "mobaxterm", "securecrt", "termius", "xshell", "extraterm",
    ];
    private static readonly HashSet<string> TerminalClasses = ["ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS", "PseudoConsoleWindow", "mintty", "PuTTY", "VirtualConsoleClass"];
    public static bool IsTerminalApp(string? appId, string? windowClass) => appId is not null && Terminals.Contains(appId) || windowClass is not null && TerminalClasses.Contains(windowClass);
}

/// <summary>An element of another app. Two of them are equal when they are the same element there.</summary>
internal sealed record UiaElement(IUIAutomationElement Native, string RuntimeId)
{
    public bool Equals(UiaElement? other) => other?.RuntimeId == RuntimeId;
    public override int GetHashCode() => RuntimeId.GetHashCode();
}

/// <summary>Length and selection of a field in UTF-16 units. Never its text.</summary>
public sealed record FieldTextState(int? Length, int? SelectionLocation, int? SelectionLength);
public enum FieldSecurity { Unknown, NotSecure, Password }

/// <summary>What Hyperglide asks Windows and other apps about the place where the user works. Safe on any thread; every question to
/// another app has a short limit.</summary>
internal static class Desktop
{
    private const int MaxTextLength = 4_000_000;
    private static readonly Lazy<CUIAutomation8> Client = new(() => Task.Run(() => // Created in the multithreaded apartment, so that every thread may use it.
    {
        var client = new CUIAutomation8();
        client.ConnectionTimeout = 700; // Milliseconds; the first question to a sleeping browser takes longer than the next ones.
        client.TransactionTimeout = 700;
        client.AutoSetFocus = 0;
        return client;
    }).GetAwaiter().GetResult());
    internal static IUIAutomation Automation => Client.Value;

    /// <summary>default when the app didn't answer, the element is gone or doesn't support the question.</summary>
    internal static T? Ask<T>(Func<T?> question)
    {
        try { return question(); }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or ArgumentException or NotImplementedException) { return default; }
    }

    public static FrontApp? Front()
    {
        nint window = GetForegroundWindow();
        bool keyboard = window != 0;
        if (window != 0 && PidOf(window) == Environment.ProcessId) { keyboard = false; window = 0; }
        if (window == 0) window = TopmostOther();
        else window = GetAncestor(window, 2) is var root and not 0 ? root : window;
        if (window == 0) return null;
        var windowClass = ClassOf(window);
        int pid = PidOf(window);
        if (windowClass == "ApplicationFrameWindow") // A packaged app inside the shared frame.
            if (FindWindowExW(window, 0, "Windows.UI.Core.CoreWindow", null) is var child and not 0) pid = PidOf(child);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        var (id, name) = AppOf(pid);
        return new(pid, window, id, name, windowClass, keyboard);
    }

    private static nint TopmostOther()
    {
        nint found = 0;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window) || PidOf(window) == Environment.ProcessId || GetWindowTextLengthW(window) == 0
                || (GetWindowLongW(window, -20) & 0x80 | GetWindowLongW(window, -20) & 0x08000000) != 0
                || DwmGetWindowAttribute(window, 14, out int cloaked, 4) == 0 && cloaked != 0 || ClassOf(window) is "Progman" or "WorkerW" or "Shell_TrayWnd") return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    private static int PidOf(nint window) { GetWindowThreadProcessId(window, out int pid); return pid; }
    private static string ClassOf(nint window)
    {
        var text = new StringBuilder(256);
        GetClassNameW(window, text, 256);
        return text.ToString();
    }

    internal static string? ExePath(int pid)
    {
        nint process = OpenProcess(0x1000, false, pid);
        if (process == 0) return null;
        try
        {
            var path = new StringBuilder(1024);
            int length = path.Capacity;
            return QueryFullProcessImageNameW(process, 0, path, ref length) ? path.ToString() : null;
        }
        finally { CloseHandle(process); }
    }

    internal static (string Id, string Name) AppOf(int pid)
    {
        var path = ExePath(pid);
        var id = Path.GetFileNameWithoutExtension(path ?? "").ToLowerInvariant();
        string? described = null;
        try { if (path is not null) described = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (id, described is { Length: > 0 and <= 60 } ? described : id.Length > 0 ? char.ToUpperInvariant(id[0]) + id[1..] : "");
    }

    internal static UiaElement? Wrap(IUIAutomationElement? element) =>
        element is null ? null : Ask(() => element.GetRuntimeId()) is int[] { Length: > 0 } id ? new(element, string.Join('.', id)) : null;

    /// <summary>The element with the keyboard focus, only when it belongs to app and app has the keyboard.</summary>
    public static UiaElement? Focused(FrontApp? app)
    {
        if (app is not { HasKeyboard: true }) return null;
        var element = Ask(Automation.GetFocusedElement);
        return element is not null && Ask(() => (int?)element.CurrentProcessId) == app.Pid ? Wrap(element) : null;
    }

    internal static T? Pattern<T>(IUIAutomationElement element, int id) where T : class => Ask(() => element.GetCurrentPattern(id) as T);
    internal static string? Property(IUIAutomationElement element, int id) => Ask(() => element.GetCurrentPropertyValue(id) as string) is { Length: > 0 } s ? s : null;

    public static FieldSecurity Security(UiaElement element)
    {
        if (Ask(() => element.Native.GetCurrentPropertyValue(UIA_PropertyIds.UIA_IsPasswordPropertyId)) is not { } answer) return FieldSecurity.Unknown;
        return answer is true ? FieldSecurity.Password : FieldSecurity.NotSecure;
    }

    /// <summary>Null when the app doesn't say.</summary>
    public static bool? IsEditable(UiaElement element)
    {
        if (Pattern<IUIAutomationValuePattern>(element.Native, UIA_PatternIds.UIA_ValuePatternId) is { } value && Ask(() => (int?)value.CurrentIsReadOnly) is { } readOnly)
            if (readOnly == 0) return true;
            else if (Ask(() => (int?)element.Native.CurrentControlType) != UIA_ControlTypeIds.UIA_DocumentControlTypeId) return false;
        if (Pattern<IUIAutomationTextPattern>(element.Native, UIA_PatternIds.UIA_TextPatternId) is { } text
            && Ask(() => text.DocumentRange.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId)) is bool locked) return !locked;
        return null;
    }

    /// <summary>The role under its name on the Mac, which the shared rules use.</summary>
    public static string? Role(UiaElement element)
    {
        var native = element.Native;
        if (Ask(() => (int?)native.CurrentControlType) is not { } type) return null;
        switch (type)
        {
            case UIA_ControlTypeIds.UIA_EditControlTypeId:
                bool lines = Property(native, UIA_PropertyIds.UIA_AriaPropertiesPropertyId)?.Contains("multiline=true", StringComparison.Ordinal) == true
                    || Ask(() => native.CurrentNativeWindowHandle) is var handle and not 0 && ClassOf(handle) == "Edit" && (GetWindowLongW(handle, -16) & 4) != 0;
                return lines ? "AXTextArea" : "AXTextField";
            case UIA_ControlTypeIds.UIA_ComboBoxControlTypeId: return "AXComboBox";
            case UIA_ControlTypeIds.UIA_ButtonControlTypeId: return "AXButton";
            case UIA_ControlTypeIds.UIA_WindowControlTypeId: return "AXWindow";
            case UIA_ControlTypeIds.UIA_DocumentControlTypeId:
                return Ask(() => native.CurrentAutomationId) == "RootWebArea" || IsEditable(element) == false && Ask(() => native.CurrentFrameworkId) is "Chrome" or "Gecko"
                    ? "AXWebArea" : "AXTextArea";
            case UIA_ControlTypeIds.UIA_GroupControlTypeId or UIA_ControlTypeIds.UIA_PaneControlTypeId or UIA_ControlTypeIds.UIA_CustomControlTypeId:
                // A rich editor on a page is often only a group that can be written in.
                bool text = Pattern<IUIAutomationTextPattern>(native, UIA_PatternIds.UIA_TextPatternId) is not null
                    && Pattern<IUIAutomationValuePattern>(native, UIA_PatternIds.UIA_ValuePatternId) is { } v && Ask(() => (int?)v.CurrentIsReadOnly) == 0;
                return text ? "AXTextArea" : type == UIA_ControlTypeIds.UIA_CustomControlTypeId ? "AXUnknown" : "AXGroup";
            case UIA_ControlTypeIds.UIA_TextControlTypeId: return "AXStaticText";
            default: return "AXOther";
        }
    }

    /// <summary>The names of a field, for telling a terminal inside an editor. Null when they couldn't be read.</summary>
    public static bool? IsTerminalField(UiaElement element)
    {
        var native = element.Native;
        if (Ask(() => native.CurrentName ?? "") is not { } name || Ask(() => native.CurrentClassName ?? "") is not { } classes) return null;
        return T3PromptField.IsTerminal(new T3FieldMetadata { Description = name, DomIdentifier = Ask(() => native.CurrentAutomationId), DomClasses = classes.SplitWords() });
    }

    public static FieldTextState? TextState(UiaElement element)
    {
        if (Pattern<IUIAutomationTextPattern>(element.Native, UIA_PatternIds.UIA_TextPatternId) is not { } pattern) return null;
        return Ask(() =>
        {
            var document = pattern.DocumentRange;
            var selections = pattern.GetSelection();
            if (selections is null || selections.Length != 1) return new FieldTextState(LengthOf(document), null, null);
            var selection = selections.GetElement(0);
            var before = document.Clone();
            before.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, selection, TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
            return new FieldTextState(LengthOf(document), LengthOf(before), LengthOf(selection));
        });
    }
    private static int? LengthOf(IUIAutomationTextRange range) => range.GetText(MaxTextLength) is { } text && text.Length < MaxTextLength ? text.Length : null;

    public static FieldLook Look()
    {
        var app = Front();
        var look = new FieldLook { Pid = app?.Pid, Window = app?.Window, Element = Focused(app) };
        if (look.Element is not UiaElement element) return look;
        look = look with { Role = Role(element), Security = Security(element) };
        if (look.Security == FieldSecurity.Password) return look;
        // Last: the length and the caret are compared with those after the paste.
        return look with { IsEditable = IsEditable(element), IsTerminalField = IsTerminalField(element), State = TextState(element) };
    }

    /// <summary>The selected text of the field with the keyboard. IsKnown is false when the app doesn't tell its selection.</summary>
    public static (string? Text, bool IsKnown) SelectedText(FrontApp app)
    {
        if (Focused(app) is not { } element) return (null, false);
        if (Security(element) != FieldSecurity.NotSecure) return (null, true);
        var node = element.Native;
        // The selection of a page belongs to its document, not to the link or group that has the focus.
        for (int i = 0; i < 12 && node is not null; i++)
        {
            if (Pattern<IUIAutomationTextPattern>(node, UIA_PatternIds.UIA_TextPatternId) is { } pattern && Ask(pattern.GetSelection) is { } ranges)
            {
                var parts = Enumerable.Range(0, Ask(() => ranges.Length)).Select(n => Ask(() => ranges.GetElement(n).GetText(NoteArchive.MaxTextBytes + 1)));
                var text = string.Join('\n', parts.Where(p => !string.IsNullOrEmpty(p))).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
                if (text.Length > 0) return (text, true);
                if (IsEditable(new(node, "")) == true) return (null, true);
            }
            var current = node;
            node = Ask(() => Automation.ControlViewWalker.GetParentElement(current));
        }
        return (null, false);
    }

    private delegate bool WindowCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string? name, string? title);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder path, ref int length);
}
