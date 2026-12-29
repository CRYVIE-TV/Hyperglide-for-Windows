using Hyperglide.Core;
using Interop.UIAutomationClient;
namespace Hyperglide.Platform;

internal sealed record WindowReading(List<WalkedElement> Elements, bool Truncated, bool Available)
{
    public IReadOnlyList<LeftOutPart> LeftOut { get; init; } = [];
    public IReadOnlyList<string> OutOfView { get; init; } = [];
    /// <summary>Null when the tree wasn't read to its end.</summary>
    public IReadOnlyList<UIElementInfo>? Whole { get; init; }
}

/// <summary>Reads one app window with its menus, popups and dialogs, on its own thread and within a time limit.</summary>
internal sealed class WindowReader : IDisposable
{
    /// <summary>For one whole reading; upstream's budget. A tree that doesn't come in one piece in time is read level by level for as long again.</summary>
    private const int BudgetMs = 180, WholeTreeMs = 350, WebStartMs = 1500, MinimumMs = 50;
    private readonly WorkerThread worker = new("Hyperglide perception", ThreadPriority.AboveNormal);
    private UiaClient? client;
    /// <summary>Windows whose tree was too big for one round trip.</summary>
    private readonly Dictionary<nint, long> big = [];
    private readonly HashSet<nint> webReady = [];

    private UiaClient Client => client ??= new(300, WholeTreeMs);

    /// <summary>Chromium and Electron build their accessibility tree only once somebody asks.</summary>
    public void Prepare(nint window)
    {
        if (!IsChromium((HWND)window) || !Elevation.CanControl((int)Win.Pid((HWND)window))) return;
        _ = worker.Run(() =>
        {
            if (webReady.Contains(window)) return;
            try
            {
                Client.TransactionTimeout = WholeTreeMs;
                if (Client.FromWindow((HWND)window) is { } e) Client.Read(e)?.Children();
            }
            catch (UiaTimeoutException) { }
        });
    }

    public Task<WindowReading> ReadAsync(nint window, RectD display, RectD screens, CancellationToken cancel, string? find = null) =>
        worker.Run(() => Read((HWND)window, display, screens, cancel, find));

    private WindowReading Read(HWND window, RectD display, RectD screens, CancellationToken cancel, string? find)
    {
        long start = Stopwatch.GetTimestamp();
        double Elapsed() => Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        uint pid = Win.Pid(window);
        // A hung window answers nothing: don't wait for the timeout to learn that.
        if (cancel.IsCancellationRequested || PInvoke.IsHungAppWindow(window)) return new([], true, false);
        try
        {
            var span = PerfTrace.Shared.Begin(PerfStage.PerceptionAxRead);
            var roots = Roots(window, cancel);
            PerfTrace.Shared.End(span);
            if (roots.Count == 0) return new([], true, false);
            span = PerfTrace.Shared.Begin(PerfStage.PerceptionAxWalk);
            double limit = Math.Max(BudgetMs * 2, Elapsed() + MinimumMs + BudgetMs);
            var walk = new ElementWalk(display, screens, () => cancel.IsCancellationRequested || Elapsed() > limit, find is null ? null : ElementFinder.Words(find));
            var elements = walk.Run(roots);
            PerfTrace.Shared.End(span);
            return new([.. elements.Select(WithExtraText)], walk.Truncated, true) { LeftOut = walk.LeftOut, OutOfView = walk.OutOfView, Whole = walk.WasCut ? null : walk.Whole };
        }
        catch (UiaTimeoutException) { return new([], true, false); }
    }

    private List<WalkRoot> Roots(HWND window, CancellationToken cancel)
    {
        var roots = new List<WalkRoot>();
        uint pid = Win.Pid(window);
        bool chromium = IsChromium(window), first = chromium && !webReady.Contains(window);
        if (Tree(window) is not { } main) return roots;
        // The page of a browser that was never asked before comes a little later.
        for (long start = Stopwatch.GetTimestamp(); first && !HasPage(main) && Stopwatch.GetElapsedTime(start).TotalMilliseconds < WebStartMs && !cancel.IsCancellationRequested;)
        {
            Thread.Sleep(80);
            if (Tree(window) is { } again) main = again;
        }
        if (chromium) webReady.Add(window);
        roots.Add(new(main, RootKind.Window, IsDialog(window, main) ? ElementLayer.Dialog : null));

        foreach (var h in Win.TopLevel(h => h != window && Win.IsShown(h) && Win.Pid(h) is var p && p != Win.OwnPid && (p == pid || Win.RootOwner(h) == window)).Take(24))
        {
            var kind = Classify(h, window);
            if (kind is null) continue;
            try
            {
                if (Tree(h) is not { } node || node.UsableFrame is null) continue;
                var layer = kind == RootKind.Dialog ? ElementLayer.Dialog : LooksLikeMenu(h, node) ? ElementLayer.Menu : ElementLayer.Popover;
                roots.Add(new(node, kind.Value, layer));
            }
            catch (UiaTimeoutException) { }
            if (roots.Count >= 8) break;
        }
        return roots;
    }

    private UiNode? Tree(HWND h)
    {
        if (Client.FromWindow(h) is not { } element) return null;
        if (!big.TryGetValue(h, out long until) || Environment.TickCount64 > until)
        {
            Client.TransactionTimeout = WholeTreeMs;
            try { return Client.ReadTree(element); }
            catch (UiaTimeoutException) when (!PInvoke.IsHungAppWindow(h)) { big[h] = Environment.TickCount64 + 60_000; }
        }
        Client.TransactionTimeout = BudgetMs;
        return Client.ReadLevels(element);
    }

    /// <summary>A Chromium window, or one with a WebView in it.</summary>
    private static bool IsChromium(HWND h)
    {
        static bool Is(HWND w) => Win.ClassName(w).StartsWith("Chrome_", StringComparison.Ordinal);
        if (Is(h)) return true;
        bool found = false;
        PInvoke.EnumChildWindows(h, (child, _) => { found = Is(child); return !found; }, 0);
        return found;
    }
    private static bool HasPage(UiNode n) => n.Role == "AXWebArea" ? n.Children().Count > 0 : n.Children().Any(HasPage);

    /// <summary>A modal dialog has a caption and an owner that it blocks. "#32770" is the class of every classic dialog box.</summary>
    private static bool IsDialog(HWND h, UiNode node) => Win.Owner(h) is { IsNull: false } owner && (!PInvoke.IsWindowEnabled(owner) || Win.ClassName(h) == "#32770") || node.Subrole == "AXDialog";

    private static RootKind? Classify(HWND h, HWND window)
    {
        var name = Win.ClassName(h);
        if (name is "tooltips_class32" or "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "IME" or "MSCTFIME UI") return null;
        if (name is "#32768" or "ComboLBox") return RootKind.Popup;
        var style = Win.Style(h);
        var frame = Win.Frame(h);
        if (frame.Width < 8 || frame.Height < 8 || Win.ExStyle(h).HasFlag(WINDOW_EX_STYLE.WS_EX_TRANSPARENT)) return null;
        bool caption = (style & WINDOW_STYLE.WS_CAPTION) == WINDOW_STYLE.WS_CAPTION, owned = Win.RootOwner(h) == Win.RootOwner(window);
        if (!caption && style.HasFlag(WINDOW_STYLE.WS_POPUP) && IsAbove(h, window)) return RootKind.Popup;
        return caption && owned && !Win.Owner(h).IsNull && IsAbove(h, window) ? RootKind.Dialog : null;
    }

    private static bool IsAbove(HWND a, HWND b)
    {
        for (var h = b; !h.IsNull; h = PInvoke.GetWindow(h, GET_WINDOW_CMD.GW_HWNDPREV)) if (h == a) return true;
        return false;
    }

    private static bool LooksLikeMenu(HWND h, UiNode node)
    {
        if (Win.ClassName(h) is "#32768" or "ComboLBox") return true;
        IReadOnlyList<UiNode> level = [node];
        for (int depth = 0; depth < 5 && level.Count is > 0 and < 60; depth++)
        {
            if (level.Any(n => n.Role is "AXMenu" or "AXMenuItem")) return true;
            if (depth > 0 && level.All(n => n.Role is "AXList" or "AXRow")) return true;
            level = [.. level.SelectMany(n => n.Children())];
        }
        return false;
    }

    /// <summary>What takes a call of its own: the choice of a closed drop-down list, and the last visible lines of a terminal, which has text but no value.</summary>
    private static WalkedElement WithExtraText(WalkedElement e)
    {
        if (e.Info.Role is not ("AXTextArea" or "AXPopUpButton") || !string.IsNullOrEmpty(e.Info.Value) || e.Node.Native is not IUIAutomationElement native) return e;
        try
        {
            if (e.Info.Role == "AXPopUpButton")
            {
                var chosen = UiaClient.Try(() => native.GetCurrentPattern(UIA_PatternIds.UIA_SelectionPatternId) is IUIAutomationSelectionPattern p && p.GetCurrentSelection() is { Length: > 0 } s ? s.GetElement(0).CurrentName : null);
                return Roles.Clean(chosen) is { Length: > 0 } name && name != e.Info.Label ? e with { Info = e.Info with { Value = name, ValueLength = name.Length } } : e;
            }
            if (e.Info.Value is not null) return e;
            var text = UiaClient.Try(() => UiaText.Visible(native, 20_000))?.TrimEnd();
            return text is null ? e : e with { Info = e.Info with { Value = text.Length <= Roles.ValueLimit ? text : text[^Roles.ValueLimit..], ValueLength = text.Length } };
        }
        catch (UiaTimeoutException) { return e; }
    }

    public void Dispose() => worker.Dispose();
}

internal static class UiaText
{
    public static IUIAutomationTextPattern? Pattern(IUIAutomationElement e) => e.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) as IUIAutomationTextPattern;

    public static string? Visible(IUIAutomationElement e, int limit)
    {
        if (Pattern(e)?.GetVisibleRanges() is not { } ranges) return null;
        var text = new StringBuilder();
        for (int i = 0; i < ranges.Length && text.Length < limit; i++) text.Append(ranges.GetElement(i).GetText(limit - text.Length));
        return text.ToString();
    }

    /// <summary>The whole line the caret is in, also when it is wrapped; of a longer one the `limit` characters before the caret. Null when the app doesn't tell where the caret is, or what is right before it.</summary>
    public static string? CaretLine(IUIAutomationElement e, int limit)
    {
        if (Pattern(e) is not { } text || text.GetSelection() is not { Length: > 0 } selection || text.GetVisibleRanges() is not { Length: > 0 } visible) return null;
        var caret = selection.GetElement(0);
        IUIAutomationTextRange before = visible.GetElement(0).Clone(), after = visible.GetElement(visible.Length - 1).Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, caret, TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
        after.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, caret, TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
        string head = before.GetText(limit), tail = after.GetText(limit);
        if (head.Length >= limit)
        {
            // The text is read from its beginning: what counts is its end.
            before.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, before, TextPatternRangeEndpoint.TextPatternRangeEndpoint_End);
            if (before.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, TextUnit.TextUnit_Character, -limit) == 0) return null;
            head = before.GetText(-1);
        }
        int end = tail.AsSpan().IndexOfAny('\r', '\n');
        return (head[(head.LastIndexOfAny(['\r', '\n']) + 1)..] + (end < 0 ? tail : tail[..end])).TrimEnd();
    }
}
