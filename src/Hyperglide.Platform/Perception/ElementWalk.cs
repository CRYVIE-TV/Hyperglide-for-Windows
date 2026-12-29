using Hyperglide.Core;
namespace Hyperglide.Platform;

internal enum RootKind
{
    /// <summary>The window being used.</summary>
    Window,
    /// <summary>A menu, drop-down list or flyout in a window of its own.</summary>
    Popup,
    /// <summary>Another dialog or tool window of the same app.</summary>
    Dialog,
}
internal sealed record WalkRoot(UiNode Node, RootKind Kind, ElementLayer? Layer = null);
internal sealed record WalkedElement(UIElementInfo Info, UiNode Node);

/// <summary>Turns the element tree into the observation's list: breadth first, layers first, under a visit and time limit, then picked by
/// priority and put in reading order. Upstream's PerceptionAXTraversal.</summary>
/// <param name="wanted">Words that `find` looks for: what fits them comes first, and what is scrolled away is noted.</param>
internal sealed class ElementWalk(RectD display, RectD screens, Func<bool> outOfTime, string[]? wanted = null)
{
    private const int MaxDepth = 60, MaxVisits = 4000, MaxElements = 220, MaxTexts = 80, MaxMenuItems = 150, MaxLayerElements = 120, MaxDialogTexts = 40, MaxLabelDistance = 3, MaxTimeouts = 3;
    private const double LineTolerance = 8;

    private sealed record Item(UiNode Node, int Depth, RectD Clip, string ParentLabel, Candidate? Owner, int OwnerDistance, bool InMenu, bool InMenuBar, ElementLayer? Layer, DialogText? Dialog, RootKind? Root, string? Page = null, int Region = 0, string? Away = null);
    private sealed class DialogText { public string? Title; public readonly List<string> Texts = []; }
    private sealed class Candidate
    {
        public required UiNode Node;
        public required string Role, Label;
        public string? Value, Page;
        public RectD Frame;
        public bool IsMenuBar, InMenu, NeedsLabel;
        public int Region;
        public ElementTier Tier;
        public ElementLayer? Layer;
        public DialogText? Dialog;
    }

    private readonly Queue<Item> queue = new(), layerQueue = new();
    private readonly HashSet<string> seen = [];
    private readonly List<Candidate> found = [];
    /// <summary>The parts of the window: 0 is all of it. Split: it was divided into others, and what is left in it is only their frame.</summary>
    private readonly List<(RectD Frame, bool IsSplit)> regions = [(display, false)];
    private RectD window = display;
    private int timeouts;
    /// <summary>Something isn't in the list. WasCut: the tree wasn't even read to its end.</summary>
    public bool Truncated { get; private set; }
    public bool WasCut { get; private set; }
    /// <summary>Where things were left out for lack of room.</summary>
    public IReadOnlyList<LeftOutPart> LeftOut { get; private set; } = [];
    /// <summary>What `find` met outside of the view.</summary>
    public List<string> OutOfView { get; } = [];
    /// <summary>Every control and text found, also those that didn't fit.</summary>
    public IReadOnlyList<UIElementInfo> Whole { get; private set; } = [];
    /// <summary>The elements behind Whole. For measuring.</summary>
    internal IEnumerable<string> Keys => found.Select(c => c.Node.Key);
    private const int MaxRegions = 14, MaxOutOfView = 12;

    public List<WalkedElement> Run(IEnumerable<WalkRoot> roots)
    {
        // Popups first: they are on top and take the clicks.
        foreach (var r in roots.OrderBy(r => r.Kind == RootKind.Popup ? 0 : 1))
        {
            bool menu = r.Layer == ElementLayer.Menu;
            if (r.Kind == RootKind.Window && r.Node.UsableFrame is { } whole) regions[0] = (window = whole.Intersection(display), false);
            var dialog = r.Layer is not null && !menu ? new DialogText { Title = Roles.Clean(r.Node.Name) } : null;
            Enqueue(new(r.Node, 0, r.Kind == RootKind.Window ? display : screens, "", null, 0, menu, false, r.Layer, dialog, r.Kind));
        }
        for (int visits = 0; layerQueue.Count + queue.Count > 0; visits++)
        {
            if (visits >= MaxVisits || timeouts >= MaxTimeouts || outOfTime()) { Truncated = WasCut = true; break; }
            Visit((layerQueue.Count > 0 ? layerQueue : queue).Dequeue());
        }
        return Finish();
    }

    private void Enqueue(Item item)
    {
        if (item.Node.Key.Length > 0 && !seen.Add(item.Node.Key)) return;
        (item.Layer is null ? queue : layerQueue).Enqueue(item);
    }

    private void Visit(Item item)
    {
        var node = item.Node;
        var role = node.Role;
        bool? holdsControls = node.IsDocument && role == "AXTextArea" ? DocumentArea.HoldsControls(node, outOfTime) : false;
        if (holdsControls is null) Truncated = WasCut = true;
        if (holdsControls == true)
        {
            if (!node.Focused) role = "AXScrollArea";
            else if (item.Away is null && node.UsableFrame?.Intersection(item.Clip) is { Width: >= 1, Height: >= 1 } shown) // It may be written in as well.
                found.Add(new() { Node = node, Role = role, Label = Roles.Clean(node.Name), Value = node.Value, Frame = shown, Tier = ElementTier.Interactive, Layer = item.Layer, Dialog = item.Dialog, Page = item.Page, Region = item.Region });
            role = "AXScrollArea";
        }
        if (role == "AXRow" && item.InMenu) role = "AXMenuItem"; // An option of an open drop-down list.
        if (role == "AXStaticText" && node.Name.Length == 0 && string.IsNullOrEmpty(node.Value)) role = "AXGroup"; // A classic "Static" window can host a whole web view.
        // Many toolkits call their menu bar a menu; an open menu stands upright.
        if (role == "AXMenu" && !item.InMenu && node.Frame.Width > 4 * node.Frame.Height) role = "AXMenuBar";
        if (role == "AXMenuItem" && item.InMenuBar) role = "AXMenuBarItem";

        // What lies outside its viewport is scrolled away. Containers without a size are still walked.
        RectD? visible = null;
        var clip = item.Clip;
        if (node.UsableFrame is { } frame)
        {
            var v = frame.Intersection(Roles.Floating.Contains(role) ? screens : clip);
            if (item.Away is not null || v.Width < 1 || v.Height < 1)
            {
                // Scrolled away. Only `find` goes on there.
                if (wanted is not null && item.Depth < MaxDepth) LookOutOfView(item, role, item.Away ?? Direction(frame, clip));
                return;
            }
            visible = v;
            if (Roles.Floating.Contains(role) || Roles.Clipping.Contains(role)) clip = v;
        }

        else if (item.Away is { } away) { LookOutOfView(item, role, away); return; }

        var label = Roles.Clean(node.Name);
        if (label.Length == 0) label = Roles.Clean(node.Help);
        var (layer, dialog) = (item.Layer, item.Dialog);
        if (item.Root is null && ElementLayers.Layer(role, node.Subrole, false) is { } own)
        {
            layer = own;
            if (own != ElementLayer.Menu) dialog = new() { Title = label };
        }
        var page = item.Page ?? (role == "AXWebArea" ? node.Host ?? "" : null);
        bool inMenu = item.InMenu || role == "AXMenu" || layer == ElementLayer.Menu;

        Candidate Make(string text, ElementTier tier, string? value = null) => new()
        {
            Node = node, Role = role, Label = text, Value = value, Frame = visible!.Value, InMenu = inMenu, Tier = tier, Layer = layer, Dialog = dialog, Page = page, Region = item.Region,
        };
        bool Repeated(string text) => Roles.Repeats(text, item.ParentLabel) || (item.Owner is { } o && Roles.Repeats(text, o.Label));

        bool descend = !Roles.Leaf.Contains(role);
        Candidate? newOwner = null;
        // The read-only cells of a file list are text fields; a labeled row already says what they do.
        bool cell = role is "AXTextField" && node.ReadOnly && !node.Focused && item.Owner is not null;
        if (role == "AXStaticText" || cell)
        {
            var text = Roles.Clean(cell ? node.Value : node.Name.Length > 0 ? node.Name : node.Value);
            if (!Roles.IsMeaningful(text)) return;
            if (dialog is not null && dialog.Texts.Count < MaxDialogTexts) dialog.Texts.Add(text);
            if (item.Owner is { Label: "" } owner) owner.Label = text;
            else if (visible is not null && !Repeated(text))
            {
                role = "AXStaticText";
                found.Add(Make(text, ElementTier.Text));
            }
            return;
        }
        if (Roles.IsInteractive(role, node.Subrole))
        {
            if (visible is null) return;
            if (label.Length == 0 && Roles.LabelFromChildren.Contains(role)) label = ChildText(node);
            if (label.Length == 0 && role is "AXMenuItem" or "AXMenuBarItem") return; // A separator.
            var value = Roles.WithValue.Contains(role) ? node.Value : null;
            // A closed drop-down list without a value of its own shows the chosen item as a child.
            if (role is "AXPopUpButton" or "AXComboBox" && string.IsNullOrEmpty(value) && !node.Expanded && ChildText(node) is { Length: > 0 } chosen && chosen != label) value = chosen;
            var c = Make(label, ElementTier.Interactive, value);
            c.IsMenuBar = role == "AXMenuBarItem";
            found.Add(c);
            descend = node.Expanded && role is "AXMenuItem" or "AXMenuBarItem" or "AXPopUpButton" or "AXComboBox" or "AXMenuButton";
            if (descend) (layer, inMenu, clip, dialog) = (ElementLayer.Menu, true, screens, null);
        }
        else if (visible is not null)
        {
            if (role is "AXRow" or "AXHeading")
            {
                newOwner = Make(label, ElementTier.Structure);
                newOwner.NeedsLabel = label.Length == 0;
                found.Add(newOwner);
            }
            else if (role is "AXCell" or "AXImage" && Roles.IsMeaningful(label))
            {
                if (role == "AXCell" && item.Owner is { Label: "" } owner) owner.Label = label;
                else if (!Repeated(label)) found.Add(Make(label, ElementTier.Structure));
            }
        }

        if (!descend || item.Depth >= MaxDepth) return;
        IReadOnlyList<UiNode> children;
        try { children = node.Children(); }
        catch (UiaTimeoutException) { timeouts++; Truncated = WasCut = true; return; }
        var (next, distance) = newOwner is not null ? (newOwner, 0) : item.Owner is not null && item.OwnerDistance < MaxLabelDistance ? (item.Owner, item.OwnerDistance + 1) : ((Candidate?)null, 0);
        bool menuBar = role == "AXMenuBar" || (item.InMenuBar && role is not "AXMenuBarItem" and not "AXMenu");
        var parts = layer is null && !inMenu && visible is { } area ? Split(item.Region, area, children) : null;
        foreach (var child in children)
            Enqueue(new(child, item.Depth + 1, clip, label.Length > 0 ? label : item.ParentLabel, next, distance, inMenu, menuBar, layer, dialog, null, page, parts?.GetValueOrDefault(child, item.Region) ?? item.Region));
    }

    /// <summary>A large container whose children are themselves large parts of the window, side by side: columns, bars, the content. Rows of a list are not parts.</summary>
    private Dictionary<UiNode, int>? Split(int region, RectD area, IReadOnlyList<UiNode> children)
    {
        if (window.Area <= 0 || area.Area < window.Area / 4 || regions.Count >= MaxRegions) return null;
        var parts = children.Where(c => !Roles.IsInteractive(c.Role, c.Subrole) && c.Role is not ("AXRow" or "AXCell" or "AXStaticText" or "AXHeading" or "AXImage") && c.UsableFrame is { } f && f.Intersection(area).Area >= window.Area * 0.03).ToList();
        if (parts.Count is < 2 or > 8) return null;
        // Layers on top of each other are not parts.
        if (parts.Sum(p => p.Frame.Intersection(area).Area) > area.Area * 1.2) return null;
        var result = new Dictionary<UiNode, int>(ReferenceEqualityComparer.Instance);
        foreach (var part in parts)
        {
            if (regions.Count >= MaxRegions) break;
            result[part] = regions.Count;
            regions.Add((part.Frame.Intersection(area), false));
        }
        regions[region] = (regions[region].Frame, true);
        return result;
    }

    private static string Direction(RectD frame, RectD clip) => frame.MinY >= clip.MaxY ? "below" : frame.MaxY <= clip.MinY ? "above" : frame.MinX >= clip.MaxX ? "to the right" : "to the left";
    private void LookOutOfView(Item item, string role, string where)
    {
        var node = item.Node;
        if (role != "AXSecureTextField" && node.Subrole != "AXSecureTextField" && OutOfView.Count < MaxOutOfView && Roles.Clean(node.Name) is { Length: > 0 } name && !Roles.Repeats(name, item.ParentLabel)
            && (Roles.IsInteractive(role, node.Subrole) || role is "AXStaticText" or "AXHeading" or "AXRow") && ElementFinder.Matches(wanted!, name))
            OutOfView.Add($"{ObservationFormatter.RoleName(role, node.Subrole)} \"{ObservationFormatter.Clean(name, 60)}\" ({where})");
        if (Roles.Leaf.Contains(role) || OutOfView.Count >= MaxOutOfView) return;
        IReadOnlyList<UiNode> children;
        try { children = node.Children(); }
        catch (UiaTimeoutException) { timeouts++; return; }
        foreach (var child in children) Enqueue(new(child, item.Depth + 1, item.Clip, Roles.Clean(node.Name), null, 0, false, false, null, null, null, item.Page, item.Region, where));
    }

    /// <summary>"left", "the middle"… of the window.</summary>
    private string Place(int region)
    {
        var f = regions[region].Frame;
        if (regions[region].IsSplit || window.Area <= 0 || f.Area > window.Area * 0.7) return "elsewhere";
        double x = (f.MidX - window.MinX) / window.Width, y = (f.MidY - window.MinY) / window.Height;
        string side = f.Width > window.Width * 0.7 ? "" : x < 0.36 ? "left" : x > 0.64 ? "right" : "", end = f.Height > window.Height * 0.7 ? "" : y < 0.25 ? "top" : y > 0.75 ? "bottom" : "";
        return (end, side) switch { ("", "") => "middle", ("", _) => side, (_, "") => end, _ => end + " " + side };
    }

    /// <summary>The first text of an unlabeled control, at most two levels down.</summary>
    private string ChildText(UiNode node)
    {
        IReadOnlyList<UiNode> level = [node];
        for (int depth = 0; depth < 2; depth++)
        {
            var next = new List<UiNode>();
            foreach (var parent in level)
                try { next.AddRange(parent.Children().Take(4)); }
                catch (UiaTimeoutException) { timeouts++; return ""; }
            foreach (var child in next)
                if (child.Subrole != "AXSecureTextField" && Roles.Clean(child.Name) is var text && Roles.IsMeaningful(text)) return text;
            level = next;
        }
        return "";
    }

    private List<WalkedElement> Finish()
    {
        var pool = found.Where(c => !(c.NeedsLabel && c.Label.Length == 0)).ToList();
        var menuBar = pool.Where(c => c.IsMenuBar).OrderBy(c => c.Frame.MinX).ToList();
        var menu = ReadingOrder(pool.Where(c => c.InMenu && !c.IsMenuBar));
        if (menu.Count > MaxMenuItems) { menu.RemoveRange(MaxMenuItems, menu.Count - MaxMenuItems); Truncated = true; }
        var others = pool.Where(c => !c.InMenu && !c.IsMenuBar).ToList();
        // The bubble that explains a control only repeats its name.
        var names = pool.Where(c => c.Tier == ElementTier.Interactive && c.Label.Length >= 3).Select(c => c.Label.ToLowerInvariant()).ToHashSet();
        foreach (var c in pool) if (c.Tier == ElementTier.Text && names.Contains(c.Label.ToLowerInvariant())) c.Tier = ElementTier.Echo;
        List<Candidate> rest = [.. ReadingOrder(others.Where(c => c.Layer is not null)), .. ReadingOrder(others.Where(c => c.Layer is null))];
        // The content: the largest part that has texts of its own. In a chat, with the field at its end, the newest are the last.
        var plain = rest.Where(c => c.Layer is null).ToList();
        int? main = regions.Count == 1 ? 0 : plain.Where(c => c.Tier == ElementTier.Text && !regions[c.Region].IsSplit).Select(c => c.Region).Distinct().OrderByDescending(r => regions[r].Frame.Area).Cast<int?>().FirstOrDefault();
        bool newestLast = main is { } m && plain.Any(c => c.Tier == ElementTier.Interactive && c.Role is "AXTextField" or "AXTextArea" && IsBelow(c.Frame, regions[m].Frame));
        var selection = ElementSelection.Choose([.. rest.Select(c => new ElementEntry(c.Layer is not null, c.Node.Focused, c.Tier, c.Label, c.Frame, c.Region, wanted is not null && ElementFinder.Matches(wanted, c.Label, c.Value)))],
            MaxElements - menuBar.Count - menu.Count, MaxLayerElements, MaxTexts, main, newestLast);
        Truncated |= selection.Truncated;
        LeftOut = [.. selection.LeftOut.GroupBy(p => Place(p.Key)).Select(g => new LeftOutPart(g.Key, g.Sum(p => p.Value.Controls), g.Sum(p => p.Value.Texts))).OrderByDescending(p => p.Controls + p.Texts)];
        Whole = [.. menuBar.Concat(menu).Concat(rest).Select(c => new UIElementInfo { Id = 0, Role = c.Role, Subrole = c.Node.Subrole, Label = c.Label, Frame = c.Frame, Enabled = c.Node.Enabled, Focused = c.Node.Focused, Selected = c.Node.Selected, IsMenuBarItem = c.IsMenuBar, Layer = c.Layer, AutomationId = c.Node.AutomationId, Page = c.Page })];
        var texts = new Dictionary<DialogText, string?>();
        return [.. menuBar.Concat(menu).Concat(selection.Chosen.Select(i => rest[i])).Select((c, i) => new WalkedElement(new()
        {
            Id = i + 1, Role = c.Role, Subrole = c.Node.Subrole, Label = c.Label, Value = c.Value is { } v ? Roles.Cut(v, Roles.ValueLimit) : null,
            ValueLength = c.Value is null ? null : c.Node.ValueLength ?? c.Value.Length, Frame = c.Frame, Enabled = c.Node.Enabled, Focused = c.Node.Focused, Selected = c.Node.Selected,
            IsMenuBarItem = c.IsMenuBar, Layer = c.Layer, AutomationId = c.Node.AutomationId, Page = c.Page,
            Dialog = c.Dialog is not { } d ? null : texts.TryGetValue(d, out var known) ? known : texts[d] = ElementLayers.DialogText(d.Title, d.Texts),
        }, c.Node))];
    }

    /// <summary>A field at the lower end of a part, or right under it.</summary>
    private static bool IsBelow(RectD field, RectD part) => field.MidX > part.MinX && field.MidX < part.MaxX && field.MidY > part.MinY + part.Height * 0.7 && field.MinY < part.MaxY + part.Height * 0.2;

    /// <summary>Lines from top to bottom (centers within the tolerance of the line's first element), left to right in a line.</summary>
    private static List<Candidate> ReadingOrder(IEnumerable<Candidate> items)
    {
        var result = new List<Candidate>();
        var line = new List<Candidate>();
        void Flush() { result.AddRange(line.OrderBy(c => c.Frame.MinX)); line.Clear(); }
        foreach (var c in items.OrderBy(c => c.Frame.MidY))
        {
            if (line.Count > 0 && c.Frame.MidY - line[0].Frame.MidY > LineTolerance) Flush();
            line.Add(c);
        }
        Flush();
        return result;
    }
}
