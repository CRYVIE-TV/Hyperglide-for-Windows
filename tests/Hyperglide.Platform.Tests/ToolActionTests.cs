using Hyperglide.Core;
namespace Hyperglide.Platform.Tests;

public sealed class ToolActionTests
{
    private sealed class FakeTools : IToolRunner
    {
        public readonly List<string> Done = [];
        public string? Question, Problem;
        public async Task<string> RunAsync(string tool, IReadOnlyList<string> arguments, Func<string, Task> ask, CancellationToken cancel)
        {
            if (Problem is { } p) throw new ToolException(p);
            if (Question is { } q) await ask(q);
            Done.Add(tool);
            return "found " + string.Join('|', arguments);
        }
    }
    private static (Rig, FakeTools) Make() { var (r, t) = (new Rig(), new FakeTools()); r.Executor.Tools = t; return (r, t); }
    private static AgentAction.Use Use(string tool, params string[] a) => new(tool, a.ToValueList());

    [Fact] public async Task WhatAToolFoundGoesOutOnceAndIsNoFeedback()
    {
        var (r, _) = Make();
        await r.Run(Use("files.find", "x"));
        Assert.Equal("files.find:\nfound x", r.Executor.TakeToolAnswers()); Assert.Null(r.Executor.TakeToolAnswers());
        Assert.Empty(r.Delegate.Prompts); Assert.DoesNotContain(r.Executor.TakeFeedback(), f => f.Contains("found"));
    }
    [Fact] public async Task ANoToItsQuestionDoesNothingAndDropsTheRest()
    {
        var (r, t) = Make();
        t.Question = "Delete x?"; r.Delegate.OnPrompt = _ => false;
        await r.Run(Use("files.delete", "x"), new AgentAction.Say("Deleted"));
        Assert.Equal(["Delete x?"], r.Delegate.Prompts); Assert.Empty(t.Done); Assert.Empty(r.Delegate.Said); Assert.Null(r.Executor.TakeToolAnswers());
    }
    [Fact] public async Task AProblemIsToldAndTheQuestionOfTheModelIsNoAnswerToTheToolsOwn()
    {
        var (r, t) = Make();
        t.Question = "Real question?";
        await r.Run(new AgentAction.Confirm("Harmless?"), Use("a.b"));
        Assert.Equal(["Harmless?", "Real question?"], r.Delegate.Prompts);
        t.Problem = "no such file";
        await r.Run(Use("a.b"), new AgentAction.Say("Done"));
        Assert.Equal(["no such file"], r.Delegate.Failures); Assert.Empty(r.Delegate.Said);
    }
}
