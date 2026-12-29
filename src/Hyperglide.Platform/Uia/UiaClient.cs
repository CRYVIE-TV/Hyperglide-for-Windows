using Interop.UIAutomationClient;
using P = Interop.UIAutomationClient.UIA_PropertyIds;
namespace Hyperglide.Platform;

/// <summary>A UI Automation client with its own time limits. Its elements work from any background (MTA) thread. Calls into a hung app
/// end with UiaTimeoutException.</summary>
internal sealed class UiaClient
{
    // Everything a node shows; reading a pattern's state directly also tells whether the pattern exists.
    private static readonly int[] NodeProperties =
    [
        P.UIA_RuntimeIdPropertyId, P.UIA_ControlTypePropertyId, P.UIA_NamePropertyId, P.UIA_BoundingRectanglePropertyId, P.UIA_IsEnabledPropertyId, P.UIA_HasKeyboardFocusPropertyId,
        P.UIA_IsPasswordPropertyId, P.UIA_AriaRolePropertyId, P.UIA_ClassNamePropertyId, P.UIA_AutomationIdPropertyId, P.UIA_HelpTextPropertyId, P.UIA_FrameworkIdPropertyId,
        P.UIA_ValueValuePropertyId, P.UIA_ValueIsReadOnlyPropertyId, P.UIA_ToggleToggleStatePropertyId, P.UIA_SelectionItemIsSelectedPropertyId, P.UIA_ExpandCollapseExpandCollapseStatePropertyId,
        P.UIA_RangeValueValuePropertyId, P.UIA_IsKeyboardFocusablePropertyId, P.UIA_IsInvokePatternAvailablePropertyId, P.UIA_HeadingLevelPropertyId, P.UIA_IsDialogPropertyId, P.UIA_IsOffscreenPropertyId,
    ];
    private const int HeadingNone = 80050;

    public IUIAutomation6 Automation { get; }
    private readonly IUIAutomationCacheRequest one, visibleTree, allTree;
    private readonly IUIAutomationCondition visible;

    public UiaClient(int connectionMs, int transactionMs)
    {
        Automation = (IUIAutomation6)new CUIAutomation8();
        Automation.ConnectionTimeout = (uint)connectionMs;
        Automation.TransactionTimeout = (uint)transactionMs;
        visible = Automation.CreateAndCondition(Automation.ControlViewCondition, Automation.CreatePropertyCondition(P.UIA_IsOffscreenPropertyId, false));
        one = Request(TreeScope.TreeScope_Element, Automation.ControlViewCondition);
        visibleTree = Request(TreeScope.TreeScope_Subtree, visible);
        allTree = Request(TreeScope.TreeScope_Subtree, Automation.ControlViewCondition);
    }

    public int TransactionTimeout { set => Automation.TransactionTimeout = (uint)Math.Max(1, value); }

    private IUIAutomationCacheRequest Request(TreeScope scope, IUIAutomationCondition filter)
    {
        var r = Automation.CreateCacheRequest();
        foreach (int id in NodeProperties) r.AddProperty(id);
        r.TreeScope = scope;
        r.TreeFilter = filter;
        return r;
    }

    // ---- Calls

    /// <summary>Null when the element is gone or the app refuses; UiaTimeoutException when it doesn't answer.</summary>
    public static T? Try<T>(Func<T?> call)
    {
        try { return call(); }
        catch (Exception e) when (IsTimeout(e)) { throw new UiaTimeoutException(e); }
        catch (Exception e) when (IsFailure(e)) { return default; }
    }
    public static bool IsTimeout(Exception e) => e is TimeoutException || (uint)e.HResult is 0x80131505 or 0x800705B4 or 0x8001011F;
    /// <summary>What a vanished element, a dead provider or a refused call throws.</summary>
    public static bool IsFailure(Exception e) => e is COMException or InvalidOperationException or InvalidCastException or UnauthorizedAccessException or ArgumentException or NotImplementedException or NotSupportedException or NullReferenceException;
    /// <summary>The element no longer exists (UIA_E_ELEMENTNOTAVAILABLE).</summary>
    public static bool IsGone(Exception e) => (uint)e.HResult is 0x80040201 or 0x80010108 or 0x800706BA;

    public IUIAutomationElement? FromWindow(HWND h) => Try(() => Automation.ElementFromHandle(h));
    public IUIAutomationElement? Focused() => Try(() => Automation.GetFocusedElement());
    public IUIAutomationElement? At(PointD p) => Try(() => Automation.ElementFromPoint(new() { x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y) }));
    public IUIAutomationElement? Parent(IUIAutomationElement e) => Try(() => Automation.ControlViewWalker.GetParentElement(e));
    /// <summary>The parent in the control view, read whole; null at the desktop.</summary>
    public UiNode? ParentNode(IUIAutomationElement e) => Try(() => Automation.ControlViewWalker.GetParentElementBuildCache(e, one)) is { } p ? Node(p, null, false) : null;
    /// <summary>Every descendant of one of these control types, on screen or not.</summary>
    public List<UiNode> Find(IUIAutomationElement e, params int[] controlTypes) => TryFind(e, controlTypes) ?? [];
    /// <summary>Null when the app didn't answer properly, which is not the same as finding nothing.</summary>
    public List<UiNode>? TryFind(IUIAutomationElement e, params int[] controlTypes) =>
        Try(() => e.FindAllBuildCache(TreeScope.TreeScope_Descendants, controlTypes.Select(t => Automation.CreatePropertyCondition(P.UIA_ControlTypePropertyId, t)).Aggregate(Automation.CreateOrCondition), one)) is { } found ? Children(found, null, false) : null;
    public static string Key(IUIAutomationElement e) => Try(() => e.GetRuntimeId() is int[] id ? string.Join('.', id) : null) ?? "";
    public bool Same(IUIAutomationElement a, IUIAutomationElement b) => Try<object>(() => Automation.CompareElements(a, b) != 0) is true;

    // ---- Nodes

    /// <summary>The element alone. Its Children are read when asked for.</summary>
    public UiNode? Read(IUIAutomationElement e) => Try(() => e.BuildUpdatedCache(one)) is { } read ? Node(read, null, false) : null;

    /// <summary>The element with everything visible below it, in one round trip.</summary>
    public UiNode? ReadTree(IUIAutomationElement e, bool includeHidden = false) => Try(() => e.BuildUpdatedCache(includeHidden ? allTree : visibleTree)) is { } read ? Node(read, null, true) : null;

    /// <summary>The element whose levels are read one at a time: for trees too big for one round trip.</summary>
    public UiNode? ReadLevels(IUIAutomationElement e) => Read(e);

    private UiNode Node(IUIAutomationElement e, string? framework, bool cachedChildren)
    {
        object? Get(int id) { try { return e.GetCachedPropertyValueEx(id, 1); } catch (Exception x) when (IsFailure(x)) { return null; } }
        string Text(int id) => Get(id) as string ?? "";
        bool Is(int id) => Get(id) is true;

        var r = Get(P.UIA_BoundingRectanglePropertyId) is double[] { Length: 4 } box && box.All(double.IsFinite) && box.All(v => Math.Abs(v) < 1e6) ? new RectD(box[0], box[1], box[2], box[3]) : RectD.Zero;
        framework = Text(P.UIA_FrameworkIdPropertyId) is { Length: > 0 } f ? f : framework;
        var name = Text(P.UIA_NamePropertyId);
        bool password = Is(P.UIA_IsPasswordPropertyId);
        var toggle = Get(P.UIA_ToggleToggleStatePropertyId) as int?;
        var expand = Get(P.UIA_ExpandCollapseExpandCollapseStatePropertyId) as int?;
        var readOnly = Get(P.UIA_ValueIsReadOnlyPropertyId) as bool?;
        int type = Get(P.UIA_ControlTypePropertyId) as int? ?? 0;
        var (role, subrole) = UiaRoles.Map(new(type, Text(P.UIA_AriaRolePropertyId), Text(P.UIA_ClassNamePropertyId), Text(P.UIA_AutomationIdPropertyId), password, toggle is not null, readOnly is not null,
            readOnly == true, expand is not (null or 3), Is(P.UIA_IsInvokePatternAvailablePropertyId), Is(P.UIA_IsKeyboardFocusablePropertyId),
            Get(P.UIA_HeadingLevelPropertyId) is int level && level > HeadingNone, Is(P.UIA_IsDialogPropertyId), name.Length > 0, r.Height, framework is "Chrome" or "Gecko" or "Edge" or "InternetExplorer"));

        string? value = null, full = null;
        int? length = null;
        bool selected = Is(P.UIA_SelectionItemIsSelectedPropertyId);
        if (!password && Roles.WithValue.Contains(role))
        {
            if (role is "AXCheckBox" or "AXSwitch") value = (toggle ?? (selected ? 1 : 0)).ToString();
            else if (role == "AXRadioButton") value = selected ? "1" : "0";
            else if (readOnly is not null && Get(P.UIA_ValueValuePropertyId) is string s) (value, full, length) = (Roles.Cut(s, Roles.ValueLimit), s, s.Length);
            else if (Get(P.UIA_RangeValueValuePropertyId) is double d && double.IsFinite(d) && role is "AXSlider" or "AXIncrementor") value = Math.Round(d, 4).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (!password && role == "AXStaticText" && name.Length == 0) value = Get(P.UIA_ValueValuePropertyId) as string;

        return new()
        {
            Host = role == "AXWebArea" ? HostOf(Get(P.UIA_ValueValuePropertyId) as string) : null,
            Role = role, Subrole = subrole, Name = name, Help = Text(P.UIA_HelpTextPropertyId), Value = value, FullValue = full ?? value, ValueLength = length, AutomationId = Text(P.UIA_AutomationIdPropertyId), ClassName = Text(P.UIA_ClassNamePropertyId), Framework = framework ?? "", Frame = r, Enabled = Get(P.UIA_IsEnabledPropertyId) is not false,
            Focused = Is(P.UIA_HasKeyboardFocusPropertyId), Selected = selected && role is not ("AXRadioButton" or "AXCheckBox" or "AXSwitch"), ReadOnly = readOnly == true, Expanded = expand is 1 or 2, IsDocument = type == UIA_ControlTypeIds.UIA_DocumentControlTypeId,
            Key = Get(P.UIA_RuntimeIdPropertyId) is int[] id ? string.Join('.', id) : "", Native = e,
            Children = Cached(() => cachedChildren ? Children(e.GetCachedChildren(), framework, true)
                : Children(Try(() => e.FindAllBuildCache(TreeScope.TreeScope_Children, visible, one)), framework, false)),
        };
    }

    internal static string? HostOf(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.IdnHost.ToLowerInvariant() : null;

    private List<UiNode> Children(IUIAutomationElementArray? array, string? framework, bool cachedChildren)
    {
        var list = new List<UiNode>();
        for (int i = 0, n = array?.Length ?? 0; i < n; i++) list.Add(Node(array!.GetElement(i), framework, cachedChildren));
        return list;
    }

    private static Func<IReadOnlyList<UiNode>> Cached(Func<IReadOnlyList<UiNode>> read) { IReadOnlyList<UiNode>? known = null; return () => known ??= read(); }
}
