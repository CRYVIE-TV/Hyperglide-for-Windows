namespace Hyperglide.Core;

/// <summary>The map: which states a window has, and which steps lead from one to another. It grows only from what tasks do anyway; nothing is ever tried out for it.
/// A state is told by its controls, not by what is in the window: hashes of interface words and ids, and the interface words themselves.</summary>
public sealed partial class InterfaceMemory
{
    internal sealed record State
    {
        public required int Id { get; init; }
        public required string Place { get; init; }
        /// <summary>The layer on top that it is about. Null: the window itself.</summary>
        public ElementLayer? Layer { get; init; }
        public List<string> Marks { get; set; } = [];
        /// <summary>Its controls, interface words only.</summary>
        public List<string> Names { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed record Contents(List<Lesson> Lessons, List<State> States);

    private const int MostStates = 300, MostStatesOfAPlace = 40, MostMarks = 60, MostStateNames = 60, MostFrom = 6, MostRouteSteps = 4, ToldRoutes = 2;
    private List<State> states = [];

    /// <summary>What the topmost layer, or the window, consists of. Null: too little to know it again.</summary>
    private static (ElementLayer? Layer, List<string> Marks, List<string> Names)? Look(ScreenObservation screen, string place)
    {
        var known = Looks.GetValue(screen, _ => []);
        return known.TryGetValue(place, out var seen) ? seen : known[place] = LookAgain(screen, place);
    }
    /// <summary>One screen is asked about for every note there is.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScreenObservation, Dictionary<string, (ElementLayer?, List<string>, List<string>)?>> Looks = [];
    private static (ElementLayer? Layer, List<string> Marks, List<string> Names)? LookAgain(ScreenObservation screen, string place)
    {
        var tree = Tree(screen);
        var layer = tree.Select(e => e.Layer).LastOrDefault(l => l is not null);
        var own = tree.Where(e => e.Layer == layer && PlaceOf(screen, e) == place).ToList();
        var marks = own.Select(e => Mark(e, screen)).OfType<string>().Distinct().Take(MostMarks).ToList();
        if (marks.Count < (layer is null ? FewestNeighbours : 1)) return null;
        var names = own.Where(e => IsControl(e) || (e.IsTextInput && !e.IsSecure) || e.Role is "AXCheckBox" or "AXSwitch" or "AXRadioButton").Select(e => InterfaceTerms.Name(e.Label)).OfType<string>().Distinct().Take(MostStateNames).ToList();
        return (layer, marks, names);
    }

    private State? FindState(string place, (ElementLayer? Layer, List<string> Marks, List<string> Names) seen)
    {
        double Likeness(State s) { int both = s.Marks.Count(seen.Marks.Contains); return both / (double)(s.Marks.Count + seen.Marks.Count - both); }
        return states.Where(s => s.Place == place && s.Layer == seen.Layer).Select(s => (State: s, Likeness: Likeness(s))).Where(s => s.Likeness >= 0.7).OrderByDescending(s => s.Likeness).FirstOrDefault().State;
    }

    /// <summary>The state of this screen; a new one is added.</summary>
    private int? NoteState(ScreenObservation screen, string place)
    {
        if (Look(screen, place) is not { } seen) return null;
        var state = FindState(place, seen);
        if (state is null) states.Add(state = new() { Id = states.Count == 0 ? 1 : states.Max(s => s.Id) + 1, Place = place, Layer = seen.Layer });
        (state.Marks, state.Names, state.At) = (seen.Marks, seen.Names, now());
        return state.Id;
    }

    private void NoteStep(Lesson l, ScreenObservation before, ScreenObservation after)
    {
        if (NoteState(before, l.Place) is { } from) l.From = [.. (l.From ?? []).Where(f => f != from).Append(from).TakeLast(MostFrom)];
        l.To = NoteState(after, l.Place);
        // It leads nowhere else than it started.
        if (l.To is { } to && l.From?.LastOrDefault() == to) l.To = null;
    }

    /// <summary>The note about a control: the one from this state of the window, else the only one there is.</summary>
    private Lesson? Pick(IReadOnlyList<Lesson> all, Lesson subject, ScreenObservation screen)
    {
        var same = all.Where(l => IsSame(l, subject)).ToList();
        return same.FirstOrDefault(l => StateOf(screen, l.Place) is { } here && l.From?.Contains(here) == true) ?? (same.Count == 1 ? same[0] : null);
    }

    /// <summary>Whether a note says something about this state: it is from here, or it has held in more than one state, as for the buttons of a sidebar.</summary>
    private bool HoldsIn(Lesson l, ScreenObservation screen) => l.From is not { Count: > 0 } from || StateOf(screen, l.Place) is not { } here || from.Contains(here)
        || from.Count > 1 && !(Lessons ?? []).Any(o => !ReferenceEquals(o, l) && IsSame(o, l));

    private static bool Agrees(Lesson l, Opened outcome, List<string> names) => l.Opens == outcome && (names.Count == 0 && l.Names.Count == 0 || names.Count(l.Names.ContainsKey) * 2 >= Math.Max(1, Math.Min(names.Count, l.Names.Count)));

    private int? StateOf(ScreenObservation screen, string place) => Look(screen, place) is { } seen ? FindState(place, seen)?.Id : null;

    private void TrimStates()
    {
        states.RemoveAll(s => now() - s.At > Kept);
        foreach (var many in states.GroupBy(s => s.Place).Where(g => g.Count() > MostStatesOfAPlace).ToList())
            foreach (var s in many.OrderBy(s => s.At).Take(many.Count() - MostStatesOfAPlace)) states.Remove(s);
        if (states.Count > MostStates) states = [.. states.OrderByDescending(s => s.At).Take(MostStates)];
    }

    /// <summary>How to reach controls the user's words name and that aren't here. Told only, never carried out.</summary>
    private List<string> Routes(ScreenObservation screen, IReadOnlyList<Lesson> all, HashSet<string> places, HashSet<string> shown, string sought)
    {
        var words = ElementFinder.Words(sought, 60);
        if (words.Length == 0) return [];
        bool IsMeant(string name) => InterfaceTerms.IsNamedIn(name, words);
        var routes = new List<(string Name, List<string> Steps, bool Old)>();
        var sure = all.Where(l => l.To is not null && l.Worked >= Enough && l.Failed == 0 && places.Contains(l.Place) && now() - l.At <= Kept).ToList();
        foreach (var goal in states.Where(s => places.Contains(s.Place)).SelectMany(s => s.Names.Where(n => !shown.Contains(n) && IsMeant(n)).Select(n => (State: s, Name: n))).OrderByDescending(g => InterfaceTerms.WordCount(g.Name)).ThenByDescending(g => g.State.At).Take(8))
        {
            if (routes.Any(r => r.Name == goal.Name)) continue;
            // The shortest way: from what can be clicked here, state by state.
            var queue = new Queue<List<Lesson>>(sure.Where(l => l.Place == goal.State.Place && (l.Role is null || Here(l, screen).Count > 0) && HoldsIn(l, screen)).Select(l => new List<Lesson> { l }));
            var seen = new HashSet<int>();
            while (queue.TryDequeue(out var way))
            {
                int at = way[^1].To!.Value;
                if (at == goal.State.Id)
                {
                    if (way.Count == 1 && way[0].Role is not null && Sure(way[0]).Contains(goal.Name)) { routes.Add((goal.Name, [], false)); break; } // The control's own line says so.
                    var steps = way.Select((l, i) => i == 0 && l.Role is not null ? $"{l.Way} {string.Join(' ', Here(l, screen).Take(1).Select(e => "#" + e.Id))}" : l.Role is null ? l.Way : $"{l.Way} “{l.Name}”").ToList();
                    routes.Add((goal.Name, steps, way.Any(l => l.Version != VersionFor(l, screen))));
                    break;
                }
                if (way.Count >= MostRouteSteps || !seen.Add(at)) continue;
                // Without a name nobody could say what to click there.
                foreach (var next in sure.Where(l => l.Place == goal.State.Place && l.From?.Contains(at) == true && (l.Role is null || l.Name is not null))) queue.Enqueue([.. way, next]);
            }
            if (routes.Count == ToldRoutes) break;
        }
        return [.. routes.Where(r => r.Steps.Count > 0).Select(r => $"“{r.Name}” isn't on this screen; it was seen after: {string.Join(", then ", r.Steps)}{(r.Old ? " (before an update of the app)" : "")}"
            + (RiskGate.RiskyLabel(new() { Id = 0, Role = "AXButton", Label = r.Name }) is null ? "" : "; the way ends there, that step itself is judged as always"))];
    }
}
