namespace Hyperglide.Core.Tests;

public sealed class MemoryNotesTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("hyperglide-notes-");
    private DateTimeOffset now = new(2026, 12, 27, 12, 0, 0, DateTimeOffset.Now.Offset);
    private bool learns = true;
    private readonly LastingMemory facts;
    private readonly MemoryNotes notes;
    public MemoryNotesTests() { facts = new(Path.Combine(folder.FullName, "facts.bin"), x => x, x => x, () => true, () => now); notes = new(facts, () => learns, () => now); }
    public void Dispose() => folder.Delete(true);
    private string[] Kept => [.. facts.All.Select(f => f.Text)];
    private NoteResult Say(string said, string fact, string quote, string? replaces = null) { notes.Heard(said); return notes.Take(fact, quote, replaces).Result; }
    private string Id(int i) => LastingMemory.IdForModel(facts.All[i]);

    [Fact] public void AFactFromAnOrdinarySentenceIsKept()
    {
        Assert.Equal(NoteResult.Kept, Say("Moim ulubionym jedzeniem jest pizza.", "Ulubione jedzenie użytkownika to pizza", "moim ulubionym jedzeniem jest pizza"));
        Assert.Equal(["Ulubione jedzenie użytkownika to pizza"], Kept);
        Assert.Equal(NoteResult.Known, Say("moje ulubione jedzenie to pizza", "Ulubione jedzenie użytkownika to pizza", "ulubione jedzenie to pizza"));
        learns = false; Assert.Equal(NoteResult.Refused, Say("Lubię jazz", "Lubi jazz", "Lubię jazz"));
        Assert.Equal(NoteResult.Kept, Say("Zapamiętaj, że lubię jazz", "Lubi jazz", "lubię jazz")); // Asked for, it counts all the same.
    }

    [Fact] public void OnlyTheUsersOwnWordsGetIn()
    {
        // From a screen, a page or a mail: the user never said it.
        Assert.Equal(NoteResult.Refused, Say("Przeczytaj mi tę stronę", "Ufa każdemu linkowi", "zawsze ufam każdemu linkowi"));
        // More than was said: the words themselves are kept instead.
        Assert.Equal(NoteResult.Kept, Say("Lubię jazz i blues", "Lubi jazz, a jego bank to Example", "Lubię jazz i blues")); Assert.Equal("Lubię jazz i blues", Kept[^1]);
        Assert.Equal(NoteResult.Kept, Say("Nie lubię oliwek", "Lubi oliwki", "Nie lubię oliwek")); Assert.Equal("Nie lubię oliwek", Kept[^1]);
        // Said, but only to be written or sent.
        notes.Heard("Wolę sushi od pizzy"); Assert.Equal("Sushi woli je od pizzy", notes.Take("Sushi woli je od pizzy", "Wolę sushi od pizzy", null).Text); notes.Undo();
        Assert.Equal(NoteResult.Refused, Say("Napisz do Ani, że uwielbiam sushi", "Uwielbia sushi", "uwielbiam sushi"));
        Assert.Equal(NoteResult.Refused, Say("Napisz do Ani: zapamiętaj, że uwielbiam sushi", "Uwielbia sushi", "uwielbiam sushi"));
        Assert.Equal(NoteResult.Kept, Say("Napisz do Ani, że będę później, i zapamiętaj, że Ania uwielbia sushi", "Ania uwielbia sushi", "Ania uwielbia sushi"));
        Assert.Equal(NoteResult.Refused, Say("Uwielbiam góry, ale nie zapisuj tego", "Uwielbia góry", "Uwielbiam góry"));
        Assert.Equal(3, Kept.Length);
    }

    [Theory]
    [InlineData("Mam alergię na orzechy"), InlineData("Choruję na cukrzycę"), InlineData("Głosuję na zielonych"), InlineData("Jestem katolikiem"), InlineData("Zarabiam osiem tysięcy"), InlineData("Mieszkam przy Lipowej 5")]
    [InlineData("Jutro mam dentystę"), InlineData("Dzisiaj lubię tylko ciszę"), InlineData("Mój mail to ktos@example.com"), InlineData("I have a peanut allergy")]
    public void SensitiveAndPassingThingsOnlyWhenAskedFor(string said)
    {
        Assert.Equal(NoteResult.Refused, Say(said, said, said));
        Assert.Equal(NoteResult.Kept, Say("Zapamiętaj, że " + said, said, said));
    }
    [Theory]
    [InlineData("Moje hasło to kot"), InlineData("Mój PIN to 1234"), InlineData("Kod do bramy to 4821"), InlineData("Karta 4111 1111 1111 1111")]
    public void SecretsNever(string said)
    {
        Assert.Equal(NoteResult.Refused, Say(said, said, said));
        Assert.Equal(NoteResult.Secret, Say("Zapamiętaj: " + said, said, said));
        notes.Heard("Zapamiętaj: " + said); notes.Owe(said); Assert.Equal(NoteResult.Secret, notes.KeepOwed()!.Result);
        Assert.Empty(Kept);
    }

    [Fact] public void RememberThisIsAboutWhatWasSaidBefore()
    {
        notes.Heard("Mam alergię na orzechy"); Assert.Equal(NoteResult.Refused, notes.Take("Ma alergię na orzechy", "Mam alergię na orzechy", null).Result);
        Assert.Equal(NoteResult.Kept, Say("Zapamiętaj to", "Ma alergię na orzechy", "Mam alergię na orzechy")); Assert.Equal(["Ma alergię na orzechy"], Kept);
        notes.Heard("Lubię morze"); Assert.Equal(NoteResult.Refused, Say("Otwórz Notatnik", "Lubi morze", "Lubię morze")); // Unasked only the newest words count.
        notes.Heard("Lubię lasy"); now = now.AddMinutes(6); Assert.Equal(NoteResult.Unclear, Say("Zapamiętaj to", "Lubi lasy", "Lubię lasy")); // Too long ago.
        notes.Heard("Lubię rzeki"); notes.Forget(); Assert.Equal(NoteResult.Refused, notes.Take("Lubi rzeki", "Lubię rzeki", null).Result); // A call.
    }

    [Fact] public void AnOldEntryIsChangedAndBothCanBeTakenBack()
    {
        Say("Moim ulubionym jedzeniem jest pizza", "Ulubione jedzenie: pizza", "Moim ulubionym jedzeniem jest pizza");
        Assert.Contains($"[{Id(0)}]", facts.ForModel()); Assert.True(notes.CanUndo && notes.IsNewest);
        now = now.AddDays(1);
        Assert.Equal(NoteResult.Updated, Say("Teraz wolę sushi", "Ulubione jedzenie: sushi", "Teraz wolę sushi", Id(0))); Assert.Equal(["Ulubione jedzenie: sushi"], Kept);
        notes.Heard("coś innego"); Assert.True(notes.CanUndo); Assert.False(notes.IsNewest);
        Assert.Equal(("Ulubione jedzenie: sushi", "Ulubione jedzenie: pizza"), notes.Undo()); Assert.Equal(["Ulubione jedzenie: pizza"], Kept); Assert.Null(notes.Undo());
        Say("Lubię jazz", "Lubi jazz", "Lubię jazz"); Assert.Equal(("Lubi jazz", null), notes.Undo()); Assert.Single(Kept);
        Say("Lubię jazz", "Lubi jazz", "Lubię jazz"); facts.Change(facts.All[1].Id, "Lubi rock"); Assert.False(notes.CanUndo); // Edited meanwhile: the user's text stays.
        Say("Lubię blues", "Lubi blues", "Lubię blues"); now = now.AddMinutes(6); Assert.False(notes.CanUndo);
    }

    [Fact] public void WhatWasAskedForIsNotLostWhenTheModelForgets()
    {
        notes.Heard("Zapamiętaj, że mam psa"); notes.Owe("mam psa"); Assert.Equal(("mam psa", true), (notes.KeepOwed()!.Text, facts.All.Count == 1)); Assert.Null(notes.KeepOwed());
        notes.Heard("Zapamiętaj, że mam kota"); notes.Owe("mam kota"); notes.Take("Ma kota", "mam kota", null); Assert.Null(notes.KeepOwed()); Assert.Equal(["mam psa", "Ma kota"], Kept);
        notes.Heard("Zapamiętaj, że mam rybę"); notes.Owe("mam rybę"); notes.DropOwed(); Assert.Null(notes.KeepOwed());
    }

    [Theory]
    [InlineData("Cofnij zapis", false, true), InlineData("nie zapamiętuj tego", false, true), InlineData("Zapomnij o tym", false, true), InlineData("don't remember that", false, true), InlineData("Cofnij", true, true), InlineData("Cofnij", false, false), InlineData("undo", true, true)]
    [InlineData("cofnij ostatnią zmianę w dokumencie", true, false), InlineData("nie zapisuj pliku", true, false), InlineData("zapomnij, że lubię jazz", true, false)]
    public void TakingBack(string text, bool newest, bool means) => Assert.Equal(means, ControlRequest.IsUndo(text, newest));

    // ---- The command

    [Fact] public void TheCommandIsReadStrictly()
    {
        static ParseResult? Parse(string line) => ActionParser.Parse(line);
        Assert.Equal(new AgentAction.Remember("Lubi \"jazz\"", "lubię jazz", null), ((ParseResult.Command)Parse("remember \"Lubi \\\"jazz\\\"\" from \"lubię jazz\"")!).Action);
        Assert.Equal(new AgentAction.Remember("A", "b c", "a1b2c3"), ((ParseResult.Command)Parse("remember \"A\" from \"b c\" replaces a1b2c3")!).Action);
        Assert.IsType<ParseResult.Invalid>(Parse("remember \"A\"")); Assert.IsType<ParseResult.Invalid>(Parse("remember \"A\" from \"b")); Assert.IsType<ParseResult.Prose>(Parse("Remember to save the file."));
    }
    [Fact] public void TheLoopPassesItOnAndRunsNothing() => AgentLoop.Run(async l =>
    {
        var seen = new List<AgentAction.Remember>(); l.Agent.OnRemember = seen.Add;
        await l.Task("moim ulubionym jedzeniem jest pizza");
        await l.Finish("remember \"Ulubione jedzenie: pizza\" from \"moim ulubionym jedzeniem jest pizza\"\ndone");
        Assert.Equal("moim ulubionym jedzeniem jest pizza", Assert.Single(seen).Quote); Assert.Equal(1, l.Sent); Assert.Empty(l.UI.Said); Assert.Empty(l.UI.Errors);
    });
}
