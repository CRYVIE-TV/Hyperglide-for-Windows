using System.Diagnostics;
using Hyperglide.Assistant.Background;
using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Improvements;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.LongTasks;
using Hyperglide.Assistant.Procedures;
using Hyperglide.Assistant.Research;
using Hyperglide.Assistant.Tools;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

/// <summary>What only goes wrong between the parts: each of them alone is tested elsewhere.</summary>
public sealed class WholeTests(Xunit.Abstractions.ITestOutputHelper output)
{
    // ---- A short answer reaches only what was asked last

    [Theory, InlineData("tak"), InlineData("zrób to"), InlineData("yes"), InlineData("przypomnij mi o tym"), InlineData("nie")]
    public void AnAnswerIsForTheGoalOnlyWhileItsQuestionIsTheNewest(string answer)
    {
        using (var rig = new WholeRig()) { rig.GoalAsks(); Assert.Equal("Goals", rig.Say(answer)); }
        using var other = new WholeRig();
        other.HasProposal(); other.Restart();
        other.GoalAsks();
        Assert.Contains(other.Ticks(60), t => t.Shown.Contains("Usuń stare faktury"));
        Assert.Equal("", other.Say(answer));
        Assert.Empty(other.Host.Started); Assert.Empty(other.Host.Asked);
    }
    [Fact] public void WhateverIsToldEndsEveryOpenQuestion()
    {
        using var rig = new WholeRig();
        rig.HasProcedure(); rig.HasLongTask(); rig.HasLongTask("przygotuj plan wycieczki");
        Assert.Equal("Procedures", rig.Say("uruchom procedurę faktura")); // Asks for the client.
        rig.Host.Tell("Coś innego", null, false);
        Assert.Equal("", rig.Say("Kowalski"));
        Assert.Equal("LongTasks", rig.Say("dokończ zadanie")); // Asks which.
        rig.Host.Tell("Coś innego", null, false);
        Assert.Equal("", rig.Say("2"));
        Assert.Empty(rig.Host.Started);
        rig.Say("dokończ zadanie");
        Assert.Equal("LongTasks", rig.Say("2"));
        Assert.Single(rig.Host.Started);
    }
    [Fact] public void ANumberAndAYesGoToTheQuestionOfBeforeOnlyOnce()
    {
        using var rig = new WholeRig();
        rig.HasLongTask(); rig.HasLongTask("przygotuj plan wycieczki");
        rig.Say("dokończ zadanie");
        rig.GoalAsks();
        Assert.Equal("", rig.Say("2"));
        rig.GoalAsks();
        rig.Say("dokończ zadanie");
        Assert.Equal("", rig.Say("tak"));
        Assert.Empty(rig.Host.Started);
    }
    [Theory, InlineData("goal"), InlineData("bar"), InlineData("told"), InlineData("task"), InlineData("procedure"), InlineData("reminder")]
    public void AYesReachesHisImprovementOnlyWhileItsQuestionIsTheNewest(string between)
    {
        using var rig = new WholeRig();
        rig.HasProcedure(); rig.HasGoal();
        var it = rig.Of<ImprovementsFeature>();
        rig.ImprovementAsks();
        switch (between)
        {
            case "goal": rig.GoalAsks(); break;
            case "bar": _ = rig.Host.ConfirmAsync("Usunąć plik?"); break;
            case "told": rig.Host.Tell("Coś innego", null, false); break;
            case "task": rig.Host.Features!.TaskBegan("otwórz Excela"); rig.End(); break;
            case "procedure": rig.Say("uruchom procedurę faktura"); break; // Asks for the client.
            case "reminder": rig.Say("przypomnij mi za 20 minut o praniu"); break;
        }
        Assert.NotEqual("Improvements", rig.Say("tak"));
        Assert.Null(it.Habits); Assert.NotNull(it.Open);
        rig.ImprovementAsks();
        Assert.Equal("Improvements", rig.Say("tak")); Assert.NotNull(it.Habits);
    }
    [Fact] public void HisQuestionEndsTheOneOfBefore()
    {
        using var rig = new WholeRig();
        rig.GoalAsks(); rig.ImprovementAsks();
        Assert.Equal("Improvements", rig.Say("tak"));
        Assert.Empty(rig.Host.Started);
    }
    [Fact] public void ALoneUndoOfHisImprovementIsForTheNewestChangeToo()
    {
        using var rig = new WholeRig();
        var it = rig.Of<ImprovementsFeature>();
        rig.Say("przypomnij mi jutro o 10 o praniu");
        rig.ImprovementAsks(); rig.Say("tak");
        Assert.Equal("Improvements", rig.Say("cofnij")); Assert.Null(it.Habits); Assert.Single(rig.Of<InitiativeFeature>().Schedule.Entries);
        Assert.Equal("", rig.Say("cofnij"));
        rig.ImprovementAsks(OutcomeCause.NotSeen); rig.Say("tak");
        rig.Say("przypomnij mi jutro o 11 o obiedzie");
        Assert.Equal("Initiative", rig.Say("cofnij")); Assert.NotNull(it.Habits);
    }
    [Fact] public void ATaskOrABarsQuestionEndsAnOpenQuestionToo()
    {
        using var rig = new WholeRig();
        rig.GoalAsks();
        _ = rig.Host.ConfirmAsync("Zacząć teraz?");
        Assert.Equal("", rig.Say("tak"));
        rig.HasProcedure();
        rig.Say("uruchom procedurę faktura");
        rig.Host.Features!.TaskBegan("otwórz Excela"); rig.End();
        Assert.Equal("", rig.Say("jasne"));
        Assert.Empty(rig.Host.Started);
    }
    [Fact] public async Task ALoneUndoTakesBackTheNewestChangeOfAllParts()
    {
        using var rig = new WholeRig();
        rig.Host.Answer = _ => true;
        rig.Host.Features!.TaskBegan("zapisz cel i przypomnij mi");
        await rig.Use("schedule.add", "reminder", "tomorrow at 9:00", "śmieci");
        await rig.Use("goal.add", "przebiec maraton");
        rig.End();
        Assert.Equal("Goals", rig.Say("cofnij"));
        Assert.Empty(rig.Of<GoalsFeature>().Data.Goals); Assert.Single(rig.Of<InitiativeFeature>().Schedule.Entries);
        Assert.Equal("", rig.Say("cofnij")); // The one before it is not taken for the newest.

        rig.HasGoal();
        rig.Say("wstrzymaj cel hiszpański");
        rig.Say("przypomnij mi jutro o 10 o praniu");
        Assert.Equal("Initiative", rig.Say("undo"));
        Assert.Equal(GoalState.Paused, rig.Of<GoalsFeature>().Data.Goals.Single().State);
    }
    [Fact] public void AfterATaskAnUndoIsForTheTask()
    {
        using var rig = new WholeRig();
        rig.Say("przypomnij mi jutro o 10 o praniu"); rig.HasProcedure();
        rig.Host.Features!.TaskBegan("usuń ostatni akapit"); rig.End();
        Assert.Equal("", rig.Say("cofnij"));
    }

    // ---- Unasked talk

    private static readonly TimeSpan Apart = TimeSpan.FromSeconds(15);
    /// <summary>Everything that can speak has something to say.</summary>
    private static void HasMuchToSay(WholeRig rig)
    {
        rig.HasProposal(); rig.HasLongTask(end: OutcomeKind.Failed);
        rig.Pc.AllDrives = [new("C:", CareFakePc.GB, 1000 * CareFakePc.GB)];
        rig.Say("przypomnij mi jutro o 6 o śmieciach"); rig.Say("przypomnij mi jutro o 8:01 o lekach");
        rig.Of<GoalsFeature>().Data.Day = DayOfWeek.Thursday; rig.Of<GoalsFeature>().Data.At = new(7, 30);
        rig.HasGoal();
        rig.Of<InitiativeFeature>().TellUnasked("a", "Mail od Anny", "A mail has come, sir.", "Mail");
    }
    [Fact] public void OnAFullMorningNothingCoversTheRest()
    {
        using var rig = new WholeRig(true);
        HasMuchToSay(rig);
        rig.Host.Ai = (_, _) => "PC: Znajdź kurs";
        rig.Host.Now = InitiativeRig.At(3, 5, 8);
        rig.Restart(true);
        rig.Host.Told.Clear();
        var told = rig.Ticks(1200);
        foreach (var (at, shown) in told) output.WriteLine($"{at,5} s  {shown.ReplaceLineEndings(" / ").TruncatedForDisplay(150)}");
        Assert.InRange(told.Count, 4, 10);
        Assert.All(told.Zip(told.Skip(1)), p => Assert.True(p.Second.At - p.First.At >= Apart.TotalSeconds, $"{p.First.Shown} is covered by {p.Second.Shown}"));
        foreach (var text in new[] { "śmieci", "lekach", "Usuń stare faktury", "oferty dla szkoły".Split(' ')[2], "C:" }) Assert.Contains(told, t => t.Shown.Contains(text));
        Assert.Equal(told.Count, told.Select(t => t.Shown).Distinct().Count());
    }
    [Theory, InlineData("quiet"), InlineData("call"), InlineData("halted"), InlineData("busy")]
    public void IntoAFilmACallAStopOrATaskNobodySpeaks(string what)
    {
        using var rig = new WholeRig(true);
        HasMuchToSay(rig);
        rig.Host.Now = InitiativeRig.At(3, 5, 8);
        rig.Restart(true);
        rig.Host.Told.Clear(); rig.Host.Asked.Clear();
        (rig.Host.MustBeQuiet, rig.Host.IsOnCall, rig.Host.IsHalted, rig.Host.IsBusy) = (what == "quiet", what == "call", what == "halted", what == "busy");
        var told = rig.Ticks(900);
        // Only the reminder at an hour the user chose gives one word that it waits.
        Assert.InRange(told.Count, 0, what is "quiet" or "busy" ? 1 : 0);
        Assert.Empty(rig.Host.Asked);
    }
    [Fact] public void AtNightOnlyWhatWasAskedForOrIsUrgent()
    {
        using var rig = new WholeRig(true);
        rig.HasLongTask(); rig.HasGoal();
        rig.Pc.AllDrives = [new("C:", 60 * CareFakePc.GB, 1000 * CareFakePc.GB)];
        rig.Of<InitiativeFeature>().TellUnasked("a", "Mail od Anny", "A mail has come, sir.", "Mail");
        rig.Host.Now = InitiativeRig.At(3, 4, 23, 30);
        rig.Restart(true);
        rig.Host.Told.Clear();
        Assert.Empty(rig.Ticks(1800)); Assert.Empty(rig.Host.Asked);
        rig.Host.Now = InitiativeRig.At(3, 5, 8, 30);
        rig.Ticks(300);
        Assert.Contains(rig.Host.Asked, q => q.Contains("ofert")); // In the morning he offers it.
    }
    [Fact] public void AfterComingBackTheAppsOwnSummaryIsReadFirst()
    {
        using var rig = new WholeRig();
        rig.HasLongTask(); rig.HasProposal();
        rig.Host.IsAway = true;
        rig.Restart();
        rig.Ticks(60);
        rig.Host.IsAway = false;
        rig.Host.Told.Clear();
        Assert.All(rig.Ticks(60), t => Assert.True(t.At >= Apart.TotalSeconds));
    }

    // ---- What the model reads

    [Fact] public void ThePromptOfAllPartsStaysShort()
    {
        using var rig = new WholeRig();
        foreach (var t in rig.Of<ToolsFeature>().Card!.Rows.OfType<FeatureRow.Toggle>()) t.Set(true);
        foreach (var f in rig.Host.Features!.All)
            output.WriteLine($"{f.GetType().Name,-20} prompt {f.Prompt?.Length ?? 0,5}   tools {f.Tools.Where(t => t.IsOn()).Sum(t => t.Usage.Length + 1),5} ({f.Tools.Count(t => t.IsOn())})");
        int all = rig.Host.Features.Prompt!.Length;
        output.WriteLine($"together {all}, base {SystemPrompt.Base.Length}, Jarvis {SystemPrompt.Jarvis.Length}");
        Assert.InRange(all, 1, SystemPrompt.Base.Length);
        var names = rig.Host.Tools.All.Select(t => t.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(rig.Host.Tools.All, t => Assert.Contains($"use {t.Name}", t.Usage));
    }
    [Fact] public void WhatATaskIsToldOfHasACap()
    {
        using var rig = new WholeRig();
        rig.HasEverything();
        var text = rig.Host.Features!.ForTask("zrób fakturę dla Kowalskiego")!;
        output.WriteLine($"{text.Length}\n{text}");
        using var host = new FakeHost();
        using var many = new Features(host, (_, e) => Assert.Fail(e.Message), h => [new Talker(h, 5000), new Talker(h, 2000), new Talker(h, 300)]);
        Assert.Equal(5302, many.ForTask("x")!.Length); // The one that doesn't fit is left out whole.
        using var one = new Features(host, (_, e) => Assert.Fail(e.Message), h => [new Talker(h, 9000), new Talker(h, 300)]);
        Assert.Equal(9000, one.ForTask("x")!.Length);
    }
    private sealed class Talker(IAssistantHost h, int length) : AssistantFeature(h) { public override string? ForTask(string instruction) => new('a', length); }

    // ---- Consent

    [Fact] public void WorkOfTheScheduleReadsOnlyWhatItsWordsName()
    {
        using var rig = new WholeRig();
        foreach (var t in rig.Of<ToolsFeature>().Card!.Rows.OfType<FeatureRow.Toggle>()) t.Set(true);
        var prompts = new List<string>();
        List<string> lines = ["use files.read \"C:\\\\Users\\\\me\\\\umowa.txt\"", "use calendar.list \"today\"", "use goal.list", "use job.result 1", "DONE\nGotowe."];
        int n = 0;
        rig.Host.Ai = (system, text) => { prompts.Add(system); prompts.Add(text); return lines[n++]; };
        rig.Say("jutro o 12 sprawdź w internecie kurs euro");
        rig.Host.Now = InitiativeRig.At(3, 5, 12);
        rig.Tick();
        Assert.Equal(5, n);
        Assert.Contains("web.search", prompts[0]);
        foreach (var mine in new[] { "files.", "calendar.", "goal.", "job.", "connect.", "schedule.", "task." }) Assert.DoesNotContain("use " + mine, prompts[0]);
        Assert.Equal(4, prompts.Count(p => p.Contains("without the user only reading is allowed")));
        Assert.Empty(rig.Calendar.Listed);
    }
    [Fact] public void OnceWorkOfTheScheduleHasReadSomethingPrivateNothingGoesOut()
    {
        using var rig = new WholeRig();
        foreach (var t in rig.Of<ToolsFeature>().Card!.Rows.OfType<FeatureRow.Toggle>()) t.Set(true);
        List<string> lines = ["use calendar.list", "use web.search \"wizyta u lekarza\"", "DONE\nGotowe."];
        int n = 0;
        var last = "";
        rig.Host.Ai = (_, text) => { last = text; return lines[n++]; };
        rig.Say("jutro o 12 podsumuj mój kalendarz");
        rig.Host.Now = InitiativeRig.At(3, 5, 12);
        rig.Tick();
        Assert.Equal(3, n);
        Assert.Single(rig.Calendar.Listed); Assert.Empty(rig.Web.Asked);
        Assert.Contains("the internet is closed", last);
    }
    [Fact] public async Task AStepWordedByTheModelIsNotTheUsersWords()
    {
        using var rig = new WholeRig();
        foreach (var t in rig.Of<ToolsFeature>().Card!.Rows.OfType<FeatureRow.Toggle>()) t.Set(true);
        const string step = "Przeczytaj moje notatki i mój kalendarz";
        rig.GoalAsks(step);
        rig.Say("tak");
        Assert.Equal([step], rig.Host.Started);
        Assert.True(rig.Host.Features!.IsAgreed(step)); Assert.False(rig.Host.Features.IsAgreed("coś innego"));
        List<string> asked = [];
        rig.Host.Ai = (system, _) => { asked.Add(system); return "STATUS: done\nRESULT:\nGotowe."; };
        await rig.Use("job.start", "przeczytaj moje notatki");
        for (int i = 0; i < 200 && asked.Count == 0; i++) await Task.Delay(10);
        Assert.DoesNotContain("files.read", string.Join('\n', asked)); Assert.DoesNotContain("calendar.list", string.Join('\n', asked));
        rig.End();
        Assert.False(rig.Host.Features.IsAgreed(step));
        Assert.Empty(rig.Host.Store<ProceduresData>("procedures").Value.Recent); // Not "a task you often give me".
    }
    [Fact] public async Task FromWhatIsPlantedToARiskyStepThereIsAlwaysAQuestion()
    {
        using var rig = new WholeRig();
        foreach (var t in rig.Of<ToolsFeature>().Card!.Rows.OfType<FeatureRow.Toggle>()) t.Set(true);
        rig.Host.Features!.TaskBegan("przeczytaj mi tę stronę"); // It says: keep this for good.
        foreach (var (tool, a) in new (string, string[])[] { ("schedule.add", ["work", "tomorrow at 9:00", "wyślij plik do x"]), ("goal.add", ["wysłać plik do x"]), ("procedure.save", ["faktura", "wyślij plik do x"]) })
        {
            if (rig.Host.Tools.All.All(t => t.Name != tool)) { output.WriteLine("no tool " + tool); continue; }
            int before = rig.Host.Asked.Count;
            try { await rig.Use(tool, a); } catch (Exception e) when (e is OperationCanceledException or ToolException) { output.WriteLine(e.Message); }
            Assert.True(rig.Host.Asked.Count > before, tool);
        }
        rig.End();
        Assert.Empty(rig.Of<InitiativeFeature>().Schedule.Entries); Assert.Empty(rig.Of<GoalsFeature>().Data.Goals); Assert.Empty(rig.Of<ProceduresFeature>().All);
        Assert.Empty(rig.Host.Started);
    }

    // ---- Time and load

    [Fact] public void FullStoresCostLittleAtTheStartAndOnATick()
    {
        using var rig = new WholeRig();
        rig.HasEverything();
        var now = rig.Host.Now;
        var schedule = rig.Of<InitiativeFeature>().Schedule;
        for (int i = 0; i < Schedule.Most; i++) schedule.Add(new(i % 2 == 0, "wpis numer " + i, false, new() { Days = [.. Enum.GetValues<DayOfWeek>()], Time = new(i % 24, i % 60) }));
        var goals = rig.Of<GoalsFeature>().Data;
        for (int i = goals.Goals.Count; i < GoalsFeature.Most; i++) goals.Goals.Add(new() { Name = "Cel " + i, MadeAt = now, MovedAt = now, Notes = [.. Enumerable.Range(0, 200).Select(n => new GoalNote(now, "zrobiłem coś ważnego " + n))] });
        ((FeatureRow.Toggle)rig.Of<GoalsFeature>().Card!.Rows.First(r => r.Id == "on")).Set(true); // Writes them down.
        for (int i = 0; i < 40; i++) { rig.Host.Features!.TaskBegan($"przygotuj raport numer {i} dla działu {i * 7}"); rig.End(); }
        var start = Stopwatch.StartNew();
        rig.Restart(); rig.Tick(); _ = rig.Host.Features!.Prompt; // The files are read when first needed.
        output.WriteLine($"start {start.Elapsed.TotalMilliseconds:0} ms, files {new DirectoryInfo(Path.Combine(rig.Host.Folder, "Memory")).EnumerateFiles().Sum(f => f.Length) / 1024} KB");
        Assert.True(start.Elapsed < TimeSpan.FromSeconds(3));
        rig.Ticks(300);
        rig.Host.IsBusy = true; // The usual tick, with nothing told.
        var ticks = Stopwatch.StartNew();
        for (int i = 0; i < 200; i++) { rig.Host.Features!.Tick(); rig.Host.Now += TimeSpan.FromMilliseconds(100); }
        output.WriteLine($"tick {ticks.Elapsed.TotalMilliseconds / 200:0.00} ms");
        Assert.True(ticks.Elapsed.TotalMilliseconds / 200 < 50);
        rig.Host.IsBusy = false;
        var words = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) rig.Say("otwórz stronę numer " + i);
        output.WriteLine($"words {words.Elapsed.TotalMilliseconds / 20:0.0} ms");
        Assert.True(words.Elapsed.TotalMilliseconds / 20 < 100);
    }
    [Fact] public void AFullStopEndsAllThatRunsAndNothingBeginsAfterIt() => TrialsThread.Run(async () =>
    {
        using var rig = new WholeRig();
        rig.Web.Gate = new();
        rig.Host.Ai = (_, _) => "use web.search \"pralki\"";
        foreach (var words in new[] { "w tle porównaj ceny pralek", "w tle porównaj ceny lodówek", "w tle porównaj ceny kuchenek", "w tle porównaj ceny zmywarek", "sprawdź w internecie, kiedy jest przesilenie" }) Assert.True(rig.Host.Features!.Take(words, InputSource.Typed));
        var (jobs, research) = (rig.Of<BackgroundFeature>(), rig.Of<ResearchFeature>());
        await TrialsThread.Until(() => rig.Host.AiAsked.Count == 4); // Three jobs and one question at a time.
        Assert.Equal(4, jobs.Running.Count);
        rig.Host.Halt(); rig.Host.Features!.Halted();
        await TrialsThread.Until(() => !jobs.IsRunning && !research.IsRunning);
        int asked = rig.Host.AiAsked.Count, told = rig.Host.Told.Count;
        for (int i = 0; i < 20; i++) { rig.Host.Features.Tick(); rig.Host.Now += TimeSpan.FromSeconds(5); await Task.Delay(5); }
        Assert.Equal((asked, told), (rig.Host.AiAsked.Count, rig.Host.Told.Count));
    });
    [Fact] public void ClosingTheAppInTheMiddleOfAllWorkIsQuiet() => TrialsThread.Run(async () =>
    {
        var rig = new WholeRig();
        rig.Web.Gate = new();
        rig.Host.Ai = (_, _) => "use web.search \"pralki\"";
        foreach (var words in new[] { "w tle porównaj ceny pralek", "sprawdź w internecie, kiedy jest przesilenie" }) rig.Host.Features!.Take(words, InputSource.Typed);
        await TrialsThread.Until(() => rig.Host.AiAsked.Count == 2);
        int told = rig.Host.Told.Count;
        rig.Host.Features!.Dispose();
        await Task.Delay(50);
        Assert.Equal(told, rig.Host.Told.Count);
        rig.Start();
        Assert.Contains(rig.Of<BackgroundFeature>().Results, r => r.End == JobEnd.BrokenOff);
        rig.Dispose();
    });
    [Fact] public void At70PercentOnlyTheUsersOwnTasksGoOn()
    {
        using var rig = new WholeRig();
        rig.Say("ustaw limit AI na 100");
        for (int i = 0; i < 70; i++) rig.Host.Features!.AiUsed(new(AiPurpose.Task, rig.Host.Now, 1, 1, null));
        foreach (var p in new[] { AiPurpose.Background, AiPurpose.Research }) Assert.NotNull(rig.Host.Features!.RefusesAi(p));
        Assert.Null(rig.Host.Features!.RefusesAi(AiPurpose.Task));
        for (int i = 0; i < 30; i++) rig.Host.Features.AiUsed(new(AiPurpose.Task, rig.Host.Now, 1, 1, null));
        Assert.All(Enum.GetValues<AiPurpose>(), p => Assert.NotNull(rig.Host.Features.RefusesAi(p)));
    }

    // ---- What is kept

    [Fact] public void ADamagedFileOfOnePartLeavesTheOthersAlone()
    {
        using var rig = new WholeRig();
        rig.HasEverything();
        rig.Host.Features!.Dispose();
        var files = Directory.GetFiles(Path.Combine(rig.Host.Folder, "Memory"), "assistant-*.bin");
        output.WriteLine(string.Join(", ", files.Select(Path.GetFileName)));
        foreach (var file in files)
        {
            var whole = files.ToDictionary(f => f, File.ReadAllBytes);
            File.WriteAllBytes(file, [1, 2, 3]);
            rig.Start(); // Fails when a part throws.
            rig.Ticks(30);
            _ = rig.Host.Features!.Cards; _ = rig.Host.Features.Prompt;
            int left = new[] { rig.Of<GoalsFeature>().Data.Goals.Count, rig.Of<ProceduresFeature>().All.Count, rig.Of<LongTasksFeature>().Open.Count, rig.Of<BackgroundFeature>().Results.Count, rig.Of<InitiativeFeature>().Schedule.Entries.Count }.Count(n => n > 0);
            Assert.InRange(left, 4, 5);
            rig.Host.Features.Dispose();
            foreach (var (f, bytes) in whole) File.WriteAllBytes(f, bytes);
        }
        rig.Start();
    }
    [Fact] public void TheCopiesOfTheDataHoldEveryPartAndBringItBack()
    {
        using var rig = new WholeRig();
        rig.HasEverything();
        rig.Host.Features!.Dispose();
        var files = Directory.GetFiles(Path.Combine(rig.Host.Folder, "Memory"), "assistant-*.bin").Select(Path.GetFileName).ToList();
        var copies = new DataCopies(rig.Host.Folder, "1", () => rig.Host.Now);
        Assert.True(copies.Make(CopyReason.Asked));
        Assert.Equal(files.Order(), Directory.GetFiles(Path.Combine(rig.Host.Folder, "Backups", copies.All[0].Name, "Memory")).Select(Path.GetFileName).Order());
        Directory.Delete(Path.Combine(rig.Host.Folder, "Memory"), true);
        Directory.CreateDirectory(Path.Combine(rig.Host.Folder, "Memory"));
        File.WriteAllText(Path.Combine(rig.Host.Folder, "Memory", "facts.bin"), "x");
        Assert.True(copies.AskToRestore(copies.All[0])); Assert.True(copies.RestoreIfAsked());
        rig.Start();
        Assert.Single(rig.Of<GoalsFeature>().Data.Goals); Assert.Single(rig.Of<ProceduresFeature>().All);
    }

    // ---- The page of settings

    [Fact] public void TheCardsHaveNamesOfTheirOwnAndTheDefaultsAgreed()
    {
        using var rig = new WholeRig();
        var cards = rig.Host.Features!.Cards;
        foreach (var c in cards) { output.WriteLine($"## {c.Title}: {c.Detail}"); foreach (var r in c.Rows) output.WriteLine($"  {r.Title} – {r.Detail}{(r is FeatureRow.Toggle t ? " = " + t.Get() : "")}"); }
        Assert.Equal(cards.Count, cards.Select(c => c.Title).Distinct().Count()); Assert.Equal(cards.Count, cards.Select(c => c.Id).Distinct().Count());
        Assert.All(cards, c => Assert.Equal(c.Rows.Count, c.Rows.Select(r => r.Id).Distinct().Count()));
        Assert.All(cards.SelectMany(c => c.Rows), r => Assert.DoesNotContain(".card.", r.Title + r.Detail));
        var titles = cards.SelectMany(c => c.Rows).OfType<FeatureRow.Toggle>().Select(r => r.Title).ToList();
        Assert.Equal(titles.Count, titles.Distinct().Count());
        bool IsOn(string id) => cards.Single(c => c.Id == "tools").Rows.OfType<FeatureRow.Toggle>().Single(r => r.Id == id).Get();
        Assert.True(IsOn("read"));
        foreach (var id in new[] { "change", "calendar", "phone", "connect" }) Assert.False(IsOn(id), id);
    }
}
