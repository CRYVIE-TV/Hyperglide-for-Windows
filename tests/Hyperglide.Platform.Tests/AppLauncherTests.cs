using System.ComponentModel;
using System.Diagnostics;
namespace Hyperglide.Platform.Tests;

/// <summary>Nothing starts: the launcher's last step is replaced.</summary>
public sealed class AppLauncherTests
{
    private readonly List<string> started = [], asked = [];
    private AppLauncher.Landing landing = new(true, 7, "Chrome");
    private readonly List<InstalledApp> installed =
    [
        App("Google Chrome", "Chrome", @"C:\Apps\chrome.exe", "chrome"), App("Chrome Remote Desktop", "Crd", null), App("Notatnik", "Microsoft.WindowsNotepad_x!App", null, "notepad"), App("Zoom Workplace", "zoom.us", null, "zoom us"),
        App("Kalkulator", "Microsoft.WindowsCalculator_x!App", null, "calculator"), App("putty", @"C:\Apps\putty.exe", @"C:\Apps\putty.exe") with { IsRegisteredPath = true },
    ];
    private readonly List<RunningApp> running = [new(new(5, "spotify", "Spotify", @"C:\Apps\Spotify.exe", null, "spotify"), 50, ["spotify"])];
    private static InstalledApp App(string name, string id, string? exe, params string[] keys) => new(name, id, [AppIndex.Normalize(name), .. keys], exe);

    private AppLauncher Launcher => new(() => installed, () => running, (info, app, _, _, cancel) =>
    {
        cancel.ThrowIfCancellationRequested();
        started.Add(app is not null ? "activate " + app.App.Name : info!.FileName + string.Concat(info.ArgumentList.Select(a => " " + a)));
        return Task.FromResult(landing);
    });
    private Task Yes(string prompt) { asked.Add(prompt); return Task.CompletedTask; }
    private static Task No(string _) => throw new OperationCanceledException();
    private Task<OpenResult> Open(string target) => Launcher.OpenAsync(target, Yes, default);

    [Theory]
    [InlineData("raport.pub"), InlineData("raport.pdf"), InlineData("README.md"), InlineData("main.swift"), InlineData("zdjecie.PNG"), InlineData("notatki.txt"), InlineData("dane.json"), InlineData("umowa.docx"),
     InlineData("install.sh"), InlineData("clip.mov"), InlineData("paczka.zip"), InlineData("\"README.md\""), InlineData("Slack.app"), InlineData("setup.exe"), InlineData(@"C:\a\b.com"), InlineData("mailto:a@b.pl"), InlineData("two words.com")]
    public void AFileNameIsNoWebAddress(string target) => Assert.Null(AppLauncher.WebUrl(target));

    [Theory]
    [InlineData("github.com", "https://github.com"), InlineData("github.com/x/README.md", "https://github.com/x/README.md"), InlineData("https://readme.md", "https://readme.md"), InlineData("claude.ai", "https://claude.ai"),
     InlineData("wp.pl", "https://wp.pl"), InlineData("zoom.us", "https://zoom.us"), InlineData("localhost:3000", "http://localhost:3000"), InlineData("127.0.0.1:8080/a", "http://127.0.0.1:8080/a"), InlineData("192.168.1.1", "http://192.168.1.1")]
    public void DomainsAreWebAddresses(string target, string url) => Assert.Equal(url, AppLauncher.WebUrl(target)?.OriginalString);

    [Theory]
    [InlineData("chrome", @"shell:AppsFolder\Chrome"), InlineData("Notepad", @"shell:AppsFolder\Microsoft.WindowsNotepad_x!App"), InlineData("notatnik", @"shell:AppsFolder\Microsoft.WindowsNotepad_x!App"),
     InlineData("KALKULATOR", @"shell:AppsFolder\Microsoft.WindowsCalculator_x!App"), InlineData("zoom.us", @"shell:AppsFolder\zoom.us"), InlineData("putty.exe", @"C:\Apps\putty.exe"), InlineData("Spotify", "activate Spotify"),
     InlineData("spot", "activate Spotify"), InlineData("microsoft.windowsnotepad_x", @"shell:AppsFolder\Microsoft.WindowsNotepad_x!App"), InlineData("youtube.com", "https://youtube.com/"), InlineData("ms-settings:display", "ms-settings:display")]
    public async Task TheRightThingOpensWithoutAQuestion(string target, string expected)
    {
        await Open(target);
        Assert.Equal([expected], started);
        Assert.Empty(asked);
    }

    [Fact] public async Task FilesOtherSchemesAndSharesAskFirst()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Hyperglide.Platform.Tests.dll");
        foreach (var target in new[] { file, "steam://run/1", "javascript:alert(1)" })
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Launcher.OpenAsync(target, No, default));
            Assert.Empty(started);
            await Open(target);
            Assert.Contains(target, Assert.Single(asked));
            Assert.Single(started);
            started.Clear();
            asked.Clear();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Launcher.OpenAsync(@"\\server.invalid\share\x.exe", No, default)); // Not even looked at.
        await Open(AppContext.BaseDirectory); // A folder is only shown.
        Assert.Empty(asked);
    }

    [Fact] public async Task FailuresSayWhy()
    {
        Assert.Equal("""no app matches "spotfy"; did you mean "Spotify"?""", (await Assert.ThrowsAsync<LaunchException>(() => Open("spotfy"))).Message);
        Assert.Equal("""no app or website matches "qqqqqqqq" """.Trim(), (await Assert.ThrowsAsync<LaunchException>(() => Open("qqqqqqqq"))).Message);
        Assert.Contains("no such file", (await Assert.ThrowsAsync<LaunchException>(() => Open(@"C:\no\such.txt"))).Message);
        await Assert.ThrowsAsync<LaunchException>(() => Open("\"\" "));
        var broken = new AppLauncher(() => installed, () => running, (_, _, _, _, _) => Task.FromException<AppLauncher.Landing>(new Win32Exception(5)));
        await Assert.ThrowsAsync<LaunchException>(() => broken.OpenAsync("chrome", Yes, default));
        Assert.Empty(started);
    }

    [Fact] public async Task AnAppThatDidNotComeToTheFrontIsReported()
    {
        landing = new(false, 7, "Chrome");
        var result = await Open("chrome");
        Assert.Equal((7, "Google Chrome"), result.NotInFront);
        Assert.EndsWith("not in front yet", result.Message);
        landing = new(false, null, null);
        Assert.Equal(-1, (await Open("chrome")).NotInFront!.Value.Pid);
    }

    [Fact] public async Task AStoppedLaunchOpensNothing()
    {
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Launcher.OpenAsync("steam://run/1", _ => { stop.Cancel(); return Task.CompletedTask; }, stop.Token));
        foreach (var target in new[] { "Spotify", "chrome", "wp.pl" }) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Launcher.OpenAsync(target, Yes, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Launcher.OpenWebPageAsync(new("https://wp.pl"), new("Chrome", 7, @"C:\Apps\chrome.exe"), stop.Token));
        Assert.Empty(started);
        await Launcher.OpenWebPageAsync(new("https://wp.pl"), new("Chrome", 7, @"C:\Apps\chrome.exe"), default);
        Assert.Equal([@"C:\Apps\chrome.exe https://wp.pl/"], started);
    }

    /// <summary>The Windows SDK's folder in the Start menu is a shortcut to explorer.exe, and stands before Explorer in the list.</summary>
    [Theory, InlineData("File Explorer"), InlineData("explorer")] public async Task AShortcutToAFolderIsNotTheExplorer(string name)
    {
        InstalledApp[] listed = [App("Some Kit", "Microsoft.AutoGenerated.{1}", @"C:\Windows\explorer.exe", "explorer", "file explorer"), App("Eksplorator plików", "Microsoft.Windows.Explorer", null, "explorer", "file explorer")];
        installed.InsertRange(0, AppIndex.ItselfFirst(listed));
        await Open(name);
        Assert.Equal([@"shell:AppsFolder\Microsoft.Windows.Explorer"], started);
    }

    [Theory, InlineData(@"C:\P\GG\SteelSeriesGGEZ.exe", @"C:\P\GG\SteelSeriesGGClient.exe", true), InlineData(@"C:\P\GG\SteelSeriesGGEZ.exe", @"C:\P\Other\SteelSeriesGGClient.exe", false),
     InlineData(@"C:\Windows\notepad.exe", @"C:\Windows\explorer.exe", false), InlineData(@"C:\Office\winword.exe", @"C:\Office\winproj.exe", false), InlineData(null, @"C:\P\a.exe", false)]
    public void AHelperAndTheWindowsProgramAreOneApp(string? started, string? shown, bool one) => Assert.Equal(one, AppLauncher.IsPartOf(started, shown, new HashSet<string>()));
    [Fact] public void AProgramInstalledUnderItsOwnNameIsNoPartOfAnother() =>
        Assert.False(AppLauncher.IsPartOf(@"C:\Suite\ContosoEditor.exe", @"C:\Suite\ContosoViewer.exe", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"c:\suite\contosoviewer.exe" }));

    // Reads the Start menu's list of names only.
    [Fact, Trait("Category", "Desktop")] public void TheStartMenuListHasWindowsOwnApps()
    {
        var apps = AppIndex.Installed();
        foreach (var name in new[] { "settings", "file explorer" }) Assert.Contains(apps, a => a.Keys.Contains(name));
        Assert.True(apps.Count > 20);
    }
}
