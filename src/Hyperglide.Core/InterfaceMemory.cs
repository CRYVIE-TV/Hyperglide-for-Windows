using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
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
        public string? Version { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private List<Lesson>? lessons;
    /// <summary>Null while the file is only held by another program: learning then would write over all that is in it.</summary>
    private List<Lesson>? Lessons => lessons ??= Load();

    // ---- Learning

    /// <summary>Notes what the only step of a batch did. With more steps nobody can tell which one did it.</summary>
    /// <param name="before">The screen the step acted on.</param>
    public void Learn(IReadOnlyList<AgentAction> batch, ScreenObservation? before, ScreenObservation after)
    {
        if (!isOn() || before is null || !before.AccessibilityAvailable || !after.AccessibilityAvailable) return;
        if (before.AppId is not { Length: > 0 } || before.AppId != after.AppId || IsPrivate(before) || IsPrivate(after)) return;
        if (batch.Where(a => a.TouchesUI && a is not AgentAction.Move).ToList() is not [var step] || Subject(step, before) is not { } subject) return;
        if (Lessons is not { } all) return;

        var (outcome, names) = Compare(before, after, subject.Place);
        if (outcome is null) return;
        var known = all.FirstOrDefault(l => IsSame(l, subject));
        if (known is null)
        {
            // Something else changed (the focus, a value): not worth a note.
            if (outcome == Opened.Nothing && !LooksUntouched(before, after)) return;
            all.Add(known = subject);
        }
        Meet(known, before.AppVersion);
        (known.Name, known.Id, known.At) = (subject.Name ?? known.Name, subject.Id ?? known.Id, now());
        if (outcome == Opened.Nothing)
        {
            bool untouched = LooksUntouched(before, after);
            known.Failed++;
            // It does something, only not what was noted.
            if (!untouched && (known.Worked == 0 || known.Failed >= Enough)) all.Remove(known);
            else if (known.Failed >= Enough) (known.Worked, known.Opens, known.Names) = (0, Opened.Nothing, []);
        }
        else
        {
            if (known.Opens != outcome) (known.Opens, known.Worked, known.Names) = (outcome.Value, 0, []); // The interface has changed.
            known.Worked++;
            known.Failed = 0;
            foreach (var old in known.Names.Keys.Except(names).ToList()) if (--known.Names[old] <= 0) known.Names.Remove(old);
            foreach (var name in names) if (known.Names.ContainsKey(name) || known.Names.Count < MostNames) known.Names[name] = known.Names.GetValueOrDefault(name) + 1;
        }
        Trim(all);
        Save();
    }

    /// <summary>After an update of the app one more look is needed before anything about it is told again.</summary>
    private static void Meet(Lesson l, string? version)
    {
        if (l.Version == version) return;
        l.Version = version;
        l.Worked = Math.Min(l.Worked, Enough - 1);
        l.Failed = Math.Min(l.Failed, Enough - 1);
        foreach (var name in l.Names.Keys.ToList()) l.Names[name] = Math.Min(l.Names[name], Enough - 1);
    }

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
                return name is null && key is null ? null : new() { Place = place, Way = Way(click), Role = RoleOf(e), Name = name, Id = key };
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

    private static string? UniqueId(UIElementInfo e, ScreenObservation screen) =>
        StableId(e.AutomationId) is { } id && screen.Elements.Count(o => o.AutomationId == e.AutomationId) == 1 ? id : null;

    /// <summary>Null for an id made up anew each time (Chromium counts its "view_24"), or numbered like the rows of a list.</summary>
    private static string? StableId(string id) => id.Length is < 3 or > 80 || !id.Any(char.IsLetter) || id.Contains(':') || id.Begins("view_") || id.Count(char.IsDigit) > 2 ? null
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16];

    // ---- What changed

    /// <summary>What opened. Null: it closed something, or can't be told.</summary>
    private static (Opened? Outcome, List<string> Names) Compare(ScreenObservation before, ScreenObservation after, string place)
    {
        var had = before.Elements.Select(e => (e.Role, e.Label)).ToHashSet();
        var layers = before.Elements.Select(e => e.Layer).ToHashSet();
        if (before.Elements.Any(e => e.Layer is { } l && after.Elements.All(a => a.Layer != l))) return (null, []);
        var fresh = after.Elements.Where(e => !had.Contains((e.Role, e.Label))).ToList();
        var layer = fresh.Where(e => e.Layer is not null && !layers.Contains(e.Layer)).ToList();
        if (layer.Count > 0) fresh = layer;
        var names = fresh.Where(e => (IsControl(e) || (e.IsTextInput && !e.IsSecure) || e.Role is "AXCheckBox" or "AXSwitch") && (layer.Count > 0 || PlaceOf(after, e) == place))
            .Select(e => InterfaceTerms.Name(e.Label)).OfType<string>().Distinct().Take(MostNames).ToList();
        if (layer.Count > 0)
            return (layer[0].Layer switch { ElementLayer.Menu => Opened.Menu, ElementLayer.Popover => Opened.Popover, _ => Opened.Dialog }, names);
        if (names.Count > 0) return (Opened.View, names);
        // Without a usable list, no news is not an answer.
        return before.Truncated || after.Truncated || after.Elements.Count(e => !e.IsMenuBarItem) < FewestElements ? (null, names) : (Opened.Nothing, names);
    }

    /// <summary>The focus and the place of things don't count: a click moves the focus even when nothing else happens.</summary>
    private static bool LooksUntouched(ScreenObservation before, ScreenObservation after) => before.WindowTitle == after.WindowTitle
        && before.Elements.Select(e => (e.Role, e.Label, e.Value, e.Selected, e.Enabled, e.Layer)).SequenceEqual(after.Elements.Select(e => (e.Role, e.Label, e.Value, e.Selected, e.Enabled, e.Layer)));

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
    internal static bool IsPrivate(ScreenObservation screen)
    {
        if (KnownApps.Canonical(screen.AppId) is not { } app || InterfaceTerms.IsPrivateApp(app)) return true;
        if (screen.Elements.Any(e => e.IsSecure || (e.Page is { Length: > 0 } page && InterfaceTerms.IsPrivateSite(page)))) return true;
        return KnownApps.BrowserAppIds.Contains(app)
            && (PrivateWindow().IsMatch(screen.WindowTitle ?? "") || screen.Elements.Any(e => e.Page is null && e.Layer is null && !IsTab(e) && PrivateWindow().IsMatch(e.Label)));
    }

    // ---- Telling

    /// <summary>Lines for the model about what is on this screen now, the surest first. Empty when nothing is known.</summary>
    public IReadOnlyList<string> Hints(ScreenObservation screen)
    {
        if (!isOn() || !screen.AccessibilityAvailable || string.IsNullOrEmpty(screen.AppId) || IsPrivate(screen) || Lessons is not { } all) return [];
        var places = screen.Elements.Select(e => PlaceOf(screen, e)).Append(PlaceOf(screen, null)).OfType<string>().ToHashSet();
        var shown = screen.Elements.Select(e => InterfaceTerms.Name(e.Label)).OfType<string>().ToHashSet();
        var (controls, shortcuts) = (new List<string>(), new List<string>());
        foreach (var l in all.Where(l => places.Contains(l.Place) && now() - l.At <= Kept).OrderByDescending(l => l.Worked).ThenByDescending(l => l.At))
        {
            // A site has no version.
            if (l.Version != screen.AppVersion || Effect(l, shown) is not { } effect) continue;
            if (l.Role is null)
            {
                if (shortcuts.Count < ToldShortcuts) shortcuts.Add($"{l.Way}: {effect}");
                continue;
            }
            if (controls.Count >= ToldHints) continue;
            var here = screen.Elements.Where(e => e.Enabled && RoleOf(e) == l.Role && IsControl(e) && PlaceOf(screen, e) == l.Place).ToList();
            var found = l.Name is null ? [] : here.Where(e => InterfaceTerms.Name(e.Label) == l.Name).Take(3).ToList();
            if (found.Count == 0 && l.Id is not null) found = [.. here.Where(e => UniqueId(e, screen) == l.Id)];
            if (found.Count > 0) controls.Add($"{l.Way} {string.Join(' ', found.Select(e => "#" + e.Id))}: {effect}");
        }
        return [.. controls, .. shortcuts];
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
        };
    }

    private static List<string> Sure(Lesson l) => [.. l.Names.Where(n => n.Value >= Enough).OrderByDescending(n => n.Value).Take(ToldNames).Select(n => n.Key)];

    // ---- What the user sees of it

    /// <summary>Control or shortcut, then what it opened; Name null when it isn't kept.</summary>
    public sealed record Known(string? Name, IReadOnlyList<string> Opened);
    public sealed record KnownPlace(string Name, int Count, IReadOnlyList<Known> Examples);

    /// <summary>Everything kept, by app and site.</summary>
    public IReadOnlyList<KnownPlace> Places => [.. (Lessons ?? []).GroupBy(l => l.Place).OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => new KnownPlace(g.Key, g.Count(), [.. g.OrderByDescending(l => l.Worked).Take(3).Select(l => new Known(l.Role is null ? l.Way : l.Name, Sure(l)))]))];

    /// <param name="place">Null: everything.</param>
    public void Forget(string? place = null)
    {
        if (place is not null)
        {
            if (Lessons is not { } all) return;
            all.RemoveAll(l => l.Place == place);
            if (all.Count > 0) { Save(); return; }
        }
        lessons = [];
        try { File.Delete(path); File.Delete(path + ".new"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Save(); }
    }

    // ---- The file

    private void Trim(List<Lesson> all)
    {
        all.RemoveAll(l => now() - l.At > Kept);
        if (all.Count > MostLessons) { var oldest = all.OrderBy(l => l.At).Take(all.Count - MostLessons).ToHashSet(); all.RemoveAll(oldest.Contains); }
    }

    private List<Lesson>? Load()
    {
        try
        {
            var all = JsonSerializer.Deserialize<List<Lesson>>(unprotect(FileRetry.Run(() => File.ReadAllBytes(path)))) ?? [];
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
            FileRetry.WriteThrough(next, protect(JsonSerializer.SerializeToUtf8Bytes(Lessons)));
            File.Move(next, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { } // Remembered until the app ends.
    }
}
