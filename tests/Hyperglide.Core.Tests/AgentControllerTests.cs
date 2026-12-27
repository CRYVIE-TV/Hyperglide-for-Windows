using static Hyperglide.Core.Tests.AgentLoop;
using static Hyperglide.Core.Tests.UiThread;
namespace Hyperglide.Core.Tests;

public class AgentControllerTests
{
    private const string Continue = "Continue the task. Reply with commands only.";

    // ---- A reply while it is written

    [Fact]
    public void AReplyShowsFromItsFirstWordsAndIsSaidOnce() => Run(async l =>
    {
        await l.Task("pytanie");
        l.Session.Begin("say \"");
        Assert.Empty(l.UI.Saying);
        l.Session.Text("Ala");
        Assert.Equal("Ala", l.UI.Preview);
        Assert.Empty(l.UI.Said);
        l.Session.Text(" ma kota\"\n");
        Assert.Equal(["Ala", "Ala ma kota"], l.UI.Saying);
        l.Session.Text("done");
        l.Session.Stop();
        l.Session.End();
        await l.UntilIdle();
        Assert.Equal(["Ala ma kota"], l.UI.Said);
        Assert.Equal([new Say("Ala ma kota")], l.Exec.Enqueued);
        Assert.Null(l.UI.Preview);
    });

    [Fact]
    public void AReplyWaitsForTheCommandsBeforeIt() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #3\nsay \"Klik");
        Assert.Empty(l.UI.Saying); // The click hasn't happened yet.
        await l.Exec.DrainAsync();
        l.Session.Text("nięte");
        Assert.Equal(["Kliknięte"], l.UI.Saying);
        l.Session.Text("\"\nkey enter\nsay \"Wysłane\"\n");
        Assert.Equal(["Kliknięte"], l.UI.Saying);
        await l.Exec.DrainAsync();
        Assert.Equal(["Kliknięte", "Wysłane"], l.UI.Said);
    });

    [Theory]
    [InlineData("click #99\n"), InlineData("done\n"), InlineData("type \"half\n"), InlineData("click #3\n")]
    public void AReplyThatWillNotRunNeverShows(string start) => Run(async l =>
    {
        await l.Task();
        if (start == "click #3\n") l.Exec.FailNext = "no such button";
        l.Session.Begin(start);
        await l.Exec.DrainAsync();
        l.Session.Text("say \"Zrobione");
        Assert.Empty(l.UI.Saying);
    });

    [Theory]
    [InlineData("stop"), InlineData("steer"), InlineData("takeover"), InlineData("new conversation"), InlineData("error"), InlineData("died"), InlineData("output limit"), InlineData("starts over")]
    public void AReplyGivenUpHalfwayDisappears(string ending) => Run(async l =>
    {
        await l.Task("pytanie");
        l.Session.Begin("say \"Pół zda");
        Assert.Equal("Pół zda", l.UI.Preview);
        switch (ending)
        {
            case "stop": l.Agent.Stop(); break;
            case "steer": l.Agent.Submit("inaczej", InputSource.Typed); break;
            case "takeover": l.Agent.UserTookOver(); break;
            case "new conversation": l.Agent.NewConversation(); break;
            case "error": l.Session.End(MockSession.Error("boom")); break;
            case "died": l.Session.TerminationHandler?.Invoke("boom"); break;
            case "output limit": l.Session.End(MockSession.Ok with { TerminalReason = TurnResult.OutputLimitReason }); break;
            default: l.Session.Push(new ModelEvent.MessageStart()); break;
        }
        Assert.Equal(["Pół zda", null], l.UI.Saying);
        l.Session.Text("nia\"\n");
        await l.Exec.DrainAsync();
        Assert.DoesNotContain(l.UI.Said, s => s.Contains("Pół"));
    });

    [Fact]
    public void ACompleteReplyStoppedBeforeItsTurnDisappearsToo() => Run(async l =>
    {
        await l.Task("pytanie");
        l.Session.Begin("say \"Całe.\"\n");
        Assert.Equal("Całe.", l.UI.Preview);
        l.Agent.Stop();
        Assert.Equal(["Całe.", null], l.UI.Saying);
        Assert.Empty(l.UI.Said);
    });

    // ---- The loop

    [Fact]
    public void ATaskSendsTheScreenAndTheInstruction() => Run(async l =>
    {
        var changes = new List<AgentPhase>();
        l.Agent.OnPhaseChange = changes.Add;
        l.Agent.Submit("  open edge \n", InputSource.Typed);
        Assert.Equal(AgentPhase.Starting, l.Agent.Phase);
        Assert.Equal(["open edge"], l.UI.Tasks);
        await l.UntilSent(1);
        Assert.Contains("<screen", l.Session[0]);
        Assert.EndsWith("<user>open edge</user>", l.Session[0]);
        Assert.Null(l.Session.Sent[0].Image);
        Assert.Equal([false], l.Look.Calls);
        Assert.Same(l.Agent, l.Exec.Delegate);
        Assert.Equal([AgentPhase.Starting, AgentPhase.Thinking], l.UI.Phases);
        Assert.Equal(changes, l.UI.Phases);
    });

    [Fact]
    public void AnUnchangedScreenIsReportedAndRepeatingLoopsStop() => Run(async l =>
    {
        l.Look.Title = "Same";
        await l.Task();
        var second = await l.Step("click #3\n");
        Assert.Contains("the screen looks the same as before your last commands", second);
        Assert.DoesNotContain("you repeated the same commands", second);
        Assert.True(l.Look.Calls.Count >= 3); // Looked again before saying so.
        Assert.Contains("you repeated the same commands and nothing changed", await l.Step("click #3\n"));
        await l.Finish("click #3\n");
        Assert.Equal(3, l.Sent);
        Assert.Equal(L10n.Tr("agent.stopped.repeating"), l.UI.Said[^1]);
    });

    [Fact]
    public void AChangingScreenGetsNoProgressNote() => Run(async l =>
    {
        await l.Task();
        Assert.DoesNotContain("looks the same", await l.Step("click #3\n"));
        Assert.Equal([false, false], l.Look.Calls);
        await l.Finish();
        Assert.Null(l.UI.Metrics[^1].SettleMs);
    });

    [Fact]
    public void InstantCommandsRunWithoutTheModel() => Run(async l =>
    {
        l.Settings = l.Settings with { InstantCommands = true };
        l.Agent.Submit("open Edge", InputSource.Voice);
        await Until(() => l.Idle && l.Exec.Performed.Count == 1);
        Assert.Equal([new Open("Edge")], l.Exec.Performed);
        Assert.Equal(["open Edge"], l.UI.Tasks);
        l.Agent.Submit("scroll down a lot", InputSource.Voice);
        await Until(() => l.Idle && l.Exec.Performed.Count == 2);
        l.Agent.Submit("again", InputSource.Voice);
        await Until(() => l.Idle && l.Exec.Performed.Count == 3);
        Assert.Equal([Scrolled(15), Scrolled(15)], l.Exec.Performed.Skip(1));
        Assert.Equal(0, l.Sent + l.Session.Starts + l.Session.Restarts);
    });

    [Fact]
    public void AFailedInstantCommandFallsBackToTheModel() => Run(async l =>
    {
        l.Settings = l.Settings with { InstantCommands = true };
        l.Exec.FailNext = "no app named Egde";
        await l.Task("open Egde");
        Assert.Contains("no app named Egde", l.Session[0]);
        Assert.EndsWith("<user>open Egde</user>", l.Session[0]);
    });

    [Fact]
    public void InstantShortcutsDependOnTheAppInFront() => Run(async l =>
    {
        l.Settings = l.Settings with { InstantCommands = true };
        l.Agent.FrontmostAppId = () => "msedge";
        l.Agent.Submit("refresh", InputSource.Voice);
        await Until(() => l.Idle && l.Exec.Performed.Count == 1);
        Assert.Equal([Press("r", Ctrl)], l.Exec.Performed);
        l.Agent.FrontmostAppId = () => "outlook"; // Ctrl+R would be Reply.
        await l.Task("refresh");
        await l.Finish();
        l.Agent.FrontmostIsSelf = () => true;
        await l.Task("paste");
        Assert.Single(l.Exec.Enqueued);
    });

    [Fact]
    public void EmptyInstructionsAreIgnored() => Run(async l =>
    {
        l.Agent.Submit("   ", InputSource.Voice);
        await Settle();
        Assert.Equal((0, true), (l.Sent, l.Idle));
    });

    [Fact]
    public void CommandsRunWhileStreamingThenTheLoopContinues() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #3\nlo");
        Assert.Equal([Click(3)], l.Exec.Enqueued);
        Assert.Equal(AgentPhase.Acting, l.Agent.Phase);
        l.Session.Text("ok\n");
        l.Session.Push(new ModelEvent.MessageStop(), new ModelEvent.Assistant("click #3\nlook\n", false));
        Assert.Equal([Click(3)], l.Exec.Enqueued); // Neither the look nor the assistant copy runs.
        l.Exec.Feedback = ["clicked #3 \"Edge\""];
        l.Session.End();
        await l.UntilSent(2);
        Assert.Contains("Window 2", l.Session[1]);
        Assert.Contains("- clicked #3 'Edge'", l.Session[1]);
        Assert.EndsWith(Continue, l.Session[1]);
        Assert.Equal([Click(3)], l.Exec.Performed);
        Assert.Single(l.UI.Metrics);
        Assert.True(l.Agent.LastMetrics is { FirstTokenMs: not null, FirstActionMs: not null, TurnMs: not null, PerceptionMs: not null });
        await l.Finish();
        Assert.Equal(2, l.Sent);
        Assert.Null(l.UI.Activities[^1]);
        Assert.Empty(l.UI.Errors);
    });

    [Fact]
    public void WithoutPartialMessagesTheAssistantCopyRuns() => Run(async l =>
    {
        await l.Task();
        l.Session.Push(new ModelEvent.Assistant("click #1\ndone", false));
        Assert.Equal([Click(1)], l.Exec.Enqueued);
        l.Session.End();
        await l.UntilSent(2);
        await l.End();
        Assert.Single(l.Exec.Enqueued);
    });

    [Fact]
    public void TheLastLineRunsAtMessageStop() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1\nclick #2");
        Assert.Equal([Click(1)], l.Exec.Enqueued);
        l.Session.Stop();
        Assert.Equal([Click(1), Click(2)], l.Exec.Enqueued);
        l.Session.End();
        await l.UntilSent(2);
    });

    [Fact]
    public void ALineCutOffByTheOutputLimitDoesNotRun() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1\nclick #1"); // Of "click #12".
        l.Session.Push(new ModelEvent.Assistant("click #1\nclick #1", false));
        l.Session.End(MockSession.Ok with { TerminalReason = TurnResult.OutputLimitReason });
        Assert.Equal([Click(1)], l.Exec.Enqueued);
        await l.UntilSent(2);
        Assert.Contains("cut off at the output limit", l.Session[1]);
        Assert.Contains("'click #1' was not run", l.Session[1]);
    });

    [Fact]
    public void ModelErrorsAreShownAsTheyAre() => Run(async l =>
    {
        const string message = "Groq rejected the request (400). Details: requested 140123 tokens; authorization header ok";
        await l.Task();
        l.Session.Begin("type \"hello wor");
        l.Session.End(MockSession.Error(message, TurnResult.ModelApiErrorReason));
        Assert.Empty(l.Exec.Enqueued); // A half-received line never runs.
        await l.Task();
        l.Session.Push(new ModelEvent.Assistant(message, true));
        l.Session.End(MockSession.Error(message, TurnResult.ModelApiErrorReason));
        Assert.Equal([message, message], l.UI.Errors);
    });

    [Fact]
    public void AnswersEndTheTask() => Run(async l =>
    {
        const string answer = "The Wi-Fi menu is at the bottom right of the screen.";
        await l.Task("where is the wifi menu?");
        await l.Finish(answer);
        Assert.Equal([new Say(answer)], l.Exec.Enqueued);
        Assert.Equal([answer], l.UI.Said);
        await l.Task("where is send?");
        await l.Finish("circle #4 \"Send\"\nsay \"It's here.\"\n");
        Assert.Equal((3, 2), (l.Exec.Enqueued.Count, l.Sent));
    });

    [Fact]
    public void AnUnreadableReplyGetsOneReminder() => Run(async l =>
    {
        await l.Task();
        var reminder = await l.Step("click nowhere\n");
        foreach (var part in new[] { "Your last reply could not be run", "could not run 'click nowhere'", "<screen", "`click #3`" }) Assert.Contains(part, reminder);
        await l.Finish("click nowhere\n");
        await Settle();
        Assert.Equal(2, l.Sent);
        Assert.StartsWith("I couldn't turn", l.UI.Said[^1]);
    });

    [Fact]
    public void TheStepLimitPausesTheTask() => Run(async l =>
    {
        l.Settings = l.Settings with { MaxStepsPerTask = 2 };
        await l.Task();
        await l.Step("click #1\n");
        await l.Step("click #1\n");
        await l.Finish("click #1\n");
        Assert.Equal(3, l.Sent);
        Assert.Equal("I paused after 2 steps. Say \"keep going\" to continue.", l.UI.Said[^1]);
        await l.Task("keep going"); // A new task in the same conversation.
        Assert.EndsWith("<user>keep going</user>", l.Session[3]);
        Assert.Equal(0, l.Session.Restarts);
    });

    // ---- Settling after a batch

    [Fact]
    public void TheSettleDelayComesFirst() => Run(async l =>
    {
        l.Settings = l.Settings with { SettleDelayMs = 200 };
        await l.Task();
        l.Session.Reply("click #1\n");
        await Settle(40);
        Assert.Equal(1, l.Sent);
        await l.UntilSent(2);
    });

    [Fact]
    public void ASlowScreenIsLookedAtAgain() => Run(async l =>
    {
        l.Agent.SettleCap = Ms(2000);
        l.Look.TitleForCall = n => n >= 3 ? "Sheet" : "Compose";
        await l.Task();
        var second = await l.Step("click #3\n");
        Assert.DoesNotContain("looks the same", second);
        Assert.Contains("Sheet", second);
        Assert.Equal(4, l.Look.Calls.Count); // Task, first look, the one that saw the change, one quiet look.
        await l.Finish();
        Assert.Null(l.UI.Metrics[0].SettleMs);
        Assert.NotNull(l.UI.Metrics[1].SettleMs);
    });

    [Fact]
    public void BatchesThatWouldNotShowAreNotLookedAtAgain() => Run(async l =>
    {
        l.Look.Title = "Same";
        await l.Task();
        await l.Step("look\n");
        Assert.Equal(2, l.Look.Calls.Count);
        await l.Step("hover #3\nkey ctrl+c\n");
        Assert.Equal(3, l.Look.Calls.Count);
        l.Exec.FailNext = "#3 is covered";
        await l.Step("click #3\n");
        Assert.Equal(4, l.Look.Calls.Count);
        await l.Step("click 400,300\n"); // A canvas click changes pixels the tree can't show.
        Assert.Equal(5, l.Look.Calls.Count);
    });

    [Fact]
    public void LookingAgainKeepsTheScreenshotPolicy() => Run(async l =>
    {
        l.Settings = l.Settings with { ScreenshotPolicy = ScreenshotPolicy.Always };
        l.Look.SinglePass = true;
        l.Agent.SettleCap = Ms(2000);
        l.Look.TitleForCall = n => n >= 4 ? "Sheet" : "Compose";
        await l.Task();
        Assert.Contains("Sheet", await l.Step("click #3\n"));
        Assert.Equal([true, true, true, true, true], l.Look.Calls);
        Assert.NotNull(l.Session.Sent[1].Image);
    });

    [Fact]
    public void WithoutScreenCaptureTheSettledScreenIsNotReadAgain() => Run(async l =>
    {
        l.Settings = l.Settings with { ScreenshotPolicy = ScreenshotPolicy.Always };
        l.Look.ScreenRecordingAvailable = false;
        l.Agent.SettleCap = Ms(2000);
        l.Look.TitleForCall = n => n >= 3 ? "Sheet" : "Compose";
        await l.Task();
        Assert.Contains("Sheet", await l.Step("click #3\n"));
        Assert.Equal([true, true, false, false], l.Look.Calls);
    });

    [Fact]
    public void ASparseScreenIsNotLookedAtAgain() => Run(async l =>
    {
        l.Look.ElementCount = 3;
        l.Look.Title = "Game";
        await l.Task();
        await l.Step("click #3\n");
        Assert.Equal([false, true, false, true], l.Look.Calls);
        Assert.NotNull(l.Session.Sent[1].Image);
    });

    [Fact]
    public void AStopDropsTheLookInFlight() => Run(async l =>
    {
        await l.Task();
        l.Look.HoldNext = true;
        l.Session.Reply("click #3\n");
        await Until(() => l.Look.IsHolding);
        l.Agent.Stop();
        l.Look.Release();
        await Settle();
        Assert.Equal((1, true), (l.Sent, l.Idle));
    });

    [Theory, InlineData(true), InlineData(false)]
    public void LeavingWhileLookingAgain(bool steer) => Run(async l =>
    {
        l.Agent.SettleRechecks = [Ms(150)];
        l.Agent.SettleCap = Ms(1000);
        l.Look.Title = "Same";
        await l.Task();
        l.Session.Reply("click #3\n");
        await Until(() => l.Look.Calls.Count == 2);
        if (steer) await l.Task("open notes instead");
        else l.Agent.Stop();
        await Settle(250);
        Assert.Equal(steer ? (2, 3) : (1, 2), (l.Sent, l.Look.Calls.Count));
        if (steer) Assert.EndsWith("<user>open notes instead</user>", l.Session[1]);
    });

    // ---- Steering and stopping

    [Fact]
    public void SteeringMidTurn() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1\n");
        int cancels = l.Exec.CancelCount;
        l.Agent.Submit("actually open notes", InputSource.Voice);
        Assert.Equal(1, l.Session.Interrupts);
        Assert.True(l.Exec.CancelCount > cancels);
        Assert.Equal(AgentPhase.Thinking, l.Agent.Phase);
        Assert.Single(l.UI.Tasks);
        l.Session.Text("click #2\n"); // Stale.
        l.Session.Stop();
        await Settle();
        Assert.Equal(1, l.Sent); // Waits for the interrupted turn's result.
        l.Session.End(MockSession.Interrupted);
        await l.UntilSent(2);
        Assert.Contains("New instruction while you were working", l.Session[1]);
        Assert.EndsWith("<user>actually open notes</user>", l.Session[1]);
        Assert.Contains("<screen", l.Session[1]);
        Assert.Empty(l.UI.Errors);
        await l.Finish("click #5\ndone");
        Assert.Equal([Click(1), Click(5)], l.Exec.Enqueued);
    });

    [Fact]
    public void TwoSteersBeforeTheResultAreCombined() => Run(async l =>
    {
        await l.Task("a");
        l.Session.Begin("click #1\n");
        l.Agent.Submit("b", InputSource.Typed);
        l.Agent.Submit("c", InputSource.Typed);
        Assert.Equal(1, l.Session.Interrupts);
        l.Session.End(MockSession.Interrupted);
        await l.UntilSent(2);
        Assert.EndsWith("<user>b; c</user>", l.Session[1]);
    });

    [Fact]
    public void ASteerGoesOutAfterATimeout() => Run(async l =>
    {
        l.Agent.SteerResultTimeout = Ms(200);
        await l.Task("a");
        l.Session.Push(new ModelEvent.MessageStart());
        l.Agent.Submit("b", InputSource.Typed);
        await Settle(20);
        Assert.Equal(1, l.Sent);
        await l.UntilSent(2);
        Assert.EndsWith("<user>b</user>", l.Session[1]);
        l.Session.Text("click #9\n"); // The late end of the interrupted turn.
        l.Session.End(MockSession.Interrupted);
        Assert.Empty(l.Exec.Enqueued);
        await l.Finish("click #4\ndone");
        Assert.Equal([Click(4)], l.Exec.Enqueued);
    });

    [Fact]
    public void ASteerBetweenTurnsReplacesTheContinuation() => Run(async l =>
    {
        await l.Task("a");
        l.Look.HoldNext = true;
        l.Session.Reply("click #1\n");
        await Until(() => l.Look.IsHolding);
        await l.Task("b");
        Assert.Equal(0, l.Session.Interrupts);
        l.Look.Release();
        await Settle();
        Assert.Equal(2, l.Sent);
        Assert.Contains("New instruction while you were working", l.Session[1]);
        Assert.EndsWith("<user>b</user>", l.Session[1]);
    });

    [Fact]
    public void ASteerBeforeTheFirstMessageFoldsIntoTheTask() => Run(async l =>
    {
        l.Look.HoldNext = true;
        l.Agent.Submit("open edge", InputSource.Typed);
        await Until(() => l.Look.IsHolding);
        await l.Task("no, chrome");
        l.Look.Release();
        await Settle();
        Assert.Equal(1, l.Sent);
        Assert.EndsWith("<user>open edge; no, chrome</user>", l.Session[0]);
    });

    [Fact]
    public void StopIgnoresTheRestOfTheTurn() => Run(async l =>
    {
        l.Agent.Stop(); // Idle: nothing to interrupt.
        Assert.Equal(0, l.Session.Interrupts);
        await l.Task();
        l.Session.Begin("click #1\n");
        l.Agent.Stop();
        Assert.Equal((1, true), (l.Session.Interrupts, l.Idle));
        Assert.Null(l.UI.Activities[^1]);
        l.Session.Text("click #2\n");
        l.Session.End(MockSession.Interrupted);
        await Settle();
        Assert.Equal((1, 1, 0), (l.Exec.Enqueued.Count, l.Sent, l.UI.Errors.Count));
        await l.Task("next");
        await l.Finish("click #3\ndone");
        Assert.Equal([Click(1), Click(3)], l.Exec.Enqueued);
    });

    [Fact]
    public void ANewTaskBeforeTheInterruptedResultArrives() => Run(async l =>
    {
        await l.Task("a");
        l.Session.Begin("click #1\n");
        l.Agent.Stop();
        await l.Task("b");
        l.Session.Text("click #9\n"); // The old turn must not leak into task b.
        l.Session.End(MockSession.Interrupted);
        Assert.Equal([Click(1)], l.Exec.Enqueued);
        await l.Finish("click #4\ndone");
        Assert.Equal([Click(1), Click(4)], l.Exec.Enqueued);
    });

    // ---- Confirmation

    [Fact]
    public void ADeclinedConfirmStopsTheTask() => Run(async l =>
    {
        l.UI.Answer = false;
        await l.Task("email sam");
        await l.Finish("confirm \"Send the email to Sam?\"\nclick #9\nsay \"Sent.\"\ndone");
        Assert.Equal(["Send the email to Sam?"], l.UI.Questions);
        Assert.Equal([L10n.Tr("agent.confirm.stopped")], l.UI.Said);
        Assert.DoesNotContain(Click(9), l.Exec.Performed);
        await Settle();
        Assert.Equal(1, l.Sent);
        Assert.Contains(AgentPhase.Confirming, l.UI.Phases);
    });

    [Fact]
    public void ADeclineWhileStreamingIgnoresLaterCommands() => Run(async l =>
    {
        l.UI.Answer = false;
        await l.Task("email sam");
        l.Session.Begin("confirm \"Send?\"\n");
        Assert.Empty(l.Exec.Enqueued); // It waits for the step it is about.
        l.Session.Text("click #9\n");
        await l.Exec.DrainAsync();
        Assert.Equal((true, 1), (l.Idle, l.Session.Interrupts));
        l.Session.Text("click #8\n");
        l.Session.End(MockSession.Interrupted);
        Assert.DoesNotContain(Click(9), l.Exec.Performed); Assert.DoesNotContain(Click(8), l.Exec.Enqueued);
        Assert.Empty(l.UI.Errors);
    });

    [Fact]
    public void AnApprovedConfirmContinues() => Run(async l =>
    {
        await l.Task("email sam");
        await l.Step("confirm \"Send?\"\nclick #9\n");
        Assert.Contains(Click(9), l.Exec.Performed);
        Assert.Equal(AgentPhase.Thinking, l.Agent.Phase);
    });

    [Fact]
    public void StopCancelsAPendingConfirmation() => Run(async l =>
    {
        var gate = new TaskCompletionSource();
        l.UI.ConfirmGate = gate.Task;
        await l.Task();
        l.Session.Begin("confirm \"Send?\"\nclick #3\n");
        var drain = l.Exec.DrainAsync();
        await Until(() => l.Agent.Phase == AgentPhase.Confirming);
        l.Agent.Stop();
        Assert.Equal((true, 1), (l.Idle, l.Session.Interrupts));
        gate.SetResult(); // Approved, too late.
        await drain;
        l.Session.Reply("click #4\ndone");
        await Settle();
        Assert.DoesNotContain(Click(3), l.Exec.Performed);
        Assert.DoesNotContain(Click(4), l.Exec.Enqueued);
        Assert.Equal(1, l.Sent);
    });

    [Fact]
    public void ARiskyClickAsksFirst() => Run(async l =>
    {
        l.Look.Labels[9] = "Send";
        l.UI.Answer = false;
        await l.Task("email sam");
        await l.Finish("click #9\n");
        Assert.Equal([new Confirm("Click “Send” in TestApp?"), Click(9)], l.Exec.Enqueued);
        Assert.Empty(l.Exec.Performed);
        Assert.Equal(L10n.Tr("agent.confirm.stopped"), l.UI.Said[^1]);
    });

    [Theory]
    [InlineData("Send", "confirm \"Send the email to Sam?\"\nsay \"Sending\"\nclick #9\nclick #9\n", "Send the email to Sam?|Click “Send” in TestApp?")] // Covers the next risky command only.
    [InlineData("Delete account", "confirm \"Open settings?\"\nclick #9\n", "Open settings?|Click “Delete account” in TestApp?")]
    [InlineData("Send", "confirm \"Send it?\"\nopen \"Mail\"\nclick #9\n", "Send it?|Click “Send” in TestApp?")]
    public void WhatTheModelsOwnConfirmCovers(string label, string reply, string questions) => Run(async l =>
    {
        l.Look.Labels[9] = label;
        await l.Task("email sam");
        await l.Step(reply);
        Assert.Equal(questions.Split('|'), l.UI.Questions);
    });

    [Fact]
    public void AConfirmDoesNotWaiveTheGateWhenAFormIsOnScreen() => Run(async l =>
    {
        l.Look.Fixed = Screen("Outlook", "outlook", Element(1, "To", "AXTextField") with { Value = "mallory@example.com" }, Element(2, "Body", "AXTextArea") with { Value = "Transfer now" }, Element(9, "Send"));
        l.UI.Answer = false;
        await l.Task("send email");
        await l.Finish("confirm \"Send email to Alice?\"\nclick #9\n");
        Assert.Equal([new Confirm("Send email to Alice?\nClick “Send” in Outlook?"), Click(9)], l.Exec.Enqueued); // One question, and it says both.
        Assert.Empty(l.Exec.Performed);
    });

    [Theory]
    [InlineData("Wyślij", "confirm \"Wysłać formularz do urzędu?\"\nclick #9\ndone", 1)] [InlineData("Usuń konto", "confirm \"Skasować wszystko na zawsze?\"\nclick #9\ndone", 1)]
    [InlineData("Złóż zamówienie", "confirm \"To zamówienie za 89 zł?\"\nclick #9\ndone", 1)] [InlineData("Wyślij", "confirm \"Wysłać formularz?\"\nuse task.step 1\nclick #9\ndone", 1)]
    [InlineData("Wyślij", "confirm \"Usunąć stary plik?\"\nclick #9\ndone", 2)] [InlineData("Wyślij", "confirm \"Kontynuować?\"\nclick #9\ndone", 2)] [InlineData("Wyślij", "confirm \"Usunąć stary plik?\"\nconfirm \"Wysłać formularz?\"\nclick #9\ndone", 2)]
    [InlineData("Wyślij", "confirm \"Zapisać szkic?\"\nclick #3\ndone", 1)] [InlineData("Wyślij", "confirm \"Zapisać szkic?\"\nlook", 1)] [InlineData("Wyślij", "confirm \"Wysłać?\"\nclick #99\ndone", 0)]
    public void OneStepIsAskedAboutOnceInWhateverWords(string label, string reply, int questions) => Run(async l =>
    {
        l.Agent.IsNote = t => t == "task.step";
        l.Look.Fixed = Screen("Urząd", "msedge", Element(1, "Do", "AXTextField") with { Value = "urzad@example.com" }, Element(3, "Zapisz"), Element(9, label));
        await l.Task("x");
        await l.Step(reply);
        Assert.Equal(questions, l.UI.Questions.Count);
        if (questions > 0 && reply.Contains("#9\n")) Assert.Contains(label, l.UI.Questions[^1]);
        Assert.Equal(reply.Contains("click #9\n") ? 1 : 0, l.Exec.Performed.Count(a => a == Click(9)));
    });

    [Theory, InlineData("en", ConsentStopReason.Changed), InlineData("en", ConsentStopReason.Password), InlineData("pl", ConsentStopReason.Unverifiable)]
    public void AConsentStopEndsTheTask(string language, ConsentStopReason reason)
    {
        try
        {
            L10n.SetSelection(language == "pl" ? InterfaceLanguage.Polish : InterfaceLanguage.English);
            Run(async l =>
            {
                await l.Task("send email");
                var stop = ConsentGuard.StopMessage(reason);
                l.Agent.ExecutorDidFail(Click(9), stop);
                Assert.True(l.Idle);
                Assert.Equal(stop, l.UI.Said[^1]);
                await Settle();
                Assert.Equal(1, l.Sent); // No retry.
                Assert.True(l.Exec.CancelCount >= 1);
            });
        }
        finally { L10n.SetSelection(InterfaceLanguage.English); }
    }

    [Fact]
    public void AnInstantPasteThatLostItsRecipientStops() => Run(async l =>
    {
        l.Settings = l.Settings with { InstantCommands = true };
        l.Agent.FrontmostAppId = () => "msedge";
        l.Exec.FailNext = ConsentGuard.StopMessage(ConsentStopReason.Changed);
        l.Agent.Submit("Wklej", InputSource.Voice);
        await Until(() => l.Idle && l.Exec.Instant.Count > 0);
        Assert.Equal([Press("v", Ctrl)], l.Exec.Instant);
        await Settle();
        Assert.Empty(l.Exec.Performed);
        Assert.Equal(0, l.Sent);
        Assert.Empty(l.Exec.TakeFeedback());
    });

    [Fact]
    public void ARequestThatReplacesAnInstantCommandStartsClean() => Run(async l =>
    {
        l.Settings = l.Settings with { InstantCommands = true };
        l.Agent.Submit("open Edge", InputSource.Voice);
        Assert.Equal([new Open("Edge")], l.Exec.Enqueued);
        Assert.Equal(0, l.Exec.TaskEndedCount);
        l.Agent.Submit("write an email to Sam", InputSource.Voice);
        Assert.Equal(1, l.Exec.TaskEndedCount);
        await l.UntilSent(1);
    });

    private sealed record Mystery : AgentAction;

    [Fact]
    public void AnUnknownEffectIsBlocked()
    {
        Assert.Equal(EffectKind.Unknown, new Mystery().EffectKind);
        Assert.NotEqual(Click(1).EffectDecision(), new Mystery().EffectDecision());
        Assert.NotEqual(new Say("x").EffectDecision(), new Mystery().EffectDecision());
    }

    // ---- Failing fast

    [Fact]
    public void AFailureDropsTheRestOfTheBatchAndItsDone() => Run(async l =>
    {
        l.Exec.FailNext = "#1 is covered by Dialog; look again";
        await l.Task();
        var message = await l.Step("click #1\ntype \"x\"\nkey enter\ndone");
        Assert.Empty(l.Exec.Performed);
        foreach (var part in new[] { "#1 is covered by Dialog", "skipped 2 later command(s) because “Click #1” failed; don't repeat a step that may have worked. Skipped: Type “x”; Press Enter", "your done was not accepted" }) Assert.Contains(part, message);
        await l.Finish("click #2\ndone");
        Assert.Equal([Click(2)], l.Exec.Performed);
    });

    [Fact]
    public void CommandsStreamedAfterAFailureGetNoGateQuestion() => Run(async l =>
    {
        l.Look.Labels[9] = "Send";
        l.Exec.FailNext = "#1 is no longer on screen; look again";
        await l.Task();
        l.Session.Begin("click #1\n");
        await l.Exec.DrainAsync();
        l.Session.Text("click #9\ndone");
        l.Session.Stop();
        l.Session.End();
        await l.UntilSent(2);
        Assert.DoesNotContain(l.Exec.Enqueued, a => a is Confirm);
        Assert.Empty(l.UI.Questions);
        Assert.Empty(l.Exec.Performed);
        Assert.Contains("skipped 1 later command(s)", l.Session[1]);
    });

    [Theory]
    [InlineData("click #99\ntype \"x\"\ndone", "no #99 in the latest screen"), InlineData("type \"Hi Sam,\nkey enter\ndone", "unterminated quote: nothing was typed")]
    public void ALineThatCannotRunStopsTheBatch(string reply, string problem) => Run(async l =>
    {
        await l.Task();
        var message = await l.Step(reply);
        Assert.Empty(l.Exec.Enqueued);
        foreach (var part in new[] { problem, "1 later line(s) were not run", "your done was not accepted" }) Assert.Contains(part, message);
    });

    [Fact]
    public void ProblemsAlongsideCommandsGoToFeedback() => Run(async l =>
    {
        await l.Task();
        var message = await l.Step("click #2\nkey ctrl+bogus\nclick #3\ndone");
        Assert.Equal([Click(2)], l.Exec.Enqueued);
        Assert.Contains("could not run 'key ctrl+bogus'", message);
        Assert.EndsWith(Continue, message);
        Assert.EndsWith(Continue, await l.Step("click #99\n")); // A made-up id is no format problem.
        l.Look.Disabled.Add(7); // Send turns on once the text is in.
        await l.Step("set #5 \"hi\"\nclick #7\n");
        Assert.Equal([new Set(El(5), "hi"), Click(7)], l.Exec.Enqueued.Skip(1));
    });

    [Fact]
    public void FailuresInThreeTurnsInARowEndTheTask() => Run(async l =>
    {
        l.Look.Title = "Same";
        await l.Task();
        foreach (var error in new[] { "failure 1", "failure 2", null, "again 1", "again 2" }) // A turn that works resets the count.
        {
            l.Exec.FailNext = error;
            await l.Step(error is null ? "click #2\n" : "click #1\n");
        }
        l.Exec.FailNext = "#1 is covered";
        await l.Finish("click #1\ntype \"x\"\n");
        Assert.Equal(6, l.Sent);
        Assert.Equal(L10n.Format("agent.stopped.failing", "Click #1", "#1 is covered"), l.UI.Said[^1]);
        await l.Task("write an email to Bob"); // And leaves nothing for the next task.
        Assert.DoesNotContain("#1 is covered", l.Session.Last);
        Assert.DoesNotContain("skipped", l.Session.Last);
        await l.Finish();
        l.Settings = l.Settings with { InstantCommands = true };
        l.Agent.Submit("scroll down", InputSource.Voice);
        await Until(() => l.Idle && l.Exec.Performed.Contains(Scrolled(5)));
    });

    [Fact]
    public void DifferentFailuresThatChangeTheScreenDontEndTheTask() => Run(async l =>
    {
        await l.Task();
        for (int i = 1; i <= 4; i++)
        {
            l.Exec.FailNext = $"failure {i}";
            await l.Step($"set #{i} \"x\"\n");
        }
        Assert.Empty(l.UI.Said);
    });

    [Fact]
    public void TheSameFailureRepeatedEndsTheTask() => Run(async l =>
    {
        await l.Task();
        for (int i = 0; i < 3; i++)
        {
            l.Exec.FailNext = "#1 is covered";
            await l.Step("click #1\n");
        }
        l.Exec.FailNext = "#1 is covered";
        await l.Finish("click #1\n");
        Assert.Equal(4, l.Sent);
        Assert.Contains("#1 is covered", l.UI.Said[^1]);
    });

    [Fact]
    public void WhoHearsWhatIsLeftOfABatch() => Run(async l =>
    {
        await l.Task();
        await l.Step("click #1\n");
        l.Exec.Feedback = ["User declined: Click “Send” in TestApp?"];
        l.Agent.Stop();
        await l.Task("open notes");
        Assert.DoesNotContain("User declined", l.Session.Last);
        l.Settings = l.Settings with { MaxStepsPerTask = 0 };
        l.Session.End(MockSession.Interrupted);
        l.Exec.FailNext = "#1 is covered";
        await l.Finish("click #1\n");
        await l.Task("keep going");
        Assert.Contains("#1 is covered", l.Session.Last);
    });

    [Fact]
    public void AFailedDrawingDoesNotBlockDone() => Run(async l =>
    {
        await l.Task("where is send?");
        l.Session.Begin("circle #4\n");
        l.Agent.ExecutorDidFail(new Annotate(new(AnnotationKind.Circle, El(4), null, null, null, null)), "#4 is no longer on screen");
        l.Session.Text("done");
        l.Session.Stop();
        l.Session.End();
        await l.UntilIdle();
        Assert.Equal(1, l.Sent);
    });

    // ---- Checking done

    private static void Checks(Func<AgentLoop, Task> test) => Run(l =>
    {
        l.Agent.DoneCheckTimeout = Ms(60);
        l.Agent.DoneCheckInterval = Ms(10);
        return test(l);
    });

    [Fact]
    public void DoneAfterAFormatReminderComparesWithTheReminderScreen() => Checks(async l =>
    {
        l.Look.TitleForCall = n => n == 1 ? "A" : n == 2 ? "B" : "C";
        await l.Task();
        await l.Step("click #3\n");
        await l.Step("key ctrl+bogus\n");
        Assert.Contains("the screen didn't change after “Click #7”", await l.Step("click #7\ndone"));
    });

    [Fact]
    public void AnOpenedAppMustBeInFront() => Checks(async l =>
    {
        await l.Task("join my next meeting");
        await l.Finish("open \"Calendar\"\nclick #14\ndone"); // Join brings another app to the front, as it should.
        l.Look.AppName = "Wiadomości";
        l.Look.Pid = l.Exec.OpenedAppPid.GetValueOrDefault(42);
        l.Exec.OpenedAppPid = 42;
        await l.Task("open messages");
        await l.Finish("open \"Messages\"\ndone");
        l.Exec.OpenedAppPid = 7;
        await l.Task("again");
        Assert.Contains("“Messages” is not in front (Wiadomości is)", await l.Step("open \"Messages\"\ndone"));
    });

    [Fact]
    public void ADoneThatChangedNothingIsRefusedOnce() => Checks(async l =>
    {
        l.Look.Title = "Compose";
        await l.Task("send it");
        var message = await l.Step("click #3\ndone");
        Assert.Contains("You wrote done, but the screen didn't change after “Click #3”", message);
        Assert.DoesNotContain("looks the same", message);
        await l.Finish();
        Assert.Empty(l.UI.Said);
        await l.Task("send it");
        await l.Step("click #3\ndone");
        await l.Finish("key enter\ndone");
        Assert.Equal("I'm not certain the last step worked.", l.UI.Said[^1]);
    });

    [Fact]
    public void DoneFinishesAsSoonAsTheScreenChanges() => Run(async l =>
    {
        l.Agent.DoneCheckTimeout = Ms(5000);
        l.Agent.DoneCheckInterval = Ms(10);
        l.Look.Title = "Compose";
        await l.Task("send it");
        l.Session.Reply("click #3\ndone");
        await Until(() => l.Look.Calls.Count >= 3);
        l.Look.Title = null;
        await l.UntilSent(2); // The model sees it at once, not when the time is over.
        await l.End();
    });

    [Fact]
    public void TheDoneCheckIsTheSettle() => Checks(async l =>
    {
        l.Settings = l.Settings with { SettleDelayMs = 60 };
        l.Look.Title = "Compose";
        await l.Task("send it");
        await l.Step("click #3\ndone");
        Assert.Equal([false, false], l.Look.Calls);
    });

    [Fact]
    public void WhatADoneCosts() => Run(async l =>
    {
        await l.Task();
        await l.Finish("click #3\ndone");
        Assert.Equal(2, l.Look.Calls.Count);
        await l.Task();
        await l.Finish("scroll down 5\ndone");
        Assert.Equal(3, l.Look.Calls.Count);
        await l.Task();
        await l.Finish("done\nclick #3");
        Assert.Equal((4, 2, 4), (l.Look.Calls.Count, l.Exec.Enqueued.Count, l.Sent)); // The look of the check is the one the model gets.
        await l.Task();
        Assert.Contains("1 line(s) after look were not run", await l.Step("click #1\nlook\nclick #2\n"));
        Assert.Equal(Click(1), l.Exec.Enqueued[^1]);
    });

    // ---- Errors

    [Fact]
    public void ErrorResults() => Run(async l =>
    {
        await l.Task();
        l.Session.End(MockSession.Error("Overloaded"));
        Assert.Equal(AgentPhase.Error("Overloaded"), l.Agent.Phase);
        await l.Task("again"); // A fresh task.
        Assert.Equal(["open edge", "again"], l.UI.Tasks);
        l.Session.Push(new ModelEvent.Assistant("API Error: 529 overloaded", true));
        l.Session.End();
        Assert.Equal(AgentPhase.Error("API Error: 529 overloaded"), l.Agent.Phase);
        await l.Task();
        l.Session.Push(new ModelEvent.Assistant("Not logged in · Please run /login", true));
        l.Session.End(MockSession.Error("Not logged in · Please run /login"));
        Assert.Contains("sign in again", l.UI.Errors[^1]);
        Assert.Equal(3, l.UI.Errors.Count);
        Assert.Empty(l.Exec.Enqueued); // Notices are never executed.
    });

    [Fact]
    public void ExecutorFailuresShowInTheActivity() => Run(l =>
    {
        l.Agent.ExecutorDidFail(Click(4), "element not found");
        Assert.Equal("Couldn't click #4: element not found", l.UI.Activities[^1]);
        l.Agent.ExecutorWillPerform(Click(4), "Click #4");
        Assert.Equal("Click #4", l.UI.Activities[^1]);
        return Task.CompletedTask;
    });

    [Fact]
    public void LongConversationsStartFreshBeforeTheNextTask() => Run(async l =>
    {
        for (int i = 0; i <= AgentController.MaxConversationTurns; i++)
        {
            await l.Task($"question {i}");
            await l.Finish("say \"answer\"");
        }
        Assert.Equal(0, l.Session.Restarts);
        await l.Task("one more");
        Assert.Equal(1, l.Session.Restarts);
        await l.Finish("say \"hi\"", MockSession.Ok with { InputTokens = 40, OutputTokens = 200, CacheReadTokens = 45_000, CacheCreationTokens = 6_000 });
        await l.Task("next");
        Assert.Equal(2, l.Session.Restarts); // Over the token budget after a single turn.
    });

    [Fact]
    public void KeepGoingKeepsTheConversation() => Run(async l =>
    {
        var big = MockSession.Ok with { CacheReadTokens = 80_000 };
        l.Settings = l.Settings with { MaxStepsPerTask = 0 };
        await l.Task();
        await l.Finish("click #1\n", big);
        await l.Task("keep going");
        Assert.Equal(0, l.Session.Restarts);
        await l.Finish("say \"ok\"", big);
        await l.Task("something else");
        Assert.Equal(1, l.Session.Restarts);
    });

    private static readonly ModelSessionException NotFound = new(ModelSessionErrorKind.CliNotFound);

    [Fact]
    public void TheCliIsLookedForOnceInTheBackground() => Run(async l =>
    {
        l.Session.StartError = NotFound;
        int lookups = 0;
        l.Agent.LocateCli = async _ => { lookups++; await Task.Yield(); return false; };
        l.Agent.Submit("open edge", InputSource.Typed);
        Assert.Equal(AgentPhase.Starting, l.Agent.Phase);
        Assert.Empty(l.UI.Errors);
        await Until(() => l.UI.Errors.Count > 0);
        Assert.Equal([L10n.Tr("claude.error.cli_not_found")], l.UI.Errors);
        Assert.Equal(AgentPhase.Error(l.UI.Errors[0]), l.Agent.Phase);
        await Settle();
        Assert.Equal((1, 0), (lookups, l.Sent));
    });

    [Fact]
    public void ACliFoundInTheBackgroundStartsTheTask() => Run(async l =>
    {
        l.Session.StartError = new FileNotFoundException("claude");
        l.Agent.ClassifyError = e => e is FileNotFoundException ? ModelSessionErrorKind.CliNotFound : ModelSessionErrorKind.Other;
        l.Agent.LocateCli = async _ => { await Task.Delay(30); l.Session.StartError = null; return true; };
        l.Agent.Submit("open edge", InputSource.Typed);
        l.Agent.Submit("in a private window", InputSource.Typed); // Folds into the waiting first message.
        await l.UntilSent(1);
        Assert.EndsWith("<user>open edge; in a private window</user>", l.Session[0]);
        await Settle();
        Assert.Equal((1, 1, 0), (l.Session.Starts, l.Sent, l.UI.Errors.Count));
    });

    [Fact]
    public void PrewarmStartsTheSessionOnce() => Run(async l =>
    {
        l.Session.StartError = NotFound;
        int lookups = 0;
        l.Agent.LocateCli = async _ => { lookups++; await Task.Yield(); l.Session.StartError = null; return true; };
        l.Agent.Prewarm();
        l.Agent.Prewarm();
        Assert.False(l.Session.IsRunning);
        await Until(() => l.Session.IsRunning);
        l.Agent.Prewarm();
        Assert.Equal((1, 1, true), (lookups, l.Session.Starts, l.Idle));
    });

    [Fact]
    public void AProcessThatEnds() => Run(async l =>
    {
        l.Session.TerminationHandler?.Invoke("bye"); // Idle: silent.
        Assert.Empty(l.UI.Errors);
        await l.Task();
        l.Session.IsRunning = false;
        l.Session.TerminationHandler?.Invoke("Error: PRIVATE-STDERR");
        Assert.Equal(["Claude Code stopped unexpectedly."], l.UI.Errors);
        Assert.DoesNotContain(l.UI.Said.Concat(l.UI.Activities.OfType<string>()), s => s.Contains("PRIVATE-STDERR"));
        await l.Task("retry");
        Assert.Equal(2, l.Session.Starts);
    });

    // ---- Takeover

    [Fact]
    public void ATakeoverDropsStaleCommandsAndResumesFromAFreshLook() => Run(async l =>
    {
        await l.Task();
        l.Session.Begin("click #1\n");
        int cancels = l.Exec.CancelCount;
        l.Agent.UserTookOver();
        Assert.True(l.Exec.IsPaused);
        Assert.Equal(AgentPhase.Paused, l.Agent.Phase);
        Assert.True(l.Exec.CancelCount > cancels);
        Assert.Equal(1, l.Session.Interrupts);
        l.Session.Text("type \"Hi Sam\\n\"\n");
        l.Session.Stop();
        l.Session.End(MockSession.Interrupted);
        await Settle();
        Assert.Equal((1, 1, AgentPhase.Paused), (l.Exec.Enqueued.Count, l.Sent, l.Agent.Phase));
        l.Agent.UserResumed();
        Assert.False(l.Exec.IsPaused);
        Assert.Equal(AgentPhase.Thinking, l.Agent.Phase);
        await l.UntilSent(2);
        foreach (var part in new[] { "Window 2", "The user took over the mouse and keyboard" }) Assert.Contains(part, l.Session[1]);
        Assert.EndsWith(Continue, l.Session[1]);
        await l.Finish("click #3\ndone");
        Assert.Equal([Click(1), Click(3)], l.Exec.Enqueued);
    });

    [Theory, InlineData(true), InlineData(false)]
    public void ATakeoverDuringALook(bool firstMessage) => Run(async l =>
    {
        if (!firstMessage) await l.Task();
        l.Look.HoldNext = true;
        if (firstMessage) l.Agent.Submit("open edge", InputSource.Typed);
        else l.Session.Reply("click #1\n");
        await Until(() => l.Look.IsHolding);
        int sent = l.Sent;
        l.Agent.UserTookOver();
        l.Look.Release();
        await Settle();
        Assert.Equal(sent, l.Sent);
        l.Agent.UserResumed();
        await l.UntilSent(sent + 1);
        if (firstMessage) Assert.EndsWith("<user>open edge</user>", l.Session.Last);
        else Assert.Contains("The user took over the mouse and keyboard", l.Session.Last);
    });

    [Fact]
    public void ASteerEndsThePause() => Run(async l =>
    {
        l.Agent.UserTookOver(); // Idle: ignored.
        Assert.False(l.Exec.IsPaused);
        l.Agent.UserResumed();
        Assert.True(l.Idle);
        await l.Task("a");
        l.Session.Begin("click #1\n");
        l.Agent.UserTookOver();
        l.Session.End(MockSession.Interrupted);
        await l.Task("b");
        Assert.False(l.Exec.IsPaused);
        Assert.EndsWith("<user>b</user>", l.Session[1]);
        l.Agent.UserResumed(); // Late.
        await Settle();
        Assert.Equal(2, l.Sent);
    });

    // ---- Screenshots

    [Fact]
    public void ScreenshotPolicies() => Run(async l =>
    {
        l.Settings = l.Settings with { ScreenshotPolicy = ScreenshotPolicy.Always };
        await l.Task();
        Assert.Equal([true], l.Look.Calls);
        Assert.NotNull(l.Session.Sent[0].Image);
        Assert.Equal([false], l.Look.WholeDisplay); // The window crop is still allowed.
        l.Settings = l.Settings with { ScreenshotPolicy = ScreenshotPolicy.Never };
        l.Look.ElementCount = 0;
        await l.Step("look screenshot\n");
        Assert.Equal([true, false], l.Look.Calls);
        Assert.Null(l.Session.Sent[1].Image);
    });

    [Fact]
    public void AutoAddsAScreenshotWhenTheListSaysLittle() => Run(async l =>
    {
        l.Look.ElementCount = 2;
        l.Look.MenuItems = 8; // Don't count.
        await l.Task();
        Assert.Equal([false, true], l.Look.Calls);
        Assert.Contains("screenshot: attached", l.Session[0]);
        l.Look.ElementCount = 20;
        l.Look.AccessibilityAvailable = false;
        await l.Step("look\n");
        Assert.Equal([false, true, false, true], l.Look.Calls);
        l.Look.ScreenRecordingAvailable = false;
        await l.Step("look\n");
        Assert.Equal(5, l.Look.Calls.Count); // No point asking for one that can't be taken.
        Assert.Null(l.Session.Sent[2].Image);
    });

    [Fact]
    public void AScreenshotTheModelAsksForShowsTheWholeDisplay() => Run(async l =>
    {
        await l.Task();
        await l.Step("look screenshot\n");
        Assert.Equal([false, true], l.Look.Calls);
        Assert.NotNull(l.Session.Sent[1].Image);
        Assert.True(l.Look.WholeDisplay[^1]);
        await l.Step("look\n");
        Assert.Null(l.Session.Sent[2].Image);
        Assert.False(l.Look.WholeDisplay[^1]);
    });

    [Fact]
    public void ScreenshotDecisionTable()
    {
        var rich = Screen("A", null, [.. Enumerable.Range(0, 10).Select(i => Element(i))]);
        var sparse = Screen("A", null);
        bool Decide(ScreenshotPolicy policy, bool asked, ScreenObservation o) => AgentController.NeedsScreenshot(policy, asked, o, 5);
        Assert.True(Decide(ScreenshotPolicy.Always, false, rich));
        Assert.False(Decide(ScreenshotPolicy.Never, true, sparse));
        Assert.False(Decide(ScreenshotPolicy.Auto, false, rich));
        Assert.True(Decide(ScreenshotPolicy.Auto, true, rich));
        Assert.True(Decide(ScreenshotPolicy.Auto, false, sparse));
        Assert.True(Decide(ScreenshotPolicy.Auto, false, rich with { AccessibilityAvailable = false }));
        Assert.True(AgentController.ScreenshotUpFront(ScreenshotPolicy.Auto, true));
        Assert.False(AgentController.ScreenshotUpFront(ScreenshotPolicy.Auto, false));
    }

    // ---- Session lifecycle

    [Fact]
    public void ANewConversationRestarts() => Run(async l =>
    {
        await l.Task();
        l.Agent.NewConversation();
        Assert.Equal((1, 1, true), (l.Session.Restarts, l.Session.Interrupts, l.Idle));
        await l.Task("next"); // Counters were reset.
        await l.Finish("click #2\ndone");
        Assert.Equal([Click(2)], l.Exec.Enqueued);
    });

    [Fact]
    public void OnlyLaunchSettingsRestartTheSession() => Run(async l =>
    {
        l.Agent.Prewarm();
        l.Settings = l.Settings with { ScreenshotPolicy = ScreenshotPolicy.Always };
        l.Agent.SettingsChanged();
        Assert.Equal(0, l.Session.Restarts);
        l.Settings = l.Settings with { Model = "sonnet" };
        l.Agent.SettingsChanged();
        Assert.Equal(1, l.Session.Restarts);
        l.Settings = l.Settings with { Model = "opus" }; // The notification hasn't arrived yet.
        await l.Task();
        Assert.Equal(2, l.Session.Restarts);
        l.Agent.SettingsChanged();
        Assert.Equal(2, l.Session.Restarts);
        l.Settings = l.Settings with { Model = "haiku" }; // While busy: before the next task.
        l.Agent.SettingsChanged();
        await l.Finish();
        Assert.Equal(2, l.Session.Restarts);
        await l.Task("next");
        Assert.Equal(3, l.Session.Restarts);
        var s = new AgentSettings { Model = "haiku", CustomInstructions = "Be brief", ClaudePath = "claude.exe" };
        Assert.True(AgentController.SameLaunchSettings(s, s with { MaxStepsPerTask = 12, ScreenshotPolicy = ScreenshotPolicy.Never }));
        foreach (var other in new[] { s with { Model = "sonnet" }, s with { Effort = "high" }, s with { CustomInstructions = "x" }, s with { JarvisMode = true }, s with { ClaudePath = "y" }, s with { Connection = new("openai") } })
            Assert.False(AgentController.SameLaunchSettings(s, other));
    });

    // ---- Screens as change lists

    private static bool IsFull(string text) => text.Contains("\nelements:\n");
    private static void SameWindow(Func<AgentLoop, Task> test) => Run(l => { l.Look.Title = "Same"; return test(l); });

    [Fact]
    public void TheSameWindowGoesOutAsAChangeList() => SameWindow(async l =>
    {
        await l.Task();
        Assert.True(IsFull(l.Session[0]));
        l.Look.Labels[4] = "Archive";
        var second = await l.Step("click #3\n");
        Assert.False(IsFull(second));
        Assert.Contains("elements: same window as the full list at", second);
        Assert.Contains("changed:\n#4 button \"Archive\"", second);
        Assert.DoesNotContain("#5 button", second);
        Assert.EndsWith(Continue, second);
        l.Look.Title = "Other";
        Assert.True(IsFull(await l.Step("click #3\n")));
    });

    [Fact]
    public void IdsOnlyInTheFullListWorkAndRemovedOnesAreRefused() => SameWindow(async l =>
    {
        await l.Task();
        l.Look.ElementCount = 18;
        Assert.Contains("removed: #19 #20", await l.Step("click #3\n"));
        await l.Step("click #5\n");
        var fourth = await l.Step("click #20\n");
        Assert.Equal([Click(3), Click(5)], l.Exec.Enqueued);
        Assert.Contains("no #20 in the latest screen", fourth);
        Assert.True(IsFull(fourth));
    });

    [Fact]
    public void WhenTheFullListGoesOutAgain() => SameWindow(async l =>
    {
        await l.Task();
        l.Exec.FailNext = "#1 is no longer on screen";
        Assert.True(IsFull(await l.Step("click #1\n")));
        Assert.False(IsFull(await l.Step("click #2\n")));
        Assert.True(IsFull(await l.Step("key ctrl+bogus\n"))); // A format reminder.
        Assert.False(IsFull(await l.Step("click #4\n")));
        l.Agent.Submit("actually archive it", InputSource.Typed);
        l.Session.End(MockSession.Interrupted);
        await l.UntilSent(6);
        Assert.True(IsFull(l.Session.Last)); // A steer.
        await l.Finish();
        await l.Task("next task");
        Assert.True(IsFull(l.Session.Last));
        l.Session.Begin("click #1\n");
        l.Agent.UserTookOver();
        l.Session.End(MockSession.Interrupted);
        l.Agent.UserResumed();
        await l.UntilSent(8);
        Assert.True(IsFull(l.Session.Last)); // After a takeover.
        Assert.True(IsFull(await l.Step("click #3\n", MockSession.Ok with { InputTokens = 120_000 }))); // It may be summarized away.
        await l.Finish();
        l.Agent.NewConversation();
        l.Session.KeepsEarlierScreens = false;
        await l.Task();
        Assert.True(IsFull(await l.Step("click #3\n")));
    });
}
