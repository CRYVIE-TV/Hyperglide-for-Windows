using Hyperglide.Core;
using Interop.UIAutomationClient;
namespace Hyperglide.Platform;

/// <summary>Live accessibility reads for the executor, off the UI thread and with short time limits: a hung app can only make an answer
/// "unknown", and unknown stops anything that needed the answer.</summary>
internal sealed class UiaAccess(ForegroundTracker tracker) : IActuationAccess, IDisposable
{
    private const int QueryMs = 300, RetryMs = 1000, KeyTargetMs = 400, ConsentMs = 600;
    private const int MaxHops = 80, MaxNodes = 5000, MaxFiles = 120, MaxText = 200_000, MostNearby = 20;
    private static readonly HashSet<string> FormRoles =
        ["AXTextField", "AXTextArea", "AXSecureTextField", "AXComboBox", "AXPopUpButton", "AXCheckBox", "AXRadioButton", "AXSwitch", "AXDateField", "AXSlider"];

    private readonly WorkerThread worker = new("Hyperglide actuation", ThreadPriority.AboveNormal), presser = new("Hyperglide presses");
    private UiaClient? client;
    private UiaClient Client => client ??= new(QueryMs, QueryMs);

    private static IUIAutomationElement? Native(object? e) => (e is ElementRef r ? r.Native : e) as IUIAutomationElement;

    /// <summary>Runs a read; `fallback` when the app doesn't answer.</summary>
    private Task<T> Read<T>(Func<UiaClient, T> read, T fallback, int timeoutMs = QueryMs) => worker.Run(() =>
    {
        try
        {
            Client.TransactionTimeout = timeoutMs;
            return read(Client);
        }
        catch (UiaTimeoutException) { return fallback; }
    });

    public FrontApp? Front
    {
        get
        {
            var h = tracker.OwnWindowInFront ? (HWND)tracker.Target : Win.Foreground;
            return h.IsNull || AppIdentity.Of((int)Win.AppPid(h)) is not { } app ? null : new(app.Pid, app.Name, app.AppId);
        }
    }
    public int OwnPid => (int)Win.OwnPid;
    public IReadOnlyList<RectD> Screens => [.. Display.All().Select(d => d.Frame)];
    public string? BlockedApp(PointD? point)
    {
        var h = point is { } p ? WindowAt(p) : Win.Foreground;
        int pid = (int)Win.Pid(h);
        return pid == 0 || pid == OwnPid || Elevation.CanControl(pid) ? null : AppIdentity.Of((int)Win.AppPid(h))?.Name ?? "The app";
    }
    public double Uptime => Environment.TickCount64 / 1000.0;
    public Task<bool> ReleaseKeyboardAsync() => OwnWindows.ReleaseKeyboardAsync(tracker.OwnWindowInFront ? tracker.Target : 0);
    public IDisposable? LetMouseThrough(IReadOnlyList<PointD> points) => OwnWindows.LetMouseThrough(points);
    public Task WaitAsync(TimeSpan time, CancellationToken cancel) => Precise.Delay(time, cancel);

    // ---- Where an element is

    /// <summary>The element and its parents up to its top-level window.</summary>
    /// <param name="Surface">The dialog or popover the element is in.</param>
    private sealed record Place(List<UiNode> Path, HWND Window, UiNode? Surface)
    {
        public UiNode Element => Path[0];
        public UiNode? Root => Path[^1].Native is IUIAutomationElement e && WindowOf(e) == Window ? Path[^1] : null;
    }

    private static HWND WindowOf(IUIAutomationElement e) => (HWND)UiaClient.Try(() => e.CurrentNativeWindowHandle);

    /// <summary>The top-level window of an element. The runtime id of most elements starts with 42 and the window that provides them.</summary>
    private static HWND TopWindow(UiaClient c, IUIAutomationElement e)
    {
        if (UiaClient.Try(e.GetRuntimeId) is int[] { Length: >= 2 } id && id[0] == 42 && PInvoke.IsWindow((HWND)(nint)id[1])) return Win.Root((HWND)(nint)id[1]);
        for (int i = 0; i < MaxHops; i++)
        {
            if (WindowOf(e) is { IsNull: false } h) return Win.Root(h);
            if (c.Parent(e) is not { } parent) break;
            e = parent;
        }
        return default;
    }

    /// <summary>The app a window belongs to. A WebView shows its lists in windows of its own process, owned by the app's.</summary>
    private static int AppOf(HWND window)
    {
        int pid = (int)Win.AppPid(window);
        return AppIdentity.Of(pid)?.ExeName == "msedgewebview2" && Win.RootOwner(window) is { IsNull: false } owner ? (int)Win.AppPid(owner) : pid;
    }

    private static ElementRef Ref(UiaClient c, UiNode n) => new(n.Native, n.Key, n.Native is IUIAutomationElement e ? AppOf(TopWindow(c, e)) : 0);

    /// <summary>Null when the way up to the window couldn't be read.</summary>
    private static Place? Locate(UiaClient c, UiNode element)
    {
        var path = new List<UiNode> { element };
        for (var node = element; path.Count < MaxHops;)
        {
            var native = (IUIAutomationElement)node.Native!;
            if (WindowOf(native) is { IsNull: false } h && Win.Root(h) == h)
                return new(path, h, path.FirstOrDefault(IsSurface) ?? (IsModal(h) ? node : null));
            if (c.ParentNode(native) is not { } parent) return null;
            path.Add(node = parent);
        }
        return null;
    }

    private static bool IsSurface(UiNode n) => ElementLayers.Layer(n.Role, n.Subrole) is ElementLayer.Dialog or ElementLayer.Sheet or ElementLayer.Popover;
    private static bool IsModal(HWND h) => Win.Owner(h) is { IsNull: false } owner && (!PInvoke.IsWindowEnabled(owner) || Win.ClassName(h) == "#32770");
    private static bool IsMenuWindow(HWND h) => Win.ClassName(h) is "#32768" or "ComboLBox" || !Win.Style(h).HasFlag(WINDOW_STYLE.WS_CAPTION) && !Win.Owner(h).IsNull && Win.Style(h).HasFlag(WINDOW_STYLE.WS_POPUP);

    // ---- Fields

    private enum FocusKind { Element, Own, Nothing }

    private static (FocusKind Kind, UiNode? Node) Focus(UiaClient c)
    {
        if (OwnWindows.HaveKeyboard) return (FocusKind.Own, null); // Asking our own UI could wait for ourselves.
        return c.Focused() is { } e && c.Read(e) is { } node ? (FocusKind.Element, node) : (FocusKind.Nothing, null);
    }

    public async Task<FocusedField> FocusedFieldAsync()
    {
        FocusedField? field = null;
        foreach (int timeout in new[] { QueryMs, RetryMs })
        {
            field = await Read(c => Focus(c) is (FocusKind.Element, { } node) ? Describe(c, node) : FocusedField.None, FocusedField.Unreadable, timeout);
            if (field.Security != FieldSecurity.Unknown || field.IsPassword) return field;
        }
        return field!;
    }

    public async Task<FocusedField> DescribeAsync(object element)
    {
        FocusedField? field = null;
        foreach (int timeout in new[] { QueryMs, RetryMs })
        {
            field = await Read(c => Native(element) is { } e && c.Read(e) is { } node ? Describe(c, node) : FocusedField.Unreadable, FocusedField.Unreadable, timeout);
            if (field.Security != FieldSecurity.Unknown || field.IsPassword) return field;
        }
        return field!;
    }

    private static FocusedField Describe(UiaClient c, UiNode node)
    {
        var labels = new List<string>();
        void Add(string? s) { if (Roles.Clean(s, 400) is { Length: > 0 } text) labels.Add(text); }
        Add(node.Name);
        if (node.Role == "AXSecureTextField" || node.Subrole == "AXSecureTextField") return new(Ref(c, node), node.Role, FieldSecurity.Secure, labels);
        // A browser whose accessibility isn't on yet answers with its bare window, whatever has the focus.
        if (node.Role is "AXWindow" or "AXGroup" && node.ClassName.StartsWith("Chrome_", StringComparison.Ordinal)) return new(Ref(c, node), node.Role, FieldSecurity.Unknown, labels);
        if (SetFocusCheck.NeverTakesText(node.Role)) return new(Ref(c, node), node.Role, FieldSecurity.NotSecure, labels);
        var security = FieldSecurity.NotSecure;
        try
        {
            var e = (IUIAutomationElement)node.Native!;
            if (UiaClient.Try(() => e.CurrentLabeledBy) is { } label) Add(UiaClient.Try(() => label.CurrentName));
            Add(UiaClient.Try(() => e.GetCurrentPropertyValue(UIA_PropertyIds.UIA_FullDescriptionPropertyId) as string));
        }
        catch (UiaTimeoutException) { security = FieldSecurity.Unknown; }
        // The help text of a web or WinUI field is its placeholder, but it can also be a sentence about the whole form ("Enter your e-mail and password").
        if (labels.Count == 0 || node.Help.Length <= 40) Add(node.Help);
        return new(Ref(c, node), node.Role, security, labels);
    }

    // ---- Checking a target again

    public Task<LiveIdentity?> IdentityAsync(object element) => Read(c => Native(element) is { } e && c.Read(e) is { } n
        ? new LiveIdentity(n.Role, Roles.Clean(n.Name) is { Length: > 0 } label ? label : null, n.Enabled) : null, null);

    public Task<FrameReading> FrameAsync(object element) => Read(_ =>
    {
        if (Native(element) is not { } e) return new FrameReading(FrameState.Unavailable);
        try
        {
            var r = e.CurrentBoundingRectangle;
            // Elements that went away or were scrolled out of a virtual list report an empty rectangle.
            return r.right > r.left && r.bottom > r.top ? new(FrameState.Known, new(r.left, r.top, r.right - r.left, r.bottom - r.top)) : new(FrameState.Gone);
        }
        catch (Exception x) when (UiaClient.IsTimeout(x) || UiaClient.IsFailure(x)) { return new(UiaClient.IsGone(x) ? FrameState.Gone : FrameState.Unavailable); }
    }, new(FrameState.Unavailable));

    private static HWND WindowAt(PointD p) => Win.Root(PInvoke.WindowFromPoint(new((int)Math.Floor(p.X), (int)Math.Floor(p.Y))));

    public Task<Coverage> CoverageAsync(PointD point, object element) => Read(c =>
    {
        var top = WindowAt(point);
        if (top.IsNull || Win.Pid(top) == Win.OwnPid || Native(element) is not { } e || TopWindow(c, e) is not { IsNull: false } target) return Coverage.Unknown;
        if (top != target)
        {
            if (AppOf(top) != AppOf(target)) return new(CoverageKind.App, AppIdentity.Of(AppOf(top))?.Name ?? "another app");
            if (Win.ClassName(top) == "tooltips_class32") return Coverage.Clear;
            return IsModal(top) ? Coverage.Dialog : new(CoverageKind.Window, Win.Title(top).Trim() is { Length: > 0 } title ? title : null);
        }
        if (!PInvoke.IsWindowEnabled(target)) return Coverage.Dialog; // A modal dialog elsewhere on the screen blocks it.
        // The target itself under the point (the usual click) can't be behind anything.
        if (c.At(point) is not { } hit || c.Same(hit, e) || c.Read(hit) is not { } hitNode || Locate(c, hitNode)?.Surface is not { } surface) return Coverage.Clear;
        return c.Read(e) is { } own && Locate(c, own) is { } place && place.Path.All(n => n.Key != surface.Key) ? Coverage.Dialog : Coverage.Clear;
    }, Coverage.Unknown);

    public Task<bool> HitsAsync(object element, PointD point) => Read(c =>
    {
        var hit = Win.Pid(WindowAt(point)) == Win.OwnPid ? null : c.At(point);
        for (int i = 0; i < 8 && hit is not null && Native(element) is { } e; i++, hit = c.Parent(hit))
            if (c.Same(hit, e)) return true;
        return false;
    }, false);

    public Task<HitElement?> HitAsync(PointD point) => Read(c =>
    {
        if (Win.Pid(WindowAt(point)) == Win.OwnPid || c.At(point) is not { } e || c.Read(e) is not { } node || Win.Pid(TopWindow(c, e)) == Win.OwnPid) return null;
        var dialog = Locate(c, node)?.Surface is { } surface ? Text(c, surface) : null;
        // A document full of controls is a part of the window, not a field: the empty place in it says nothing. Nor does one that couldn't be looked through.
        long start = Stopwatch.GetTimestamp();
        if (node.IsDocument && node.Role == "AXTextArea" && DocumentArea.HoldsControls(node, () => Stopwatch.GetElapsedTime(start).TotalMilliseconds > KeyTargetMs) != false) node = node with { Role = "AXScrollArea" };
        return new HitElement(Ref(c, node), Info(node) with { Dialog = dialog }, Describe(c, node));
    }, null, KeyTargetMs);

    private static UIElementInfo Info(UiNode n) => new()
    {
        Id = 0, Role = n.Role, Subrole = n.Subrole, Label = Roles.Clean(n.Name) is { Length: > 0 } name ? name : Roles.Clean(n.Help), Enabled = n.Enabled, Focused = n.Focused, Frame = n.Frame,
    };

    public Task<string?> DialogTextAsync(object element) => Read(c =>
        Native(element) is { } e && c.Read(e) is { } node && Locate(c, node)?.Surface is { } surface ? Text(c, surface) : null, null, KeyTargetMs);

    /// <summary>The title and first texts of a dialog or window. Never those of a web page, or of a password field.</summary>
    private static string? Text(UiaClient c, UiNode container)
    {
        if (c.ReadTree((IUIAutomationElement)container.Native!) is not { } tree) return null;
        var texts = new List<string>();
        void Walk(UiNode n)
        {
            if (texts.Count >= 40 || n.Role is "AXWebArea" or "AXSecureTextField") return;
            if (n.Role is "AXStaticText" or "AXHeading") texts.Add(n.Name.Length > 0 ? n.Name : n.Value ?? "");
            foreach (var child in n.Children()) Walk(child);
        }
        foreach (var child in tree.Children()) Walk(child);
        return ElementLayers.DialogText(tree.Name, texts);
    }

    // ---- What Return or Space would press

    public Task<LiveKeyTarget?> KeyTargetAsync(string key) => Read(c =>
    {
        long start = Stopwatch.GetTimestamp();
        bool Spent() => Stopwatch.GetElapsedTime(start).TotalMilliseconds > KeyTargetMs * 2;
        var (kind, node) = Focus(c);
        if (kind == FocusKind.Own) return null;
        var focused = node is null ? null : Info(node) with { Focused = true };
        bool wantsDefault = LiveKeyCheck.DefaultButtonCounts(key, focused);
        // Space, or Return in a text area, presses at most the focused element: usually nothing more can change the answer.
        if (!wantsDefault && !LiveKeyCheck.NeedsContainerText(key, focused, null)) return new LiveKeyTarget(focused, null);

        var place = node is null ? null : Locate(c, node);
        if (node is not null && place is null) return null;
        var window = Active(place?.Window ?? Win.Root(Win.Foreground));
        if (window.IsNull) return null;
        var container = place?.Surface ?? (c.FromWindow(window) is { } w ? c.Read(w) : null);
        if (container is null) return null;
        // A page has no default button that could be asked for.
        bool inPage = place?.Path.Any(n => n.Role == "AXWebArea") == true;
        var target = new LiveKeyTarget(focused, wantsDefault && !inPage ? DefaultButton(c, container, window) : null);
        if (Spent()) return null;
        if (LiveKeyCheck.NeedsContainerText(key, focused, target.DefaultButton)) target = target with { ContainerText = Text(c, container) };
        return Spent() ? null : target;
    }, null, KeyTargetMs);

    /// <summary>The dialog that blocks a window, or the window.</summary>
    private static HWND Active(HWND window) => window.IsNull || PInvoke.IsWindowEnabled(window) ? window : PInvoke.GetLastActivePopup(window);

    private static UIElementInfo? DefaultButton(UiaClient c, UiNode container, HWND window)
    {
        const int stateDefault = 0x100;
        var buttons = c.Find((IUIAutomationElement)container.Native!, UIA_ControlTypeIds.UIA_ButtonControlTypeId).Where(b => b.UsableFrame is not null && b.Subrole is null).Take(40).ToList();
        foreach (var b in buttons)
            if (UiaClient.Try(() => ((IUIAutomationElement)b.Native!).GetCurrentPropertyValue(UIA_PropertyIds.UIA_LegacyIAccessibleStatePropertyId)) is int state && (state & stateDefault) != 0) return Info(b);
        unsafe
        {
            nuint id = 0;
            if (Win.ClassName(window) == "#32770" && PInvoke.SendMessageTimeout(window, PInvoke.DM_GETDEFID, 0, 0, SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 100, &id) != 0 && (id >> 16) == PInvoke.DC_HASDEFID)
                return PInvoke.GetDlgItem(window, (int)(id & 0xFFFF)) is { IsNull: false } button && c.FromWindow(button) is { } e && c.Read(e) is { } node ? Info(node) : null;
        }
        // WPF and WinUI don't say which button is the default one. In a dialog, count on the one that would do harm.
        return container.Framework is "WPF" or "XAML" or "DirectUI" && (IsModal(window) || ElementLayers.Layer(container.Role, container.Subrole) == ElementLayer.Dialog)
            ? buttons.Select(Info).OrderByDescending(b => RiskGate.RiskyLabel(b) is not null).FirstOrDefault(b => RiskGate.RiskyLabel(b) is not null || RiskGate.AcceptsDialogWarning(b.Label)) : null;
    }

    // ---- Focus and text

    public Task<bool> SetFocusAsync(object element) => Read(_ =>
    {
        try
        {
            if (Native(element) is not { } e) return false;
            e.SetFocus();
            return true;
        }
        catch (Exception x) when (UiaClient.IsTimeout(x) || UiaClient.IsFailure(x)) { return false; }
    }, false);

    public Task<FocusRelation> RelationAsync(ElementRef? focused, object target) => Read(c =>
    {
        if (Native(focused) is not { } f || Native(target) is not { } t) return FocusRelation.Unknown;
        string focusedKey = focused!.Key, targetKey = UiaClient.Key(t);
        if (focusedKey.Length > 0 ? focusedKey == targetKey : c.Same(f, t)) return FocusRelation.Same;
        return HasAncestor(c, f, targetKey) ? FocusRelation.Inside : HasAncestor(c, t, focusedKey) ? FocusRelation.Around : FocusRelation.Different;
    }, FocusRelation.Unknown);

    private static bool HasAncestor(UiaClient c, IUIAutomationElement e, string key)
    {
        for (int i = 0; i < 4 && key.Length > 0; i++)
        {
            if (WindowOf(e) is { IsNull: false } h && Win.Root(h) == h || c.Parent(e) is not { } parent) return false;
            if (UiaClient.Key(parent) == key) return true;
            e = parent;
        }
        return false;
    }

    public Task<bool?> IsInsideWebPageAsync(object element) => Read<bool?>(c =>
        Native(element) is { } e && c.Read(e) is { } node && Locate(c, node) is { } place ? place.Path.Any(n => n.Role == "AXWebArea") : null, null);

    public Task<bool?> StartsProgramAsync(PointD? point)
    {
        var window = point is { } p ? WindowAt(p) : default;
        if (window.IsNull || Win.Pid(window) == Win.OwnPid) window = Win.Root(tracker.OwnWindowInFront ? (HWND)tracker.Target : Win.Foreground);
        if (!FolderItems.IsFolderWindow(window)) return Task.FromResult<bool?>(false);
        return Read<bool?>(c => (point is { } at ? c.At(at) : c.Focused()) is { } e ? FolderItems.StartsProgram(c, e, window, point is null) : null, null, KeyTargetMs);
    }

    public Task<TextState?> TextStateAsync(object element) => Read(_ => Native(element) is { } e ? State(e) : null, null);

    private static TextState? State(IUIAutomationElement e) => UiaClient.Try(() =>
    {
        int? length = null, start = null, selected = null;
        if (e.CurrentIsPassword != 0) return null;
        if (e.GetCurrentPropertyValueEx(UIA_PropertyIds.UIA_ValueValuePropertyId, 1) is string value) length = value.Length;
        if (UiaText.Pattern(e) is { } text)
        {
            var document = text.DocumentRange;
            if (length is null && document.GetText(MaxText + 1) is { Length: <= MaxText } all) length = all.Length;
            if (length is <= MaxText && text.GetSelection() is { Length: > 0 } ranges)
            {
                var selection = ranges.GetElement(0);
                selected = selection.GetText(MaxText).Length;
                document.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, selection, TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
                start = document.GetText(MaxText).Length;
            }
        }
        return length is null && start is null ? null : new TextState(length, start, selected);
    });

    /// <summary>For InputController: notices when a paste has landed.</summary>
    public async Task<IPasteProbe?> PasteProbeAsync() =>
        await Read(c => Focus(c).Node is { } node && State((IUIAutomationElement)node.Native!) is { } state ? new Probe(this, node.Native!, state) : null, null);

    private sealed class Probe(UiaAccess access, object element, TextState before) : IPasteProbe
    {
        // Half, because apps drop characters (line breaks in a single-line field), and earlier keys may still be coming in.
        public async Task<bool> WaitForInsertionAsync(int count, TimeSpan timeout)
        {
            int needed = Math.Max(1, count / 2);
            for (long start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start) < timeout;)
            {
                await Task.Delay(50);
                if (await access.TextStateAsync(element) is not { } now) continue;
                if (now.Length is { } length && before.Length is { } old ? length - (old - (before.Selected ?? 0)) >= needed : now.Start - before.Start >= needed) return true;
            }
            return false;
        }
    }

    /// <summary>A press that opens a modal window may answer only when that closes; a time-out therefore counts as pressed. On a thread of its own,
    /// so the next read doesn't wait for it.</summary>
    public Task<PressOutcome> PressAsync(object element) => presser.Run(() =>
    {
        if (Native(element) is not { } e) return PressOutcome.Unsupported;
        try
        {
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_InvokePatternId) is IUIAutomationInvokePattern invoke) invoke.Invoke();
            else if (e.GetCurrentPattern(UIA_PatternIds.UIA_ExpandCollapsePatternId) is IUIAutomationExpandCollapsePattern { CurrentExpandCollapseState: ExpandCollapseState.ExpandCollapseState_Collapsed } menu) menu.Expand();
            else if (e.GetCurrentPattern(UIA_PatternIds.UIA_TogglePatternId) is IUIAutomationTogglePattern toggle) toggle.Toggle();
            else return PressOutcome.Unsupported;
            return PressOutcome.Performed;
        }
        catch (Exception x) when (UiaClient.IsTimeout(x) || x is UiaTimeoutException) { return PressOutcome.Performed; }
        catch (Exception x) when (UiaClient.IsFailure(x)) { return PressOutcome.Failed; }
    });

    // ---- Consent

    public Task<ConsentRead> CaptureAsync(ConsentRequest request)
    {
        var front = request.ExpectedApp ?? Front;
        return Read(c => Capture(c, request, front), ConsentRead.Unverifiable(ConsentStopReason.Unverifiable), ConsentMs);
    }

    private static ConsentRead Capture(UiaClient c, ConsentRequest r, FrontApp? front)
    {
        var unverifiable = ConsentRead.Unverifiable(ConsentStopReason.Unverifiable);
        var changed = ConsentRead.Unverifiable(ConsentStopReason.Changed);
        if (front is null || front.Pid <= 0 || front.Pid == Win.OwnPid) return unverifiable;

        UiNode? element = null;
        if (r.Element is not null && (Native(r.Element) is not { } e || (element = c.Read(e)) is null)) return unverifiable;
        if (element is null && r.Point is { } point && (Win.Pid(WindowAt(point)) == Win.OwnPid || c.At(point) is not { } hit || (element = c.Read(hit)) is null)) return unverifiable;
        if (r.IsKeyAction)
        {
            if (Focus(c) is not (FocusKind.Element, { } focused)) return unverifiable;
            if (element is not null && element.Key != focused.Key) return changed;
            element = focused;
        }

        Place? place = null;
        if (element is not null)
        {
            if ((place = Locate(c, element)) is null) return unverifiable;
            if (AppOf(place.Window) != front.Pid) return changed;
        }
        // The dialog the action is in, else its window; a menu acts on the window it belongs to.
        var window = place is null || (place.Surface is null && IsMenuWindow(place.Window)) ? FrontWindow(front.Pid) : place.Window;
        window = Active(window);
        if (window.IsNull && !r.AllowMissingWindow) return unverifiable;

        var fields = new List<ConsentField>();
        var texts = new List<string>();
        IEnumerable<string> compared = [];
        string? title = null, identity = null;
        bool complete = true;
        if (!window.IsNull)
        {
            var surface = place?.Surface is { } s && place.Window == window ? s : c.FromWindow(window) is { } w ? c.Read(w) : null;
            if (surface is null || c.ReadTree((IUIAutomationElement)surface.Native!) is not { } tree) return unverifiable;
            // A dialog drawn inside the window gets the keys and hides what is behind it.
            bool isDialog = place?.Surface is not null && surface == place.Surface || IsModal(window);
            if (surface != place?.Surface && FindDialog(tree) is { } inner) { surface = tree = inner; isDialog = true; }
            title = Roles.Clean(tree.Name, 200) is { Length: > 0 } name ? name : Win.Title(window);
            identity = $"{front.Pid}:{(nint)window}:{surface.Key}:{surface.AutomationId}";
            if (r.Operation == ConsentOperation.Send && element?.Role is "AXTextArea" or "AXTextField" && element.Subrole != "AXSearchField" && place?.Surface is null && surface.Key == tree.Key
                && FindDialog(tree) is null && RiskGate.IsMessagingApp(front.AppId, front.Name) && ChatSend(element, r, front, title, identity) is { } chat) return ConsentRead.Verified(chat);
            if (r is { Operation: ConsentOperation.Send, IsPlainReturn: true } && QuickSwitcher.Knows(front.AppId) && place is not null && Jump(c, place, r, front, window) is { } jump) return jump;
            if (!r.IsKeyAction && element is not null && place is not null && SendStart.Could(r.Operation, element.Role, Info(element).Label)
                && Start(c, place, surface, r, front, title, identity) is { } start) return ConsentRead.Verified(start);
            var seen = new HashSet<string>();
            var screens = KnownApps.TerminalAppIds.Contains(KnownApps.Canonical(front.AppId) ?? "") ? new List<UiNode>() : null;
            complete = Collect(tree, r.Salt, fields, texts, seen, screens);
            // A terminal goes on printing: what counts there is the line the keys go to. Another pane is none of this step's business.
            if (screens?.FirstOrDefault(n => n.Key == element?.Key) is { } screen)
            {
                var line = UiaClient.Try(() => UiaText.CaretLine((IUIAutomationElement)screen.Native!, MaxText));
                if (line is null) AddField(screen, r.Salt, fields);
                else if (line.Length > 0) fields.Add(new(ConsentFieldKind.Other, Info(screen).Label, line, false, true, r.Salt));
            }
            compared = isDialog ? texts : [.. Nearby(tree, element, r.IsKeyAction, texts), .. texts.Where(t => RiskGate.Warning(t) is not null)];
            // Fields that are scrolled out of view, such as the recipient of a long letter.
            foreach (var hidden in c.Find((IUIAutomationElement)surface.Native!, UIA_ControlTypeIds.UIA_EditControlTypeId, UIA_ControlTypeIds.UIA_ComboBoxControlTypeId).Where(n => !seen.Contains(n.Key)))
                AddField(hidden, r.Salt, fields);

            if (r is { IsKeyAction: true, KeyName: { } key } && element is not null && LiveKeyCheck.DefaultButtonCounts(key, Info(element)) && !place!.Path.Any(n => n.Role == "AXWebArea")
                && DefaultButton(c, surface, window) is { } button)
                fields.Add(new(ConsentFieldKind.Other, "default-button", $"{button.Role}|{button.Label}|{button.Enabled}", false, true, r.Salt));
        }

        if (r is { Operation: ConsentOperation.Delete, IsKeyAction: true } && front.AppId == "explorer")
        {
            // The list stays the same element when other files are selected in it.
            if (element is null || SelectedFiles.Of(c, place!.Path, place.Window) is not { Count: > 0 and <= MaxFiles } files) return unverifiable;
            fields.AddRange(files.Select(f => new ConsentField(ConsentFieldKind.File, "", f, false, true, r.Salt)));
        }

        fields.AddRange(ConsentGuard.ExtractStaticFields(texts, r.Salt));
        if (r.TypedText is { } typed) fields.Add(new(ConsentFieldKind.Content, "", typed, r.TypedTextIsSensitive, true, r.Salt));
        var dialogText = ElementLayers.DialogText(title, texts);
        return ConsentRead.Verified(new(r.Operation, new()
        {
            AppName = front.Name, AppId = front.AppId, Pid = front.Pid, WindowTitle = title is null ? null : ChatField.Title(title), WindowIdentity = identity, ElementRole = element?.Role, ElementId = r.ElementId,
            ElementLabel = element is null ? null : Info(element).Label is { Length: > 0 } label ? label : null, ElementIdentifier = element?.AutomationId,
            ElementIdentityKey = element is null ? null : $"{front.Pid}:{element.Key}:{element.AutomationId}",
        }, r.Salt, r.Detail, r.Payload, fields, dialogText is null ? null : RiskGate.Warning(dialogText), string.Concat(compared.Select(t => $"{t.Length}:{t}")), complete, r.IsRisky));
    }

    /// <summary>The texts that say what a button outside a dialog is about: those of the smallest part of the window around it that has any. When that is the whole page or
    /// window, or a long list, only the heading above it, else the text before it: the rest lives on by itself (messages, counters, clocks). For keys the field itself
    /// counts, with its value. All texts when the element isn't found.</summary>
    private static List<string> Nearby(UiNode tree, UiNode? element, bool isKey, List<string> all)
    {
        if (element is null || isKey && element.Role is "AXTextArea" or "AXTextField" or "AXComboBox") return [];
        var near = new List<string>();
        string? heading = null, before = null;
        bool passed = false;
        void Texts(UiNode n)
        {
            if (n.Key == element.Key) { passed = true; return; } // Its label is compared by itself.
            if (n.Role is "AXStaticText" or "AXHeading" && (n.Name.Trim() is { Length: > 0 } name ? name : n.Value) is { Length: > 0 } text)
            {
                near.Add(text);
                if (!passed && n.Role == "AXHeading") heading = text;
                if (!passed) before = text;
            }
            foreach (var child in n.Children()) Texts(child);
        }
        bool Find(UiNode n)
        {
            if (n.Key == element.Key) return true;
            if (!n.Children().Any(Find)) return false;
            if (near.Count > 0) return true;
            Texts(n);
            if (near.Count > MostNearby || n.Role == "AXWebArea" || n.Key == tree.Key) near = (heading ?? before) is { } title ? [title] : near;
            return true;
        }
        return Find(tree) ? near : all;
    }

    /// <summary>Return in Discord's Ctrl+K list. Null: the focus isn't in that list, or in its field.</summary>
    private static ConsentRead? Jump(UiaClient c, Place place, ConsentRequest r, FrontApp front, HWND window)
    {
        // While something is typed the focus is on the highlighted result, else in the field beside the list.
        int list = place.Path.FindIndex(n => n.AutomationId == QuickSwitcher.ResultsId), at = list < 0 ? 1 : list + 1;
        if (at >= place.Path.Count - 1 || c.ReadTree((IUIAutomationElement)place.Path[at].Native!) is not { } box) return null;
        var all = new List<UiNode>();
        void Walk(UiNode n) { if (all.Count > MaxNodes) return; all.Add(n); foreach (var child in n.Children()) Walk(child); }
        Walk(box);
        if (all.Where(n => n.AutomationId == QuickSwitcher.ResultsId).ToList() is not [var results]) return null;
        var unverifiable = ConsentRead.Unverifiable(ConsentStopReason.Unverifiable);
        // Its one field is what was searched for. With any other field this is something else, where Return might send.
        if (all.Count > MaxNodes || all.Where(n => n.Role is "AXTextField" or "AXTextArea" or "AXSecureTextField" or "AXComboBox").ToList() is not [{ Role: "AXTextField" or "AXComboBox" } field]) return unverifiable;
        var options = new List<UiNode>();
        void Gather(UiNode n) { if (n.AutomationId.StartsWith(QuickSwitcher.OptionPrefix, StringComparison.Ordinal)) options.Add(n); foreach (var child in n.Children()) Gather(child); }
        Gather(results);
        if (place.Element.Key != field.Key && options.All(o => o.Key != place.Element.Key)) return unverifiable;
        if (QuickSwitcher.Highlighted([.. options.Select(o => new QuickSwitcher.Option(o.AutomationId, Info(o).Label, o.Key == place.Element.Key, o.Selected))]) is not { } target) return unverifiable;
        var fields = new List<ConsentField> { new(ConsentFieldKind.Recipient, "", target.Label, false, true, r.Salt), new(ConsentFieldKind.Other, "", field.FullValue ?? "", false, field.FullValue is not null, r.Salt) };
        return ConsentRead.Verified(new(ConsentOperation.Open, new()
        {
            AppName = front.Name, AppId = front.AppId, Pid = front.Pid, WindowTitle = box.Name, WindowIdentity = $"{front.Pid}:{(nint)window}:{QuickSwitcher.ResultsId}", ElementRole = "AXRow",
            ElementLabel = target.Label, ElementIdentifier = target.Id,
        }, r.Salt, r.Detail, r.Payload, fields, isRisky: r.IsRisky));
    }

    /// <summary>A click on "Send message to Ala" and the like while nothing is written: the approval is about this very button, in this window or dialog. The rest of
    /// the page lives on by itself. Null: there is a text, or it isn't certain that there is none.</summary>
    private static ConsentSnapshot? Start(UiaClient c, Place place, UiNode surface, ConsentRequest r, FrontApp front, string title, string identity)
    {
        var element = place.Element;
        bool isLink = element.Role == "AXLink";
        // In a browser the whole page counts, but not the address bar around it.
        var root = place.Path.LastOrDefault(n => n.Role == "AXWebArea") ?? place.Path[^1];
        if (c.TryFind((IUIAutomationElement)root.Native!, UIA_ControlTypeIds.UIA_EditControlTypeId, UIA_ControlTypeIds.UIA_ComboBoxControlTypeId) is not { } inputs) return null;
        var fields = new List<ConsentField>();
        foreach (var n in inputs)
        {
            var label = Info(n).Label;
            var value = n.Role == "AXComboBox" ? n.FullValue ?? "" : n.FullValue ?? UiaClient.Try(() => UiaText.Visible((IUIAutomationElement)n.Native!, MaxText));
            if (SendStart.IsDraft(n.Role, n.Subrole, label, value, isLink)) return null;
            // Who an invitation goes to, for example.
            if (!isLink && ChatField.HasText(value) && ConsentGuard.ClassifyField(label, n.Role, n.Subrole).Kind == ConsentFieldKind.Recipient) fields.Add(new(ConsentFieldKind.Recipient, label, value, false, true, r.Salt));
        }
        var dialog = place.Surface is null ? null : Text(c, surface);
        return new(ConsentOperation.Click, new()
        {
            AppName = front.Name, AppId = front.AppId, Pid = front.Pid, WindowTitle = ChatField.Title(title), WindowIdentity = identity, ElementRole = element.Role, ElementId = r.ElementId,
            ElementLabel = Info(element).Label, ElementIdentifier = element.AutomationId, ElementIdentityKey = $"{front.Pid}:{element.Key}:{element.AutomationId}",
        }, r.Salt, L10n.Tr("risk.consent.no_text"), r.Payload, fields, dialog is null ? null : RiskGate.Warning(dialog), dialog, isRisky: r.IsRisky);
    }

    /// <summary>What Return sends in a chat: the text in the field, to the conversation the field belongs to. The rest of the window lives on by itself (new
    /// messages, "is typing", counters, calls), so it can neither be part of the approval nor of the check. Null: the field doesn't tell the conversation.</summary>
    private static ConsentSnapshot? ChatSend(UiNode field, ConsentRequest r, FrontApp front, string title, string identity)
    {
        var label = Info(field).Label;
        if (ChatField.Recipient(label) is not { } recipient) return null;
        var fields = new List<ConsentField> { new(ConsentFieldKind.Recipient, "", recipient, false, true, r.Salt) };
        // `set` replaces what is there; a key or a paste sends it along.
        if (r.IsKeyAction)
        {
            var written = field.FullValue ?? UiaClient.Try(() => UiaText.Visible((IUIAutomationElement)field.Native!, MaxText));
            if (written is null || ChatField.HasText(written) || ChatField.IsBlank(r.TypedText)) fields.Add(new(ConsentFieldKind.Content, "", ChatField.HasText(written) ? written : null, false, ChatField.HasText(written), r.Salt));
        }
        if (!ChatField.IsBlank(r.TypedText)) fields.Add(new(ConsentFieldKind.Content, "", r.TypedText, r.TypedTextIsSensitive, true, r.Salt));
        return new(r.Operation, new()
        {
            AppName = front.Name, AppId = front.AppId, Pid = front.Pid, WindowTitle = ChatField.Title(title), WindowIdentity = identity, ElementRole = field.Role, ElementId = r.ElementId,
            ElementLabel = label, ElementIdentifier = field.AutomationId, ElementIdentityKey = $"{front.Pid}:{field.Key}:{field.AutomationId}",
        }, r.Salt, r.Detail, r.Payload, fields, isRisky: r.IsRisky);
    }

    private static HWND FrontWindow(int pid)
    {
        var front = Win.Root(Win.Foreground);
        return AppOf(front) == pid ? front : Win.TopLevel(h => Win.IsAppWindow(h) && !PInvoke.IsIconic(h) && AppOf(h) == pid).FirstOrDefault();
    }

    private static UiNode? FindDialog(UiNode tree)
    {
        foreach (var child in tree.Children())
            if ((ElementLayers.Layer(child.Role, child.Subrole) == ElementLayer.Dialog ? child : FindDialog(child)) is { } found) return found;
        return null;
    }

    /// <summary>Everything visible comes in one round trip, so the limits only guard against endless trees. False: something is missing.</summary>
    /// <param name="screens">For a terminal: takes its screens, which aren't fields to compare whole.</param>
    private static bool Collect(UiNode root, byte[] salt, List<ConsentField> fields, List<string> texts, HashSet<string> seen, List<UiNode>? screens)
    {
        var queue = new Queue<UiNode>([root]);
        for (int visited = 0; queue.TryDequeue(out var n); visited++)
        {
            if (visited >= MaxNodes) return false;
            seen.Add(n.Key);
            if (screens is not null && n is { Role: "AXTextArea", FullValue: null }) screens.Add(n);
            else if (FormRoles.Contains(n.Role) || n.Subrole is "AXSearchField" or "AXSecureTextField") AddField(n, salt, fields);
            else if (n.Role is "AXStaticText" or "AXHeading" && (n.Name.Trim() is { Length: > 0 } name ? name : n.Value) is { Length: > 0 } text) texts.Add(text);
            foreach (var child in n.Children()) queue.Enqueue(child);
        }
        return true;
    }

    private static void AddField(UiNode n, byte[] salt, List<ConsentField> fields)
    {
        var label = Info(n).Label;
        var (kind, sensitive) = ConsentGuard.ClassifyField(label, n.Role, n.Subrole);
        // Neither length nor presence can verify the exact contents of a protected field.
        if (sensitive) { fields.Add(new(kind, label, null, true, false, salt)); return; }
        var e = (IUIAutomationElement)n.Native!;
        string? value = n.FullValue ?? n.Role switch
        {
            "AXPopUpButton" or "AXComboBox" => UiaClient.Try(() => e.GetCurrentPattern(UIA_PatternIds.UIA_SelectionPatternId) is IUIAutomationSelectionPattern p && p.GetCurrentSelection() is { Length: > 0 } s ? s.GetElement(0).CurrentName : null) ?? "",
            "AXTextArea" or "AXTextField" => UiaClient.Try(() => UiaText.Visible(e, MaxText)),
            _ => "",
        };
        if (value is not "" || kind != ConsentFieldKind.Other) fields.Add(new(kind, label, value, false, value is not null, salt));
    }

    public void Dispose() { worker.Dispose(); presser.Dispose(); }
}

/// <summary>The files that Delete in File Explorer or on the desktop would remove.</summary>
internal static class SelectedFiles
{
    /// <summary>Full paths; null when they can't be told for sure.</summary>
    public static List<string>? Of(UiaClient c, IReadOnlyList<UiNode> path, HWND window)
    {
        var selected = path.Select(n => UiaClient.Try(() => ((IUIAutomationElement)n.Native!).GetCurrentPattern(UIA_PatternIds.UIA_SelectionPatternId)) as IUIAutomationSelectionPattern).FirstOrDefault(p => p is not null);
        if (UiaClient.Try(() => selected?.GetCurrentSelection()) is not { Length: > 0 } items) return null;
        var names = new List<string>();
        for (int i = 0; i < items.Length; i++) names.Add(UiaClient.Try(() => items.GetElement(i).CurrentName) ?? "");
        if (Win.ClassName(window) is "Progman" or "WorkerW") return [.. names.Select(n => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), n))];

        // Each tab of an Explorer window is a shell window of its own; the visible one is the one with this very selection.
        List<string>? match = null;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic? tab in shell.Windows())
            {
                if (tab is null || (nint)(long)tab.HWND != window) continue;
                var paths = new List<string>();
                foreach (dynamic item in tab.Document.SelectedItems()) paths.Add((string)item.Path);
                if (paths.Count != names.Count || !names.All(n => paths.Any(p => Path.GetFileName(p.TrimEnd('\\')).StartsWith(n, StringComparison.OrdinalIgnoreCase)))) continue;
                if (match is not null && !match.SequenceEqual(paths)) return null;
                match = paths;
            }
        }
        catch (Exception e) when (UiaClient.IsFailure(e) || e is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
        return match;
    }
}
