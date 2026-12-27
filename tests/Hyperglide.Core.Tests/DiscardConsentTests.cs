namespace Hyperglide.Core.Tests;

public sealed class DiscardConsentTests
{
    private const string Three = "Zamknąć bez zapisywania trzy karty: „Posiłki na tydzień”, „Treningi na tydzień” i „Zakupy na tydzień”? Ich treść zostanie usunięta.";
    private static bool Covers(string yes, string dialog, string button = "Nie zapisuj", double later = 5) { var d = new DiscardConsent(); d.Approved(yes, 100); return d.Covers(button, dialog, 100 + later); }

    [Theory]
    [InlineData("Zamknąć kartę „Góry” bez zapisywania? Zawiera tylko tytuł wiersza i zostanie usunięta.", "Notatnik Czy chcesz zapisać zmiany w pliku Góry?")]
    [InlineData("Usunąć niedokończony plan „Posiłki na tydzień” i zamknąć jego kartę w Notatniku bez zapisywania?", "Notatnik Chcesz zapisać zmiany w „Posiłki na tydzień”? Zapisz Nie zapisuj Anuluj")]
    [InlineData("Close \"notes.txt\" without saving?", "Notepad Do you want to save changes to notes.txt?", "Don't save")]
    [InlineData("Discard the changes in “Plan”?", "Do you want to save the changes you made to \"Plan\"?", "Don’t Save")]
    public void AYesThatNamesTheDocumentIsEnough(string yes, string dialog, string button = "Nie zapisuj") => Assert.True(Covers(yes, dialog, button));

    [Fact] public void EachNamedDocumentCountsOnce()
    {
        var d = new DiscardConsent(); d.Approved(Three, 0);
        foreach (var n in new[] { "Zakupy", "Treningi", "Posiłki" }) Assert.True(d.Covers("Nie zapisuj", $"Notatnik Czy chcesz zapisać zmiany w pliku {n} na tydzień?", 30));
        Assert.False(d.Covers("Nie zapisuj", "Notatnik Czy chcesz zapisać zmiany w pliku Zakupy na tydzień?", 31));
    }

    [Theory] // Another document.
    [InlineData("Notatnik Czy chcesz zapisać zmiany w pliku Praca magisterska?")]
    [InlineData("Notatnik Czy chcesz zapisać zmiany w pliku Stare Zakupy na tydzień?")]
    [InlineData("Notatnik Czy chcesz zapisać zmiany w pliku Zakupy na tydzień – kopia?")]
    [InlineData("Notatnik Czy chcesz zapisać zmiany w pliku Zakupy na tydzień? Praca?")]
    [InlineData("Notatnik Czy chcesz zapisać zmiany w pliku Zakupy na tydzień i Praca?")]
    [InlineData(@"Notatnik Czy chcesz zapisać zmiany w pliku C:\Praca\Zakupy na tydzień?")]
    [InlineData("Notatnik Czy chcesz zapisać zmiany?")] [InlineData("Usunąć trwale plik Zakupy na tydzień?")] [InlineData("Zakupy na tydzień")]
    public void AnythingElseIsAskedAbout(string dialog) => Assert.False(Covers(Three, dialog));

    [Theory]
    [InlineData("Usunąć plik „Góry”?")] [InlineData("Wysłać „Góry” do Ani?")] [InlineData("Zamknąć kartę Góry bez zapisywania?")] [InlineData("Zamknąć Notatnik bez zapisywania?")]
    [InlineData("Zamknąć „Plan” bez zapisywania i zapisać „Góry”?")] [InlineData("Close \"Plan\" without saving and keep \"Góry\"?")]
    public void AYesToSomethingElseIsNoYes(string yes) => Assert.False(Covers(yes, "Notatnik Czy chcesz zapisać zmiany w pliku Góry?"));

    [Theory] [InlineData("Usuń")] [InlineData("Zapisz")] [InlineData("Usuń trwale")] [InlineData("Nie zapisuj i usuń plik")]
    public void OnlyTheButtonThatDoesNotSave(string button) => Assert.False(Covers("Zamknąć „Góry” bez zapisywania?", "Czy chcesz zapisać zmiany w pliku Góry?", button));

    [Fact] public void ItRunsOutAndANewerYesReplacesIt()
    {
        const string yes = "Zamknąć „Góry” bez zapisywania?", dialog = "Czy chcesz zapisać zmiany w pliku Góry?";
        Assert.False(Covers(yes, dialog, later: DiscardConsent.Window + 1)); Assert.False(Covers(yes, dialog, later: -1));
        var d = new DiscardConsent(); d.Approved(yes, 0); d.Approved("Wysłać?", 1); Assert.False(d.Covers("Nie zapisuj", dialog, 2));
        d.Approved(yes, 3); d.Clear(); Assert.False(d.Covers("Nie zapisuj", dialog, 4));
    }
}
