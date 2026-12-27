using Hyperglide.Assistant.LongTasks;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

public sealed class LongTasksTests : IDisposable
{
    private readonly FakeHost host = new();
    private LongTasksFeature tasks;
    private const string Report = "Zrób raport o sprzedaży w Excelu, a potem prezentację";
    public LongTasksTests() => tasks = Start();
    public void Dispose() { tasks.Dispose(); host.Dispose(); }

    /// <summary>The app starts (again): what isn't stored is gone.</summary>
    private LongTasksFeature Start()
    {
        tasks = new(host);
        host.OwnTools = [.. tasks.Tools];
        host.OnStart = tasks.TaskBegan;
        tasks.Launched();
        return tasks;
    }
    private Task<string> Use(string tool, params string[] a) => host.Tools.RunAsync(tool, a, _ => throw new InvalidOperationException("asked"), default);
    private async Task Begin(string words = Report, params string[] steps) { host.Now += TimeSpan.FromMinutes(1); tasks.TaskBegan(words); await Use("task.plan", steps.Length > 0 ? steps : ["zebrać dane", "zrobić wykres", "zrobić prezentację"]); }
    private async Task BreakOff(string words = Report) { await Begin(words); await Use("task.step", "1", "dane są w arkuszu"); tasks.TaskEnded(TaskEnd.Stopped); }
    private void Later(TimeSpan? time = null) { host.Now += time ?? TimeSpan.FromMinutes(1); tasks.Tick(); }

    // ---- The plan

    [Fact] public async Task ATaskThatEndsWellLeavesNothing()
    {
        await Begin();
        foreach (var n in new[] { "1", "2", "3" }) await Use("task.step", n);
        tasks.TaskEnded(TaskEnd.Done);
        await Begin(); await Use("task.close"); tasks.TaskEnded(TaskEnd.Done);
        Assert.Empty(tasks.Open); Assert.Empty(Start().Open);
    }
    [Fact] public async Task ATaskWithoutAPlanIsNotKeptAndGetsNoWord()
    {
        tasks.TaskBegan("otwórz notatnik"); Assert.Null(tasks.ForTask("otwórz notatnik")); tasks.TaskEnded(TaskEnd.Failed);
        await Begin("krótkie", "jeden"); tasks.TaskEnded(TaskEnd.Stopped);
        Assert.Empty(tasks.Open);
    }
    [Fact] public async Task WhatWasDoneAndWhyItEndedComesBackAfterARestart()
    {
        await BreakOff();
        var open = Assert.Single(Start().Open);
        Assert.Equal((Report, LongStop.Stopped), (open.Words, open.Why));
        Assert.Equal(["zebrać dane"], open.Done); Assert.Equal(["zrobić wykres", "zrobić prezentację"], open.Left);
    }
    [Fact] public async Task ACrashInTheMiddleIsARestart() { await Begin(); await Use("task.step", "1"); Assert.Equal(LongStop.Restart, Assert.Single(Start().Open).Why); }
    [Fact] public async Task ClosedButThenFailedItStaysOpen() { await Begin(); await Use("task.close"); tasks.TaskEnded(TaskEnd.Failed); Assert.Equal(LongStop.Failed, Assert.Single(tasks.Open).Why); }
    [Fact] public async Task AChangedPlanKeepsWhatIsDone()
    {
        await Begin(); await Use("task.step", "1");
        Assert.Contains("1. [done] zebrać dane\n2. [ ] napisać tekst\n3. [ ] wysłać plik", await Use("task.plan", "napisać tekst", "wysłać plik"));
        Assert.Contains("[done] zebrać dane", await Use("task.plan"));
    }
    [Fact] public async Task AWrongLineIsAnsweredAndDropsNothing()
    {
        Assert.Contains("no task", await Use("task.plan", "a", "b"));
        tasks.TaskBegan("x");
        Assert.Contains("no plan", await Use("task.step", "1")); Assert.Contains("no plan", await Use("task.close"));
        await Use("task.plan", "a", "b");
        foreach (var wrong in new[] { "9", "0", "-1", "dwa", "" }) Assert.Contains("no such step", await Use("task.step", wrong));
    }

    [Fact] public async Task NothingSecretAndNoTextOfAMessageIsKept()
    {
        await Begin("Zaloguj się, hasło to Zima-1234, i zrób porządek", "wpisać hasło Zima-1234", "napisać do Oli „kocham cię”", "konto 12 3456 7890 1234 5678");
        await Use("task.step", "2", "wysłane: \"kocham cię\"");
        tasks.Logged(LogKind.Step, "Przygotuj e-mail: zwolnienie Marka"); tasks.Logged(LogKind.Step, "Kliknij „kocham cię”");
        tasks.TaskEnded(TaskEnd.Stopped);
        var open = Assert.Single(tasks.Open);
        var all = string.Join('\n', [open.Words, .. open.Done, .. open.Left]) + Told();
        foreach (var leak in new[] { "Zima", "kocham", "3456", "Marka" }) Assert.DoesNotContain(leak, all);
        string Told() { tasks.GoOn(open.Number); return tasks.ForTask("")!; }
    }
    [Fact] public async Task WhatTheUserAddsMeanwhileBelongsToTheTask()
    {
        await Begin(); tasks.Logged(LogKind.Asked, "i dodaj logo"); tasks.TaskEnded(TaskEnd.Failed);
        Assert.Equal(Report + "; i dodaj logo", Assert.Single(tasks.Open).Words);
    }
    [Fact] public async Task FewAreKeptAndOldOnesGo()
    {
        for (int i = 0; i < 8; i++) await BreakOff("zadanie numer " + i);
        Assert.Equal(LongTasksFeature.MostOpen, tasks.Open.Count);
        Assert.Equal("zadanie numer 7", tasks.Open[0].Words); Assert.Equal(5, tasks.Open.Select(t => t.Number).Distinct().Count());
        host.Now += LongTasksFeature.Kept + TimeSpan.FromDays(1);
        Assert.Empty(tasks.Open); Assert.Empty(Start().Open);
    }

    // ---- Going on

    [Fact] public async Task AfterAStartOneOfferIsMadeAndOnlyAYesBeginsIt()
    {
        await BreakOff(); Start();
        tasks.Tick(); Assert.Empty(host.Asked); // Not in the first moment.
        Later(); await tasks.Offering;
        Assert.Contains("raport", Assert.Single(host.Asked)); Assert.Single(host.Told); Assert.Empty(host.Started);
        Later(); Assert.Single(host.Asked);
        Start(); Later(); await tasks.Offering; Assert.Single(host.Asked); // Nor again after the next start.
        await BreakOff("inne zadanie"); host.Answer = _ => true; Start(); Later(); await tasks.Offering;
        Assert.DoesNotContain("inne", Assert.Single(host.Started)); // No old words: they would read like an order.
        Assert.Equal("Zrób raport o sprzedaży w Excelu, a potem prezentację", Assert.Single(tasks.Open).Words);
    }
    [Fact] public async Task NoOfferWhileTheUserIsAwayBusyOrInAGameOrHeIsStopped()
    {
        await BreakOff(); Start(); host.Answer = _ => true;
        foreach (var set in new Action<bool>[] { on => host.IsAway = on, on => host.IsBusy = on, on => host.MustBeQuiet = on, on => host.IsHalted = on, on => host.IsOnCall = on, on => host.Idle = TimeSpan.FromMinutes(on ? 5 : 0) })
        {
            set(true); Later(); Assert.Empty(host.Asked); Assert.Empty(host.Told); set(false);
        }
        Later(); await tasks.Offering; Assert.Single(host.Started);
    }
    [Fact] public async Task ABreakOfThisRunIsNotOffered() { Later(); await BreakOff(); Later(); Later(); Assert.Empty(host.Asked); }
    [Fact] public async Task AStopDuringTheQuestionBeginsNothing()
    {
        await BreakOff(); Start(); host.Answer = _ => { host.IsHalted = true; return true; };
        Later(); await tasks.Offering; Assert.Empty(host.Started);
    }
    [Fact] public async Task TheModelGetsThePlanAndIsToldThatNoApprovalHolds()
    {
        await BreakOff("Napisz raport i wyślij go Ani"); Start();
        Assert.True(tasks.Take("dokończ zadanie", InputSource.Voice));
        var told = tasks.ForTask(host.Started[0])!;
        foreach (var part in new[] { "Napisz raport i wyślij go Ani", "1. zebrać dane – done", "dane są w arkuszu", "2. zrobić wykres – not marked", "First look at what is really done", "No approval and no order to send from before holds any more" }) Assert.Contains(part, told);
        Assert.DoesNotContain("Ani", host.Started[0]);
        await Use("task.step", "2"); await Use("task.step", "3"); tasks.TaskEnded(TaskEnd.Done);
        Assert.Empty(tasks.Open);
    }
    [Fact] public async Task TheAppsOwnResumeMeansTheTaskJustStopped()
    {
        await BreakOff(); tasks.TaskBegan(L10n.Tr("app.finish_task")); Assert.Contains("zebrać dane", tasks.ForTask("")); tasks.TaskEnded(TaskEnd.Stopped);
        tasks.TaskBegan("otwórz notatnik"); Assert.Null(tasks.ForTask("")); tasks.TaskEnded(TaskEnd.Done);
        tasks.TaskBegan(L10n.Tr("app.finish_task")); Assert.Null(tasks.ForTask("")); // That one was the notepad.
    }

    // ---- Words

    [Fact] public async Task ItIsFoundByWhatItWasAboutAndByItsNumber()
    {
        await BreakOff(); await BreakOff("posegreguj zdjęcia z wakacji");
        Assert.True(tasks.Take("Wróć do zadania o raporcie.", InputSource.Voice)); Assert.Contains("raport", tasks.ForTask("")); tasks.TaskEnded(TaskEnd.Stopped);
        Assert.True(tasks.Take("go back to the task about zdjęcia", InputSource.Typed)); Assert.Contains("wakacji", tasks.ForTask("")); tasks.TaskEnded(TaskEnd.Stopped);
        Assert.False(tasks.Take("wróć do zadania o ogrodzie", InputSource.Typed)); // The assistant's.
        Assert.True(tasks.Take("dokończ zadanie", InputSource.Voice)); Assert.Equal(2, host.Started.Count); Assert.Contains("1. ", host.Told[^1].Shown);
        Assert.True(tasks.Take("2", InputSource.Voice)); Assert.Equal(3, host.Started.Count); Assert.Contains("wakacji", tasks.ForTask("")); tasks.TaskEnded(TaskEnd.Stopped);
        Assert.False(tasks.Take("2", InputSource.Voice));
        Assert.True(tasks.Take("resume task 1", InputSource.Voice)); Assert.Contains("raport", tasks.ForTask(""));
    }
    [Fact] public async Task WhatIsLeftIsListed()
    {
        Assert.False(tasks.Take("co zostało do zrobienia", InputSource.Voice));
        await BreakOff();
        foreach (var words in new[] { "Co zostało do zrobienia?", "Jarvis, co mi jeszcze zostało do dokończenia?", "what's left to do", "pokaż niedokończone zadania" }) Assert.True(tasks.Take(words, InputSource.Voice), words);
        Assert.Contains("zrobić wykres", host.Told[^1].Shown); Assert.DoesNotContain("raport", host.Told[^1].Aloud); Assert.Empty(host.Started);
    }
    [Fact] public async Task OtherWordsAndOtherMomentsAreLeftAlone()
    {
        await BreakOff();
        foreach (var words in new[] { "wznów", "resume", "dokończ", "dokończ zadanie z matematyki", "napisz zadanie", "co zostało w lodówce", "2", "wróć do poprzedniej strony", "dokończ zdanie", "co zostało w koszyku", "wróć do zadania 5" }) Assert.False(tasks.Take(words, InputSource.Voice), words);
        host.IsBusy = true; Assert.False(tasks.Take("dokończ zadanie", InputSource.Voice)); host.IsBusy = false;
        host.IsOnCall = true; Assert.False(tasks.Take("co zostało do zrobienia", InputSource.Voice)); host.IsOnCall = false;
        host.IsHalted = true; Assert.False(tasks.Take("dokończ zadanie", InputSource.Voice)); Assert.False(tasks.GoOn(1));
        Assert.Empty(host.Told); Assert.Empty(host.Started);
    }
    [Fact] public async Task WhatCannotBeginIsToldAndStaysOpen()
    {
        await BreakOff(); host.CanStart = false;
        Assert.True(tasks.Take("dokończ zadanie", InputSource.Voice)); Assert.True(Assert.Single(host.Told).Failed); Assert.Single(tasks.Open);
        tasks.TaskBegan("coś innego"); Assert.Null(tasks.ForTask(""));
    }

    [Fact] public async Task CommonWordsDoNotTellWhichTaskIsMeant()
    {
        await BreakOff("write the report and send the slides");
        Assert.False(tasks.Take("finish the task on the screen", InputSource.Typed)); Assert.Empty(host.Started);
        Assert.True(tasks.Take("finish the task about the slides", InputSource.Typed)); Assert.Single(host.Started);
    }
    [Fact] public async Task InACallNothingIsNotedAndNothingFails()
    {
        tasks.TaskBegan("x"); host.IsOnCall = true; host.OwnTools = [.. tasks.Tools];
        Assert.Contains("in a call", await Use("task.plan", "a", "b")); Assert.Contains("in a call", await Use("task.step", "1"));
        tasks.TaskEnded(TaskEnd.Failed); Assert.Empty(tasks.Open);
    }
    [Fact] public async Task WhatIsTooOldLeavesTheFileToo()
    {
        byte[] Stored() => File.ReadAllBytes(Path.Combine(host.Folder, "Memory", "assistant-longtasks.bin"));
        int empty = 0;
        foreach (bool restarts in new[] { true, false })
        {
            await BreakOff(); int full = Stored().Length;
            host.Now += LongTasksFeature.Kept + TimeSpan.FromDays(1);
            if (restarts) { Start(); empty = Stored().Length; } else tasks.Tick();
            Assert.True(Stored().Length < full); Assert.Equal(empty, Stored().Length);
        }
    }

    // ---- Settings

    [Fact] public async Task TheCardListsGoesOnAndRemoves()
    {
        await BreakOff(); await BreakOff("drugie zadanie");
        FeatureRow.Entry[] Rows() => [.. tasks.Card!.Rows.OfType<FeatureRow.Entry>()];
        Assert.Equal(2, Rows().Length);
        Rows()[0].Buttons.First(b => b.IsDanger).Press();
        Assert.Equal(Report, Assert.Single(tasks.Open).Words); Assert.Single(Start().Open);
        Rows()[0].Buttons.First(b => !b.IsDanger).Press(); Assert.Single(host.Started);
        Assert.Contains(host.Logged, l => l.Kind == LogKind.LongTask);
    }
    [Fact] public async Task SwitchedOffItKeepsNothingAndSaysNothing()
    {
        await BreakOff(); ((FeatureRow.Toggle)tasks.Card!.Rows[0]).Set(false);
        Assert.Null(tasks.Prompt); await Assert.ThrowsAsync<ToolException>(() => Use("task.plan", "a", "b"));
        Assert.False(tasks.Take("dokończ zadanie", InputSource.Voice)); Start(); Later(); Assert.Empty(host.Asked);
        Assert.Single(tasks.Card!.Rows.OfType<FeatureRow.Entry>()); // It can still be removed.
    }
    [Fact] public void ThePromptStaysShort() => Assert.InRange(tasks.Prompt!.Length + tasks.Tools.Sum(t => t.Usage.Length), 1, 800);

    // ---- Without a plan: the model thought the task short, and the app was closed in the middle

    private const string Week = "To jeszcze raz w notatniku, przygotuj mi plan tygodnia, posiłki, treningi i zakupy każde osobno.";
    private void Working(string words = Week) { host.Now += TimeSpan.FromMinutes(1); tasks.TaskBegan(words); tasks.Logged(LogKind.Step, L10n.Format("executor.activity.open", "Notepad")); tasks.Logged(LogKind.Step, "Naciśnij Ctrl+N"); }

    [Fact] public async Task ATaskWithoutAPlanIsOfferedAfterTheAppWasClosedInTheMiddle()
    {
        Working(); Assert.Empty(tasks.Open); Assert.Null(tasks.ForTask(Week)); Assert.Null(tasks.StillOpen());
        Start(); Assert.Equal((Week, LongStop.Restart), (Assert.Single(tasks.Open).Words, tasks.Open[0].Why));
        Assert.Empty(host.Started); Later(); await tasks.Offering; Assert.Empty(host.Started); Assert.Single(host.Asked); // A no.
        host.Answer = _ => true; Working("inne zadanie w notatniku"); Start(); Later(); await tasks.Offering;
        Assert.Single(host.Started);
        Assert.Contains("inne zadanie w notatniku", tasks.ForTask("")); Assert.Contains("Notepad", tasks.ForTask("")); Assert.Contains("ask again with `confirm`", tasks.ForTask(""));
        tasks.TaskEnded(TaskEnd.Done); Assert.Equal(Week, Assert.Single(tasks.Open).Words);
    }
    [Theory] [InlineData(TaskEnd.Done)] [InlineData(TaskEnd.Stopped)] [InlineData(TaskEnd.Failed)]
    public void WithoutAPlanNothingStaysOnceItHasEnded(TaskEnd end) { Working(); tasks.TaskEnded(end); Assert.Empty(tasks.Open); Assert.Empty(Start().Open); }
    [Fact] public async Task APlanMadeLaterIsForTheSameTaskAndShortTasksPushNoneOut()
    {
        for (int i = 0; i < LongTasksFeature.MostOpen; i++) await BreakOff("zadanie " + i);
        Working(); tasks.TaskEnded(TaskEnd.Done); Assert.Equal(LongTasksFeature.MostOpen, tasks.Open.Count);
        Working(); await Use("task.plan", "posiłki", "treningi"); tasks.TaskEnded(TaskEnd.Stopped);
        Assert.Equal(LongTasksFeature.MostOpen, tasks.Open.Count); Assert.Equal(Week, tasks.Open[0].Words);
        Assert.Equal([1, 2, 3, 4, 5], tasks.Open.Select(t => t.Number).Order());
        Working(); Assert.Equal(LongTasksFeature.MostOpen, Start().Open.Count);
    }
    [Theory] [InlineData("zrestartuj komputer", false)] [InlineData("wyłącz komputer", false)] [InlineData("zamknij Hyperglide", false)] [InlineData("shut down the PC", false)] [InlineData("restart the computer", false)]
    [InlineData("zamknij kartę w Notatniku", true)] [InlineData("Przygotuj w notatniku plan tygodnia, posiłki, treningi i zakupy. W połowie zamknij Hyperglide z ikony i uruchom ponownie.", true)]
    public void WhatEndsTheAppItselfIsNotOfferedAgain(string words, bool isKept) { Working(words); Assert.Equal(isKept ? 1 : 0, Start().Open.Count); }
    [Fact] public void InACallNothingIsKept() { host.IsOnCall = true; Working(); host.IsOnCall = false; Assert.Empty(Start().Open); }
    [Fact] public void ClosingTheAppIsNoStopByTheUser()
    {
        using var rig = new WholeRig();
        rig.Host.Features!.TaskBegan(Week); rig.Host.Features.Logged(LogKind.Step, "Naciśnij Ctrl+N");
        // The app closes its parts first and stops the agent afterwards.
        var closing = rig.Host.Features; closing.Dispose(); closing.TaskChecked(new(OutcomeKind.Stopped, OutcomeCause.User)); closing.TaskEnded(TaskEnd.Stopped);
        rig.Start();
        Assert.Equal(LongStop.Restart, Assert.Single(rig.Of<LongTasksFeature>().Open).Why);
    }
}
