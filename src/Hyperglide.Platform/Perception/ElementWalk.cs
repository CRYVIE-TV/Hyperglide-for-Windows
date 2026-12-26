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
internal sealed class ElementWalk(RectD display, RectD screens, Func<bool> outOfTime)
{
    private const int MaxDepth = 60, MaxVisits = 4000, MaxElements = 220, MaxTexts = 80, MaxMenuItems = 150, MaxLayerElements = 120, MaxDialogTexts = 40, MaxLabelDistance = 3, MaxTimeouts = 3;
    private const double LineTolerance = 8;

    private sealed record Item(UiNode Node, int Depth, RectD Clip, string ParentLabel, Candidate? Owner, int OwnerDistance, bool InMenu, bool InMenuBar, ElementLayer? Layer, DialogText? Dialog, RootKind? Root, string? Page = null);
    private sealed class DialogText { public string? Title; public readonly List<string> Texts = []; }
    private sealed class Candidate
    {
        public required UiNode Node;
        public required string Role, Label;
        public string? Value, Page;
        public RectD Frame;
        public bool IsMenuBar, InMenu, NeedsLabel;
        public ElementTier Tier;
        public ElementLayer? Layer;
        public DialogText? Dialog;
    }

    private readonly Queue<Item> queue = new(), layerQueue = new();
    private readonly HashSet<string> seen = [];
    private readonly List<Candidate> found = [];
    private int timeouts;
    public bool Truncated { get; private set; }

    public List<WalkedElement> Run(IEnumerable<WalkRoot> roots)
    {
        // Popups first: they are on top and take the clicks.
        foreach (var r in roots.OrderBy(r => r.Kind == RootKind.Popup ? 0 : 1))
        {
            bool menu = r.Layer == ElementLayer.Menu;
            var dialog = r.Layer is not null && !menu ? new DialogText { Title = Roles.Clean(r.Node.Name) } : null;
            Enqueue(new(r.Node, 0, r.Kind == RootKind.Window ? display : screens, "", null, 0, menu, false, r.Layer, dialog, r.Kind));
        }
        for (int visits = 0; layerQueue.Count + queue.Count > 0; visits++)
        {
            if (visits >= MaxVisits || timeouts >= MaxTimeouts || outOfTime()) { Truncated = true; break; }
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
            if (v.Width < 1 || v.Height < 1) return;
            visible = v;
            if (Roles.Floating.Contains(role) || Roles.Clipping.Contains(role)) clip = v;
        }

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
            Node = node, Role = role, Label = text, Value = value, Frame = visible!.Value, InMenu = inMenu, Tier = tier, Layer = layer, Dialog = dialog, Page = page,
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
        catch (UiaTimeoutException) { timeouts++; Truncated = true; return; }
        var (next, distance) = newOwner is not null ? (newOwner, 0) : item.Owner is not null && item.OwnerDistance < MaxLabelDistance ? (item.Owner, item.OwnerDistance + 1) : ((Candidate?)null, 0);
        bool menuBar = role == "AXMenuBar" || (item.InMenuBar && role is not "AXMenuBarItem" and not "AXMenu");
        foreach (var child in children)
            Enqueue(new(child, item.Depth + 1, clip, label.Length > 0 ? label : item.ParentLabel, next, distance, inMenu, menuBar, layer, dialog, null, page));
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
        List<Candidate> rest = [.. ReadingOrder(others.Where(c => c.Layer is not null)), .. ReadingOrder(others.Where(c => c.Layer is null))];
        var selection = ElementSelection.Choose([.. rest.Select(c => new ElementEntry(c.Layer is not null, c.Node.Focused, c.Tier, c.Label, c.Frame))],
            MaxElements - menuBar.Count - menu.Count, MaxLayerElements, MaxTexts);
        Truncated |= selection.Truncated;
        var texts = new Dictionary<DialogText, string?>();
        return [.. menuBar.Concat(menu).Concat(selection.Chosen.Select(i => rest[i])).Select((c, i) => new WalkedElement(new()
        {
            Id = i + 1, Role = c.Role, Subrole = c.Node.Subrole, Label = c.Label, Value = c.Value is { } v ? Roles.Cut(v, Roles.ValueLimit) : null,
            ValueLength = c.Value is null ? null : c.Node.ValueLength ?? c.Value.Length, Frame = c.Frame, Enabled = c.Node.Enabled, Focused = c.Node.Focused, Selected = c.Node.Selected,
            IsMenuBarItem = c.IsMenuBar, Layer = c.Layer, AutomationId = c.Node.AutomationId, Page = c.Page,
            Dialog = c.Dialog is not { } d ? null : texts.TryGetValue(d, out var known) ? known : texts[d] = ElementLayers.DialogText(d.Title, d.Texts),
        }, c.Node))];
    }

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
