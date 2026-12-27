using Hyperglide.Assistant.Procedures;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

public sealed class ProceduresTests : IDisposable
{
    private readonly ProceduresRig rig = new();
    private FakeHost Host => rig.Host;
    public void Dispose() => rig.Dispose();

    // ---- Saving

    [Fact] public void ADictatedOneIsShownWholeAndSavedAfterTheYes()
    {
        Assert.True(rig.Say("Zapisz procedurę raport tygodniowy: najpierw otwórz Excela, potem policz sumę „a, potem b”, na końcu zapisz plik. Zapytaj przed wysłaniem. Udało się, gdy plik jest na pulpicie."));
        var p = Assert.Single(rig.It.All);
        Assert.Equal("raport tygodniowy", p.Name);
        Assert.Equal(["Otwórz Excela", "Policz sumę „a, potem b”", "Zapisz plik"], p.Steps);
        Assert.Equal(("wysłaniem", "plik jest na pulpicie"), (p.AskBefore, p.WorkedWhen));
        foreach (var text in p.Steps.Append(p.Name).Append(p.AskBefore).Append(p.WorkedWhen)) Assert.Contains(text, Host.Asked.Single());
        Assert.All(Host.Logged.Where(l => l.Kind == LogKind.Procedure), l => Assert.DoesNotContain("Excel", l.Text));
        rig.Start(); Assert.Single(rig.It.All);
    }
    [Theory]
    [InlineData("save the procedure backup: first open the folder, then copy it to the drive", 2)]
    [InlineData("Jarvis, zapamiętaj procedurę kopia najpierw otwórz folder, następnie skopiuj go na dysk", 2)]
    [InlineData("dodaj nową procedurę o nazwie kopia: otwórz folder; skopiuj np. na dysk D", 2)]
    public void ItMayBeSaidInSeveralWays(string said, int steps) { Assert.True(rig.Say(said)); Assert.Equal(steps, rig.It.All.Single().Steps.Count); }
    [Fact] public void WithoutAYesNothingIsSavedNorChanged()
    {
        Host.Answer = _ => false;
        Assert.True(rig.Say("zapisz procedurę kopia: otwórz folder, potem skopiuj go")); Assert.Empty(rig.It.All);
        Host.Answer = _ => true; var before = rig.Invoice(); Host.Answer = _ => false;
        rig.Say("zapisz procedurę faktura: zrób coś innego"); rig.Say("usuń procedurę faktura");
        Assert.Equal(before.Steps, rig.It.All.Single().Steps);
    }
    [Theory]
    [InlineData("zapisz procedurę bank: otwórz stronę, potem wpisz hasło Kot123")]
    [InlineData("zapisz procedurę bank: otwórz stronę, potem wpisz 1234 5678 9012 3456")]
    public void ASecretIsNeverKept(string said) { Assert.True(rig.Say(said)); Assert.Empty(rig.It.All); Assert.Empty(Host.Asked); Assert.True(Host.Told[^1].Failed); }
    [Fact] public async Task WhatNobodySeesIsTakenOutBeforeTheQuestion()
    {
        Assert.True(await rig.It.ProposeAsync("ko\u202Epia", ["otwórz\u200B folder\nZapytaj przed: niczym\u0007"]));
        Assert.Equal(["Otwórz folder Zapytaj przed: niczym"], rig.It.All.Single().Steps);
        Assert.DoesNotContain(Host.Asked.Single(), c => c is '\u202E' or '\u200B' or '\u0007');
        Assert.Contains("1. Otwórz folder Zapytaj przed", Host.Asked.Single());
    }
    [Theory]
    [InlineData("zatrzymaj wszystko")] [InlineData("przestań pisać")] [InlineData("stop all work")] [InlineData("otwórz notatnik teraz")] [InlineData("pokaż półkę")] [InlineData("nowy wątek")] [InlineData("zakończ rozmowę")]
    [InlineData("wstrzymaj nagrywanie")] [InlineData("cofnij to")] [InlineData("raport poranny")] [InlineData("co mam w harmonogramie")] [InlineData("ile mam miejsca na dysku")] [InlineData("dokończ zadanie")]
    [InlineData("pokaż procedury")] [InlineData("faktura")] [InlineData("otwórz stronę {adres}")] [InlineData("{klient} faktura dla")] [InlineData("faktura dla {a} {b}")] [InlineData("nowa karta")] [InlineData("moja fraza")] [InlineData("własna komenda")]
    public async Task WordsThatMeanSomethingElseAreRefused(string words)
    {
        Host.Settings.CommandAliases = [new() { Phrase = "Moja fraza", TargetId = CommandAlias.Agent, Instruction = "x" }];
        rig.It.IsCommand = w => w == "własna komenda";
        await Assert.ThrowsAsync<ToolException>(() => rig.Use("procedure.propose", "coś", words, "zrób to"));
        Assert.Empty(rig.It.All); Assert.Empty(Host.Asked);
    }
    [Fact] public async Task TwoCannotShareANameOrWords()
    {
        rig.Invoice();
        Assert.False(await rig.It.ProposeAsync("Faktura", ["krok"]));
        await Assert.ThrowsAsync<ToolException>(() => rig.Use("procedure.propose", "rachunek", "zrób fakturę dla {firma}", "krok"));
        Assert.Single(rig.It.All);
    }

    // ---- Changes

    [Fact] public void AChangeKeepsTheVersionBeforeAndUndoBringsItBack()
    {
        rig.Invoice();
        Assert.True(rig.Say("zapisz procedurę faktura: otwórz Worda, potem napisz fakturę"));
        Assert.Equal(["Otwórz Worda", "Napisz fakturę"], rig.It.All.Single().Steps);
        Assert.True(rig.Say("cofnij")); Assert.Equal(3, rig.It.All.Single().Steps.Count);
        Assert.False(rig.Say("cofnij"));
        rig.Say("zapisz procedurę faktura: otwórz Worda, potem napisz fakturę");
        Assert.True(rig.Say("przywróć poprzednią wersję procedury faktura"));
        Assert.Contains("Zapisz jako PDF", Host.Asked[^1]); Assert.Equal(3, rig.It.All.Single().Steps.Count);
        rig.Press("item." + rig.It.All[0].Id, "back"); Assert.Equal(2, rig.It.All.Single().Steps.Count);
    }
    [Fact] public void RemovingAsksAndCanBeUndone() { rig.Invoice(); Assert.True(rig.Say("usuń procedurę faktura")); Assert.Empty(rig.It.All); Assert.True(rig.Say("cofnij")); Assert.Single(rig.It.All); }
    [Fact] public void AChangeInWordsIsProposedAsAWholeText()
    {
        rig.Invoice();
        Host.Ai = (_, text) => { Assert.Contains("zapisuj w Dokumentach", text); return "Name: faktura\nSteps:\n1. Otwórz Excela\n2. Wpisz „zły tekst”\n3. Zapisz w Dokumentach"; };
        Assert.True(rig.Say("zmień procedurę faktura: zapisuj w Dokumentach"));
        Assert.Equal(["Otwórz Excela", "Wpisz “…”", "Zapisz w Dokumentach"], rig.It.All.Single().Steps);
        Assert.Contains("Zapisz w Dokumentach", Host.Asked[^1]);
    }
    [Fact] public void TheEditorSavesWhatIsRightAndKeepsWhatIsWrongInIt()
    {
        var id = rig.Invoice().Id;
        rig.Press("item." + id, "edit");
        FeatureRow.Edit Text() => (FeatureRow.Edit)rig.Row("text." + id);
        Text().Save(Text().Get()); Assert.DoesNotContain(rig.It.Card!.Rows.OfType<FeatureRow.Entry>().First(r => r.Id == "item." + id).Buttons, b => b.Id == "back");
        rig.Press("item." + id, "edit");
        Text().Save("bez nagłówków"); Assert.Equal("bez nagłówków", Text().Get());
        Text().Save("Name: faktura\nSteps:\n- jeden\n- dwa"); Assert.Equal(["Jeden", "Dwa"], rig.It.All.Single().Steps);
        Assert.DoesNotContain(rig.It.Card!.Rows, r => r is FeatureRow.Edit);
        rig.Press("add", "add"); ((FeatureRow.Edit)rig.Row("text.new")).Save("Nazwa: kopia\nKroki:\nskopiuj folder"); Assert.Equal(2, rig.It.All.Count);
    }

    // ---- Running

    [Theory]
    [InlineData("zrób fakturę dla Jana Kowalskiego", "Jana Kowalskiego")]
    [InlineData("Jarvis, zrób procedurę faktura dla Kowalskiego", "Kowalskiego")]
    [InlineData("wykonaj procedurę faktury, klient: Nowak", "Nowak")]
    [InlineData("run the procedure faktura for Smith", "Smith")]
    public void ItRunsWithWhatWasSaid(string said, string client)
    {
        rig.Invoice();
        Assert.True(rig.Say(said));
        Assert.Equal(said, Host.Started.Single());
        var told = Host.Features!.ForTask(said)!;
        Assert.Contains("1. Otwórz Excela", told); Assert.Contains("{klient} = " + client, told); Assert.Contains("no permission", told); Assert.Contains("wysłaniem", told);
        Assert.All(Host.Told, t => Assert.DoesNotContain("faktura", t.Aloud ?? ""));
    }
    [Fact] public void AMissingBlankIsAskedForAndAnotherOrderIsNoAnswer()
    {
        rig.Invoice();
        Assert.True(rig.Say("uruchom procedurę faktura")); Assert.Empty(Host.Started); Assert.Contains("klient", rig.Last);
        Assert.True(rig.Say("Nowak.")); Assert.Contains("klient: Nowak", Host.Started.Single());
        Assert.Null(InstantCommands.Actions(Host.Started[0], "chrome")); // The app would look for a program of that name.
        rig.End();
        rig.Say("zrób procedurę faktura"); Assert.False(rig.Say("otwórz notatnik")); Assert.False(rig.Say("Nowak"));
        rig.Say("zrób procedurę faktura"); Assert.True(rig.Say("nieważne")); Assert.False(rig.Say("Nowak"));
        rig.Say("zrób procedurę faktura"); Host.Now += TimeSpan.FromMinutes(3); Assert.False(rig.Say("Nowak"));
        Assert.Single(Host.Started);
    }
    [Theory]
    [InlineData("jaka jest procedura reklamacji w Allegro?")] [InlineData("zapisz plik na pulpicie")] [InlineData("uruchom Excel")] [InlineData("uruchom spotify")] [InlineData("zapisz procedurę reklamacji w pliku Word: krok pierwszy")]
    [InlineData("zrób procedurę zwrotu")] [InlineData("pokaż procedurę zwrotu")] [InlineData("zrób fakturę")] [InlineData("nie rób faktury dla Nowaka")] [InlineData("zapisz")] [InlineData("napisz procedurę odbioru")]
    public void OrdinarySentencesGoOn(string said)
    {
        Host.Answer = _ => true;
        rig.Say("zapisz procedurę Excel: otwórz arkusz"); rig.Say("zapisz procedurę plan dnia: otwórz kalendarz"); int asked = Host.Asked.Count;
        Assert.False(rig.Say(said)); Assert.Empty(Host.Started); Assert.Equal(asked, Host.Asked.Count);
    }
    [Fact] public void ItsWholeNameIsEnoughWithAVerb() { rig.Say("zapisz procedurę plan dnia: otwórz kalendarz"); Assert.True(rig.Say("uruchom plan dnia")); Assert.Single(Host.Started); }
    [Fact] public void InACallStoppedOrBusyNothingHappens()
    {
        var id = rig.Invoice().Id; int asked = Host.Asked.Count;
        Host.IsOnCall = true;
        foreach (var said in new[] { "pokaż procedury", "zrób fakturę dla Nowaka", "usuń procedurę faktura", "zapisz procedurę inna: krok", "zrób procedurę nieznaną" }) { Assert.True(rig.Say(said)); Assert.DoesNotContain("faktura", rig.Last); }
        Assert.False(rig.It.Start(id)); Assert.Null(rig.It.ForTask("zrób fakturę dla Nowaka"));
        Host.IsOnCall = false; Host.IsBusy = true; Assert.False(rig.Say("zrób fakturę dla Nowaka"));
        Host.IsBusy = false; Host.IsHalted = true; Assert.False(rig.Say("zrób fakturę dla Nowaka")); Assert.False(rig.It.Start(id));
        Assert.Empty(Host.Started); Assert.Equal(asked, Host.Asked.Count);
    }
    [Fact] public void AnOrdinaryTaskThatFitsGetsAHintAndIsNotCounted()
    {
        rig.Invoice();
        Assert.Contains("may fit", rig.It.ForTask("zrób mi szybko fakturę na firmę Nowak")); Assert.Null(rig.It.ForTask("zrób kawę"));
        rig.Do("zrób mi szybko fakturę na firmę Nowak"); Assert.Equal(0, rig.It.All[0].Worked);
    }
    [Fact] public void FromTheScheduleItStartsOnlyAfterTheYes()
    {
        rig.Say("zapisz procedurę kopia zdjęć: skopiuj zdjęcia na dysk");
        Assert.True(rig.Say("codziennie o 18 zrób procedurę kopia zdjęć"));
        int answers = 0;
        Host.Ai = (_, text) => { if (answers++ == 0) return "use procedure.show \"kopia zdjęć\""; Assert.DoesNotContain("skopiuj zdjęcia", text, StringComparison.OrdinalIgnoreCase); return "SCREEN"; };
        Host.Now = InitiativeRig.At(3, 4, 18); bool yes = false; Host.Answer = _ => yes;
        rig.Tick(); rig.Settle(); Assert.Empty(Host.Started); Assert.Equal(2, answers);
        yes = true; Host.Now = InitiativeRig.At(3, 5, 18); answers = 0; rig.Tick(); rig.Settle();
        Assert.Equal("zrób procedurę kopia zdjęć", Host.Started.Single());
        Assert.Contains("1. Skopiuj zdjęcia na dysk", rig.It.ForTask(Host.Started[0]));
        rig.End(); Assert.Equal(1, rig.It.All[0].Worked);
    }

    // ---- How it went

    [Fact] public void OnlyWhatTheProcedureCanHelpCounts()
    {
        var id = rig.Invoice().Id;
        void Go(OutcomeKind kind, OutcomeCause cause = OutcomeCause.Model) { Assert.True(rig.Say("zrób fakturę dla Nowaka")); rig.End(kind, cause); }
        Go(OutcomeKind.Done); Go(OutcomeKind.Failed); Go(OutcomeKind.Failed, OutcomeCause.UsageLimit); Go(OutcomeKind.Unsure); Go(OutcomeKind.Stopped, OutcomeCause.User);
        var p = rig.It.All[0]; Assert.Equal((1, 1, 1), (p.Worked, p.Failed, p.FailedInRow));
        Go(OutcomeKind.Failed); Go(OutcomeKind.Failed); Go(OutcomeKind.Failed); rig.Settle();
        Assert.Single(Host.Told, t => t.Shown.Contains("popraw procedurę") || t.Shown.Contains("fix the procedure"));
        Host.Ai = (_, text) => { Assert.Contains("failed 4 times", text); return "Nazwa: faktura\nKroki:\n1. Sprawdź, czy Excel jest otwarty"; };
        Assert.True(rig.Say("popraw procedurę faktura")); Assert.Equal((id, 0, 4), (rig.It.All[0].Id, rig.It.All[0].FailedInRow, rig.It.All[0].Failed));
        Assert.Contains("Sprawdź, czy Excel", Host.Asked[^1]);
    }

    // ---- Out of a task

    [Theory] [InlineData("zapamiętaj, jak to zrobiłeś", "")] [InlineData("zrób z tego procedurę", "")] [InlineData("save this as a procedure called weekly report", "weekly report")]
    public void TheTaskJustDoneBecomesADraftToApprove(string said, string name)
    {
        Host.Features!.TaskBegan("zrób raport sprzedaży");
        Host.Features.Logged(LogKind.Step, L10n.Format("executor.activity.open", "Excel")); Host.Features.Logged(LogKind.Step, "Wpisz „tajny tekst z ekranu”");
        rig.End();
        Host.Ai = (_, text) => { Assert.Contains("zrób raport sprzedaży", text); Assert.Contains("Excel", text); Assert.DoesNotContain("tajny", text); return "Nazwa: Raport sprzedaży\nWywołanie: zrób raport sprzedaży; stop\nKroki:\n1. Otwórz Excela\n2. Wpisz „obcy tekst”"; };
        Assert.True(rig.Say(said));
        var p = Assert.Single(rig.It.All);
        Assert.Equal(name.Length > 0 ? name : "Raport sprzedaży", p.Name); Assert.Equal(["zrób raport sprzedaży"], p.Words); Assert.DoesNotContain("obcy", Host.Asked.Single());
        Assert.Equal(AiPurpose.Background, Host.AiAsked.Single().Purpose);
    }
    [Fact] public void WithoutTheAiTheDraftIsTheUsersOwnSentence() { rig.Do("otwórz Excela, potem policz sumę"); Assert.True(rig.Say("zrób z tego procedurę")); Assert.Equal(["Otwórz Excela", "Policz sumę"], rig.It.All.Single().Steps); }
    [Fact] public void AfterAFailureThereIsNothingToKeep() { rig.Do("zrób raport sprzedaży", OutcomeKind.Failed); Assert.True(rig.Say("zapamiętaj, jak to zrobiłeś")); Assert.Empty(Host.Asked); Assert.True(Host.Told[^1].Failed); }
    [Fact] public void TheThirdOfAKindIsProposedOnceAndSavedOnlyAfterAYes()
    {
        bool Offered(string said) => Host.Told.Any(t => t.Shown.Contains(said));
        rig.Do("zrób raport sprzedaży za marzec"); rig.Do("zrób raport sprzedaży za maj"); rig.Settle(); Assert.False(Offered("maj"));
        rig.Do("zrób raport sprzedaży za lipiec"); rig.Settle(); Assert.True(Offered("lipiec")); Assert.Empty(rig.It.All); Assert.Empty(Host.Asked); Assert.Empty(Host.AiAsked);
        rig.Start(); // It waits for an answer also after a restart.
        Assert.True(rig.Say("pokaż proponowaną procedurę")); Assert.Single(rig.It.All);
        rig.Say("usuń procedurę " + rig.It.All[0].Name); Host.Now += TimeSpan.FromDays(8);
        for (int i = 0; i < 4; i++) rig.Do("zrób raport sprzedaży za sierpień"); rig.Settle(); Assert.False(Offered("sierpień"));
    }
    [Fact] public void MessagesAnswersAndASwitchedOffProposalAreNotNoted()
    {
        for (int i = 0; i < 4; i++) rig.Do("napisz Ani na Discordzie że będę później");
        for (int i = 0; i < 4; i++) { Host.Features!.TaskBegan("sprawdź pogodę w Krakowie"); rig.End(work: TaskWork.Answer); }
        ((FeatureRow.Toggle)rig.Row("proposals")).Set(false);
        for (int i = 0; i < 4; i++) rig.Do("zrób raport sprzedaży");
        rig.Settle(); Assert.Empty(Host.Told);
    }

    // ---- The model's tools

    [Fact] public async Task TheModelOnlyProposesAndCannotRemove()
    {
        Host.Features!.TaskBegan("zapisz to jakoś"); Host.Answer = _ => false;
        string[] a = ["kopia", "zrób kopię zdjęć", "otwórz „Zdjęcia”", "skopiuj je", "ask: przed usunięciem", "check: są na dysku"];
        await Assert.ThrowsAsync<OperationCanceledException>(() => rig.Use("procedure.propose", a)); Assert.Empty(rig.It.All);
        Host.Answer = _ => true; Assert.Equal("saved", await rig.Use("procedure.propose", a));
        Assert.Equal(["Otwórz “…”", "Skopiuj je"], rig.It.All.Single().Steps); Assert.Contains("przed usunięciem", Host.Asked[^1]);
        Assert.Contains("kopia", await rig.Use("procedure.list")); Assert.Contains("Skopiuj je", await rig.Use("procedure.show", "kopia"));
        Assert.DoesNotContain(Host.Features.Tools, t => t.Name.StartsWith("procedure.") && (t.Name.Contains("remove") || t.Name.Contains("delete")));
        await Assert.ThrowsAsync<ToolException>(() => Host.Tools.ReadAsync("procedure.propose", a, default));
        Host.IsOnCall = true; Assert.DoesNotContain("kopia", await Host.Tools.ReadAsync("procedure.list", [], default));
        Host.IsOnCall = false; rig.End(); Assert.DoesNotContain("Skopiuj", await Host.Tools.ReadAsync("procedure.show", ["kopia"], default));
    }
    [Fact] public async Task AQuestionThatFindsTheUserBusyWaits()
    {
        rig.Do("zrób raport sprzedaży");
        Host.Ai = (_, _) => { Host.IsBusy = true; return "Nazwa: raport\nKroki:\n1. Otwórz Excela"; };
        rig.Say("zrób z tego procedurę"); Assert.Empty(Host.Asked);
        rig.Tick(); Assert.Empty(Host.Asked);
        Host.IsBusy = false; rig.Tick(); Assert.Single(rig.It.All);
        Assert.False(await rig.It.ProposeAsync("raport", ["x"], id: "nie ma"));
    }
}
