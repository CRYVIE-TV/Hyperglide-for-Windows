using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Improvements;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tests;

public sealed class FeatureLinksTests
{
    [Fact] public async Task TheMorningReportTellsWhatCareFound()
    {
        using var host = new FakeHost();
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e), h => [new CareFeature(h, new CareFakePc()), new InitiativeFeature(h), new Tools.ToolsFeature(h), new Goals.GoalsFeature(h)]);
        FeatureLinks.Connect(all);
        var report = all.Get<InitiativeFeature>().Report;
        report.Show(); await report.Running;
        Assert.Contains(host.Told, t => t.Aloud?.Contains("computer") == true && t.Aloud.All(char.IsAscii) && t.Shown.Contains(CareText.Summary(all.Get<CareFeature>().Latest!, L10n.Language)));
    }

    [Fact] public async Task TheMorningReportTellsOfAGoalWhoseDayHasCome()
    {
        using var host = new FakeHost();
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e), h => [new CareFeature(h, new CareFakePc()), new InitiativeFeature(h), new Tools.ToolsFeature(h), new Goals.GoalsFeature(h)]);
        FeatureLinks.Connect(all);
        Assert.True(all.Take("mój cel: przebiec maraton do jutra", InputSource.Typed));
        var report = all.Get<InitiativeFeature>().Report;
        report.Show(); await report.Running;
        Assert.Contains(host.Told, t => t.Aloud?.Contains("One of your goals needs a look today.") == true && !t.Aloud.Contains("maraton") && t.Shown.Contains("Przebiec maraton"));
    }

    [Fact] public async Task HisImprovementsReachOnlyTheListedSettingsAndSeeWhatHappens()
    {
        using var host = new FakeHost();
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e));
        FeatureLinks.Connect(all);
        var it = all.Get<ImprovementsFeature>(); var initiative = all.Get<InitiativeFeature>();
        Assert.Equal(Enum.GetValues<ImprovementSetting>(), it.Dials.Keys.Order());
        foreach (var (setting, to) in new[] { (ImprovementSetting.NotesADay, 5), (ImprovementSetting.ReportAt, 570), (ImprovementSetting.GoalLooks, 0), (ImprovementSetting.LimitWarning, 60) })
        {
            Assert.True(ImprovementSettings.May(setting, it.Dials[setting].Get(), to));
            it.Dials[setting].Set(to); Assert.Equal(to, it.Dials[setting].Get());
        }
        Assert.Equal((5, new TimeOnly(9, 30), 60, AiLimit.Usual), (initiative.Settings.NotesADay, initiative.Settings.ReportAt, initiative.Limit.WarnAt, initiative.Limit.Limit));
        initiative.Limit.Set(0); Assert.False(it.Dials[ImprovementSetting.LimitWarning].IsInUse); Assert.Equal(60, it.Dials[ImprovementSetting.LimitWarning].Get());
        initiative.Limit.Set(10); Assert.True(it.Dials[ImprovementSetting.LimitWarning].IsInUse);
        for (int i = 0; i < 6; i++) all.AiUsed(new(AiPurpose.Task, host.Now, 1, 1, null));
        host.Now += TimeSpan.FromMinutes(1); initiative.Limit.Tick();
        Assert.Equal("60 percent of today's limit for the AI is used, sir.", host.Told[^1].Aloud);

        await host.Tools.ReadAsync("improvement.list", [], default);
        await Assert.ThrowsAsync<ToolException>(() => host.Tools.ReadAsync("files.find", [], default));
        Assert.Equal((1, 0), (it.Data.Days[^1].Tools["improvement.list"].Worked, it.Data.Days[^1].Tools["improvement.list"].Failed));
        Assert.Equal(1, it.Data.Days[^1].Tools["files.find"].Failed);

        for (int i = 0; i < 10; i++) all.TaskChecked(new(i < 5 ? OutcomeKind.Done : OutcomeKind.Unsure, i < 5 ? OutcomeCause.None : OutcomeCause.NotSeen) { Work = TaskWork.Screen });
        Assert.True(all.Take("jak możesz się poprawić", InputSource.Typed)); await it.Looking;
        Assert.True(all.Take("mój cel: przebiec maraton", InputSource.Typed));
        Assert.False(all.Take("tak", InputSource.Typed)); Assert.NotNull(it.Open);
        Assert.True(all.Take("jak możesz się poprawić", InputSource.Typed));
        Assert.True(all.Take("tak", InputSource.Typed)); Assert.Null(it.Open);
        Assert.True(all.Take("mój cel: nauczyć się pływać", InputSource.Typed)); // A newer change.
        Assert.True(all.Take("cofnij", InputSource.Typed)); Assert.Single(all.Get<Goals.GoalsFeature>().Data.Goals); Assert.NotNull(it.Habits);
        Assert.Equal(it.Habits, all.Get<Trials.TrialsFeature>().Habits!()); Assert.NotNull(it.Habits);
    }

    [Theory, InlineData(MailPhase.Ready, "free today"), InlineData(MailPhase.Expired, "could not read your calendar")]
    public async Task ACalendarThatCannotBeReadIsNoFreeDay(MailPhase phase, string aloud)
    {
        using var host = new FakeHost();
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e), h => [new CareFeature(h, new CareFakePc()), new InitiativeFeature(h), new Tools.ToolsFeature(h), new Goals.GoalsFeature(h)]);
        var tools = all.Get<Tools.ToolsFeature>();
        tools.Calendar = new FakeCalendar { Phase = phase };
        tools.Card!.Rows.OfType<FeatureRow.Toggle>().Single(r => r.Id == "calendar").Set(true);
        FeatureLinks.Connect(all);
        var report = all.Get<InitiativeFeature>().Report;
        report.Show(); await report.Running;
        Assert.Contains(host.Told, t => t.Aloud?.Contains(aloud) == true);
    }

    [Fact] public async Task TheTestTasksAreDoneWithHisNotes()
    {
        var prompt = "";
        await Assert.ThrowsAsync<AiException>(() => new Trials.TrialRunner(p => { prompt = p; throw new AiException("x"); }, new()) { Habits = "# Your notes" }.RunAsync(Trials.TrialSet.All[0], default));
        Assert.EndsWith("\n\n# Your notes", prompt);
    }
}
