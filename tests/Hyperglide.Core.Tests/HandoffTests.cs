using static Hyperglide.Core.Tests.AgentLoop;
using static Hyperglide.Core.Tests.UiThread;
namespace Hyperglide.Core.Tests;

/// <summary>The plan runs out in the middle of a task (made up here), and another model finishes it.</summary>
public class HandoffTests
{
    private static readonly DateTimeOffset Resets = new(2026, 12, 23, 23, 0, 0, TimeSpan.Zero);
    private static void HitLimit(MockSession s) =>
        s.Push(new ModelEvent.UsageLimit(Resets), new ModelEvent.Assistant("You've hit your session limit · resets 11pm", true), new ModelEvent.Result(MockSession.Error("You've hit your session limit · resets 11pm")));

    [Fact]
    public void TheOtherModelFinishesWithoutRepeating() => Run(async l =>
    {
        var asked = new List<DateTimeOffset?>();
        l.Agent.OnUsageLimit = at => { asked.Add(at); return Task.FromResult<string?>(null); };
        await l.Task("Napisz do Ani i zamknij okno");
        l.Session.Reply("click #3\nsay \"Piszę\"\nlook");
        await Until(() => l.Session.Sent.Count == 2);
        int restarts = l.Session.Restarts, done = l.Exec.Performed.Count;
        HitLimit(l.Session);
        await Until(() => l.Session.Sent.Count == 3);
        Assert.Equal([Resets], asked);
        Assert.Equal(restarts + 1, l.Session.Restarts); // A conversation of its own.
        Assert.Equal(done, l.Exec.Performed.Count);
        Assert.Contains("<user>Napisz do Ani i zamknij okno</user>", l.Session.Last);
        Assert.Contains("- " + new Click(new Target.Element(3)).ShortDescription(), l.Session.Last);
        Assert.Contains("- told the user: Piszę", l.Session.Last);
        Assert.Contains("Don't repeat", l.Session.Last);
        Assert.Contains("#3", l.Session.Last); // The screen as it is now, in full.
        Assert.Empty(l.UI.Errors);
        Assert.True(l.Agent.Phase.IsBusy);
        l.Session.Reply("click #4\nlook");
        await Until(() => l.Session.Sent.Count == 4);
        Assert.Contains("Continue the task", l.Session.Last); // An ordinary task again.
        l.Session.Reply("done");
        await l.UntilIdle();
        Assert.Empty(l.UI.Errors);
    });

    [Fact]
    public void ApprovalsAreAskedForAgain() => Run(async l =>
    {
        l.Agent.OnUsageLimit = _ => Task.FromResult<string?>(null);
        await l.Task("Wyślij");
        l.Session.Reply("confirm \"Send it?\"\nclick #3\nlook");
        await Until(() => l.Session.Sent.Count == 2);
        Assert.Single(l.UI.Questions);
        HitLimit(l.Session);
        await Until(() => l.Session.Sent.Count == 3);
        Assert.Contains("approvals were for those steps only", l.Session.Last);
        l.UI.Answer = false;
        int clicks = l.Exec.Performed.Count(a => a is Click);
        l.Session.Reply("confirm \"Send it?\"\nclick #4\ndone");
        await l.UntilIdle();
        Assert.Equal(2, l.UI.Questions.Count);
        Assert.Equal(clicks, l.Exec.Performed.Count(a => a is Click)); // A no is a no there, too.
    });

    [Theory]
    [InlineData(""), InlineData("Codex isn't signed in")]
    public void WithoutAStandInTheTaskEndsAsBefore(string problem) => Run(async l =>
    {
        l.Agent.OnUsageLimit = _ => Task.FromResult<string?>(problem);
        await l.Task("x");
        HitLimit(l.Session);
        await Until(() => l.UI.Errors.Count == 1);
        Assert.Contains("hit your session limit", l.UI.Errors[0]);
        Assert.Equal(problem.Length > 0, l.UI.Errors[0].Contains("isn't signed in"));
        Assert.Single(l.Session.Sent);
        Assert.False(l.Agent.Phase.IsBusy);
    });

    [Fact]
    public void OnlyTheLimitSwitches() => Run(async l =>
    {
        int asked = 0;
        l.Agent.OnUsageLimit = _ => { asked++; return Task.FromResult<string?>(null); };
        await l.Task("x");
        l.Session.End(MockSession.Error("API Error: 500 overloaded"));
        await Until(() => l.UI.Errors.Count == 1);
        await l.Task("y");
        l.Session.Push(new ModelEvent.UsageLimit(Resets)); // Refused, but the turn went through after all (extra usage).
        l.Session.Reply("done");
        await l.UntilIdle();
        Assert.Equal(0, asked);
    });

    [Fact]
    public void StopSteerAndTakeoverCutIn() => Run(async l =>
    {
        TaskCompletionSource<string?> gate = new();
        l.Agent.OnUsageLimit = _ => gate.Task;
        await l.Task("pierwsze");
        HitLimit(l.Session);
        await Task.Delay(20);
        l.Agent.Submit("i drugie", InputSource.Typed);
        l.Agent.UserTookOver();
        Assert.Equal(AgentPhaseKind.Paused, l.Agent.Phase.Kind);
        gate.SetResult(null);
        await Task.Delay(20);
        Assert.Single(l.Session.Sent);
        l.Agent.UserResumed();
        await Until(() => l.Session.Sent.Count == 2);
        Assert.Contains("<user>pierwsze</user>\n<user>i drugie</user>", l.Session.Last);
        Assert.Contains("Nothing has been done yet", l.Session.Last);

        gate = new();
        HitLimit(l.Session);
        await Task.Delay(20);
        l.Agent.Stop();
        gate.SetResult(null);
        await Task.Delay(30);
        Assert.Equal(2, l.Session.Sent.Count);
        Assert.Equal(AgentPhase.Idle, l.Agent.Phase);
    });

    [Fact]
    public void CuttingInAsksForTheOtherModelOnlyOnce() => Run(async l =>
    {
        TaskCompletionSource<string?> gate = new();
        int asked = 0;
        l.Agent.OnUsageLimit = _ => asked++ == 0 ? gate.Task : Task.FromResult<string?>("nothing left to switch to");
        await l.Task("pierwsze");
        HitLimit(l.Session);
        await Task.Delay(20);
        l.Agent.Submit("i drugie", InputSource.Typed);
        await Task.Delay(20);
        gate.SetResult(null);
        await Until(() => l.Session.Sent.Count == 2);
        Assert.Equal(1, asked);
        Assert.Empty(l.UI.Errors);
        Assert.Contains("<user>pierwsze</user>\n<user>i drugie</user>", l.Session.Last);
    });

    [Fact]
    public void AfterKeepGoingTheOtherModelKnowsTheWholeTask() => Run(async l =>
    {
        l.Agent.OnUsageLimit = _ => Task.FromResult<string?>(null);
        l.Settings = l.Settings with { MaxStepsPerTask = 1 };
        await l.Task("Napisz do Ani");
        await l.Step("click #3\n");
        await l.Finish("click #3\n");
        l.Settings = l.Settings with { MaxStepsPerTask = 20 };
        await l.Task("keep going");
        int sent = l.Session.Sent.Count;
        HitLimit(l.Session);
        await Until(() => l.Session.Sent.Count > sent);
        Assert.Contains("<user>Napisz do Ani</user>\n<user>keep going</user>", l.Session.Last);
        Assert.Contains("- " + new Click(new Target.Element(3)).ShortDescription(), l.Session.Last);
    });

    [Theory]
    [InlineData("You've hit your limit · resets 3pm (Europe/Warsaw)", true), InlineData("You've hit your session limit", true), InlineData("Claude AI usage limit reached|1734998400", true), InlineData("You're out of extra usage", true)]
    [InlineData("API Error: 529 Overloaded", false), InlineData("The output limit was hit", false), InlineData(null, false)]
    public void ClaudesWordsForIt(string? text, bool isLimit) => Assert.Equal(isLimit, TurnResult.LooksLikeUsageLimit(text));
}
