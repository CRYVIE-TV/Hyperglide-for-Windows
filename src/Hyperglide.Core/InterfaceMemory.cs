using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hyperglide;
namespace Hyperglide.Core;

/// <summary>What buttons, tabs, menus and shortcuts of apps and sites turned out to do, noted while tasks run, so the next task needn't try
/// them out again. The model hears of it as information next to the screen: nothing here is ever carried out by itself, and no question
/// before a risky step is left out because of it (RiskGate never sees it).
/// Kept: the app or the site's domain, the kind of control, what opened, and names made only of common interface words (InterfaceTerms).
/// Never: values, texts, rows, links, titles, addresses, or what the user asked for. One encrypted file; one that can't be read counts as empty. UI thread.</summary>
public sealed partial class InterfaceMemory(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect, Func<bool> isOn, Func<DateTimeOffset>? clock = null)
{
    /// <summary>Seen this often, something is told; failed this often in a row, it is no longer believed.</summary>
    internal const int Enough = 2;
    private const int MostLessons = 800, MostNames = 8, ToldNames = 4, ToldHints = 6, ToldShortcuts = 2, FewestElements = 12;
    private static readonly TimeSpan Kept = TimeSpan.FromDays(120);
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);

    internal enum Opened { Nothing, View, Menu, Popover, Dialog }

    /// <summary>One control or shortcut in one place.</summary>
    internal sealed record Lesson
    {
        /// <summary>AppId, or the domain of a site.</summary>
        public required string Place { get; init; }
        /// <summary>"click", "double-click", "right-click" or a shortcut ("Ctrl+K").</summary>
        public required string Way { get; init; }
        /// <summary>Null for a shortcut.</summary>
        public string? Role { get; init; }
        /// <summary>Null when it isn't made of interface words only; the id then tells the control.</summary>
        public string? Name { get; set; }
        /// <summary>A hash: an id may carry a name as well.</summary>
        public string? Id { get; set; }
        public Opened Opens { get; set; }
        /// <summary>What appeared, and how often.</summary>
        public Dictionary<string, int> Names { get; set; } = [];
        public int Worked { get; set; }
        /// <summary>In a row.</summary>
        public int Failed { get; set; }
        /// <summary>The full version of the app. Null for a site.</summary>
        public string? Version { get; set; }
        /// <summary>Hashes of the controls around it, to tell after an update whether this part of the window is still the same.</summary>
        public List<string>? Near { get; set; }
        /// <summary>The states of the window it was used in, and the one it led to.</summary>
        public List<int>? From { get; set; }
        public int? To { get; set; }
        public DateTimeOffset At { get; set; }
    }

    /// <summary>Guess: seen too rarely to be told. Suspect: the last try or an update speaks against it. Gone: it failed again and again.</summary>
    internal enum Trust { Guess, Confirmed, Suspect, Gone }
    private static Trust TrustIn(Lesson l, ScreenObservation screen) => l.Failed >= Enough ? Trust.Gone : l.Worked < Enough ? Trust.Guess
        : l.Failed > 0 || !IsStillThere(l, screen) ? Trust.Suspect : Trust.Confirmed;

    private List<Lesson>? lessons;
    /// <summary>Null while the file is only held by another program: learning then would write over all that is in it.</summary>
    private List<Lesson>? Lessons => lessons ??= Load();

    // ---- Learning

    /// <summary>Notes what the only step of a batch did. With more steps nobody can tell which one did it.</summary>
    /// <param name="before">The screen the step acted on.</param>
    public void Learn(IReadOnlyList<AgentAction> batch, ScreenObservation? before, ScreenObservation after)
    {
        if (before is not null && batch.Where(a => a.TouchesUI && a is not AgentAction.Move).ToList() is [var step]) Learn(step, before, before, after, true);
    }

    /// <summary>Whether another look at what this step does would teach something.</summary>
    public bool IsUnsure(AgentAction step, ScreenObservation screen) => isOn() && screen.AccessibilityAvailable && !IsPrivate(screen) && Lessons is { } all && Subject(step, screen) is { } s
        && !(Pick(all, s, screen) is { } known && TrustIn(known, screen) == Trust.Confirmed);

    /// <param name="screen">Where the step's element ids come from.</param>
    /// <param name="isSettled">False: read shortly after the step, so only what did appear counts.</param>
    public void Learn(AgentAction step, ScreenObservation screen, ScreenObservation before, ScreenObservation after, bool isSettled)
    {
        if (!isOn() || !before.AccessibilityAvailable || !after.AccessibilityAvailable) return;
        if (before.AppId is not { Length: > 0 } || before.AppId != after.AppId || screen.AppId != before.AppId || IsPrivate(screen) || IsPrivate(before) || IsPrivate(after)) return;
        if (Subject(step, screen) is not { } subject || Lessons is not { } all) return;

        var (outcome, names) = Compare(before, after, subject.Place);
        if (outcome == Opened.Nothing && !isSettled) return;
        if (outcome is null) return;
        var known = Pick(all, subject, before);
        // The same name in another view may do something else there: that is another note, not a mistake of the first.
        if (known is not null && outcome != Opened.Nothing && !HoldsIn(known, before) && !Agrees(known, outcome.Value, names)) known = null;
        if (known is null)
        {
            // Something else changed (the focus, a value): not worth a note.
            if (outcome == Opened.Nothing && !LooksUntouched(before, after)) return;
            all.Add(known = subject);
        }
        Meet(known, screen);
        if (subject.Near is { Count: > 0 }) known.Near = subject.Near;
        (known.Name, known.Id, known.At) = (subject.Name ?? known.Name, subject.Id ?? known.Id, now());
        if (outcome == Opened.Nothing)
        {
            bool untouched = LooksUntouched(before, after);
            known.Failed++;
            // It does something, only not what was noted.
            if (!untouched && (known.Worked == 0 || known.Failed >= Enough)) all.Remove(known);
            else if (known.Failed >= Enough) (known.Worked, known.Opens, known.Names, known.To) = (0, Opened.Nothing, [], null);
        }
        else
        {
            if (known.Opens != outcome) (known.Opens, known.Worked, known.Names) = (outcome.Value, 0, []); // The interface has changed.
            known.Worked++;
            known.Failed = 0;
            foreach (var old in known.Names.Keys.Except(names).ToList()) if (--known.Names[old] <= 0) known.Names.Remove(old);
            NoteStep(known, before, after);
            foreach (var name in names) if (known.Names.ContainsKey(name) || known.Names.Count < MostNames) known.Names[name] = known.Names.GetValueOrDefault(name) + 1;
        }
        Trim(all);
        Save();
    }

    /// <summary>After an update of the app one more look is needed before anything about it is told again, unless this part of the window has stayed the same.</summary>
    private static void Meet(Lesson l, ScreenObservation screen)
    {
        var version = VersionFor(l, screen);
        if (l.Version == version) return;
        bool same = IsStillThere(l, screen);
        l.Version = version;
        if (same) return;
        l.Worked = Math.Min(l.Worked, Enough - 1);
        l.Failed = Math.Min(l.Failed, Enough - 1);
        foreach (var name in l.Names.Keys.ToList()) l.Names[name] = Math.Min(l.Names[name], Enough - 1);
    }

    /// <summary>A site has no version: the browser's says nothing about it.</summary>
    private static string? VersionFor(Lesson l, ScreenObservation screen) => l.Place == KnownApps.Canonical(screen.AppId) ? screen.AppVersion : null;

    private const int Neighbours = 8, FewestNeighbours = 4;
    private static bool IsStillThere(Lesson l, ScreenObservation screen)
    {
        if (l.Version == VersionFor(l, screen)) return true;
        if (l.Near is not { Count: >= FewestNeighbours } near) return false;
        var here = Marks.GetValue(screen, s => [.. Tree(s).Select(e => Mark(e, s)).OfType<string>()]);
        return near.Count(here.Contains) * 4 >= near.Count * 3;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScreenObservation, HashSet<string>> Marks = [];

    /// <summary>A control by its kind and name (or its id), hashed. Null when it has neither that may be kept.</summary>
    private static string? Mark(UIElementInfo e, ScreenObservation screen) => IsControl(e) && (InterfaceTerms.Name(e.Label) ?? UniqueId(e, screen)) is { } name
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(RoleOf(e) + "|" + name)))[..10] : null;
    private static List<string> Around(UIElementInfo e, ScreenObservation screen) => [.. Tree(screen).Where(o => o.Layer == e.Layer && !(o.Label == e.Label && o.Role == e.Role))
        .OrderBy(o => Math.Abs(o.Frame.MidX - e.Frame.MidX) + Math.Abs(o.Frame.MidY - e.Frame.MidY)).Select(o => Mark(o, screen)).OfType<string>().Distinct().Take(Neighbours)];

    /// <summary>All of the window when it was read to its end, not only what fitted in the list.</summary>
    private static IReadOnlyList<UIElementInfo> Tree(ScreenObservation screen) => screen.Whole is { Count: > 0 } all ? all : screen.Elements;

    private static readonly HashSet<string> Controls = ["AXButton", "AXMenuButton", "AXPopUpButton", "AXMenuItem", "AXMenuBarItem", "AXDisclosureTriangle"];
    private static bool IsTab(UIElementInfo e) => e.Role == "AXTab" || e.Subrole == "AXTabButton";
    /// <summary>Tabs of a browser or an editor are named after what is open in them.</summary>
    private static bool IsControl(UIElementInfo e) => !e.IsSecure && (IsTab(e) ? !string.IsNullOrEmpty(e.Page) || StableId(e.AutomationId) is not null : Controls.Contains(e.Role));
    private static string RoleOf(UIElementInfo e) => ObservationFormatter.RoleName(e.Role, e.Subrole);

    private Lesson? Subject(AgentAction step, ScreenObservation screen)
    {
        switch (step)
        {
            case AgentAction.Click { Target: Target.Element { Id: var id }, Modifiers: KeyModifiers.None, Count: 1 or 2 } click:
                if (screen.Elements.FirstOrDefault(e => e.Id == id) is not { } e || !IsControl(e) || PlaceOf(screen, e) is not { } place) return null;
                // Risky buttons and the answers of dialogs always have to be judged anew.
                if (RiskGate.RiskyLabel(e) is not null || RiskTerms.ConfirmLabels.Contains(string.Join(' ', RiskGate.Words(e.Label)))) return null;
                var (name, key) = (InterfaceTerms.Name(e.Label), UniqueId(e, screen));
                return name is null && key is null ? null : new() { Place = place, Way = Way(click), Role = RoleOf(e), Name = name, Id = key, Near = Around(e, screen) };
            case AgentAction.Key { Combos: [{ RepeatCount: 1 } combo] } when IsShortcut(combo) && RiskGate.RiskyShortcut(combo, screen.AppId, screen.AppName, screen.FocusedElement) is null:
                return PlaceOf(screen, screen.FocusedElement) is { } where ? new() { Place = where, Way = combo.WindowsName() } : null;
            default: return null;
        }
    }

    private static string Way(AgentAction.Click c) => c.Button == MouseButton.Right ? "right-click" : c.Count == 2 ? "double-click" : "click";

    /// <summary>Never a key that writes something, and none that only edits.</summary>
    private static bool IsShortcut(KeyCombo c) => !c.EntersText() && !c.IsReturn() && (FunctionKey().IsMatch(c.Key) && c.Modifiers == 0
        || c.Key.Length == 1 && c.Modifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift) or KeyModifiers.Alt && !(c.Modifiers == KeyModifiers.Control && "acvxyz".Contains(c.Key)));
    [GeneratedRegex(@"^f\d{1,2}$")] private static partial Regex FunctionKey();

    private static bool IsSame(Lesson l, Lesson s) => l.Place == s.Place && l.Way == s.Way && l.Role == s.Role
        && (l.Role is null || (l.Name is not null && l.Name == s.Name) || (l.Id is not null && l.Id == s.Id)); // The same id with another name: it was renamed.

    /// <summary>Of the elements of one screen, those that something could be noted about. For measuring.</summary>
    public static int CountLearnable(IReadOnlyList<UIElementInfo> elements)
    {
        var screen = new ScreenObservation { Elements = elements };
        return elements.Count(e => IsControl(e) && (InterfaceTerms.Name(e.Label) is not null || UniqueId(e, screen) is not null));
    }

    private static string? UniqueId(UIElementInfo e, ScreenObservation screen) =>
        StableId(e.AutomationId) is { } id && Tree(screen).Count(o => o.AutomationId == e.AutomationId) == 1 ? id : null;

    /// <summary>Null for an id made up anew each time (Chromium counts its "view_24"), or numbered like the rows of a list.</summary>
    private static string? StableId(string id) => id.Length is < 3 or > 80 || !id.Any(char.IsLetter) || id.Contains(':') || id.Begins("view_") || id.Count(char.IsDigit) > 2 ? null
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16];

    // ---- What changed

    /// <summary>What opened. Null: it closed something, or can't be told.</summary>
    private static (Opened? Outcome, List<string> Names) Compare(ScreenObservation before, ScreenObservation after, string place)
    {
        var (old, all, isWhole) = Trees(before, after);
        var had = old.Select(e => (e.Role, e.Label)).ToHashSet();
        var layers = old.Select(e => e.Layer).ToHashSet();
        if (old.Any(e => e.Layer is { } l && all.All(a => a.Layer != l))) return (null, []);
        var fresh = all.Where(e => !had.Contains((e.Role, e.Label))).ToList();
        var layer = fresh.Where(e => e.Layer is not null && !layers.Contains(e.Layer)).ToList();
        if (layer.Count > 0) fresh = layer;
        var names = fresh.Where(e => (IsControl(e) || (e.IsTextInput && !e.IsSecure) || e.Role is "AXCheckBox" or "AXSwitch") && (layer.Count > 0 || PlaceOf(after, e) == place))
            .Select(e => InterfaceTerms.Name(e.Label)).OfType<string>().Distinct().Take(MostNames).ToList();
        if (layer.Count > 0)
            return (layer[0].Layer switch { ElementLayer.Menu => Opened.Menu, ElementLayer.Popover => Opened.Popover, _ => Opened.Dialog }, names);
        if (names.Count > 0) return (Opened.View, names);
        // Without a usable list, no news is not an answer.
        return !isWhole && (before.Truncated || after.Truncated) || all.Count(e => !e.IsMenuBarItem) < FewestElements ? (null, names) : (Opened.Nothing, names);
    }

    /// <summary>The focus and the place of things don't count: a click moves the focus even when nothing else happens.</summary>
    private static bool LooksUntouched(ScreenObservation before, ScreenObservation after)
    {
        if (before.WindowTitle != after.WindowTitle) return false;
        var (old, all, _) = Trees(before, after);
        static Dictionary<(string, string), string?> Values(ScreenObservation s) => s.Elements.Where(e => e.Value is not null).GroupBy(e => (e.Role, e.Label)).ToDictionary(g => g.Key, g => g.First().Value);
        var (was, now) = (Values(before), Values(after));
        return old.Select(e => (e.Role, e.Label, e.Selected, e.Enabled, e.Layer)).SequenceEqual(all.Select(e => (e.Role, e.Label, e.Selected, e.Enabled, e.Layer)))
            && was.All(v => !now.TryGetValue(v.Key, out var value) || value == v.Value);
    }

    /// <summary>Both in full, or both as listed: a list that was cut elsewhere looks like a change.</summary>
    private static (IReadOnlyList<UIElementInfo> Before, IReadOnlyList<UIElementInfo> After, bool IsWhole) Trees(ScreenObservation before, ScreenObservation after) =>
        before.Whole is { Count: > 0 } a && after.Whole is { Count: > 0 } b ? (a, b, true) : (before.Elements, after.Elements, false);

    /// <summary>Whether controls came or went. New texts and rows don't count: a message may arrive at any time.</summary>
    internal static bool LooksDifferent(ScreenObservation before, ScreenObservation after)
    {
        var (old, all, _) = Trees(before, after);
        static HashSet<(string, string, ElementLayer?)> Parts(IReadOnlyList<UIElementInfo> tree) => [.. tree.Where(e => IsControl(e) || e.IsTextInput).Select(e => (e.Role, e.Label, e.Layer))];
        return !Parts(old).SetEquals(Parts(all));
    }

    // ---- Where

    private static string? PlaceOf(ScreenObservation screen, UIElementInfo? e)
    {
        var app = KnownApps.Canonical(screen.AppId)!;
        if (e?.Page is not { } page || !KnownApps.BrowserAppIds.Contains(app)) return app;
        // The page's own controls belong to the site; one whose address isn't known, or that is on this network, is left alone.
        return page.Length is > 3 and <= 100 && page.Contains('.') && !page.All(c => char.IsAsciiDigit(c) || c is '.' or ':') && !page.Ends(".local") ? page.Begins("www.") ? page[4..] : page : null;
    }

    [GeneratedRegex(@"incognito|inprivate|private|prywatn", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PrivateWindow();

    /// <summary>Passwords, money and private windows: nothing is learned there, and nothing told.</summary>
    public static bool IsPrivate(ScreenObservation screen)
    {
        if (KnownApps.Canonical(screen.AppId) is not { } app || InterfaceTerms.IsPrivateApp(app)) return true;
        if (screen.Elements.Concat(screen.Whole ?? []).Any(e => e.IsSecure || (e.Page is { Length: > 0 } page && InterfaceTerms.IsPrivateSite(page)))) return true;
        return KnownApps.BrowserAppIds.Contains(app)
            && (PrivateWindow().IsMatch(screen.WindowTitle ?? "") || screen.Elements.Any(e => e.Page is null && e.Layer is null && !IsTab(e) && PrivateWindow().IsMatch(e.Label)));
    }

    // ---- Telling

    /// <summary>Lines for the model about what is on this screen now, the surest first. Empty when nothing is known.</summary>
    /// <param name="sought">What the user asked for, in their words: where a control with such a name was seen is told too. It is never kept.</param>
    public IReadOnlyList<string> Hints(ScreenObservation screen, string? sought = null)
    {
        if (!isOn() || !screen.AccessibilityAvailable || string.IsNullOrEmpty(screen.AppId) || IsPrivate(screen) || Lessons is not { } all) return [];
        var places = screen.Elements.Select(e => PlaceOf(screen, e)).Append(PlaceOf(screen, null)).OfType<string>().ToHashSet();
        var shown = screen.Elements.Select(e => InterfaceTerms.Name(e.Label)).OfType<string>().ToHashSet();
        var (controls, shortcuts) = (new List<string>(), new List<string>());
        var meant = sought is null ? [] : ElementFinder.Words(sought, 60);
        foreach (var l in all.Where(l => places.Contains(l.Place) && now() - l.At <= Kept).OrderByDescending(l => meant.Length > 0 && Sure(l).Any(n => InterfaceTerms.IsNamedIn(n, meant))).ThenByDescending(l => l.Worked).ThenByDescending(l => l.At))
        {
            var trust = TrustIn(l, screen);
            if (trust == Trust.Guess || !IsStillThere(l, screen) || Effect(l, shown) is not { } effect) continue;
            if (l.Role is null)
            {
                if (shortcuts.Count < ToldShortcuts) shortcuts.Add($"{l.Way}: {effect}");
                continue;
            }
            if (controls.Count >= ToldHints) continue;
            var found = Here(l, screen);
            if (found.Count > 0 && HoldsIn(l, screen)) controls.Add($"{l.Way} {string.Join(' ', found.Select(e => "#" + e.Id))}: {effect}");
        }
        if (sought is not null) shown.UnionWith(Tree(screen).Select(e => InterfaceTerms.Name(e.Label)).OfType<string>());
        return [.. sought is null ? [] : Routes(screen, all, places, shown, sought), .. controls, .. shortcuts, .. General(screen, all)];
    }

    /// <summary>The lesson's control on this screen.</summary>
    private static List<UIElementInfo> Here(Lesson l, ScreenObservation screen)
    {
        var here = screen.Elements.Where(e => e.Enabled && RoleOf(e) == l.Role && IsControl(e) && PlaceOf(screen, e) == l.Place).ToList();
        var found = l.Name is null ? [] : here.Where(e => InterfaceTerms.Name(e.Label) == l.Name).Take(3).ToList();
        return found.Count == 0 && l.Id is not null ? [.. here.Where(e => UniqueId(e, screen) == l.Id)] : found;
    }

    private static string? Effect(Lesson l, HashSet<string> shown)
    {
        if (l.Failed >= Enough) return $"nothing visible happened the last {l.Failed} times";
        if (l.Worked < Enough) return null;
        var names = Sure(l);
        if (names.Count > 0 && names.All(shown.Contains)) return null; // It is open already.
        var with = names.Count == 0 ? "" : string.Join(", ", names.Select(n => $"“{n}”"));
        return l.Opens switch
        {
            Opened.View => with.Length == 0 ? null : "led to " + with,
            Opened.Nothing => null,
            var kind => $"opened a {kind.ToString().ToLowerInvariant()}" + (with.Length == 0 ? "" : " with " + with),
        } is { } effect ? effect + (l.Failed > 0 ? " (not the last time)" : "") : null;
    }

    private static List<string> Sure(Lesson l) => [.. l.Names.Where(n => n.Value >= Enough).OrderByDescending(n => n.Value).Take(ToldNames).Select(n => n.Key)];

    // ---- What the user sees of it

    /// <summary>Control or shortcut, then what it opened; Name null when it isn't kept.</summary>
    public sealed record Known(string? Name, IReadOnlyList<string> Opened);
    public sealed record KnownPlace(string Name, int Count, IReadOnlyList<Known> Examples);

    /// <summary>Everything kept, by app and site.</summary>
    public IReadOnlyList<KnownPlace> Places => [.. (Lessons ?? []).GroupBy(l => l.Place).OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => new KnownPlace(g.Key, g.Count(), [.. g.OrderByDescending(l => l.Worked).Take(3).Select(l => new Known(l.Role is null ? l.Way : l.Name, Sure(l)))]))];

    /// <summary>What was forgotten must not come back with an older copy of the file.</summary>
    public Action? OnForgotten { get; set; }

    /// <param name="place">Null: everything.</param>
    public void Forget(string? place = null)
    {
        ForgetHere(place);
        OnForgotten?.Invoke();
    }
    private void ForgetHere(string? place)
    {
        if (place is not null)
        {
            if (Lessons is not { } all) return;
            all.RemoveAll(l => l.Place == place);
            states.RemoveAll(s => s.Place == place);
            if (all.Count > 0) { Save(); return; }
        }
        (lessons, states) = ([], []);
        try { File.Delete(path); File.Delete(path + ".new"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Save(); }
    }

    // ---- The file

    private void Trim(List<Lesson> all)
    {
        all.RemoveAll(l => now() - l.At > Kept);
        TrimStates();
        if (all.Count > MostLessons) { var oldest = all.OrderBy(l => l.At).Take(all.Count - MostLessons).ToHashSet(); all.RemoveAll(oldest.Contains); }
    }

    private List<Lesson>? Load()
    {
        try
        {
            var data = unprotect(FileRetry.Run(() => File.ReadAllBytes(path)));
            // Up to 0.23 the file was only the list.
            var kept = data.AsSpan().TrimStart(" \r\n\t"u8) is [(byte)'[', ..] ? new(JsonSerializer.Deserialize<List<Lesson>>(data) ?? [], []) : JsonSerializer.Deserialize<Contents>(data);
            var all = kept?.Lessons ?? [];
            states = [.. (kept?.States ?? []).Where(s => s is { Place: not null, Marks: not null, Names: not null } && s.Names.All(n => InterfaceTerms.Name(n) == n))];
            // Told to the model: whatever is in the file has to be such a name too.
            all.RemoveAll(l => l is not { Place: not null, Way: not null, Names: not null } || (l.Name is not null && InterfaceTerms.Name(l.Name) != l.Name) || l.Names.Keys.Any(n => InterfaceTerms.Name(n) != n));
            Trim(all);
            return all;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException or CryptographicException or NotSupportedException) { return []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var next = path + ".new";
            FileRetry.WriteThrough(next, protect(JsonSerializer.SerializeToUtf8Bytes(new Contents(Lessons ?? [], states))));
            File.Move(next, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { } // Remembered until the app ends.
    }
}

/// <summary>Tries to carry out the user's instruction using only local interface knowledge. Returns a plan of actions
/// when confident, else null. Never bypasses RiskGate: every step still goes through the executor's consent checks.
/// Only learns from user-commanded actions (InterfaceMemory); this only executes what was already learned.</summary>
public sealed partial class InterfaceMemory
{
    /// <summary>A plan of actions derived from local interface knowledge.</summary>
    public sealed record LocalPlan(IReadOnlyList<AgentAction> Actions, IReadOnlyList<string> Descriptions, string Goal, double Confidence);

    /// <summary>How many learned steps must match the user's words to consider it a candidate.</summary>
    private const int MinWordOverlap = 1;
    /// <summary>Minimum confidence (0-1) to act locally. Confirmed=1.0, Suspect=0.5, Guess=0.3.</summary>
    private const double MinConfidence = 0.6;
    /// <summary>Maximum steps in a local plan.</summary>
    private const int MaxPlanSteps = 4;

    private static readonly System.Text.RegularExpressions.Regex WordSplitter = new(@"\p{L}+|\p{N}+", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Tries to find a local plan for the user's instruction on the given screen.
    /// Returns null when local knowledge is insufficient or disabled.</summary>
    public LocalPlan? TryActivate(string instruction, ScreenObservation screen)
    {
        if (!isOn()) return null;
        if (Lessons is not { Count: > 0 } lessons) return null;
        if (!screen.AccessibilityAvailable || string.IsNullOrEmpty(screen.AppId) || IsPrivate(screen)) return null;

        var words = ExtractWords(instruction);
        if (words.Count == 0) return null;

        var places = screen.Elements.Select(e => PlaceOf(screen, e)).Append(PlaceOf(screen, null)).OfType<string>().ToHashSet();
        var relevant = lessons.Where(l => places.Contains(l.Place) && l.Worked >= Enough && l.Failed == 0).ToList();
        if (relevant.Count == 0) return null;

        // Find goal states that match the user's words
        var goalStates = states
            .Where(s => places.Contains(s.Place) && s.Names.Any(n => words.Any(w => InterfaceTerms.IsNamedIn(n, [w]))))
            .OrderByDescending(s => s.Names.Count(n => words.Any(w => InterfaceTerms.IsNamedIn(n, [w]))))
            .ThenByDescending(s => s.At)
            .Take(8)
            .ToList();

        if (goalStates.Count == 0) return null;

        // For each goal, try to find a route from the current state
        var currentPlace = places.FirstOrDefault(p => relevant.Any(l => l.Place == p));
        if (currentPlace is null) return null;
        var currentStateId = StateOf(screen, currentPlace);
        if (currentStateId is null) return null;

        // For route finding, we need all confirmed lessons in this place, not just ones that hold in the current state
        // (HoldsIn is only for the first step; subsequent steps chain through states)
        var sureLessons = relevant.Where(l => l.To is not null && l.Worked >= Enough && l.Failed == 0).ToList();
        if (sureLessons.Count == 0) return null;

        LocalPlan? bestPlan = null;
        double bestScore = 0;

        foreach (var goal in goalStates)
        {
            // First step must be executable from current screen
            var firstStepLessons = sureLessons.Where(l => HoldsIn(l, screen) && (l.Role is null || Here(l, screen).Count > 0)).ToList();
            if (firstStepLessons.Count == 0) continue;
            var plan = FindRoute(currentStateId.Value, goal, sureLessons, screen, words);
            if (plan is not null)
            {
                double score = ScorePlan(plan, words);
                if (score > bestScore && score >= MinConfidence)
                {
                    bestScore = score;
                    bestPlan = plan;
                }
            }
        }

        return bestPlan;
    }

    private List<string> ExtractWords(string text) => [.. WordSplitter.Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length >= 2).Distinct()];

    private LocalPlan? FindRoute(int fromState, State goal, List<Lesson> sure, ScreenObservation screen, List<string> words)
    {
        var queue = new System.Collections.Generic.Queue<List<Lesson>>(sure.Where(l => l.From?.Contains(fromState) == true && (l.Role is null || Here(l, screen).Count > 0)).Select(l => new List<Lesson> { l }));
        var seen = new HashSet<int>();

        while (queue.TryDequeue(out var way))
        {
            if (way.Count >= MaxPlanSteps) continue;
            int at = way[^1].To!.Value;

            if (at == goal.Id)
            {
                return BuildPlan(way, screen, words, goal);
            }

            if (!seen.Add(at)) continue;

            foreach (var next in sure.Where(l => l.From?.Contains(at) == true && (l.Role is null || l.Name is not null)))
            {
                queue.Enqueue([.. way, next]);
            }
        }
        return null;
    }

    private LocalPlan BuildPlan(List<Lesson> way, ScreenObservation screen, List<string> words, State goal)
    {
        var actions = new List<AgentAction>();
        var descriptions = new List<string>();

        for (int i = 0; i < way.Count; i++)
        {
            var lesson = way[i];
            var here = Here(lesson, screen);
            var target = here.Count > 0 ? new Hyperglide.Target.Element(here[0].Id) : null;

            if (target is not null)
            {
                var action = lesson.Way switch
                {
                    "click" => new AgentAction.Click(target),
                    "double-click" => new AgentAction.Click(target, MouseButton.Left, 2),
                    "right-click" => new AgentAction.Click(target, MouseButton.Right),
                    _ => null
                };
                if (action is not null)
                {
                    actions.Add(action);
                    descriptions.Add($"{lesson.Way} {string.Join(' ', here.Take(1).Select(e => "#" + e.Id))} ({lesson.Name ?? lesson.Role})");
                }
            }
            else if (lesson.Role is null) // shortcut
            {
                if (KeyCodes.ParseCombo(lesson.Way) is { } combo)
                {
                    actions.Add(new AgentAction.Key([combo]));
                    descriptions.Add($"{lesson.Way} (shortcut)");
                }
            }
        }

        if (actions.Count == 0) return null;

        double confidence = way.All(l => l.Worked >= Enough && l.Failed == 0 && IsStillThere(l, screen)) ? 1.0
            : way.Any(l => l.Failed > 0 || !IsStillThere(l, screen)) ? 0.5 : 0.8;

        return new LocalPlan(actions, descriptions, goal.Names.FirstOrDefault(n => words.Any(w => InterfaceTerms.IsNamedIn(n, [w]))) ?? "local knowledge", confidence);
    }

    private double ScorePlan(LocalPlan plan, List<string> words)
    {
        double baseScore = plan.Confidence;
        // Boost if plan descriptions contain user's words
        int wordMatches = plan.Descriptions.Count(d => words.Any(w => d.Contains(w, StringComparison.OrdinalIgnoreCase)));
        return Math.Min(1.0, baseScore + wordMatches * 0.1);
    }
}
