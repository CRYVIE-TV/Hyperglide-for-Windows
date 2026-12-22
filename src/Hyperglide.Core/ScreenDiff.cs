namespace Hyperglide.Core;

/// <summary>Keeps element ids stable from one look to the next, so a screen can list only what changed. Each look's elements are
/// matched to the previous look's: first by the native element itself with the same role, then by role, subrole, label and layer
/// at about the same place (or, when exactly one element on each side has that role and label, anywhere). A new element gets an
/// id never used before in this app. Ids start over from 1 for another app, and when nothing at all matched.</summary>
/// <typeparam name="TIdentity">The native element, or something that stands for it such as its runtime id.</typeparam>
/// <param name="sameNativeElement">Tells whether two identities are the same native element (and hashes them).</param>
/// <param name="nearDistance">Elements with centers this close (in screen pixels) and the same role and label are the same
/// element. Pass 24 × the display scale.</param>
public sealed class ElementIDTracker<TIdentity>(IEqualityComparer<TIdentity>? sameNativeElement = null, double nearDistance = 24)
    where TIdentity : class
{
    private readonly record struct MatchKey(string Role, string? Subrole, string Label, bool IsMenuBarItem, ElementLayer? Layer)
    {
        public MatchKey(UIElementInfo e) : this(e.Role, e.Subrole, e.Label, e.IsMenuBarItem, e.Layer) { }
    }

    private readonly IEqualityComparer<TIdentity> comparer = sameNativeElement ?? EqualityComparer<TIdentity>.Default;
    private List<(UIElementInfo Info, TIdentity? Identity)> previous = [];
    private int? pid;

    /// <summary>The next fresh id.</summary>
    public int NextId { get; private set; } = 1;

    /// <summary>Forget the previous look: the next one is numbered from 1.</summary>
    public void Reset() { previous = []; pid = null; NextId = 1; }

    /// <summary>`elements` (one look, in list order) with stable ids, and the tracker to keep if this look is the one that counts
    /// (perception publishes only the newest of overlapping looks). Safe on a background thread: this tracker isn't changed.</summary>
    public (IReadOnlyList<UIElementInfo> Elements, ElementIDTracker<TIdentity> Tracker) Assigning(
        IReadOnlyList<UIElementInfo> elements, IReadOnlyList<TIdentity?> identities, int pid)
    {
        var next = new ElementIDTracker<TIdentity>(comparer, nearDistance) { previous = previous, pid = this.pid, NextId = NextId };
        var result = next.Assign(elements, identities, pid);
        return (result, next);
    }

    /// <summary>Assigns and keeps the result.</summary>
    public IReadOnlyList<UIElementInfo> Assign(IReadOnlyList<UIElementInfo> elements, IReadOnlyList<TIdentity?> identities, int pid)
    {
        TIdentity? IdentityAt(int i) => i < identities.Count ? identities[i] : null;
        var ids = AssignIds(elements, IdentityAt, pid);
        var result = elements.Select((e, i) => e.Id == ids[i] ? e : e with { Id = ids[i] }).ToArray();
        previous = [.. result.Select((e, i) => (e, IdentityAt(i)))];
        this.pid = pid;
        return result;
    }

    private int[] AssignIds(IReadOnlyList<UIElementInfo> elements, Func<int, TIdentity?> identityAt, int pid)
    {
        if (pid != this.pid || previous.Count == 0) return FreshIds(elements.Count);
        var ids = new int?[elements.Count];
        var claimed = new bool[previous.Count];
        int matched = 0;
        void Match(int index, int old) { ids[index] = previous[old].Info.Id; claimed[old] = true; matched++; }

        // 1. The same native element, still the same kind of element.
        var byIdentity = new Dictionary<TIdentity, int>(comparer);
        for (int o = 0; o < previous.Count; o++) if (previous[o].Identity is { } identity) byIdentity.TryAdd(identity, o);
        for (int n = 0; n < elements.Count; n++)
            if (identityAt(n) is { } identity && byIdentity.TryGetValue(identity, out var o) && !claimed[o] && previous[o].Info.Role == elements[n].Role)
                Match(n, o);

        // 2. Same role, label and layer: nearest pairs first, within nearDistance, or a unique pair anywhere.
        var oldByKey = Enumerable.Range(0, previous.Count).Where(o => !claimed[o]).ToLookup(o => new MatchKey(previous[o].Info));
        foreach (var group in Enumerable.Range(0, elements.Count).Where(n => ids[n] is null).GroupBy(n => new MatchKey(elements[n])).ToList())
        {
            var fresh = group.ToList();
            var olds = oldByKey[group.Key].ToList();
            bool unique = fresh.Count == 1 && olds.Count == 1;
            var pairs = from n in fresh
                        from o in olds
                        let distance = elements[n].Frame.Center.DistanceTo(previous[o].Info.Frame.Center)
                        where unique || distance <= nearDistance
                        orderby distance, n, o
                        select (n, o);
            foreach (var (n, o) in pairs.ToList()) if (ids[n] is null && !claimed[o]) Match(n, o);
        }

        // 3. Nothing matched: a new screen, numbered afresh. Otherwise new elements get unused ids.
        if (matched == 0) return FreshIds(elements.Count);
        NextId = Math.Max(NextId, previous.Max(p => p.Info.Id) + 1);
        return [.. ids.Select(id => id ?? NextId++)];
    }

    private int[] FreshIds(int count)
    {
        NextId = count + 1;
        return [.. Enumerable.Range(1, count)];
    }
}

/// <summary>The full element list the model was last shown, kept to write the next screens as change lists.</summary>
public sealed class ScreenListBase
{
    /// <summary>The `time` of the screen that carried it.</summary>
    public string Time { get; internal init; } = "";
    internal string AppName { get; init; } = "";
    internal int Pid { get; init; }
    internal string? WindowTitle { get; init; }
    internal Canvas Canvas { get; init; }
    internal ElementSection Section { get; init; } = null!;
    internal string? RunningApps { get; init; }
    internal Dictionary<int, string> Lines { get; init; } = [];
    /// <summary>Change lists sent since this full list.</summary>
    public int ChangeListsSent { get; internal set; }
}

/// <summary>Why a screen went out in full.</summary>
public enum FullScreenReason { NoBase, Requested, OtherScreen, BaseNotVisible, Refresh, TooManyChanges, NoElementList }

/// <summary>One written screen block. FullReason is null when it is a change list.</summary>
public sealed record RenderedScreen(string Text, FullScreenReason? FullReason)
{
    public bool IsChangeList => FullReason is null;
}

/// <summary>Writes each screen in full or, when it is mostly the one the model last saw in full, as a compact change list against
/// that full list:
/// <code>
/// elements: same window as the full list at 12:00:05; only changes are listed (every other element there is unchanged)
/// changed:
/// #11 field "Search" ="cats" @640,60 520x28 (focused)
/// added:
/// #57 button "Go" @700,60
/// removed: #13 #14
/// </code>
/// A change list always describes the difference from that one full list, so the model needs only the full list and the newest
/// change list.</summary>
public sealed class ScreenListMemory
{
    public const int MaxChangeListsPerBase = 8;
    public const double MaxChangeRatio = 0.6;

    public ScreenListBase? Base { get; private set; }

    /// <summary>Forget the full list (a new conversation): the next screen goes out in full.</summary>
    public void Reset() => Base = null;

    /// <summary>Writes `obs` and remembers what the model now has. baseVisible: the full list sent earlier is still in what the
    /// model reads.</summary>
    public RenderedScreen Render(ScreenObservation obs, IReadOnlyList<string>? feedback = null, bool forceFull = false, bool baseVisible = true)
    {
        var parts = new ScreenParts(obs);
        feedback ??= [];
        if (ReasonForFull(obs, parts, forceFull, baseVisible) is { } reason) return RenderFull(parts, obs, feedback, reason);
        var diff = ChangeBody(parts, Base!);
        if (ScreenParts.JoinedLength(diff) > ScreenParts.JoinedLength(parts.FullBody) * MaxChangeRatio)
            return RenderFull(parts, obs, feedback, FullScreenReason.TooManyChanges);
        Base!.ChangeListsSent++;
        return new(parts.Assemble(diff, feedback, includeAppNotes: false), null);
    }

    private RenderedScreen RenderFull(ScreenParts parts, ScreenObservation obs, IReadOnlyList<string> feedback, FullScreenReason reason)
    {
        Base = null;
        if (parts.Section is { Lines.Count: > 0 } section)
        {
            var lines = new Dictionary<int, string>();
            foreach (var line in section.Lines) lines[line.Id] = line.Text;
            Base = new()
            {
                Time = parts.Time, AppName = obs.AppName, Pid = obs.Pid, WindowTitle = obs.WindowTitle, Canvas = obs.Canvas,
                Section = section, RunningApps = parts.RunningApps, Lines = lines,
            };
        }
        return new(parts.Assemble(parts.FullBody, feedback), reason);
    }

    private FullScreenReason? ReasonForFull(ScreenObservation obs, ScreenParts parts, bool forceFull, bool baseVisible)
    {
        if (Base is null) return FullScreenReason.NoBase;
        if (forceFull) return FullScreenReason.Requested;
        if (parts.Section is not { Lines.Count: > 0 }) return FullScreenReason.NoElementList;
        if (Base.Pid != obs.Pid || Base.AppName != obs.AppName || Base.WindowTitle != obs.WindowTitle || Base.Canvas != obs.Canvas) return FullScreenReason.OtherScreen;
        if (!baseVisible) return FullScreenReason.BaseNotVisible;
        return Base.ChangeListsSent >= MaxChangeListsPerBase ? FullScreenReason.Refresh : null;
    }

    private static List<string> ChangeBody(ScreenParts parts, ScreenListBase b)
    {
        var section = parts.Section!;
        var changed = section.Lines.Where(l => b.Lines.TryGetValue(l.Id, out var old) && old != l.Text).Select(l => l.Text).ToList();
        var added = section.Lines.Where(l => !b.Lines.ContainsKey(l.Id)).Select(l => l.Text).ToList();
        var present = section.Lines.Select(l => l.Id).ToHashSet();
        var removed = b.Section.Lines.Where(l => !present.Contains(l.Id)).Select(l => l.Id).ToList();
        var body = new List<string>();
        if (section.MenuLine != b.Section.MenuLine) body.Add(section.MenuLine ?? "menu: (none now)");
        if (!section.LayerHeaders.SequenceEqual(b.Section.LayerHeaders))
            body.AddRange(section.LayerHeaders.Count == 0 ? ["no sheet, dialog or popover is open now"] : section.LayerHeaders);
        if (changed.Count + added.Count + removed.Count == 0) body.Add($"elements: same as the full list at {b.Time} (no changes)");
        else
        {
            body.Add($"elements: same window as the full list at {b.Time}; only changes are listed (every other element there is unchanged)");
            if (changed.Count > 0) { body.Add("changed:"); body.AddRange(changed); }
            if (added.Count > 0) { body.Add("added:"); body.AddRange(added); }
            if (removed.Count > 0) body.Add("removed: " + string.Join(' ', removed.Select(id => "#" + id)));
        }
        if (section.Truncated) body.Add(ScreenParts.TruncatedNote);
        if (parts.RunningApps != b.RunningApps && parts.RunningApps is not null) body.Add(parts.RunningApps);
        return body;
    }

    /// <summary>The element lines (id → line) the model has after reading the full list and then the change list `text`: for tests
    /// and checks, the inverse of ChangeBody.</summary>
    public static Dictionary<int, string> Apply(string text, ScreenListBase b)
    {
        var lines = new Dictionary<int, string>(b.Lines);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Begins("removed: "))
                foreach (var token in line["removed: ".Length..].Split(' ')) { if (int.TryParse(token[1..], out var id)) lines.Remove(id); }
            else if (line[0] == '#' && int.TryParse(string.Concat(line.Skip(1).TakeWhile(char.IsAsciiDigit)), out var id)) lines[id] = line;
        }
        return lines;
    }
}
