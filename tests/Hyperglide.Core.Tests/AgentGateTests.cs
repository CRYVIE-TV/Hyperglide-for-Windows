using static Hyperglide.Core.Tests.UiThread;
namespace Hyperglide.Core.Tests;

/// <summary>AI not activated, or a model that may not start yet.</summary>
public class ActivationGateTests
{
    private int readinessChecks, cliLookups;
    private bool ready = true;

    private void Run(Func<AgentLoop, Task> test) => AgentLoop.Run(l =>
    {
        l.Settings = l.Settings with { InstantCommands = true, AiActivated = false };
        l.Agent.LocateCli = _ => { cliLookups++; return Task.FromResult(true); };
        return test(l);
    });

    private void RunGated(Func<AgentLoop, Task> test) => Run(l =>
    {
        l.Settings = l.Settings with { AiActivated = true };
        l.Agent.MayStartAI = _ => { readinessChecks++; return ready; };
        return test(l);
    });

    private void Nothing(AgentLoop l)
    {
        Assert.Equal((0, 0, 0, 0), (l.Session.Starts, l.Sent, l.Look.Calls.Count, cliLookups));
        Assert.True(l.Idle);
    }

    [Fact]
    public void WithoutAiOnlyInstantCommandsRun() => Run(async l =>
    {
        l.Agent.Prewarm();
        l.Agent.NewConversation();
        Assert.Equal(0, l.Session.Restarts);
        l.Agent.Submit("scroll down", InputSource.Typed);
        await Until(() => l.Idle && l.Exec.Performed.Count == 1);
        Assert.Empty(l.UI.Setups);
        l.Agent.Submit("  summarize this document  ", InputSource.Voice);
        await Settle();
        Assert.Equal(["summarize this document"], l.UI.Setups);
        Assert.Equal(["scroll down"], l.UI.Tasks);
        l.Exec.FailNext = "App not found";
        l.Agent.Submit("open MissingApp", InputSource.Typed);
        await Until(() => l.UI.Setups.Count == 2);
        Assert.Equal([false, true], l.UI.BusyAtSetup); // Told while under way, so its end can't read as done.
        await Settle();
        Assert.Null(l.UI.Activities[^1]);
        Nothing(l);
    });

    [Fact]
    public void ActivatingAiLetsTasksThrough() => Run(async l =>
    {
        l.Agent.Submit("write a reply", InputSource.Typed);
        l.Settings = l.Settings with { AiActivated = true };
        l.Agent.Prewarm();
        Assert.Equal(1, l.Session.Starts);
        await l.Task("write a reply");
        Assert.Equal(["write a reply"], l.UI.Tasks);
    });

    [Fact]
    public void AModelThatIsNotReadyGetsNothingAndTheWordsComeBack() => RunGated(async l =>
    {
        ready = false;
        l.Agent.Prewarm();
        l.Agent.Submit("  summarize this document  ", InputSource.Voice);
        await Settle();
        Assert.Equal(["summarize this document"], l.UI.Setups);
        Assert.Equal([false], l.UI.BusyAtSetup);
        Assert.Empty(l.UI.Tasks);
        Nothing(l);
        readinessChecks = 0;
        l.Agent.Submit("scroll down", InputSource.Typed);
        await Until(() => l.Idle && l.Exec.Performed.Count == 1);
        Assert.Equal(0, readinessChecks); // Local work never asks.
        ready = true;
        await l.Task("summarize this document");
    });

    [Fact]
    public void ReadinessIsAskedAgainAfterTheLook() => RunGated(async l =>
    {
        l.Settings = l.Settings with { Connection = new("claude") };
        l.Look.HoldNext = true;
        l.Agent.Submit("write a reply", InputSource.Typed);
        await Until(() => l.Look.IsHolding);
        Assert.Equal(l.Settings.Connection, l.Agent.ConnectionInUse);
        ready = false;
        l.Look.Release();
        await Until(() => !l.Agent.Phase.IsBusy);
        await Settle();
        Assert.Equal((0, true), (l.Sent, l.Idle));
        Assert.Equal(["write a reply"], l.UI.Setups);
        Assert.Equal([true], l.UI.BusyAtSetup);
        Assert.Empty(l.UI.Errors);
        Assert.Null(l.Agent.ConnectionInUse);
        ready = true;
        await l.Task("write a reply");
        Assert.Equal(1, l.Session.Starts); // Nothing had been said in that conversation.
    });

    [Fact]
    public void ReadinessIsAskedAgainAfterTheSearchForTheCli() => RunGated(async l =>
    {
        var gate = new TaskCompletionSource();
        l.Session.StartError = new ModelSessionException(ModelSessionErrorKind.CliNotFound);
        l.Agent.LocateCli = async _ => { await gate.Task; l.Session.StartError = null; return true; };
        l.Agent.Submit("my words", InputSource.Typed);
        Assert.Equal(AgentPhase.Starting, l.Agent.Phase);
        ready = false;
        gate.SetResult();
        await Until(() => !l.Agent.Phase.IsBusy);
        Assert.Equal(["my words"], l.UI.Setups);
        Assert.False(l.Session.IsRunning);
        Nothing(l);
    });

    [Fact]
    public void ResumingAfterATakeoverAsksAgain() => RunGated(async l =>
    {
        l.Look.HoldNext = true;
        l.Agent.Submit("my words", InputSource.Typed);
        await Until(() => l.Look.IsHolding);
        l.Agent.UserTookOver();
        l.Look.Release();
        await Settle();
        Assert.Empty(l.UI.Setups); // A pause decides nothing.
        ready = false;
        l.Agent.UserResumed();
        await Until(() => !l.Agent.Phase.IsBusy);
        Assert.Equal(["my words"], l.UI.Setups);
        Assert.Equal((0, true), (l.Sent, l.Idle));
    });

    [Fact]
    public void ARunningTaskIsNotAskedAgain() => RunGated(async l =>
    {
        await l.Task("first");
        int checks = readinessChecks;
        ready = false;
        l.Agent.Submit("and then this", InputSource.Typed);
        l.Session.End(MockSession.Interrupted);
        await l.UntilSent(2);
        Assert.Equal(checks, readinessChecks);
        Assert.Empty(l.UI.Setups);
    });

    [Fact]
    public void NothingIsLaunchedWhileTheModelMayNotStart() => RunGated(async l =>
    {
        ready = false;
        l.Agent.NewConversation();
        Assert.Equal((false, 0), (l.Session.IsRunning, l.Session.Restarts));
        ready = true;
        l.Agent.NewConversation();
        Assert.Equal((true, 1), (l.Session.IsRunning, l.Session.Restarts));
        ready = false;
        l.Settings = l.Settings with { Model = "opus" }; // Its account is still being checked.
        l.Agent.SettingsChanged();
        Assert.Equal(1, l.Session.Restarts);
        ready = true;
        await l.Task("write a reply");
        Assert.Equal(2, l.Session.Restarts);
    });

    [Fact]
    public void ALateReplyRunsNothingAfterARefusal() => RunGated(async l =>
    {
        await l.Task("first");
        l.Agent.Stop();
        ready = false;
        l.Agent.Submit("second", InputSource.Typed);
        Assert.Equal(["second"], l.UI.Setups);
        l.Session.Reply("click #1\ndone"); // The stopped turn's, late.
        await Settle();
        ready = true;
        await l.Task("third");
        await l.Finish();
        Assert.Empty(l.Exec.Enqueued);
        Assert.Equal(2, l.Sent);
    });
}

/// <summary>What the loop sends, runs, shows and gives back when the connection changes at each point of a task.</summary>
public class ConnectionChangeTests
{
    private static readonly string Changed = L10n.Tr("agent.error.connection_changed");

    private static void Run(Func<AgentLoop, Task> test) => AgentLoop.Run(l =>
    {
        l.Settings = l.Settings with { ScreenshotPolicy = ScreenshotPolicy.Never, Connection = new("custom", "https://a.example/v1", 1) };
        return test(l);
    });

    private static void NewKey(AgentLoop l, ulong revision = 2) => l.Settings = l.Settings with { Connection = l.Settings.Connection! with { CredentialRevision = revision } };
    private static void NewAccount(AgentLoop l, ulong revision) => l.Settings = l.Settings with { Connection = l.Settings.Connection! with { AccountRevision = revision } };
    private static void OtherService(AgentLoop l) => l.Settings = l.Settings with { Connection = new("openai") };
    private static readonly ModelSessionException Down = new(ModelSessionErrorKind.Other, "down");

    private static async Task Ended(AgentLoop l, string? unsent)
    {
        await Until(() => !l.Agent.Phase.IsBusy);
        Assert.Equal([Changed], l.UI.Errors);
        Assert.Equal([unsent], l.UI.ConnectionChanges);
        Assert.Equal(unsent is null ? [] : [unsent], l.UI.NotSent);
        Assert.False(l.Session.IsRunning); // The conversation is gone.
    }

    private static async Task HoldLook(AgentLoop l, string words = "my words")
    {
        l.Look.HoldNext = true;
        l.Agent.Submit(words, InputSource.Typed);
        await Until(() => l.Look.IsHolding);
    }

    private static async Task Fail(AgentLoop l)
    {
        l.Session.End(MockSession.Error("down", TurnResult.ModelApiErrorReason));
        await Until(() => l.Agent.Phase == AgentPhase.Error("down"));
    }

    /// <summary>A task whose words never went out: sending fails, the session itself stays.</summary>
    private static async Task FailBeforeSending(AgentLoop l)
    {
        await HoldLook(l);
        l.Session.StartError = Down;
        l.Look.Release();
        await Until(() => !l.Agent.Phase.IsBusy);
        l.Session.StartError = null;
        Assert.True(l.Session.IsRunning);
    }

    private static void ProcessDies(AgentLoop l) { l.Session.IsRunning = false; l.Session.TerminationHandler?.Invoke("PRIVATE-STDERR"); }

    [Theory, InlineData(true), InlineData(false)]
    public void AChangeWhileLookingSendsNothingAndGivesTheWordsBack(bool key) => Run(async l =>
    {
        await HoldLook(l);
        if (key) NewKey(l); else l.Session.AccountHasChanged = true;
        l.Look.Release();
        await Ended(l, "my words");
        Assert.Equal(0, l.Sent);
        Assert.True(l.Agent.MayRepeatWhatIsShown()); // Never said to anyone.
        await l.Task("my words");
        Assert.Equal((1, 2), (l.Sent, l.Session.Starts));
    });

    [Fact]
    public void AReplyToTheEarlierAccountRunsNothingMore() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1\n");
        l.Session.AccountHasChanged = true;
        l.Session.Text("click #2\n");
        await Ended(l, null);
        l.Session.Reply("click #3\ndone"); // The rest of it, late.
        Assert.Equal([Click(1)], l.Exec.Enqueued);
        Assert.Empty(l.Exec.Performed);
        Assert.Single(l.UI.Errors);
    });

    [Fact]
    public void TheLastLineIsNotCompletedAfterAChange() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1");
        l.Session.AccountHasChanged = true;
        l.Session.Stop();
        await Ended(l, null);
        Assert.Empty(l.Exec.Enqueued);
    });

    [Fact]
    public void ACompleteReplyIsCheckedToo() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1\ndone");
        l.Session.Stop();
        l.Session.AccountHasChanged = true;
        l.Session.End();
        await Ended(l, null);
        Assert.Empty(l.Exec.Performed);
    });

    [Fact]
    public void CommandsStillWaitingAreNotRunAfterAChange() => Run(async l =>
    {
        await l.Task();
        l.Exec.DidPerform = _ => l.Session.AccountHasChanged = true;
        l.Session.Reply("click #1\nclick #2\nsay \"SECRET-A\"\n");
        await Ended(l, null);
        Assert.Equal([Click(1)], l.Exec.Performed);
        Assert.Empty(l.UI.Said);
    });

    [Fact]
    public void AnApprovalGivenAfterAChangeAllowsNothing() => Run(async l =>
    {
        await l.Task();
        l.UI.OnConfirm = () => NewKey(l);
        l.Session.Reply("confirm \"Send it?\"\nclick #1\n");
        await Ended(l, null);
        Assert.Equal(["Send it?"], l.UI.Questions);
        Assert.Empty(l.Exec.Performed);
    });

    [Fact]
    public void AnAccountNobodyCanTellGetsOneMessage() => Run(async l =>
    {
        l.Session.AccountIsUnknown = true;
        await l.Task();
        l.Session.Reply("look\n");
        await Ended(l, null);
        Assert.Equal(1, l.Sent);
        await l.Task("next");
        await l.Finish();
        await l.Task("another");
        Assert.Equal((1, 2), (l.Session.Restarts, l.UI.ConnectionChanges.Count));
    });

    [Fact]
    public void ASteerThatCannotGoOutComesBack() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1\n");
        l.Agent.Submit("second", InputSource.Typed);
        l.Session.AccountHasChanged = true;
        l.Session.End(MockSession.Interrupted);
        await Ended(l, "second");
        Assert.Equal(1, l.Sent);
    });

    [Theory, InlineData(TurnResult.ConnectionChangedReason, "my words"), InlineData(TurnResult.ConnectionLostReason, null)]
    public void WordsTheSessionRefusedComeBack(string reason, string? unsent) => Run(async l =>
    {
        await l.Task("my words");
        l.Session.End(MockSession.Error(Changed, reason));
        await Ended(l, unsent);
    });

    [Fact]
    public void AChangeWhileLookingForTheSecondStepStops() => Run(async l =>
    {
        await l.Task("SECRET-A");
        l.Look.HoldNext = true;
        l.Session.Reply("look\n");
        await Until(() => l.Look.IsHolding);
        NewKey(l);
        l.Look.Release();
        await Ended(l, null);
        await l.Task("hello B");
        Assert.DoesNotContain("SECRET-A", l.Session.Last);
    });

    // ---- Try again

    [Fact]
    public void AnInstructionIsOnlyRepeatedOnTheConnectionItWentTo() => Run(async l =>
    {
        await l.Task();
        await Fail(l);
        Assert.True(l.Agent.MayRepeatWhatIsShown());
        NewKey(l); // Nobody called SettingsChanged yet.
        Assert.False(l.Agent.MayRepeatWhatIsShown());
        Assert.Equal([null], l.UI.ConnectionChanges);
        Assert.Empty(l.UI.NotSent);
        Assert.Equal(1, l.Sent);
    });

    [Fact]
    public void AnInstructionThatNeverWentOutComesBackInsteadOfBeingRepeated() => Run(async l =>
    {
        await l.Task();
        await l.Finish();
        l.Session.Shutdown();
        l.Session.StartError = Down;
        l.Agent.Submit("my words", InputSource.Typed);
        Assert.False(l.Agent.Phase.IsBusy);
        Assert.Equal([null], l.UI.ConnectionChanges);
        OtherService(l);
        Assert.False(l.Agent.MayRepeatWhatIsShown());
        Assert.Equal([null, "my words"], l.UI.ConnectionChanges);
        Assert.Equal(["my words"], l.UI.NotSent);
    });

    [Fact]
    public void AFirstInstructionThatNeverWentOutIsNotTriedOnAnotherKey() => Run(async l =>
    {
        await FailBeforeSending(l);
        Assert.True(l.Agent.MayRepeatWhatIsShown());
        NewKey(l);
        l.Agent.MayStartAI = _ => false;
        Assert.False(l.Agent.MayRepeatWhatIsShown());
        Assert.Equal(["my words"], l.UI.NotSent);
        Assert.Equal(["my words"], l.UI.ConnectionChanges);
        Assert.Equal(0, l.Sent);
    });

    [Fact]
    public void WordsForAProcessThatNeverStartedAreNotRepeatedByThemselves() => Run(l =>
    {
        l.Session.StartError = Down;
        l.Agent.Submit("my words", InputSource.Typed);
        l.Session.StartError = null;
        l.Agent.Prewarm(); // Signed in as whoever it is by now.
        Assert.False(l.Agent.MayRepeatWhatIsShown());
        Assert.Equal(["my words"], l.UI.NotSent);
        return Task.CompletedTask;
    });

    [Fact]
    public void TryAgainOnTheSameConnectionStillWaitsForTheModel() => Run(async l =>
    {
        await l.Task();
        await Fail(l);
        l.Agent.MayStartAI = _ => false;
        Assert.True(l.Agent.MayRepeatWhatIsShown());
        l.Agent.Submit("open edge", InputSource.Typed);
        Assert.Equal((true, 1, 1, 0), (l.Idle, l.Sent, l.UI.Tasks.Count, l.UI.ConnectionChanges.Count));
    });

    [Fact]
    public void ARefusedRequestTakesWhatAnotherConnectionSaidOffTheScreen() => Run(async l =>
    {
        await l.Task("SECRET-A");
        await Fail(l);
        NewKey(l);
        l.Agent.MayStartAI = _ => false;
        l.Agent.Submit("newer words", InputSource.Typed);
        Assert.True(l.Idle);
        Assert.True(l.Agent.MayRepeatWhatIsShown());
        l.Agent.MayStartAI = _ => true;
        await l.Task("newer words");
        Assert.Equal(1, l.Session.Restarts);
        Assert.DoesNotContain("SECRET-A", l.Session[1]);
        Assert.Equal([null], l.UI.ConnectionChanges);
        Assert.Empty(l.UI.NotSent);
    });

    // ---- Words for an account that is gone

    [Fact]
    public void WordsForAnAccountToldApartDontComeBackForAnother() => Run(async l =>
    {
        NewAccount(l, 1);
        await FailBeforeSending(l);
        NewAccount(l, 2);
        l.Agent.SettingsChanged();
        l.Agent.Prewarm();
        Assert.False(l.Agent.MayRepeatWhatIsShown());
        l.Agent.MayRepeatWhatIsShown(); // A late Try again.
        Assert.Equal([null], l.UI.ConnectionChanges);
        Assert.Empty(l.UI.NotSent);
        Assert.Equal(0, l.Sent);
    });

    [Fact]
    public void WordsForTheFirstAccountReadMayStillBeTriedAgain() => Run(async l =>
    {
        await FailBeforeSending(l);
        NewAccount(l, 1); // The account it was for, read for the first time.
        Assert.True(l.Agent.MayRepeatWhatIsShown());
        Assert.Empty(l.UI.ConnectionChanges);
    });

    [Fact]
    public void WordsForASessionWhoseAccountChangedDontComeBack() => Run(async l =>
    {
        await FailBeforeSending(l);
        l.Session.AccountHasChanged = true;
        l.Settings = l.Settings with { Effort = "high" };
        l.Agent.SettingsChanged();
        Assert.False(l.Session.AccountHasChanged); // The new process knows nothing of it.
        l.Agent.Prewarm();
        Assert.False(l.Agent.MayRepeatWhatIsShown());
        Assert.Empty(l.UI.NotSent);
        Assert.Equal([null], l.UI.ConnectionChanges);
    });

    [Fact]
    public void WordsGivenBackOnceDontComeBackAgain() => Run(async l =>
    {
        await HoldLook(l);
        NewKey(l);
        l.Look.Release();
        await Ended(l, "my words");
        NewKey(l, 3);
        Assert.False(l.Agent.MayRepeatWhatIsShown());
        Assert.Equal(["my words"], l.UI.NotSent);
        Assert.Equal(["my words", null], l.UI.ConnectionChanges);
    });

    // ---- The process dies

    [Fact]
    public void NothingSaidToADeadProcessIsRepeated() => Run(async l =>
    {
        await l.Task();
        await Fail(l);
        ProcessDies(l);
        l.Agent.Prewarm();
        Assert.True(l.Session.IsRunning);
        Assert.False(l.Agent.MayRepeatWhatIsShown());
        Assert.Equal([null], l.UI.ConnectionChanges);
        Assert.Empty(l.UI.NotSent);
    });

    [Fact]
    public void TheNextTaskAfterADeadProcessStartsWithNothingOnShow() => Run(async l =>
    {
        await l.Task();
        await l.Finish();
        ProcessDies(l);
        Assert.Empty(l.UI.Errors);
        Assert.Empty(l.UI.ConnectionChanges); // Nobody is disturbed while idle.
        l.Agent.Prewarm();
        await l.Task("next");
        Assert.Equal([null], l.UI.ConnectionChanges);
    });

    [Fact]
    public void AProcessThatDiesDuringATaskTakesTheConversationAlong() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1\n");
        l.Session.IsRunning = false; // Not reported yet: prewarming must not replace it.
        l.Agent.Prewarm();
        Assert.Equal((false, 1), (l.Session.IsRunning, l.Session.Starts));
        ProcessDies(l);
        Assert.Single(l.UI.Errors);
        Assert.Equal([null], l.UI.ConnectionChanges);
        Assert.Empty(l.UI.NotSent);
        Assert.Empty(l.Exec.Performed);
        await l.Task("next");
    });

    [Fact]
    public void WordsWaitingForAProcessThatDiesComeBack() => Run(async l =>
    {
        await HoldLook(l);
        ProcessDies(l);
        l.Look.Release();
        Assert.Equal(["my words"], l.UI.NotSent);
        Assert.Equal(["my words"], l.UI.ConnectionChanges);
        l.Agent.Prewarm();
        Assert.False(l.Agent.MayRepeatWhatIsShown()); // Nothing proves that it is the same account.
        Assert.Equal(0, l.Sent);
    });

    [Theory, InlineData(true), InlineData(false)]
    public void AnInstantCommandThatFailsAfterAChangeIsNotHandedOver(bool dies) => Run(async l =>
    {
        if (dies) { await l.Task(); await l.Finish(); }
        int sent = l.Sent;
        l.Settings = l.Settings with { InstantCommands = true };
        l.Exec.FailNext = "no app named Egde";
        l.Agent.Submit("open Egde", InputSource.Typed);
        if (dies) ProcessDies(l); else OtherService(l); // While it runs.
        await Ended(l, "open Egde");
        Assert.Equal(sent, l.Sent);
    });

    // ---- Changes between tasks

    [Fact]
    public void AnotherServicePickedDuringATaskIsForTheNextOne() => Run(async l =>
    {
        await l.Task();
        OtherService(l);
        await l.Step("look\n");
        await l.Finish();
        Assert.Empty(l.UI.Errors);
        Assert.Empty(l.UI.ConnectionChanges);
        await l.Task("next");
        Assert.Equal(1, l.Session.Restarts);
        Assert.Equal([null], l.UI.ConnectionChanges);
    });

    [Fact]
    public void AnAccountChangeDuringAnIdleRestartStillClearsWhatIsShown() => Run(async l =>
    {
        await l.Task();
        await l.Finish();
        l.Session.AccountHasChanged = true;
        l.Settings = l.Settings with { Effort = "high" };
        l.Agent.SettingsChanged();
        Assert.False(l.Session.AccountHasChanged);
        await l.Task("next");
        Assert.Equal([null], l.UI.ConnectionChanges);
    });

    [Theory, InlineData(true), InlineData(false)]
    public void ResultsKeptForKeepGoingAreNotToldToAnotherConnection(bool instant) => Run(async l =>
    {
        l.Settings = l.Settings with { MaxStepsPerTask = 0 };
        await l.Task();
        l.Exec.FailNext = "SECRET-A is covered";
        await l.Finish("click #1\n");
        NewKey(l);
        if (instant) l.Settings = l.Settings with { InstantCommands = true };
        if (instant) l.Exec.FailNext = "no app named Egde";
        await l.Task(instant ? "open Egde" : "keep going");
        Assert.DoesNotContain("SECRET-A", l.Session[1]);
        Assert.Equal(instant, l.Session[1].Contains("no app named Egde"));
        Assert.Equal(1, l.Session.Restarts);
    });

    [Fact]
    public void WordsAfterAnInstantCommandStartATaskOfTheirOwn() => Run(async l =>
    {
        await l.Task();
        await l.Finish();
        OtherService(l);
        l.Settings = l.Settings with { InstantCommands = true };
        l.Agent.Submit("open Edge", InputSource.Typed); // Still running:
        await l.Task("what is on the screen");
        Assert.Equal(1, l.Session.Restarts);
        Assert.EndsWith("<user>what is on the screen</user>", l.Session[1]);
    });

    [Fact]
    public void ResumingAfterAnInstantCommandSendsNothing() => Run(async l =>
    {
        await l.Task();
        await l.Finish();
        l.Settings = l.Settings with { InstantCommands = true };
        l.Agent.Submit("open Edge", InputSource.Typed);
        l.Agent.UserTookOver();
        l.Agent.UserResumed();
        Assert.True(l.Idle);
        await Settle();
        Assert.Equal(1, l.Sent);
    });

    // ---- Waiting for the CLI

    [Theory, InlineData(true), InlineData(false)]
    public void WhileWaitingForTheCli(bool stop) => Run(async l =>
    {
        var gate = new TaskCompletionSource();
        l.Session.StartError = new ModelSessionException(ModelSessionErrorKind.CliNotFound);
        l.Agent.LocateCli = async _ => { await gate.Task; l.Session.StartError = null; return true; };
        l.Agent.Submit("my words", InputSource.Typed);
        Assert.Equal(AgentPhase.Starting, l.Agent.Phase);
        if (stop) l.Agent.Stop(); else OtherService(l);
        gate.SetResult();
        await Until(() => l.Session.StartError is null);
        await Settle();
        Assert.Equal(0, l.Sent);
        if (stop) { Assert.True(l.Idle); return; }
        await Ended(l, "my words");
        await l.Task("my words");
    });
}
