namespace Hyperglide.Core;

/// <summary>Requests simple enough to run without asking the model: "open Notepad", "scroll down", "new tab". They still go
/// through the risk gate and the executor's own checks. Anything this grammar doesn't recognize exactly, or an `open` that
/// fails, goes to the model as usual.
/// Shortcuts depend on the app in front: Ctrl+R is Reload in a browser but Reply in Outlook, Ctrl+C interrupts a program in a
/// terminal, and Ctrl+W closes the whole window in an app without tabs. Those go to the model unless the app in front is one
/// where they mean what was asked.</summary>
public static class InstantCommands
{
    /// <summary>The commands for `instruction`, or null when it needs the model.</summary>
    /// <param name="frontmostAppId">The app that will get the keys (null when unknown: app-specific shortcuts go to the model).</param>
    /// <param name="frontIsSelf">Hyperglide itself is in front: every shortcut would land in its own windows, so they go to the
    /// model. Scrolls and `open` stay instant.</param>
    /// <param name="lastScroll">The last instant scroll, for "again" / "more".</param>
    public static IReadOnlyList<AgentAction>? Actions(string instruction, string? frontmostAppId = null, bool frontIsSelf = false,
        (DateTimeOffset At, int Dy)? lastScroll = null, DateTimeOffset? now = null)
    {
        var text = Normalized(instruction);
        if (text.Length is 0 or > 60) return null;
        // A gated phrase never falls through to `open` or `scroll` ("new tab" in Outlook is not "open tab").
        if (Shortcuts.TryGetValue(text, out var shortcut))
            return !frontIsSelf && Keys(shortcut, KnownApps.Canonical(frontmostAppId)) is { } keys ? [new AgentAction.Key([keys])] : null;
        var action = RepeatScroll(text, lastScroll, now ?? DateTimeOffset.Now) ?? ScrollCommands.GetValueOrDefault(text) ?? Open(text, instruction);
        return action is null ? null : [action];
    }

    private enum Shortcut
    {
        NewWindow, Undo, Redo, Copy, Paste, SelectAll, Save, Find, ZoomIn, ZoomOut, // Nearly every app.
        NewTab, CloseTab, ReopenTab, NextTab, PreviousTab, // Apps with tabs.
        Reload, Back, Forward, // Browsers.
    }

    private static KeyCombo? Keys(Shortcut shortcut, string? app)
    {
        const KeyModifiers ctrl = KeyModifiers.Control, ctrlShift = KeyModifiers.Control | KeyModifiers.Shift;
        if (app is not null && KnownApps.TerminalAppIds.Contains(app))
        {
            // Ctrl+C, Ctrl+Z, Ctrl+S and others go to the program running in a terminal.
            bool windowsTerminal = app == "windowsterminal";
            return shortcut switch
            {
                Shortcut.Paste when windowsTerminal || app is "cmd" or "powershell" or "pwsh" or "conhost" => new(ctrl, "v"),
                _ when !windowsTerminal => null,
                Shortcut.Copy => new(ctrlShift, "c"),
                Shortcut.NewWindow => new(ctrlShift, "n"),
                Shortcut.Find => new(ctrlShift, "f"),
                Shortcut.SelectAll => new(ctrlShift, "a"),
                Shortcut.ZoomIn => new(ctrl, "="),
                Shortcut.ZoomOut => new(ctrl, "-"),
                Shortcut.NewTab => new(ctrlShift, "t"),
                Shortcut.CloseTab => new(ctrlShift, "w"),
                Shortcut.NextTab => new(ctrl, "tab"),
                Shortcut.PreviousTab => new(ctrlShift, "tab"),
                _ => null,
            };
        }
        bool browser = app is not null && KnownApps.BrowserAppIds.Contains(app);
        bool tabs = app is not null && KnownApps.TabbedAppIds.Contains(app);
        return shortcut switch
        {
            Shortcut.NewWindow => new(ctrl, "n"),
            Shortcut.Undo => new(ctrl, "z"),
            Shortcut.Redo => new(ctrl, "y"),
            Shortcut.Copy => new(ctrl, "c"),
            Shortcut.Paste => new(ctrl, "v"),
            Shortcut.SelectAll => new(ctrl, "a"),
            Shortcut.Save => new(ctrl, "s"),
            Shortcut.Find => new(ctrl, "f"),
            Shortcut.ZoomIn => new(ctrl, "="),
            Shortcut.ZoomOut => new(ctrl, "-"),
            Shortcut.NewTab when tabs => new(ctrl, "t"),
            Shortcut.CloseTab when tabs => new(ctrl, "w"),
            Shortcut.NextTab when tabs => new(ctrl, "tab"),
            Shortcut.PreviousTab when tabs => new(ctrlShift, "tab"),
            Shortcut.ReopenTab when browser => new(ctrlShift, "t"),
            Shortcut.Reload when browser => new(ctrl, "r"),
            Shortcut.Back when browser => new(KeyModifiers.Alt, "left"),
            Shortcut.Forward when browser => new(KeyModifiers.Alt, "right"),
            _ => null,
        };
    }

    private static readonly Dictionary<string, Shortcut> Shortcuts = MakeShortcuts(
        (Shortcut.NewWindow, ["new window", "open a new window", "nowe okno", "otworz nowe okno"]),
        (Shortcut.Undo, ["undo", "cofnij", "cofnij to", "cofnac"]),
        (Shortcut.Redo, ["redo", "ponow", "ponow to", "ponowic"]),
        (Shortcut.Copy, ["copy", "copy that", "kopiuj", "kopiuj to", "skopiuj", "skopiuj to", "skopiowac"]),
        (Shortcut.Paste, ["paste", "paste it", "wklej", "wklej to", "wkleic"]),
        (Shortcut.SelectAll, ["select all", "zaznacz wszystko", "zaznacz calosc", "zaznaczyc wszystko"]),
        (Shortcut.Save, ["save", "save it", "zapisz", "zapisac"]),
        (Shortcut.Find, ["find", "znajdz", "szukaj", "wyszukaj", "znalezc"]),
        (Shortcut.ZoomIn, ["zoom in", "powieksz", "przybliz", "powieksz widok", "przybliz widok", "powiekszyc", "przyblizyc"]),
        (Shortcut.ZoomOut, ["zoom out", "pomniejsz", "oddal", "pomniejsz widok", "oddal widok", "pomniejszyc", "oddalic"]),
        (Shortcut.NewTab, ["new tab", "open a new tab", "open new tab", "nowa karta", "otworz nowa karte", "otworz karte", "otworzyc nowa karte",
            "nowa zakladka", "otworz nowa zakladke"]),
        (Shortcut.CloseTab, ["close tab", "close this tab", "close the tab", "zamknij karte", "zamknij ta karte", "zamknij te karte",
            "zamknij obecna karte", "zamknij biezaca karte", "zamknij aktywna karte", "zamknac karte", "zamknij zakladke", "zamknij ta zakladke", "zamknij te zakladke"]),
        (Shortcut.ReopenTab, ["reopen closed tab", "otworz ponownie zamknieta karte", "przywroc zamknieta karte", "przywroc karte",
            "otworz zamknieta karte", "cofnij zamkniecie karty", "przywroc zamknieta zakladke", "przywroc zakladke"]),
        (Shortcut.NextTab, ["next tab", "nastepna karta", "kolejna karta", "przelacz na nastepna karte", "przejdz do nastepnej karty", "nastepna zakladka", "kolejna zakladka"]),
        (Shortcut.PreviousTab, ["previous tab", "poprzednia karta", "wczesniejsza karta", "przelacz na poprzednia karte", "przejdz do poprzedniej karty", "poprzednia zakladka"]),
        (Shortcut.Reload, ["reload", "reload the page", "refresh", "refresh the page", "odswiez", "odswiez strone", "odswiezyc", "odswiezyc strone",
            "przeladuj", "przeladuj strone", "przeladowac", "przeladowac strone"]),
        (Shortcut.Back, ["go back", "wroc", "wstecz", "cofnij strone", "poprzednia strona", "wroc do poprzedniej strony"]),
        (Shortcut.Forward, ["go forward", "do przodu", "naprzod", "nastepna strona", "przejdz dalej", "idz dalej"]));

    private static Dictionary<string, Shortcut> MakeShortcuts(params (Shortcut Shortcut, string[] Phrases)[] groups) =>
        groups.SelectMany(g => g.Phrases.Select(p => (p, g.Shortcut))).ToDictionary(x => x.p, x => x.Shortcut);

    /// <summary>How long after an instant scroll "again" or "more" repeats it.</summary>
    internal static readonly TimeSpan RepeatScrollWindow = TimeSpan.FromSeconds(15);

    private static AgentAction? RepeatScroll(string text, (DateTimeOffset At, int Dy)? last, DateTimeOffset now)
    {
        if (last is not { Dy: not 0 } scroll || now - scroll.At > RepeatScrollWindow) return null;
        return text switch
        {
            "again" or "more" or "jeszcze" or "jeszcze raz" or "wiecej" => Scroll(scroll.Dy),
            "a little more" or "a bit more" or "troche wiecej" or "jeszcze troche" or "odrobine wiecej" or "lekko wiecej" =>
                Scroll(scroll.Dy / 2 is not 0 and var half ? half : Math.Sign(scroll.Dy)),
            _ => null,
        };
    }

    private static AgentAction Scroll(int lines) => new AgentAction.Scroll(null, 0, lines);

    /// <summary>Lines in a "page down".</summary>
    internal const int PageLines = 25;

    private static readonly Dictionary<string, AgentAction> ScrollCommands = MakeScrollCommands();

    private static Dictionary<string, AgentAction> MakeScrollCommands()
    {
        var map = new Dictionary<string, AgentAction>();
        foreach (var (direction, sign) in new[] { ("down", 1), ("up", -1) })
        {
            map["page " + direction] = Scroll(sign * PageLines);
            foreach (var (suffix, lines) in new[] { ("", 5), (" a bit", 2), (" a little", 2), (" a lot", 15), (" more", 5), (" a page", PageLines) })
                map[$"scroll {direction}{suffix}"] = Scroll(sign * lines);
        }
        (string[] Phrases, string Bare, string[] Verbs, int Sign)[] directions =
        [
            (["w dol", "na dol", "do dolu"], "dol", ["przewin", "przewinac", "zjedz"], 1),
            (["w gore", "do gory", "na gore"], "gore", ["przewin", "przewinac"], -1),
        ];
        (string[] Words, int Lines, bool AllowBare)[] amounts =
        [
            (["troche", "odrobine", "kawalek", "lekko"], 2, true),
            (["mocno", "duzo", "bardzo", "szybko"], 15, true),
            (["dalej", "wiecej", "jeszcze"], 5, false),
        ];
        foreach (var d in directions)
        {
            foreach (var dir in d.Phrases)
            {
                map[dir] = Scroll(d.Sign * 5);
                foreach (var verb in d.Verbs) map[$"{verb} {dir}"] = Scroll(d.Sign * 5);
                foreach (var (words, lines, allowBare) in amounts)
                    foreach (var word in words)
                    {
                        if (allowBare) map[$"{word} {dir}"] = Scroll(d.Sign * lines);
                        map[$"przewin {word} {dir}"] = map[$"przewinac {word} {dir}"] = map[$"przewin {dir} {word}"] = Scroll(d.Sign * lines);
                    }
                foreach (var page in new[] { "strona", "strone", "przewin strone", "przewin o strone" }) map[$"{page} {dir}"] = Scroll(d.Sign * PageLines);
            }
            map["przewin " + d.Bare] = Scroll(d.Sign * 5);
        }
        return map;
    }

    private static readonly HashSet<string> AddressOnlyOpenVerbs =
    [
        "go to ",
        "przejdz do ", "przejdz na ", "przejsc do ", "przejsc na ",
        "idz do ", "idz na ",
        "wejdz na ", "wejdz do ", "wejsc na ", "wejsc do ",
        "otworz strone ", "otworzyc strone ",
    ];

    private static readonly string[] OpenVerbs =
    [
        "open ", "launch ", "start ", "switch to ", "go to ", "open up ",
        "otworz ", "otworzyc ", "otworz aplikacje ", "otworzyc aplikacje ",
        "uruchom ", "uruchomic ", "uruchom aplikacje ", "uruchomic aplikacje ",
        "wlacz ", "wlaczyc ", "wlacz aplikacje ", "wlaczyc aplikacje ",
        "odpal ", "odpalic ",
        "przelacz na ", "przelaczyc na ", "przelacz do ", "przelaczyc do ",
        "przelacz sie na ", "przelaczyc sie na ",
        "przejdz do ", "przejdz na ", "przejsc do ", "przejsc na ",
        "idz do ", "idz na ",
        "wejdz na ", "wejdz do ", "wejsc na ", "wejsc do ",
        "otworz strone ", "otworzyc strone ",
    ];

    private static readonly HashSet<string> BlockedOpenWords =
    [
        // English
        "the", "my", "a", "an", "this", "that", "it", "new", "and", "then", "in", "on",
        "with", "for", "to", "from", "of", "all", "last", "latest", "first", "next",
        "previous", "settings", "preferences", "file", "folder", "tab", "window", "email",
        "message", "link", "page", "document", "procedure",
        // Polish pronouns, determiners, ordinals, conjunctions, prepositions, generic UI nouns
        "ten", "ta", "te", "to", "tym", "tej", "tego", "moj", "moja", "moje", "moim", "mojej", "mojego",
        "twoj", "twoja", "twoje", "nasz", "nasza", "nasze", "jakis", "jakas", "jakies",
        "nowy", "nowa", "nowe", "nowego", "nowej",
        "ostatni", "ostatnia", "ostatnie", "ostatniego", "ostatniej",
        "pierwszy", "pierwsza", "pierwsze", "pierwszego", "pierwszej",
        "nastepny", "nastepna", "nastepne", "nastepnego", "nastepnej",
        "kolejny", "kolejna", "kolejne", "kolejnego", "kolejnej",
        "poprzedni", "poprzednia", "poprzednie", "poprzedniego", "poprzedniej",
        "wszystkie", "wszystkich", "wszystko",
        "i", "oraz", "lub", "albo", "a", "ale", "potem", "nastepnie",
        "w", "we", "na", "z", "ze", "dla", "do", "od", "po", "o", "u", "nad", "pod", "przed", "przez", "bez", "za",
        "czy", "jak", "gdzie", "kiedy",
        "ustawienia", "ustawien", "ustawienie", "preferencje", "preferencji",
        "plik", "pliki", "pliku", "plikow", "folder", "foldery", "folderu", "folderow", "katalog", "katalogu",
        "karta", "karte", "karty", "kart", "zakladka", "zakladke", "zakladki",
        "okno", "okna", "okien", "email", "emaile", "emaila", "e-mail", "maila", "maile",
        "wiadomosc", "link", "linki", "linka", "linkow", "strona", "strone", "strony", "stron",
        "dokument", "dokumenty", "dokumentu", "dokumentow", "efekt", "efekty", "efektow", "tryb", "trybu",
        // Negations: "otwórz nie Safari" or "open Safari not Chrome" is not a plain request to open something.
        "nie", "nigdy", "zamiast", "not", "never", "dont", "instead",
    ];

    /// <summary>"open Notepad", "switch to Slack", "go to github.com" (and Polish equivalents). Only a short name or address: "open
    /// the settings", "open Edge and search for…" or "open my last email" need the model, and so does a file name ("raport.pdf").</summary>
    private static AgentAction? Open(string text, string original)
    {
        var verb = OpenVerbs.Where(text.Begins).MaxBy(v => v.Length);
        if (verb is null) return null;
        var target = text[verb.Length..].Trim();
        var words = target.SplitWords();
        if (words.Length is 0 or > 3 || FileNameCheck.LooksLikeFileName(target)) return null;
        bool address = IsAddress(target);
        if (AddressOnlyOpenVerbs.Contains(verb) && !address) return null;
        if (!address && (words.Any(BlockedOpenWords.Contains) || !target.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.' or '+'))) return null;
        // The user's own spelling (the app name's case matters for display, not for launching).
        return new AgentAction.Open(OriginalTarget(original, target));
    }

    private static bool IsAddress(string target)
    {
        if (target.Has(" ")) return false;
        if (target.Begins("http://") || target.Begins("https://")) return true;
        var parts = target.Split('.');
        return parts.Length >= 2 && parts[^1].Length is >= 2 and <= 6 && parts[^1].All(char.IsLetter) && parts.All(p => p.Length > 0);
    }

    private static readonly string[] PolitePrefixes =
    [
        .. new[] { "please, ", "please ", "can you ", "could you ", "prosze, ", "prosze ", "czy mozesz ", "mozesz " }
            .Concat(from name in ProductName.SpokenForms from hey in new[] { "", "hey ", "hej " } from end in new[] { ", ", " " } select hey + name + end)
            .OrderByDescending(p => p.Length),
    ];

    private static readonly string[] PoliteSuffixes =
        [.. new[] { ", please", " please", " for me", ", prosze", " prosze", ", dla mnie", " dla mnie" }.OrderByDescending(s => s.Length)];

    private static string Fold(string s) => TextTools.Fold(s.Normalize(), dropInvisible: false);
    private static string StripEnd(string s) => s.TrimEnd('.', '!', '?', ',', '…');

    internal static string Normalized(string instruction)
    {
        var t = Fold(StripEnd(instruction.Trim())).CollapseSpaces();
        while (PolitePrefixes.FirstOrDefault(t.Begins) is { } prefix) t = t[prefix.Length..];
        while (PoliteSuffixes.FirstOrDefault(t.Ends) is { } suffix) t = StripEnd(t[..^suffix.Length]);
        return t.CollapseSpaces();
    }

    private static string OriginalTarget(string original, string folded)
    {
        var t = StripEnd(original.Normalize().Trim());
        while (PoliteSuffixes.FirstOrDefault(s => t.Length >= s.Length && Fold(t[^s.Length..]) == s) is { } suffix) t = StripEnd(t[..^suffix.Length]).Trim();
        if (t.Length < folded.Length) return folded;
        var candidate = t[^folded.Length..];
        return Fold(candidate) == folded ? candidate : folded;
    }
}

/// <summary>Names like "raport.pdf", "README.md" or "setup.exe": a file, not a web address, even where the extension is also a
/// top-level domain (.md, .py, .sh, .zip, .mov). The one check for instant commands and the app launcher, so neither turns a spoken
/// file name into `https://…` and sends it to whoever owns that domain. An explicit scheme, a `host:port`, a path and a file in a
/// URL path (`github.com/x/README.md`) are not file names here.</summary>
public static class FileNameCheck
{
    /// <summary>Common document, code, image, media and archive extensions. Not those used mostly as domains (.ai, .io, .pl, .app, .dev).</summary>
    internal static readonly HashSet<string> Extensions =
    [
        // Documents and text
        "pdf", "txt", "md", "markdown", "rtf", "rtfd", "doc", "docx", "xls", "xlsx", "csv", "tsv", "ppt", "pptx",
        "key", "pages", "numbers", "pub", "odt", "ods", "odp", "epub", "log",
        // Data and configuration
        "json", "xml", "yaml", "yml", "toml", "ini", "cfg", "conf", "plist", "env", "lock", "sql", "ipynb",
        // Code
        "swift", "py", "js", "mjs", "cjs", "ts", "tsx", "jsx", "java", "kt", "cpp", "hpp", "cs", "rb", "go",
        "rs", "php", "sh", "zsh", "bash", "html", "htm", "css", "scss",
        // Images and design
        "png", "jpg", "jpeg", "gif", "heic", "webp", "svg", "tif", "tiff", "bmp", "ico", "psd", "sketch", "fig",
        // Audio, video and subtitles
        "mp3", "mp4", "mov", "m4a", "m4v", "wav", "aac", "flac", "aiff", "avi", "mkv", "webm", "srt", "vtt",
        "fcpxml", "screenstudio",
        // Archives, disk images and leftovers
        "zip", "rar", "tar", "gz", "tgz", "dmg", "pkg", "iso", "bak", "tmp",
        // Windows
        "exe", "msi", "msix", "appx", "bat", "cmd", "ps1", "psm1", "vbs", "lnk", "url", "dll", "sys", "reg", "docm", "xlsm", "xlsb", "pptm", "one",
        "pst", "msg", "eml", "accdb", "7z", "cab", "vhd", "vhdx", "wma", "wmv", "sln", "csproj", "xaml",
    ];

    /// <summary>True when `target`, with no scheme, port or path in front, names a file by its extension.</summary>
    public static bool LooksLikeFileName(string target)
    {
        var text = target.Trim();
        if (text.Has(":") || text.Begins("/") || text.Begins("\\") || text.Begins("~")) return false;
        int end = text.IndexOfAny(['/', '?', '#']);
        var host = end < 0 ? text : text[..end];
        int dot = host.LastIndexOf('.');
        return dot > 0 && dot + 1 < host.Length && host[..dot].Any(char.IsLetterOrDigit) && Extensions.Contains(host[(dot + 1)..].ToLowerInvariant());
    }
}
