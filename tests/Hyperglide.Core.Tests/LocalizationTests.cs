using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Core.Tests;

public partial class LocalizationTests
{
    [GeneratedRegex(@"\{\d+\}")] private static partial Regex Placeholder();

    private static Dictionary<string, string> Table(string language)
    {
        var assembly = typeof(AgentController).Assembly;
        var name = Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith($"core.{language}.json"));
        using var stream = assembly.GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    [Fact]
    public void BothLanguagesHaveTheSameKeysAndPlaceholders()
    {
        Dictionary<string, string> en = Table("en"), pl = Table("pl");
        Assert.Equal(en.Keys.Order(), pl.Keys.Order());
        foreach (var (key, text) in en)
        {
            Assert.Equal(Placeholder().Matches(text).Select(m => m.Value).Order(), Placeholder().Matches(pl[key]).Select(m => m.Value).Order());
            Assert.Equal(text, L10n.Tr(key, "en")); // This project's wording wins over the shared one.
            Assert.Equal(pl[key], L10n.Tr(key, "pl"));
        }
    }

    [Fact]
    public void EveryKeyUsedHereExists()
    {
        var folder = Path.GetFullPath(Path.Combine(SourceFolder(), "..", "..", "src", "Hyperglide.Core"));
        var keys = Directory.GetFiles(folder, "*.cs").SelectMany(f => Regex.Matches(File.ReadAllText(f), "L10n\\.(?:Tr|Format)\\(\"([a-z0-9_.]*[a-z0-9])\"")).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(keys.Count > 20);
        foreach (var key in keys)
            foreach (var language in new[] { "en", "pl" }) Assert.NotEqual(key, L10n.Tr(key, language));
    }

    private static string SourceFolder([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
