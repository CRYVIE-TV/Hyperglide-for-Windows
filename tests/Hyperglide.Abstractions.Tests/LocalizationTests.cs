namespace Hyperglide.Abstractions.Tests;

public class LocalizationTests
{
    [Fact]
    public void BaseTablesAreEmbeddedAndHaveTheSameKeys()
    {
        Assert.True(L10n.Table("en").Count > 1400);
        Assert.Equal(L10n.Table("en").Keys.Order(), L10n.Table("pl").Keys.Order());
    }

    [Fact]
    public void EveryTemplateFormats()
    {
        object[] args = [.. Enumerable.Range(0, 10).Select(i => (object)i)];
        foreach (var lang in new[] { "en", "pl" })
            foreach (var (key, value) in L10n.Table(lang))
                if (value.Contains("{0")) Assert.NotEmpty(L10n.FormatIn(lang, key, args));
    }
}
