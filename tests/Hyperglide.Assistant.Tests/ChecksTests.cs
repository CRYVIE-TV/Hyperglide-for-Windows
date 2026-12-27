using Hyperglide.Assistant.Checks;
using Hyperglide.Assistant.LongTasks;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

public sealed class ChecksTests : IDisposable
{
    private readonly FakeHost host = new();
    private readonly ChecksFeature checks;
    public ChecksTests() => checks = new(host);
    public void Dispose() => host.Dispose();
    private void End(OutcomeKind kind, OutcomeCause cause = OutcomeCause.None, TaskWork work = TaskWork.Screen, string? app = "excel", string? note = null) => checks.TaskChecked(new(kind, cause, note) { Work = work, AppId = app, Turns = 3 });

    [Fact] public void WhatFailsOftenComesFirstAndNoWordIsKept()
    {
        End(OutcomeKind.Done); End(OutcomeKind.Done, work: TaskWork.Answer, app: null);
        for (int i = 0; i < 3; i++) End(OutcomeKind.Failed, OutcomeCause.Model, app: "chrome", note: "tajna treść");
        End(OutcomeKind.Unsure, OutcomeCause.StepFailed, app: "chrome", note: "tajna treść");
        var again = new ChecksFeature(host);
        var worst = again.Totals(TimeSpan.FromDays(1))[0];
        Assert.Equal((TaskWork.Screen, "chrome", 3, 1, OutcomeCause.Model), (worst.Work, worst.App, worst.Failed, worst.Unsure, worst.Commonest));
        Assert.Equal((6, OutcomeKind.Unsure), (again.Last.Count, again.Last[0].Outcome));
        var file = File.ReadAllBytes(Path.Combine(host.Folder, "Memory", "assistant-checks.bin")); Array.Reverse(file);
        Assert.DoesNotContain("tajna", System.Text.RegularExpressions.Regex.Unescape(System.Text.Encoding.UTF8.GetString(file)));
        Assert.All(host.Logged, l => { Assert.Equal(LogKind.Check, l.Kind); Assert.DoesNotContain("tajna", l.Text); });
        Assert.Equal(4, host.Logged.Count);
    }
    [Fact] public void OldOnesGoAndTheUserCanRemoveAll()
    {
        End(OutcomeKind.Done); host.Now += ChecksFeature.Kept + TimeSpan.FromDays(1); Assert.Empty(checks.Last);
        for (int i = 0; i < ChecksFeature.Most + 5; i++) End(OutcomeKind.Failed, OutcomeCause.Repeating);
        Assert.Equal(ChecksFeature.Most, checks.Last.Count);
        Assert.Contains(checks.Card!.Rows, r => r is FeatureRow.Info { Id: "worst", Warns: true });
        checks.Card!.Rows.OfType<FeatureRow.Entry>().Single().Buttons[0].Press(); Assert.Empty(checks.Last);
    }
    [Fact] public void EveryReasonAndKindHasItsWords()
    {
        foreach (var cause in Enum.GetValues<OutcomeCause>()) Assert.NotEqual("checks.cause." + cause.ToString().ToLowerInvariant(), L10n.Tr("checks.cause." + cause.ToString().ToLowerInvariant()));
        foreach (var kind in Enum.GetValues<OutcomeKind>()) Assert.NotEqual("checks.kind." + kind.ToString().ToLowerInvariant(), L10n.Tr("checks.kind." + kind.ToString().ToLowerInvariant()));
        foreach (var work in Enum.GetValues<TaskWork>()) Assert.NotEqual("checks.work." + work.ToString().ToLowerInvariant(), L10n.Tr("checks.work." + work.ToString().ToLowerInvariant()));
        foreach (var why in Enum.GetValues<LongStop>()) Assert.NotEqual("longtasks.why." + why.ToString().ToLowerInvariant(), L10n.Tr("longtasks.why." + why.ToString().ToLowerInvariant()));
    }
    [Fact] public void TheVoiceSaysPlainlyAndOnlyInEnglish()
    {
        var failed = new TaskOutcome(OutcomeKind.Failed, OutcomeCause.Model, "nie ma pliku.");
        Assert.Contains("nie ma pliku", CheckWords.Shown(failed));
        Assert.Equal("I am afraid that is not done, sir. The details are on your screen.", CheckWords.Aloud(failed, _ => false));
        Assert.Equal("I am afraid that is not done, sir. The file is missing.", CheckWords.Aloud(failed with { Note = "the file is missing" }, _ => true));
        Assert.DoesNotContain("1234", CheckWords.Aloud(failed with { Note = "the password 1234 was refused" }, _ => true));
        Assert.StartsWith("I am not certain", CheckWords.Aloud(new(OutcomeKind.Unsure, OutcomeCause.StepFailed, "Click #3: covered"), _ => true));
        foreach (var o in new TaskOutcome[] { new(OutcomeKind.Unsure, OutcomeCause.Model), new(OutcomeKind.Failed, OutcomeCause.Model), new(OutcomeKind.Unsure, OutcomeCause.NotSeen) }) Assert.DoesNotContain("checks.", CheckWords.Shown(o));
    }

    [Fact] public async Task ALongTaskThatFailedOrIsUnsureStaysOpenAndKnowsWhy()
    {
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e));
        var tasks = all.Get<LongTasksFeature>();
        async Task Work(TaskOutcome outcome, bool reminded = false)
        {
            host.Now += TimeSpan.FromMinutes(1); all.TaskBegan("raport"); await host.Tools.RunAsync("task.plan", ["a", "b"], _ => Task.CompletedTask, default);
            if (reminded) Assert.Contains("2 open step(s): 1. a; 2. b", tasks.StillOpen());
            all.TaskChecked(outcome); all.TaskEnded(outcome.Kind == OutcomeKind.Done ? TaskEnd.Done : TaskEnd.Failed);
        }
        await Work(new(OutcomeKind.Failed, OutcomeCause.UsageLimit)); Assert.Equal(LongStop.AiLimit, tasks.Open[0].Why);
        await Work(new(OutcomeKind.Unsure, OutcomeCause.Model)); Assert.Equal(LongStop.Failed, tasks.Open[0].Why);
        await Work(new(OutcomeKind.Done)); Assert.Equal((3, LongStop.Left), (tasks.Open.Count, tasks.Open[0].Why));
        await Work(new(OutcomeKind.Done), reminded: true); Assert.Equal(3, tasks.Open.Count); // Asked about its open steps, it said again that all is done.
        Assert.Equal(4, all.Get<ChecksFeature>().Last.Count);
    }
}
