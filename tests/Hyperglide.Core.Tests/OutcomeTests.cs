namespace Hyperglide.Core.Tests;

/// <summary>How a task ends, and what that costs.</summary>
public sealed class OutcomeTests
{
    private static void Run(Func<AgentLoop, Task> test) => AgentLoop.Run(l =>
    {
        (l.Agent.DoneCheckTimeout, l.Agent.DoneCheckInterval) = (Ms(60), Ms(10));
        return test(l);
    });
    private static (OutcomeKind, OutcomeCause) End(AgentLoop l) => l.Agent.LastOutcome is { } o ? (o.Kind, o.Cause) : throw new InvalidOperationException("no outcome");
    private static readonly (OutcomeKind, OutcomeCause) Good = (OutcomeKind.Done, OutcomeCause.None);

    // ---- The words

    [Theory]
    [InlineData("done failed \"brak pliku\"", OutcomeKind.Failed, "brak pliku"), InlineData("Done: failed – no such file", OutcomeKind.Failed, "no such file"), InlineData("done failed", OutcomeKind.Failed, null)]
    [InlineData("done unsure \"czy wysłano\"", OutcomeKind.Unsure, "czy wysłano"), InlineData("done not sure \"x\"", OutcomeKind.Unsure, "x"), InlineData("done uncertain", OutcomeKind.Unsure, null), InlineData("done not finished", OutcomeKind.Failed, "finished")]
    [InlineData("done failed \"never closed", OutcomeKind.Failed, "never closed")]
    [InlineData("done", OutcomeKind.Done, null), InlineData("done!", OutcomeKind.Done, null), InlineData("done - opened Notepad", OutcomeKind.Done, null), InlineData("done \"failed\"", OutcomeKind.Done, null), InlineData("done not failed", OutcomeKind.Failed, "failed")]
    public void TheModelSaysWhatCameOfIt(string line, OutcomeKind kind, string? note) =>
        Assert.Equal(new Done(kind, note), Assert.IsType<ParseResult.Command>(ActionParser.Parse(line)).Action);
    [Fact] public void AToolMayHaveTwoDotsInItsName() => Assert.Equal("care.autostart.off", Assert.IsType<Use>(Assert.IsType<ParseResult.Command>(ActionParser.Parse("use care.autostart.off \"x\"")).Action).Tool);

    // ---- What it costs

    /// <summary>The replies of a model that knows the rules, and how many turns the task takes: no more than there are replies.</summary>
    [Theory]
    [InlineData("an answer", "say \"It is five, sir.\"\ndone")]
    [InlineData("pointing something out", "arrow #3 \"Tutaj\"\nsay \"Here, sir.\"\ndone")]
    [InlineData("one app", "open \"TestApp\"\nsay \"It is open, sir.\"\ndone")]
    [InlineData("one page", "open \"https://example.com\"\ndone")]
    [InlineData("scrolling", "scroll down 5\ndone")]
    [InlineData("a mail", "mail to \"me\" subject \"x\" text \"y\"\ndone")]
    [InlineData("a tool", "use files.find \"x\"", "say \"In Documents, sir.\"\ndone")]
    [InlineData("a message", "click #4\nlook", "set #5 \"Hi\"\nclick #6\nlook", "say \"Sent, sir.\"\ndone")]
    [InlineData("a setting", "open \"Settings\"\nlook", "click #2\nlook", "click #3\nlook", "done")]
    public void ATaskThatShowsItsResultTakesNoExtraTurn(string what, params string[] replies) => Run(async l =>
    {
        await l.Task(what);
        foreach (var reply in replies[..^1]) await l.Step(reply);
        await l.End(replies[^1]);
        Assert.Equal((Good, false, replies.Length), (End(l), l.Agent.LastOutcome!.LookedAgain, l.Agent.LastOutcome.Turns));
        Assert.Empty(l.UI.Outcomes);
    });

    [Theory]
    [InlineData("click #3\ndone"), InlineData("key ctrl+t\ntype \"wikipedia.org\\n\"\ndone"), InlineData("set #3 \"x\"\ndone"), InlineData("open \"TestApp\"\ntype \"x\"\ndone")]
    public void AChangeNotSeenCostsOneLookAndNeverTwo(string reply) => Run(async l =>
    {
        await l.Task();
        Assert.Contains(AgentLoop.LookFirst, await l.Step(reply));
        Assert.Contains("done failed", l.Session.Last);
        await l.End("click #5\ndone"); // Mended something after the look: that was the one turn.
        Assert.Equal((Good, true, 2), (End(l), l.Agent.LastOutcome!.LookedAgain, l.Agent.LastOutcome.Turns));
        await l.Task();
        Assert.Contains(AgentLoop.LookFirst, await l.Step(reply)); // The next task has its own.
    });
    [Fact] public void TheLookGoesOutWholeAndNotCutShort() => Run(async l =>
    {
        l.Agent.OpenWork = () => "Your plan has 1 open step(s): 2. x. Do them, or if they are done, reply with done alone.";
        await l.Task();
        var lines = (await l.Step("click #3\ndone")).Split('\n').SkipWhile(x => !x.StartsWith("results of")).ToList();
        foreach (var end in new[] { "don't repeat your say.", "that may have worked.", "reply with done alone." }) Assert.Contains(lines, x => x.EndsWith(end));
    });
    [Fact] public void AnOpenThatShowsNothingIsLookedAt() => Run(async l =>
    {
        l.Look.Title = "Same";
        await l.Task(); Assert.Contains(AgentLoop.LookFirst, await l.Step("open \"https://example.com\"\ndone"));
        await l.End();
        l.Look.Title = null;
        await l.Task(); await l.Step("open \"TestApp\"\nlook");
        await l.Step("open \"TestApp\"\ndone"); // The second thing opened is no lone one.
    });
    [Fact] public void OpenStepsOfAPlanAreAskedAboutOnce() => Run(async l =>
    {
        int asked = 0;
        l.Agent.OpenWork = () => { asked++; return "Your plan has 2 open step(s)."; };
        await l.Task(); Assert.Contains("open step(s)", await l.Step("say \"All done.\"\ndone"));
        await l.End(); Assert.Equal(1, asked); Assert.Equal(Good, End(l));
    });

    // ---- What doesn't stand

    [Fact] public void FailedAndUnsureAreToldAndEndTheTask() => Run(async l =>
    {
        await l.Task(); await l.End("click #3\ndone failed \"nie ma pliku\"");
        Assert.Equal((OutcomeKind.Failed, OutcomeCause.Model), End(l)); Assert.Equal("nie ma pliku", Assert.Single(l.UI.Outcomes).Note);
        await l.Task(); await l.Step("click #3\ndone unsure \"czy wysłano\""); // It could still look.
        await l.End("done unsure \"czy wysłano\"");
        Assert.Equal((OutcomeKind.Unsure, OutcomeCause.Model), End(l)); Assert.Equal(2, l.UI.Outcomes.Count);
    });
    [Fact] public void DoneAfterAFailedStepIsNoSuccess() => Run(async l =>
    {
        await l.Task(); l.Exec.FailNext = "#3 is covered";
        Assert.Contains("your done was not accepted", await l.Step("click #3\ndone"));
        await l.End("say \"Saved, sir.\"\ndone");
        Assert.Equal((OutcomeKind.Unsure, OutcomeCause.StepFailed), End(l)); Assert.Contains("#3 is covered", Assert.Single(l.UI.Outcomes).Note);
        await l.Task(); l.Exec.FailNext = "#3 is covered";
        await l.Step("click #3\nlook"); await l.End("say \"Saved, sir.\""); // Also without the word.
        Assert.Equal((OutcomeKind.Unsure, OutcomeCause.StepFailed), End(l));
        await l.Task(); l.Exec.FailNext = "#3 is covered";
        await l.Step("click #3\nlook"); await l.Step("click #4\nlook"); await l.End(); // Another way worked.
        Assert.Equal(Good, End(l));
    });
    [Fact] public void ALineThatNeverRanIsNotDone() => Run(async l =>
    {
        await l.Task(); Assert.Contains("your done was not accepted", await l.Step("click Save\ndone"));
        await l.End(); Assert.Equal((OutcomeKind.Unsure, OutcomeCause.StepFailed), End(l));
        await l.Task(); await l.End("ok\nsay \"Five, sir.\"\ndone"); // Chatter is no step.
        Assert.Equal(Good, End(l));
        await l.Task(); await l.Step("click #99\nclick #3\ndone"); await l.End();
        Assert.Equal((OutcomeKind.Unsure, OutcomeCause.StepFailed), End(l));
    });
    [Fact] public void AChangeWithoutEffectIsUncertain() => Run(async l =>
    {
        l.Look.Title = "Same";
        await l.Task(); await l.Step("click #3\ndone"); await l.End("click #4\ndone");
        Assert.Equal((OutcomeKind.Unsure, OutcomeCause.NoEffect), End(l)); Assert.Empty(l.UI.Outcomes); // Already said in the bar.
        Assert.Single(l.UI.Said);
    });
    [Fact] public void EveryOtherEndHasItsReason() => Run(async l =>
    {
        await l.Task(); l.Agent.Stop(); l.Session.End(MockSession.Interrupted); Assert.Equal((OutcomeKind.Stopped, OutcomeCause.User), End(l));
        l.UI.Answer = false; await l.Task(); await l.End("confirm \"Delete?\"\nclick #3\ndone"); Assert.Equal((OutcomeKind.Stopped, OutcomeCause.Declined), End(l)); l.UI.Answer = true;
        l.Settings = l.Settings with { MaxStepsPerTask = 0 };
        await l.Task(); await l.End("look"); Assert.Equal((OutcomeKind.Failed, OutcomeCause.StepLimit), End(l));
        await l.Task(); await l.End("set #3 \"x\"\ndone"); Assert.Equal((OutcomeKind.Unsure, OutcomeCause.NotSeen), End(l)); Assert.Equal(OutcomeCause.NotSeen, Assert.Single(l.UI.Outcomes).Cause);
        await l.Task(); await l.End("click #3\ndone"); Assert.Equal((OutcomeKind.Unsure, OutcomeCause.NotSeen), End(l));
        l.Settings = l.Settings with { MaxStepsPerTask = 40 };
        await l.Task(); l.Session.Reply("", MockSession.Error("You've hit your limit")); await UiThread.Until(() => !l.Agent.Phase.IsBusy); Assert.Equal((OutcomeKind.Failed, OutcomeCause.UsageLimit), End(l));
        await l.Task(); l.Session.Reply("", MockSession.Error("broken")); await UiThread.Until(() => !l.Agent.Phase.IsBusy); Assert.Equal((OutcomeKind.Failed, OutcomeCause.Error), End(l));
        await l.Task(); l.Session.IsRunning = false; l.Session.TerminationHandler!(null); Assert.Equal((OutcomeKind.Failed, OutcomeCause.Connection), End(l));
        Assert.NotNull(l.Agent.TakeOutcome()); Assert.Null(l.Agent.TakeOutcome());
    });
    [Fact] public void TheEndIsKnownBeforeThePhaseTellsOfIt() => Run(async l =>
    {
        TaskOutcome? seen = null;
        l.Agent.OnPhaseChange = p => { if (!p.IsBusy) seen = l.Agent.TakeOutcome(); };
        await l.Task(); await l.End("click #3\ndone failed \"x\"");
        Assert.Equal((OutcomeKind.Failed, TaskWork.Screen), (seen!.Kind, seen.Work));
        await l.Task(); l.Agent.Stop(); Assert.Equal(OutcomeKind.Stopped, seen.Kind);
        l.Agent.Stop(); Assert.Null(l.Agent.LastOutcome); // Nothing ran.
    });
    [Fact] public void WhatANewInstructionAskedForIsSeenToo() => Run(async l =>
    {
        await l.Task(); await l.Step("click #3\ndone");
        l.Agent.Submit("and that too", InputSource.Typed); l.Session.End(MockSession.Interrupted);
        await UiThread.Until(() => l.Session.Last.Contains("and that too"));
        Assert.Contains(AgentLoop.LookFirst, await l.Step("click #4\ndone"));
        await l.End(); Assert.Equal(4, l.Agent.LastOutcome!.Turns);
    });
    [Fact] public void AnOldFailureDoesNotSpoilWhatHasNothingToDoWithIt() => Run(async l =>
    {
        await l.Task(); l.Exec.FailNext = "#3 is covered"; await l.Step("click #3\nlook");
        l.Agent.Submit("never mind, what time is it?", InputSource.Typed); l.Session.End(MockSession.Interrupted);
        await UiThread.Until(() => l.Session.Last.Contains("never mind"));
        await l.End("say \"Five, sir.\"\ndone"); Assert.Equal(Good, End(l));
        await l.Task(); l.Exec.FailNext = "#3 is covered"; await l.Step("click #3\nlook"); // The user does it by hand.
        int sent = l.Sent; l.Agent.UserTookOver(); l.Session.End(MockSession.Interrupted); l.Agent.UserResumed(); await l.UntilSent(sent + 1);
        await l.End(); Assert.Equal(Good, End(l));
        await l.Task(); l.Exec.FailNext = "nothing to scroll"; await l.Step("scroll down 3\nlook"); await l.End("say \"Five, sir.\"\ndone"); Assert.Equal(Good, End(l));
    });
    [Theory, InlineData("pc.disk", true), InlineData("files.trash", false)] public void AToolThatOnlyReadsMayFailAndTheAnswerStands(string tool, bool stands) => Run(async l =>
    {
        l.Agent.OnlyReads = t => t == "pc.disk";
        await l.Task("ile mam miejsca?"); l.Session.Begin($"use {tool}\n");
        l.Agent.ExecutorDidFail(new Use(tool, []), "no answer"); int sent = l.Sent; l.Session.End(); await l.UntilSent(sent + 1);
        await l.End("say \"I could not find out, sir.\"\ndone");
        Assert.Equal(stands ? Good : (OutcomeKind.Unsure, OutcomeCause.StepFailed), End(l));
    });
    [Fact] public void ThePromptTeachesTheThreeEndings()
    {
        foreach (var part in new[] { "`done failed \"what is missing\"`", "`done unsure \"what you could not check\"`", "After your last change `look`" }) Assert.Contains(part, SystemPrompt.Base);
        Assert.DoesNotContain("wikipedia.org\\n\"\ndone", SystemPrompt.Base);
    }
}
