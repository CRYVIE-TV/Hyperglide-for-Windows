namespace Hyperglide.Platform.Tests;

public sealed class FolderItemsTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("hyperglide-folder-").FullName;
    public FolderItemsTests()
    {
        foreach (var name in new[] { "invoice.exe", "report.docx", "photo.jpg.scr", "both.txt", "both.bat", "link.lnk", "setup.txt", "v1.2 notes.md", "noending" }) File.WriteAllText(Path.Combine(folder, name), "");
        Directory.CreateDirectory(Path.Combine(folder, "tools"));
        Directory.CreateDirectory(Path.Combine(folder, "archive.com"));
    }
    public void Dispose() => Directory.Delete(folder, true);

    [Theory]
    [InlineData("invoice", true), InlineData("INVOICE", true), InlineData("invoice.exe", true), InlineData("photo.jpg", true), InlineData("both", true), InlineData("link", true)]
    [InlineData("report", false), InlineData("report.docx", false), InlineData("setup", false), InlineData("v1.2 notes", false), InlineData("noending", false), InlineData("tools", false), InlineData("archive.com", false)]
    [InlineData("in", null), InlineData("gone", null), InlineData("", null), InlineData("a*", null), InlineData("Local Disk (C:)", null)]
    public void TheFileItselfTells(string shown, bool? starts) => Assert.Equal(starts, FolderItems.InFiles(folder, shown));

    [Fact] public void AFolderThatCannotBeReadTellsNothing()
    {
        Assert.Null(FolderItems.InFiles(Path.Combine(folder, "none"), "invoice"));
        Assert.Null(FolderItems.InFiles(null, "invoice"));
        Assert.Null(FolderItems.Judge("invoice", []));
    }

    [Fact] public void WindowsOwnListOfAFolderTellsTheSame()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        var place = FolderItems.Of(shell.NameSpace(folder));
        Assert.Equal(folder, place.Path);
        // By the names it shows, whether this PC hides the endings or not.
        var shown = new Dictionary<string, string>();
        foreach (dynamic item in ((dynamic)place.Shell!).Items()) shown[Path.GetFileName((string)item.Path)] = (string)item.Name;
        Assert.True(FolderItems.InShell(place.Shell, shown["invoice.exe"]));
        Assert.True(FolderItems.InShell(place.Shell, shown["link.lnk"]));
        Assert.False(FolderItems.InShell(place.Shell, shown["report.docx"]));
        Assert.False(FolderItems.InShell(place.Shell, shown["tools"]));
        Assert.Null(FolderItems.InShell(place.Shell, "gone"));
        Assert.Null(FolderItems.Of(shell.NameSpace(17)).Path); // This PC is no folder on a disk.
    }

    [Fact] public void OneProgramAmongSeveralIsEnoughAndOneUnknownIsNoNo()
    {
        Assert.True(FolderItems.Together([false, null, true]));
        Assert.Null(FolderItems.Together([false, null]));
        Assert.False(FolderItems.Together([false, false]));
        var other = Directory.CreateDirectory(Path.Combine(folder, "tools", "x")).FullName;
        File.WriteAllText(Path.Combine(other, "report.exe"), "");
        Assert.True(FolderItems.Judge("report", [new(folder, null), new(other, null)])); // Two tabs of one window.
    }

    [Fact] public void ShortcutsOfTheDesktopStartWithoutAQuestion()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        Assert.False(FolderItems.IsProgram(Path.Combine(desktop, "Edge.lnk")));
        Assert.True(FolderItems.IsProgram(Path.Combine(desktop, "Edge.exe")));
        Assert.True(FolderItems.IsProgram(Path.Combine(desktop, "new", "Edge.lnk")));
    }
}