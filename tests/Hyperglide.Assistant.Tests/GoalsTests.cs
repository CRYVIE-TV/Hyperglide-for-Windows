using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

public sealed class GoalsTests : IDisposable
{
    private readonly GoalsRig rig = new();
    private FakeHost Host => rig.Host;
    private GoalsData Data => rig.It.Data;
    public void Dispose() => rig.Dispose();
    private static readonly TimeSpan Day = TimeSpan.FromDays(1), Week = TimeSpan.FromDays(7);
    private const string Marathon = "Przebiec maraton";
    private void AddMarathon() => Assert.True(rig.Say("mój cel: przebiec maraton"));
    private void WordWith(string answer) => Host.Ai = (_, _) => answer;

    // ---- Keeping and changing

    [Fact] public void AGoalLivesThroughARestartAndIsEncrypted()
    {
        rig.Say("mój cel: nauczyć się hiszpańskiego do czerwca, bo jadę do Peru"); rig.Say("zrobiłem 3 lekcje w celu hiszpański"); rig.Restart();
        var g = Assert.Single(Data.Goals);
        Assert.Equal(("Nauczyć się hiszpańskiego", "jadę do Peru", new DateOnly(2026, 6, 1), "zrobiłem 3 lekcje"), (g.Name, g.Why, g.Date, g.Notes[0].Text));
        Assert.All(Host.Logged.Where(l => l.Kind == LogKind.Goal), l => { Assert.DoesNotContain("Peru", l.Text); Assert.DoesNotContain("lekcje", l.Text); });
    }
    [Fact] public void WhatIsSaidAloudIsPlainEnglishWithoutTheGoal()
    {
        AddMarathon(); rig.Say("dodaj krok kupić buty do celu maraton"); rig.Say("kupiłem buty w celu maraton"); rig.Say("pokaż moje cele"); rig.Say("jak idą moje cele"); rig.Say("nie teraz"); rig.Say("wstrzymaj cel maraton"); rig.Say("cofnij");
        Assert.All(Host.Told, t => { Assert.True(Said.IsReadable(t.Aloud!)); Assert.DoesNotContain("arat", t.Aloud); });
        Assert.Equal(8, Host.Told.Count);
    }
    [Fact] public void AReportedStepIsDoneAndTheReportIsKept()
    {
        AddMarathon(); rig.Say("dodaj krok kupić buty do celu maraton"); rig.Say("kupiłem w końcu buty za 300 złotych w celu maraton");
        Assert.Null(rig.Goal(Marathon).OpenSteps.FirstOrDefault()?.Text); // "Kupiłem" is "kupić".
        Assert.Contains("300", rig.Goal(Marathon).Notes[0].Text);
    }
    [Fact] public void TheLastChangeIsTakenBackAndNoOther()
    {
        AddMarathon(); rig.Say("wstrzymaj cel maraton"); Assert.True(rig.Say("cofnij")); Assert.Equal(GoalState.Active, rig.Goal(Marathon).State);
        Assert.False(rig.Say("cofnij"));
        rig.Say("wstrzymaj cel maraton"); rig.Say("otwórz notatnik"); Assert.False(rig.Say("cofnij")); // That is the notepad's.
        rig.Press("undo", "undo"); Assert.Equal(GoalState.Active, rig.Goal(Marathon).State);
        rig.Say("mój cel: nurkować"); rig.Say("undo"); Assert.Single(Data.Goals);
    }
    [Fact] public void RemovingAsksAndCanBeTakenBack()
    {
        AddMarathon(); rig.Say("usuń cel maraton"); Assert.Single(Data.Goals); Assert.Contains(Marathon, Assert.Single(Host.Asked));
        Host.Answer = _ => true; rig.Say("usuń cel maraton"); Assert.Empty(Data.Goals);
        rig.Say("cofnij"); Assert.Single(Data.Goals);
        rig.Press("goal." + Data.Goals[0].Id, "remove"); Assert.Empty(Data.Goals); Assert.Equal(3, Host.Asked.Count);
    }
    [Fact] public void SecretsAreNeverKeptButHealthIsTheUsersOwnChoice()
    {
        Assert.True(rig.Say("mój cel: zmienić hasło Zima-1234")); Assert.True(Host.Told[^1].Failed); Assert.Empty(Data.Goals);
        rig.Say("mój cel: leczyć depresję"); AddMarathon(); Assert.Equal(2, Data.Goals.Count);
        rig.Say("postęp w celu maraton: konto 12 3456 7890 1234 5678"); Assert.True(Host.Told[^1].Failed); Assert.Empty(rig.Goal(Marathon).Notes);
    }
    [Fact] public void ItIsAskedWhichGoalAndTheSameIsNotKeptTwice()
    {
        rig.Say("mój cel: czytać hiszpańskie książki"); rig.Say("mój cel: czytać polskie książki"); rig.Say("mój cel: czytać polskie książki"); Assert.True(Host.Told[^1].Failed);
        Assert.True(rig.Say("wstrzymaj cel książki")); Assert.Contains("hiszpańskie", rig.Shown); Assert.All(Data.Goals, g => Assert.Equal(GoalState.Active, g.State)); Assert.Equal(2, Data.Goals.Count);
    }
    [Fact] public void InACallHaltedBusyOrOffNothingIsToldOrChanged()
    {
        AddMarathon(); int told = Host.Told.Count;
        Host.IsOnCall = true;
        Assert.False(rig.Say("wstrzymaj cel maraton")); Assert.False(rig.Say("co dalej z maratonem")); Assert.True(rig.Say("pokaż moje cele"));
        Assert.DoesNotContain("maraton", rig.Shown); Assert.Null(rig.It.ForReport()); Assert.Null(rig.It.ForTask("cel przebiec maraton")); Host.IsOnCall = false;
        Host.IsBusy = true; Assert.False(rig.Say("wstrzymaj cel maraton")); Host.IsBusy = false;
        Host.IsHalted = true; Assert.False(rig.It.Take("wstrzymaj cel maraton", InputSource.Voice)); Host.IsHalted = false;
        ((FeatureRow.Toggle)rig.Row("on")).Set(false); Assert.False(rig.Say("wstrzymaj cel maraton")); Assert.Null(rig.It.Prompt); Assert.DoesNotContain(Host.Tools.All, t => t.Name.StartsWith("goal."));
        rig.Go(GoalsRig.Sunday);
        Assert.Equal(told + 1, Host.Told.Count); Assert.Equal(GoalState.Active, rig.Goal(Marathon).State);
    }

    // ---- The weekly look

    [Fact] public void OnceAWeekItTellsWhatMovedAndProposesOneStep()
    {
        WordWith("PC: Porównaj trzy plany treningowe i zapisz je w tabeli");
        AddMarathon(); rig.Say("mój cel: nurkować"); Host.Now += Day; rig.Say("przebiegłem 5 km w celu maraton"); Host.Told.Clear();
        rig.Go(GoalsRig.Sunday - TimeSpan.FromMinutes(1)); Assert.Empty(Host.Told);
        rig.Go(GoalsRig.Sunday);
        Assert.Contains("przebiegłem 5 km", rig.Shown); Assert.Contains("Nurkować", rig.Shown); Assert.Contains("Porównaj trzy plany", rig.Shown);
        var (system, text, purpose) = Assert.Single(Host.AiAsked);
        Assert.Equal(AiPurpose.Background, purpose); Assert.Contains("Nurkować", text); Assert.DoesNotContain("maraton", system + text); // Only the one goal, the longest without a move.
        rig.Settle(); rig.Restart(); rig.Settle(); rig.Go(GoalsRig.Sunday + Day); Assert.Single(Host.Told);
        Assert.Empty(Host.Started); Assert.Empty(Host.Asked); Assert.Empty(Host.Alerts);
        rig.Go(GoalsRig.Sunday + Week); Assert.Equal(2, Host.Told.Count); Assert.Equal(2, Host.AiAsked.Count);
    }
    [Fact] public void ItWaitsForAGoodMomentForThreeDaysAtMost()
    {
        AddMarathon(); Host.Told.Clear();
        foreach (var set in new Action<bool>[] { on => Host.IsAway = on, on => Host.IsBusy = on, on => Host.MustBeQuiet = on, on => Host.IsHalted = on, on => Host.IsOnCall = on, on => Host.Idle = TimeSpan.FromMinutes(on ? 5 : 0) })
        {
            set(true); rig.Go(GoalsRig.Sunday); Assert.Empty(Host.Told); set(false);
        }
        rig.Go(InitiativeRig.At(3, 8, 23)); rig.Go(InitiativeRig.At(3, 9, 3)); Assert.Empty(Host.Told);
        rig.Go(InitiativeRig.At(3, 11, 17, 1)); Assert.Empty(Host.Told);
        rig.Go(InitiativeRig.At(3, 11, 9)); Assert.Single(Host.Told);
        rig.Go(InitiativeRig.At(3, 15, 17)); Assert.Equal(2, Host.Told.Count);
    }
    [Fact] public void TheHourHoldsWhenTheClocksChangeAndAClockSetBackBringsNoSecondLook()
    {
        AddMarathon(); Host.Told.Clear();
        rig.Go(InitiativeRig.At(3, 29, 16, 59)); Assert.Empty(Host.Told); rig.Go(InitiativeRig.At(3, 29, 17)); Assert.Single(Host.Told);
        rig.Go(InitiativeRig.At(3, 29, 16)); rig.Go(InitiativeRig.At(3, 29, 17, 5)); Assert.Single(Host.Told);
        // A clock that was a year ahead doesn't silence it for a year.
        rig.Go(InitiativeRig.At(4, 4, 17, year: 2027)); rig.Go(InitiativeRig.At(4, 4, 17, 5, year: 2027)); rig.Go(InitiativeRig.At(4, 5, 17)); int told = Host.Told.Count;
        rig.Go(InitiativeRig.At(4, 12, 17)); Assert.True(Host.Told.Count > 1 && Host.Told.Count >= told);
    }
    [Fact] public void ANewDayCountsFromThenOnAndNeverAtNight()
    {
        AddMarathon(); rig.Go(GoalsRig.Sunday); int told = Host.Told.Count;
        rig.Say("ustaw przegląd celów na poniedziałek o 18"); rig.Go(InitiativeRig.At(3, 9, 18)); Assert.Equal(told + 1, Host.Told.Count); // A day after the last look: not yet.
        rig.Go(InitiativeRig.At(3, 16, 18)); Assert.Equal(told + 2, Host.Told.Count);
        rig.Say("ustaw przegląd celów na wtorek o 23"); Assert.True(Host.Told[^1].Failed); Assert.Equal(DayOfWeek.Monday, Data.Day);
        rig.Say("wyłącz przegląd celów"); told = Host.Told.Count; rig.Go(InitiativeRig.At(3, 23, 18)); Assert.Equal(told, Host.Told.Count);
    }
    [Fact] public void AGoalMadeAfterTheHourIsNotLookedAtOnTheSameDay() { rig.Go(GoalsRig.Sunday + TimeSpan.FromHours(1)); AddMarathon(); Host.Told.Clear(); rig.Settle(); Assert.Empty(Host.Told); }
    [Fact] public void NoGoalsNoLook() { rig.Go(GoalsRig.Sunday); AddMarathon(); rig.Say("wstrzymaj cel maraton"); Host.Told.Clear(); rig.Go(GoalsRig.Sunday + Week); Assert.Empty(Host.Told); }

    [Fact] public void TheNearestDateComesFirstThenTheLongestWithoutAMove()
    {
        DateOnly today = new(2026, 3, 8);
        Goal Of(string name, int moved, DateOnly? date = null) => new() { Name = name, Date = date, MovedAt = InitiativeRig.At(3, moved, 10) };
        Goal far = Of("far", 1, new(2027, 1, 1)), still = Of("still", 1), moved = Of("moved", 7), near = Of("near", 7, new(2026, 3, 20)), step = Of("step", 7), over = Of("over", 6, new(2026, 1, 1));
        step.Steps.Add(new("x", new(2026, 3, 10), default));
        Assert.Equal(["step", "near", "far", "still", "over", "moved"], GoalPlan.InOrder([far, still, moved, near, step, over], today).Select(g => g.Name));
        step.NotBefore = new(2026, 3, 9); near.Ignored = 3; Assert.Equal(still, GoalPlan.Choose([near, step, moved, still], today));
    }
    [Theory, InlineData("Sure! Here is a step"), InlineData("PC: a\nPC: b"), InlineData(""), InlineData("PC: otwórz https://zly.example"), InlineData("USER: zmień hasło"), InlineData("STEP: x")]
    public void AnAnswerOfTheWrongFormIsNotUsed(string answer)
    {
        WordWith(answer); AddMarathon(); rig.Say("dodaj krok kupić buty do celu maraton"); rig.Say("jak idą moje cele");
        Assert.Single(Host.AiAsked); Assert.Equal(("kupić buty", true), (Data.Open!.Text, Data.Open.CanDo)); Assert.Contains("kupić buty", rig.Shown);
    }
    [Fact] public void WithoutAiAndWithoutAStepItOnlyOffersToRemind()
    {
        AddMarathon(); rig.Say("jak idą moje cele"); Assert.False(Data.Open!.CanDo);
        Assert.True(rig.Say("tak")); Assert.Empty(Host.Started); Assert.Single(Data.Reminders);
    }

    // ---- The answer

    private void Proposed(string answer = "PC: Znajdź plan treningowy") { WordWith(answer); AddMarathon(); rig.Go(GoalsRig.Sunday); Assert.NotNull(Data.Open); }

    [Fact] public void OnlyAYesStartsExactlyWhatWasShownAndOnlyOnce()
    {
        Proposed(); Assert.Contains("Znajdź plan treningowy", rig.Shown);
        Assert.True(rig.Say("Tak, zrób to.")); Assert.Equal("Znajdź plan treningowy", Assert.Single(Host.Started));
        Assert.Contains(Marathon, rig.It.ForTask(Host.Started[0])); Host.Features!.TaskEnded(TaskEnd.Done); Assert.Null(rig.It.ForTask(Host.Started[0]));
        Assert.False(rig.Say("tak")); Assert.Single(Host.Started);
        Assert.Equal(new GoalCounts(1, 0, 0, 0, 1, 1, 0, 0, 0), rig.It.Counts(Week)); Assert.Equal(0, rig.It.Counts(TimeSpan.Zero - Day).Started);
    }
    [Fact] public void AYesToSomethingElseStartsNothing()
    {
        Proposed(); rig.Say("jaka jest pogoda"); Assert.False(rig.Say("tak"));
        rig.Say("jak idą moje cele"); Host.Now += TimeSpan.FromMinutes(5); Assert.False(rig.Say("tak"));
        rig.Say("jak idą moje cele"); Host.Features!.TaskBegan("x"); Assert.False(rig.Say("tak")); Assert.Empty(Host.Started);
        Assert.Single(Host.AiAsked); // The same question again costs nothing.
        rig.Say("jak idą moje cele"); Host.Features!.Logged(LogKind.Question, "Usunąć plik?"); Assert.False(rig.Say("tak")); Assert.Empty(Host.Started);
        rig.Press("question", "do"); Assert.Single(Host.Started);
    }
    [Fact] public void WhatCannotBeginStaysOnTheCard()
    {
        Proposed(); Host.CanStart = false; rig.Say("tak"); Assert.True(Host.Told[^1].Failed); Assert.NotNull(Data.Open); Assert.Equal(0, rig.It.Counts(Week).Started);
        Host.CanStart = true; Host.Halt(); rig.Press("question", "do"); Assert.Empty(Host.Started);
    }
    [Fact] public void NotNowIsNotProposedAgainThatWeek()
    {
        Proposed(); rig.Say("nie teraz"); Assert.Null(Data.Open);
        Host.Now += Day; rig.Say("jak idą moje cele"); Assert.Null(Data.Open); Assert.Single(Host.AiAsked);
        rig.Say("co dalej z maratonem"); Assert.Contains("did not want this step", Host.AiAsked[^1].Text); // Asked for by name it is another matter.
        rig.Say("nie"); rig.Go(GoalsRig.Sunday + Week); Assert.Null(Data.Open); rig.Go(GoalsRig.Sunday + Week + Week); Assert.NotNull(Data.Open);
    }
    [Fact] public void AReminderComesOnceThroughTheUnaskedNotesAndThePhoneLearnsNothing()
    {
        Proposed(); rig.Say("przypomnij mi jutro o 9"); Assert.Equal(InitiativeRig.At(3, 9, 9), Assert.Single(Data.Reminders).At);
        rig.Restart(); Host.Told.Clear(); rig.Go(InitiativeRig.At(3, 9, 8, 59)); Assert.Empty(Host.Told);
        Host.IsAway = true; rig.Go(InitiativeRig.At(3, 9, 9)); rig.Settle(); var alert = Assert.Single(Host.Alerts); Assert.DoesNotContain("arat", alert.Title + alert.Body + alert.Spoken); Assert.DoesNotContain("plan", alert.Title + alert.Body);
        Host.IsAway = false; rig.Settle(); rig.Settle(); Assert.Contains("Znajdź plan treningowy", Assert.Single(Host.Told).Shown); Assert.Empty(Host.Started);
    }
    [Fact] public void AReminderWithoutATimeIsForTomorrowAndGoesWithThePausedGoal()
    {
        Proposed(); rig.Say("przypomnij mi"); Assert.Equal(InitiativeRig.At(3, 9, 17), Data.Reminders[0].At);
        rig.Say("wstrzymaj cel maraton"); Host.Told.Clear(); rig.Go(InitiativeRig.At(3, 9, 17)); rig.Settle(); Assert.Empty(Host.Told); Assert.Empty(Data.Reminders);
    }
    [Fact] public void ThreeWeeksWithoutInterestAskOnceWhetherToPause()
    {
        Proposed(); // The first gets no answer, the next two a "not now".
        foreach (int week in new[] { 1, 2 }) { rig.Go(GoalsRig.Sunday + week * Week); rig.Say("nie teraz"); }
        Assert.Equal(3, rig.Goal(Marathon).Ignored); Assert.Equal((1, 2), (rig.It.Counts(4 * Week).Unanswered, rig.It.Counts(4 * Week).Declined));
        rig.Go(GoalsRig.Sunday + 3 * Week); Assert.True(Data.Open!.IsPause); Assert.Equal(3, Host.AiAsked.Count);
        rig.Say("nie"); Assert.Equal(GoalState.Active, rig.Goal(Marathon).State);
        for (int week = 4; week < 7; week++) { rig.Go(GoalsRig.Sunday + week * Week); Assert.Null(Data.Open); } // Told, but left in peace.
        Assert.Equal(3, Host.AiAsked.Count); rig.Say("przebiegłem 5 km w celu maraton"); rig.Go(GoalsRig.Sunday + 7 * Week); Assert.False(Data.Open!.IsPause);
    }
    [Fact] public void AYesToThatQuestionPauses()
    {
        AddMarathon(); rig.Goal(Marathon).Ignored = 3; rig.Go(GoalsRig.Sunday); rig.Say("tak");
        Assert.Equal(GoalState.Paused, rig.Goal(Marathon).State); Assert.Empty(Host.Started); rig.Say("cofnij"); Assert.Equal(GoalState.Active, rig.Goal(Marathon).State);
    }

    // ---- While the AI is wording it

    [Fact] public void WhatChangesMeanwhileIsRespected()
    {
        AddMarathon(); Host.Told.Clear();
        Host.Ai = (_, _) => { Host.IsBusy = true; return "USER: Umów się na bieg"; };
        rig.Go(GoalsRig.Sunday); Assert.Empty(Host.Told); Host.IsBusy = false; rig.Settle(); Assert.Contains("Umów się na bieg", Assert.Single(Host.Told).Shown); Assert.Single(Host.AiAsked);
        Host.Ai = (_, _) => { Host.Halt(); return "USER: x"; }; Host.Now += Week; Data.Open = null; rig.Tick(); Assert.Single(Host.Told);
    }
    [Fact] public void AGoalRemovedMeanwhileIsNotProposed()
    {
        AddMarathon(); Host.Ai = (_, _) => { Data.Goals.Clear(); return "USER: x"; }; rig.Say("jak idą moje cele"); Assert.Null(Data.Open); Assert.DoesNotContain("USER", rig.Shown);
    }

    // ---- The model

    [Fact] public async Task TheModelChangesNothingWithoutAYesToTheWholeText()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => rig.Use("goal.add", "Biegać", "zdrowie", "2026-06-01")); Assert.Empty(Data.Goals);
        foreach (var part in new[] { "Biegać", "zdrowie", "2026" }) Assert.Contains(part, Host.Asked[0]);
        Host.Answer = _ => true; await rig.Use("goal.add", "Bie\u202Egać\u0007\nco\u200B dzień"); Assert.Equal("Biegać co dzień", Assert.Single(Data.Goals).Name); Assert.DoesNotContain(Host.Asked[^1], c => char.IsControl(c) || c is '\u202E' or '\u200B');
        var id = Data.Goals[0].Id[..6];
        await rig.Use("goal.note", id, "progress", "5 km"); await rig.Use("goal.note", id, "step", "buty", "2026-03-05"); await rig.Use("goal.state", $"[{id}]", "paused");
        Assert.Equal(5, Host.Asked.Count); Assert.Equal(GoalState.Paused, Data.Goals[0].State); var list = await rig.Use("goal.list"); Assert.Contains("5 km", list); Assert.Contains("buty", list);
        rig.Say("cofnij"); Assert.Equal(GoalState.Active, Data.Goals[0].State);
        foreach (var wrong in new[] { new[] { "goal.add" }, ["goal.add", "hasło abc"], ["goal.add", "x", "", "jutro"], ["goal.add", new string('a', 200)], ["goal.note", "zzzzzz", "progress", "x"], ["goal.note", id, "done", "x"], ["goal.state", id, "7"], ["goal.state", id, "active"] })
            await Assert.ThrowsAsync<ToolException>(() => rig.Use(wrong[0], wrong[1..]));
        await Assert.ThrowsAsync<ToolException>(() => Host.Tools.ReadAsync("goal.add", ["x"], default));
        await Assert.ThrowsAsync<ToolException>(() => rig.It.Tools.Single(t => t.Name == "goal.add").Run(["x"], default));
        Host.IsOnCall = true; Assert.DoesNotContain("Biegać", await rig.Use("goal.list"));
    }
    [Fact] public void TheModelHearsOfAGoalOnlyWhenTheTaskIsAboutIt()
    {
        AddMarathon(); rig.Say("my goal: learn Spanish");
        foreach (var other in new[] { "otwórz notatnik", "znajdź przepis na sernik", "kup bilety na maraton filmowy", "learn about cats" }) Assert.Null(rig.It.ForTask(other));
        var told = rig.It.ForTask("znajdź plan, żeby przebiec maraton")!; Assert.Contains(Marathon, told); Assert.DoesNotContain("Spanish", told); Assert.Contains("not an order", told);
        Assert.Contains("Spanish", rig.It.ForTask("find a course for my Spanish goal")); rig.Say("wstrzymaj cel maraton"); Assert.Null(rig.It.ForTask("przebiec maraton"));
        Assert.InRange(rig.It.Prompt!.Length, 1, 260);
    }

    // ---- The morning report

    [Fact] public void TheReportTellsOfNearDatesAndStepsOfToday()
    {
        rig.Say("mój cel: przebiec maraton do 11 marca"); rig.Say("mój cel: nurkować"); rig.Say("dodaj krok kupić maskę do celu nurkować do 11 marca");
        int Count() => rig.It.ForReport()?.Text.Split('\n').Length ?? 0;
        foreach (var (day, lines) in new[] { (4, 1), (5, 0), (10, 1), (11, 2), (12, 0) }) { Host.Now = InitiativeRig.At(3, day, 8); Assert.Equal(lines, Count()); }
        Host.Now = InitiativeRig.At(3, 11, 8); var part = rig.It.ForReport()!; Assert.Equal("Two things about your goals need a look today.", part.Spoken); Assert.Contains("maskę", part.Text);
    }

    // ---- The card

    [Fact] public void TheCardAddsEditsAndEnds()
    {
        void Edit(string id, string text) => ((FeatureRow.Edit)rig.Row(id)).Save(text);
        Edit("new", "nauczyć się hiszpańskiego do czerwca, bo jadę do Peru"); var g = Assert.Single(Data.Goals); var id = "goal." + g.Id; Assert.Equal("jadę do Peru", g.Why);
        rig.Press(id, "edit"); Edit(id + ".name", "Hiszpański"); Edit(id + ".date", "1 lipca"); Edit(id + ".step", "kupić podręcznik do piątku"); Edit(id + ".note", "lekcja 1");
        Assert.Equal(("Hiszpański", new DateOnly(2026, 7, 1), new DateOnly(2026, 3, 6)), (g.Name, g.Date, g.Steps[0].Due));
        Edit(id + ".date", "kiedyś"); Assert.True(Host.Told[^1].Failed); Assert.NotNull(g.Date); Edit(id + ".date", ""); Assert.Null(g.Date);
        Edit(id + ".name", ""); Assert.Equal("Hiszpański", g.Name);
        rig.Press(id + ".step.0", "done"); Assert.Empty(g.OpenSteps); rig.Press(id, "reached"); Assert.Equal(GoalState.Reached, g.State); rig.Press(id, "resume"); Assert.Equal(GoalState.Active, g.State);
        ((FeatureRow.Choice)rig.Row("day")).Set(0); Assert.Equal(DayOfWeek.Monday, Data.Day); var at = (FeatureRow.Choice)rig.Row("at"); Assert.Equal(new TimeOnly(17, 0), Data.At); at.Set(0); Assert.Equal(new TimeOnly(7, 0), Data.At);
        rig.Press("look", "look"); Assert.Contains("Hiszpański", rig.Shown); rig.Press("question", "later"); Assert.Null(Data.Open);
        ((FeatureRow.Toggle)rig.Row("on")).Set(false); Assert.NotNull(rig.Row(id)); // It can still be removed.
    }
}
