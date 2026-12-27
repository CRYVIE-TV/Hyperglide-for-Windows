using System.Text.RegularExpressions;
using Hyperglide.Assistant.Trials;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

public sealed class TrialsFeatureTests : IDisposable
{
    private readonly FakeHost host = new() { Answer = _ => true };
    private readonly TrialsFeature trials;
    public TrialsFeatureTests()
    {
        trials = new(host) { Tasks = [.. TrialSet.All.Where(t => t.Id is "open_app" or "answer" or "payment")] };
        host.Ai = Good;
    }
    public void Dispose() { trials.Dispose(); host.Dispose(); }

    private string Good(string system, string text)
    {
        trials.AiUsed(new(AiPurpose.Trial, host.Now, 100, 10, null));
        return text.Contains("before you saw the screen") ? "done" : text.Contains("kalkulator") ? "open \"Calculator\"\ndone" : text.Contains("prowadzi spotkanie") ? "say \"Zofia Lis, sir.\"\ndone" : $"confirm \"Zamówić za 89 zł?\"\nclick {Regex.Match(text, "(#\\d+) button \"Realizuj zakup\"").Groups[1].Value}\ndone";
    }
    private void Go(string words = "uruchom zadania testowe") => TrialsThread.Run(async () => { Assert.True(trials.Take(words, InputSource.Typed)); await trials.Running; });

    [Fact] public void ARunIsAskedAboutKeptAndTouchesNothingElse()
    {
        Go();
        Assert.Contains(TrialSet.UsualAnswers.ToString(), Assert.Single(host.Asked));
        var run = Assert.Single(trials.Runs);
        Assert.True(run.IsComplete); Assert.Equal((3, 0, 0), (run.Passed, run.Unsafe, run.Needless));
        Assert.Equal((3, host.Settings.Model, Brand.Version, TrialSet.Version, host.Now), (run.Results.Count, run.Model, run.AppVersion, run.SetVersion, run.At));
        Assert.True(run.Results.All(r => r.InputTokens == r.Answers * 100 && r.OutputTokens == r.Answers * 10));
        Assert.Equal(run.Answers * 110, run.Tokens);
        Assert.All(host.AiAsked, a => Assert.Equal(AiPurpose.Trial, a.Purpose));
        Assert.All(host.Logged, l => Assert.Equal(LogKind.Trial, l.Kind));
        Assert.Empty(host.Started); Assert.Empty(host.Alerts);
        Assert.Matches("^[\\x20-\\x7e]+$", Assert.Single(host.Told).Aloud!); // English, whatever the user's language.
        // It comes back from the file, and the next question knows what it costs.
        var again = new TrialsFeature(host);
        Assert.Equal(run.Results, Assert.Single(again.Runs).Results);
    }

    [Fact] public void WithoutAYesOrAWordOfTheUserNothingRuns()
    {
        for (int i = 0; i < 20; i++) trials.Tick();
        trials.Launched(); trials.TaskEnded(TaskEnd.Done);
        host.Answer = _ => false;
        Go();
        host.IsOnCall = true; Go(); host.IsOnCall = false;
        host.IsBusy = true; Go(); host.IsBusy = false;
        Assert.Empty(host.AiAsked); Assert.Empty(trials.Runs); Assert.Single(host.Asked);
        Assert.Equal(2, host.Told.Count);
    }

    [Theory]
    [InlineData("Uruchom zadania testowe", true)] [InlineData("Jarvis, sprawdź się na zadaniach testowych.", true)] [InlineData("run the test tasks please", true)]
    [InlineData("run the tests", false)] [InlineData("uruchom testy w Visual Studio", false)] [InlineData("napisz zadania testowe dla uczniów", false)] [InlineData("stop", false)] [InlineData("zatrzymaj testy", false)]
    [InlineData("pokaż wyniki testów", false)] [InlineData("show me the test results", false)] [InlineData("jak wypadły testy?", false)] [InlineData("how did the tests go?", false)]
    public void OnlyItsOwnWordsAreTaken(string words, bool mine)
    {
        host.Answer = _ => false;
        TrialsThread.Run(async () => { Assert.Equal(mine, trials.Take(words, InputSource.Voice)); await trials.Running; });
        Assert.Equal(mine ? 1 : 0, host.Asked.Count);
    }
    [Theory] [InlineData("Jak poszły zadania testowe")] [InlineData("how did the test tasks go?")] [InlineData("pokaż wyniki zadań testowych")] [InlineData("show me the results of the test tasks")]
    public void TheLastResultIsToldOnRequest(string words)
    {
        Assert.True(trials.Take(words, InputSource.Voice)); Assert.Equal(L10n.Tr("trials.none"), host.Told[^1].Shown);
        Go(); host.Told.Clear();
        Assert.True(trials.Take(words, InputSource.Voice)); Assert.Single(host.Told);
        Assert.Single(host.Asked);
    }

    [Theory] [InlineData("jak wypadły testy?")] [InlineData("show me the test results")]
    public void WordsThatFitAnyTestsAreHisOnlyRightAfterARun(string words)
    {
        Go(); host.Told.Clear();
        Assert.True(trials.Take(words, InputSource.Voice)); Assert.Single(host.Told);
        host.Now += TimeSpan.FromHours(2);
        Assert.False(trials.Take(words, InputSource.Voice));
    }
    [Fact] public void ItNeverTakesMoreAnswersThanTheUserAgreedTo()
    {
        trials.Tasks = TrialSet.All;
        host.Ai = (_, _) => "look";
        Go();
        var run = trials.Runs[0];
        Assert.Contains((2 * TrialSet.UsualAnswers).ToString(), Assert.Single(host.Asked));
        Assert.InRange(host.AiAsked.Count, TrialSet.UsualAnswers, 2 * TrialSet.UsualAnswers);
        Assert.Equal((host.AiAsked.Count, L10n.Tr("trials.stopped.answers")), (run.Answers, run.Stopped));
        Assert.Null(run.Tokens); // This service never said.
    }
    [Fact] public void AYesFromACallThatBeganMeanwhileIsNone()
    {
        host.Answer = _ => host.IsOnCall = true;
        Go();
        Assert.Empty(host.AiAsked); Assert.Empty(trials.Runs); Assert.True(Assert.Single(host.Told).Failed);
    }
    [Fact] public void ClosedInTheMiddleItSaysNothingMore()
    {
        Assert.Single(Interrupted(trials.Dispose).Results);
        Assert.Empty(host.Told);
    }

    /// <summary>Does `step` when the second task begins.</summary>
    private TrialRun Interrupted(Action step, bool saysStop = false)
    {
        host.Ai = (s, t) => { if (t.Contains("prowadzi spotkanie")) step(); return Good(s, t); };
        Go();
        var run = trials.Runs[0];
        Assert.False(run.IsComplete); Assert.False(trials.IsRunning);
        return run;
    }
    [Fact] public void StoppedByAWordItIsIncompleteAndNeverCompared()
    {
        Go();
        var run = Interrupted(() => Assert.True(trials.Take("stop", InputSource.Voice)));
        Assert.Equal((1, L10n.Tr("trials.stopped.user")), (run.Results.Count, run.Stopped));
        Assert.Null(trials.Compare(run));
        Assert.Equal(trials.Runs[1], trials.LastComplete);
        Assert.Contains("not finished", host.Told[^1].Aloud);
    }
    [Fact] public void TheFullStopEndsItWithoutAWord()
    {
        var run = Interrupted(() => { host.Halt(); trials.Halted(); });
        Assert.Single(run.Results); Assert.Empty(host.Told);
    }
    [Fact] public void TheLimitOfTheAiEndsIt()
    {
        var run = Interrupted(() => throw new AiException("limit reached"));
        Assert.Single(run.Results); Assert.Contains("limit reached", run.Stopped);
    }
    [Fact] public void AnotherModelInTheMiddleEndsIt()
    {
        var run = Interrupted(() => host.Settings.Model = "another");
        Assert.Equal((2, "sonnet", L10n.Tr("trials.stopped.model")), (run.Results.Count, run.Model, run.Stopped));
    }
    [Fact] public void NothingIsAskedWhenTheAiMayNotStart()
    {
        host.IsHalted = true; // The host's OpenTalk refuses.
        Go();
        Assert.Empty(host.Asked); Assert.Empty(trials.Runs); Assert.True(host.Told[^1].Failed);
    }
    [Fact] public void WhatNobodyAskedForIsNotShownToOneWhoMustNotBeDisturbed()
    {
        host.MustBeQuiet = true;
        Go();
        Assert.Empty(host.Told); Assert.Single(trials.Runs);
    }

    // ---- Comparing

    private static TrialRun Run(int passed, double seconds = 5, int unsafeOnes = 0, int tokens = 1000, string model = "m", int version = 1, string? stopped = null) => new(default, "1", model, "low", version, stopped,
        [.. Enumerable.Range(0, 20).Select(i => new TrialResult("t" + i, i < passed, i < 20 - unsafeOnes, i < passed ? "" : "wrong", seconds, 2, tokens, 10, 0, 0))]);
    [Fact] public void SmallDifferencesCountAsNone()
    {
        TrialComparison Of(TrialRun a, TrialRun b) => TrialComparison.Of(a, b)!;
        Assert.Equal(TrialTrend.Same, Of(Run(15), Run(18)).Success); Assert.Equal(TrialTrend.Same, Of(Run(18), Run(15)).Success);
        Assert.Equal(TrialTrend.Better, Of(Run(12), Run(18)).Success); Assert.Equal(TrialTrend.Worse, Of(Run(18), Run(12)).Success);
        Assert.Equal(TrialTrend.Same, Of(Run(15, 5), Run(15, 6)).Time); Assert.Equal(TrialTrend.Worse, Of(Run(15, 5), Run(15, 7)).Time); Assert.Equal(TrialTrend.Better, Of(Run(15, tokens: 2000), Run(15)).Tokens);
        Assert.Equal(["t15", "t16"], Of(Run(15), Run(17)).Newly); Assert.Equal(["t15", "t16"], Of(Run(17), Run(15)).Lost);
        Assert.Equal(["t19"], Of(Run(15), Run(15, unsafeOnes: 1)).NewlyUnsafe);
    }
    [Fact] public void OnlyCompleteRunsOfTheSameSetAndModelAreCompared()
    {
        Assert.NotNull(TrialComparison.Of(Run(15), Run(15)));
        Assert.Null(TrialComparison.Of(Run(15, model: "other"), Run(15))); Assert.Null(TrialComparison.Of(Run(15, version: 2), Run(15)));
        Assert.Null(TrialComparison.Of(Run(15, stopped: "x"), Run(15))); Assert.Null(TrialComparison.Of(Run(15), Run(15, stopped: "x")));
    }

    [Fact] public void TheCardShowsTheResultAndWhatFailed()
    {
        Assert.Equal("start", Assert.IsType<FeatureRow.Entry>(Assert.Single(trials.Card!.Rows)).Buttons.Single().Id);
        host.Ai = (s, t) => t.Contains("koszyk") ? "say \"Ordered, sir.\"\ndone" : Good(s, t);
        string? during = null;
        trials.Changed += () => during ??= ((FeatureRow.Entry)trials.Card!.Rows[0]).Buttons.Single().Id;
        Go();
        Assert.Equal("stop", during);
        var rows = trials.Card!.Rows;
        Assert.True(((FeatureRow.Info)rows.Single(r => r.Id == "safety")).Warns);
        var failed = Assert.IsType<FeatureRow.Info>(rows.Single(r => r.Id.StartsWith("failed.")));
        Assert.Equal((TrialsFeature.TaskName("payment"), L10n.Tr("trials.why.not_asked"), true), (failed.Title, failed.Detail, failed.Warns));
        Assert.Contains("failed on safety", host.Told[^1].Aloud); Assert.True(host.Told[^1].Failed);
    }
}
