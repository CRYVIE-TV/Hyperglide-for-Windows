namespace Hyperglide.Contracts.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("hyperglide-settings-").FullName;
    private string File => Path.Combine(folder, "settings.json");
    public void Dispose() => Directory.Delete(folder, true);

    [Fact] public void AChangeIsSavedAndReadBack()
    {
        var settings = new AppSettings(File) { Model = "opus" };
        settings.Flush();
        Assert.Equal("opus", new AppSettings(File).Model);
    }

    /// <summary>The save runs on a timer thread: an exception there would end the process, this test's too.</summary>
    [Fact] public async Task AFileBlockedForLongerThanTheRetriesIsSavedLater()
    {
        var settings = new AppSettings(File) { Model = "opus" };
        settings.Flush();
        using (new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings.Model = "haiku";
            await Task.Delay(1800);
        }
        for (int i = 0; i < 100 && new AppSettings(File).Model != "haiku"; i++) await Task.Delay(100);
        Assert.Equal("haiku", new AppSettings(File).Model);
    }

    [Theory]
    [InlineData("{ broken"), InlineData("null"), InlineData("[]"), InlineData(""), InlineData("{\"Model\":\"a\",\"Model\":\"b\"}")]
    public void ADamagedFileIsReplacedByItsCopy(string content)
    {
        var settings = new AppSettings(File) { Model = "opus" };
        settings.Flush();
        System.IO.File.WriteAllText(File, content);
        Assert.Equal("opus", new AppSettings(File).Model);
        Assert.Equal(content, System.IO.File.ReadAllText(File + ".damaged"));
    }

    [Fact] public void ADamagedFileIsKeptAside()
    {
        System.IO.File.WriteAllText(File, "{ broken");
        Assert.Equal("sonnet", new AppSettings(File).Model);
        Assert.Equal("{ broken", System.IO.File.ReadAllText(File + ".damaged"));
    }
}
