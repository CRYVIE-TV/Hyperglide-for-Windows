namespace Hyperglide.Core.Tests;

public class InstantCommandsTests
{
    private static AgentAction? Run(string text, string? app = null, bool self = false, (DateTimeOffset, int)? last = null, DateTimeOffset? now = null) =>
        InstantCommands.Actions(text, app, self, last, now) is { } actions ? Assert.Single(actions) : null;
    private static void Model(string? app, params string[] texts) { foreach (var t in texts) Assert.True(Run(t, app) is null, t); }

    [Theory]
    [InlineData("Open Edge.", "Edge"), InlineData("please launch Visual Studio Code", "Visual Studio Code"), InlineData("switch to Slack", "Slack"), InlineData("go to github.com", "github.com")]
    [InlineData("open https://example.com/a?b=1", "https://example.com/a?b=1"), InlineData("Otwórz Notatnik.", "Notatnik"), InlineData("otworz Edge,", "Edge"), InlineData("uruchom Visual Studio Code", "Visual Studio Code")]
    [InlineData("włącz Slack", "Slack"), InlineData("odpal Terminal", "Terminal"), InlineData("przełącz na Slack", "Slack"), InlineData("proszę otwórz Edge", "Edge"), InlineData("Otwórz Edge, proszę.", "Edge")]
    [InlineData("Hej Glide, uruchom Notes.", "Notes"), InlineData("przejdź do github.com", "github.com"), InlineData("wejdź na github.com", "github.com"), InlineData("Otwórz Książki.", "Książki")]
    [InlineData("otwórz https://readme.md", "https://readme.md"), InlineData("wejdź na wp.pl", "wp.pl"), InlineData("otwórz claude.ai", "claude.ai"), InlineData("otwórz zoom.us", "zoom.us")]
    [InlineData(@"otwórz C:\Temp\Raport.pdf", @"C:\Temp\Raport.pdf"), InlineData("otwórz ~/Documents/Raport.pdf", "~/Documents/Raport.pdf")]
    public void Opens(string text, string target) =>
        Assert.Equal(new Open(target), Run(text));

    [Fact]
    public void RequestsThatNeedTheModel()
    {
        Model("msedge", "open the settings", "open Edge and search for cats", "open my last email", "go to settings", "open a new folder in Explorer", "send an email to Sam", "open", "scroll to the bottom",
            "open file.txt in Notes", "delete this", "open Notes then write a list", "otwórz Edge i znajdź przepis na pierogi", "cofnij ostatnią zmianę w dokumencie i zapisz", "czy mam nową kartę?", "efekt",
            "karta graficzna", "włącz efekt", "otwórz ustawienia", "przejdź do ustawień", "otwórz mój ostatni mail", "otwórz nowy folder w Eksploratorze", "otwórz plik.txt w Notatkach", "przewiń na sam dół strony",
            "nie otwieraj Edge", "jak otworzyć nową kartę?", "zamknij wszystkie karty oprócz tej", "zapisz ten dokument jako PDF", "wklej to do notatki i popraw", "zapisz to");
        Model("msedge", "Otwórz nie Edge", "otwórz Edge nie Chrome", "uruchom nigdy Slack", "przełącz na nie Slack", "otwórz zamiast Edge", "open not Edge", "launch never Slack", "open Edge instead");
        Model("msedge", "Otwórz raport.pub", "Otwórz raport.pdf", "Otwórz README.md", "Otwórz main.swift", "otwórz zdjęcie.PNG", "otwórz notatki.txt", "otwórz dane.json", "otwórz umowa.docx", "open budget.xlsx",
            "przejdź do README.md", "wejdź na install.sh", "go to main.py", "open clip.mov", "otwórz paczka.zip", "open setup.exe");
    }

    [Fact]
    public void FileNames()
    {
        Assert.True(FileNameCheck.LooksLikeFileName("README.md"));
        foreach (var name in new[] { "github.com/x/README.md", "https://readme.md", "readme.md:8080", ".md", "github.com", @"C:\a.txt" }) Assert.False(FileNameCheck.LooksLikeFileName(name), name);
    }

    private static readonly (string Texts, AgentAction Keys)[] Everywhere =
    [
        ("new window|nowe okno|otwórz nowe okno", Press("n", Ctrl)), ("undo|undo please|cofnij", Press("z", Ctrl)), ("redo|ponów|ponow", Press("y", Ctrl)), ("copy|kopiuj|skopiuj", Press("c", Ctrl)),
        ("paste|wklej|wklej to", Press("v", Ctrl)), ("select all|zaznacz wszystko", Press("a", Ctrl)), ("save|zapisz", Press("s", Ctrl)), ("find|znajdź|znajdz", Press("f", Ctrl)),
        ("zoom in|powiększ|przybliż", Press("=", Ctrl)), ("zoom out|pomniejsz|oddal", Press("-", Ctrl)),
    ];

    [Fact]
    public void ShortcutsThatWorkInNearlyEveryApp()
    {
        foreach (var (texts, keys) in Everywhere)
            foreach (var text in texts.Split('|'))
            {
                Assert.Equal(keys, Run(text));
                Assert.Equal(keys, Run(text, "outlook"));
                Assert.Null(Run(text, "msedge", self: true)); // They would land in Hyperglide's own window.
            }
        Assert.Equal(Scrolled(5), Run("scroll down", self: true));
        Assert.Equal(new Open("Edge"), Run("otwórz Edge", self: true));
    }

    [Theory]
    [InlineData("chrome"), InlineData("msedge"), InlineData("firefox"), InlineData("Mozilla.Firefox_n80bbvh6b1yt2")]
    public void BrowserShortcuts(string app)
    {
        (string, AgentAction)[] cases =
        [
            ("New tab|nowa karta|otwórz nową kartę", Press("t", Ctrl)), ("close tab|zamknij kartę", Press("w", Ctrl)), ("next tab|następna karta", Press("tab", Ctrl)), ("previous tab|poprzednia karta", Press("tab", Ctrl | Shift)),
            ("reopen closed tab|przywróć zamkniętą kartę", Press("t", Ctrl | Shift)), ("refresh|reload the page|odśwież|odswiez strone|przeładuj", Press("r", Ctrl)), ("go back|wróć", Press("left", Alt)),
            ("go forward|do przodu", Press("right", Alt)),
        ];
        foreach (var (texts, keys) in cases)
            foreach (var text in texts.Split('|'))
            {
                Assert.Equal(keys, Run(text, app));
                Model(null, text);
                Model("notepad", text); // And never `open "tab"`.
                Model("outlook", text); // Ctrl+R is Reply.
            }
        Model(app, "go back to the inbox");
    }

    [Fact]
    public void ExplorerAndTerminals()
    {
        Assert.Equal(Press("t", Ctrl), Run("new tab", "explorer"));
        Model("explorer", "refresh", "do przodu", "przywróć zamkniętą kartę");
        const string terminal = "Microsoft.WindowsTerminal_8wekyb3d8bbwe";
        Assert.Equal(Press("t", Ctrl | Shift), Run("new tab", terminal));
        Assert.Equal(Press("w", Ctrl | Shift), Run("zamknij kartę", "windowsterminal"));
        Assert.Equal(Press("c", Ctrl | Shift), Run("copy", "windowsterminal")); // Ctrl+C would interrupt the program.
        Assert.Equal(Press("v", Ctrl), Run("paste", "pwsh"));
        Model("windowsterminal", "undo", "save", "refresh");
        Model("cmd", "copy", "undo", "new tab", "select all");
        Assert.Superset(KnownApps.BrowserAppIds.ToHashSet(), KnownApps.TabbedAppIds.ToHashSet());
    }

    [Theory]
    [InlineData("scroll down", 5), InlineData("Scroll up a lot!", -15), InlineData("scroll down more", 5), InlineData("page down", 25), InlineData("Page up.", -25), InlineData("scroll down a page", 25)]
    [InlineData("przewiń w dół", 5), InlineData("przewin w dol,", 5), InlineData("na dół", 5), InlineData("w dół", 5), InlineData("przewiń w górę", -5), InlineData("przewin do gory.", -5), InlineData("do góry", -5)]
    [InlineData("przewiń trochę w dół", 2), InlineData("przewiń odrobinę w górę", -2), InlineData("przewiń dużo w dół", 15), InlineData("przewiń mocno w górę", -15), InlineData("strona w dół", 25), InlineData("stronę w górę", -25)]
    public void Scrolling(string text, int lines) => Assert.Equal(Scrolled(lines), Run(text));

    [Fact]
    public void ScrollingAgain()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var recent = (now.AddSeconds(-5), -15);
        foreach (var text in new[] { "again", "more", "jeszcze", "jeszcze raz", "więcej" }) Assert.Equal(Scrolled(-15), Run(text, last: recent, now: now));
        foreach (var text in new[] { "a little more", "trochę więcej", "jeszcze trochę" }) Assert.Equal(Scrolled(-7), Run(text, last: recent, now: now));
        Assert.Null(Run("again", last: (now.AddSeconds(-20), 5), now: now));
        Model(null, "again", "jeszcze");
    }

    [Fact]
    public void AppNotesInTheScreenBlock()
    {
        string Text(string? app) => ObservationFormatter.Format(Screen("App", app));
        Assert.Contains("app notes: Ctrl+L focuses the address bar", Text("msedge"));
        Assert.Contains("app notes: ", Text("Microsoft.WindowsTerminal_8wekyb3d8bbwe"));
        Assert.DoesNotContain("app notes:", Text(null));
        try
        {
            Directory.CreateDirectory(ProductName.DataFolder);
            File.WriteAllText(AppNotes.CustomFile, """{"msedge": "", "MyApp": "Use the sidebar <b>"}""");
            AppNotes.LoadCustom();
            Assert.DoesNotContain("app notes:", Text("msedge")); // An empty custom note hides the built-in one.
            Assert.Contains("app notes: Use the sidebar ‹b>", Text("myapp"));
        }
        finally
        {
            File.Delete(AppNotes.CustomFile);
            AppNotes.LoadCustom();
        }
        Assert.Contains("app notes:", Text("msedge"));
        Assert.Equal("b", AppNotes.Parse("""{"a": "b"}""")["a"]);
        Assert.Empty(AppNotes.Parse("not json"));
    }

    [Fact]
    public void MatchingIsFast()
    {
        string[] samples = ["Otwórz Edge.", "nowa karta", "przewiń w dół", "cofnij", "otwórz Edge i znajdź przepis na pierogi", "karta graficzna"];
        foreach (var s in samples) Run(s, "msedge");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 200; i++) foreach (var s in samples) Run(s, "msedge");
        Assert.True(clock.Elapsed.TotalMilliseconds / (200 * samples.Length) < 1);
    }
}
