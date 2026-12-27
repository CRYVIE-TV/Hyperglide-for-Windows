using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

/// <summary>What the review of the stage found.</summary>
public sealed class GoalsReviewTests : IDisposable
{
    private readonly GoalsRig rig = new();
    private FakeHost Host => rig.Host;
    private GoalsData Data => rig.It.Data;
    public void Dispose() => rig.Dispose();
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);
    private static GoalWish? Of(string said) => GoalWords.Of(said, InitiativeRig.At(3, 4, 10), InitiativeRig.Warsaw);
    private void Proposed(string answer = "PC: Znajdź plan treningowy") { Host.Ai = (_, _) => answer; rig.Say("mój cel: przebiec maraton"); rig.Go(GoalsRig.Sunday); Assert.NotNull(Data.Open); }

    // ---- "Yes" to something else

    [Fact] public void ALookRightAfterATaskWaitsSoThatAYesToTheAssistantStartsNothing()
    {
        Host.Ai = (_, _) => "PC: Znajdź plan treningowy"; rig.Say("mój cel: przebiec maraton"); Host.Told.Clear();
        Host.Now = GoalsRig.Sunday - TimeSpan.FromSeconds(5); Host.Features!.TaskEnded(TaskEnd.Done); // "Shall I also…?"
        rig.Go(GoalsRig.Sunday); Assert.Empty(Host.Told); Assert.False(rig.Say("tak")); Assert.Empty(Host.Started);
        rig.Go(GoalsRig.Sunday + TimeSpan.FromMinutes(2)); Assert.Single(Host.Told);
    }
    [Fact] public void AnAnswerThatComesDuringATaskAsksOnlyOnTheCard()
    {
        rig.Say("mój cel: przebiec maraton");
        Host.Ai = (_, _) => { Host.Features!.TaskBegan("wyślij raport"); Host.IsBusy = true; return "PC: Znajdź plan treningowy"; };
        rig.Say("jak idą moje cele"); Host.IsBusy = false; Host.Features!.TaskEnded(TaskEnd.Done);
        Assert.False(rig.Say("tak")); Assert.Empty(Host.Started); Assert.NotNull(Data.Open);
    }
    [Theory, InlineData(LogKind.Command), InlineData(LogKind.Care), InlineData(LogKind.Notice), InlineData(LogKind.LongTask)]
    public void WhatHappenedSinceMakesAYesNoAnswer(LogKind kind) { Proposed(); Host.Features!.Logged(kind, "x"); Assert.False(rig.Say("tak")); Assert.Empty(Host.Started); }

    [Fact] public void AStepThatIsDoneIsNotProposedAgain()
    {
        rig.Say("mój cel: przebiec maraton"); rig.Say("dodaj krok kupić buty do celu maraton"); rig.Go(GoalsRig.Sunday); Assert.Equal("kupić buty", Data.Open!.Text);
        rig.Say("kupiłem buty w celu maraton"); Assert.Null(Data.Open); Assert.False(rig.Say("tak")); Assert.Empty(Host.Started);
        rig.Say("jak idą moje cele"); Assert.NotEqual("kupić buty", Data.Open!.Text);
        rig.Go(GoalsRig.Sunday + Week); Assert.Equal(0, rig.Goal("Przebiec maraton").Ignored);
    }

    // ---- The look

    [Fact] public void AnotherDayNeverBringsASecondLookWithinAWeek()
    {
        rig.Say("mój cel: przebiec maraton"); rig.Go(GoalsRig.Sunday); int told = Host.Told.Count;
        rig.Say("ustaw przegląd celów na czwartek o 18"); rig.Go(InitiativeRig.At(3, 12, 18)); Assert.Equal(told + 1, Host.Told.Count);
        rig.Go(InitiativeRig.At(3, 19, 18)); Assert.Equal(told + 2, Host.Told.Count);
    }
    [Fact] public void ALookForTomorrowIsNotEveryWeek()
    {
        foreach (var said in new[] { "przegląd celów jutro o 18", "ustaw przegląd celów na dziś o 20", "set my goal review for tomorrow at 7 pm" }) Assert.Null(Of(said));
        Assert.Equal(new GoalWish.Plan(DayOfWeek.Thursday, new(18, 0)), Of("ustaw przegląd celów na czwartek o 18"));
    }
    [Fact] public void ANoteAndTheLookOfTheSameMomentDoNotCoverEachOther()
    {
        rig.Say("mój cel: przebiec maraton"); Host.Told.Clear();
        Host.Features!.Get<InitiativeFeature>().TellUnasked("x", "Nowa wiadomość", "News, sir.", "News");
        rig.Go(GoalsRig.Sunday); Assert.Equal("Nowa wiadomość", Assert.Single(Host.Told).Shown);
        rig.Settle(); Assert.Equal(2, Host.Told.Count); Assert.Contains("maraton", rig.Shown);
        Host.Features!.Get<InitiativeFeature>().TellUnasked("y", "Druga", "More, sir.", "News"); rig.Go(GoalsRig.Sunday + Week); rig.Settle(); Assert.Equal(4, Host.Told.Count);
    }
    [Fact] public void AReminderComesAtTheHourAgreedOnAlsoLateAndAfterManyNotes()
    {
        Proposed(); var initiative = Host.Features!.Get<InitiativeFeature>(); initiative.Settings.NotesADay = 1;
        rig.Say("przypomnij mi dziś o 23"); initiative.TellUnasked("x", "Nowa wiadomość", "News, sir.", "News"); rig.Settle(); Host.Told.Clear();
        rig.Go(InitiativeRig.At(3, 8, 23)); rig.Settle(); Assert.Contains("Znajdź plan treningowy", Assert.Single(Host.Told).Shown);
    }
    [Fact] public void TheOnlyGoalIsNotOneOfThem()
    {
        rig.Say("mój cel: przebiec maraton"); Data.Goals[0].Ignored = 3; rig.Go(GoalsRig.Sunday); Assert.True(Data.Open!.IsPause); Assert.DoesNotContain("One of them", Host.Told[^1].Aloud); Assert.True(Said.IsReadable(Host.Told[^1].Aloud!));
    }

    // ---- What the model hears

    [Fact] public void OneCommonWordTellsTheModelNothing()
    {
        rig.Say("my goal: learn Spanish"); rig.Say("mój cel: nowy dom"); rig.Say("mój cel: kupić dom nad morzem"); rig.Say("mój cel: remont mieszkania");
        foreach (var other in new[] { "learn about project management", "otwórz nowy projekt", "kup domenę nad-morzem.pl i domeną się nie przejmuj", "zapisz projekt w folderze mieszkania", "new project" }) Assert.Null(rig.It.ForTask(other));
        Assert.Contains("Spanish", rig.It.ForTask("find a course for my Spanish goal")); Assert.Contains("Remont", rig.It.ForTask("znajdź ekipę do projektu remont"));
    }

    // ---- Ordinary sentences, as they are spoken

    public static readonly string[] Spoken =
    [
        "celem tego maila jest przeprosiny", "celem tego spotkania jest omówienie budżetu", "zrobiłem kawę", "zrobiłam kawę i ciasto", "chcę do piątku skończyć raport", "dodaj cel podróży w mapach", "dodaj cel wycieczki", "zapisz cel zamówienia", "zanotuj cel zebrania", "zapisz cel raportu", "strzel gola", "kto strzelił gola",
        "mój cel to otworzyć ustawienia", "moim celem jest wysłać tę ofertę", "moim celem jest skopiować pliki na pendrive", "mój cel to wydrukować umowę", "mój cel na dziś", "co jest moim celem", "do celu", "daleko do celu", "ile zostało do celu", "nawiguj do celu", "zmień cel podróży", "cel podróży Kraków", "dodaj cel pracy magisterskiej",
        "chcę kupić mleko", "planuję kupić mleko", "zamierzam jutro biegać", "chcę wznowić subskrypcję", "wznów subskrypcję", "porzuć koszyk", "odłóż to na później", "osiągnąłem już szczyt", "ukończyłem kurs", "zakończ zadanie", "usuń ostatni krok", "dodaj krok do przepisu", "następny krok", "jaki jest następny krok w instrukcji",
        "przypomnij mi o tym jutro o 9", "co dalej z tym mailem", "co dalej w kalendarzu", "przeczytaj cele z dokumentu", "przegląd wiadomości", "przegląd celów z pliku", "jak idą prace", "jak wygląda projekt", "otwórz folder projekty", "usuń projekt", "nowy projekt w Figmie", "zapisz projekt jako kopię", "zamknij projekt", "wstrzymaj projekt",
        "zrobiłem błąd w celu poprawy", "napisałem maila w celu wyjaśnienia sprawy", "zadzwoniłem w celu umówienia wizyty",
        "the goal of this email is to apologize", "I made coffee", "I want to finish the report by Friday", "add goal scored by Messi", "add goal tracker widget", "add goal number three", "add goal sound", "set goal weight to 75 kilos", "my goal is to open the settings", "my goal is to open", "my goal is to copy the files to a drive", "my goal is to send an offer", "my goal is to print the contract",
        "what a goal", "nice goal", "did they score a goal", "watch the goal again", "replay the goal", "the goal line", "goal difference", "open the project folder", "rename the project", "delete the project", "pause the project", "resume the project", "drop the project file into the folder", "I finished the project", "I reached the airport", "I've completed the form",
        "what's next in the playlist", "what's next for lunch", "next step", "what's the next step in the recipe", "give up the seat", "go back to the page", "get back to work", "put the call on hold", "hold on", "update the app", "update on the weather", "note to self buy milk", "progress bar", "remind me about it tomorrow at 9",
        "I bought a ball for the game", "I saved the file in the project folder", "add a step to the tutorial", "list my projects", "review my code", "show my calendar", "how am I doing", "enable dark mode", "turn off the review reminders",
    ];
    [Fact] public void SpokenSentencesGoOnToTheAssistant()
    {
        rig.Say("mój cel: przebiec maraton"); rig.Say("my goal: learn Spanish"); rig.Say("mój cel: remont łazienki"); rig.Say("x");
        var before = System.Text.Json.JsonSerializer.Serialize(Data);
        foreach (var said in Spoken) Assert.False(Host.Features!.Take(said, InputSource.Voice), said);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(Data)); Assert.True(Spoken.Length >= 100);
    }
    [Theory, InlineData("moim celem jest znaleźć nową pracę"), InlineData("my goal is to find a new job"), InlineData("dodaj cel rzucić palenie"), InlineData("mój cel: otworzyć własną kawiarnię"), InlineData("add a goal to write a book")]
    public void RealGoalsAreStillKept(string said) => Assert.IsType<GoalWish.Add>(Of(said));

    // ---- "Remind me of it" while his question stands

    [Theory, InlineData("przypomnij mi o tym jutro o 9"), InlineData("remind me about it tomorrow at 9"), InlineData("nie, przypomnij mi o tym jutro o 9"), InlineData("przypomnij mi jutro o 9 o tym")]
    public void RemindMeOfItIsTheAnswerToTheQuestion(string said)
    {
        Proposed(); Assert.True(rig.Say(said)); var r = Assert.Single(Data.Reminders); Assert.Equal(("Znajdź plan treningowy", InitiativeRig.At(3, 9, 9)), (r.Text, r.At));
        Assert.Empty(Host.Features!.Get<InitiativeFeature>().Schedule.Entries); Assert.Empty(Host.Started);
    }
}
