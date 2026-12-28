namespace Hyperglide.Bar.Tests;

public class ConfirmationTests : PanelTest
{
    private (Guid Id, Task<bool> Answer) Ask(string question)
    {
        var answer = Panel.AgentConfirmAsync(question);
        return (Model.ConfirmationId!.Value, answer);
    }

    [Fact]
    public async Task ClickSpaceAndFreshEnterApproveTheCurrentCard()
    {
        foreach (var kind in new[] { InputKind.Click, InputKind.Space })
        {
            var (id, answer) = Ask("Send it?");
            Assert.Equal(BarSurface.Confirming, Model.Surface);
            Assert.True(Panel.IsVisible);
            Clock.Now += 1;
            Press(kind);
            Panel.AnswerConfirmation(id, true);
            Assert.True(await answer);
            Assert.Null(Model.Confirmation);
            Assert.False(Panel.HasPendingConfirmation);
        }
        Panel.FocusInput();
        var (_, last) = Ask("Delete draft?");
        Clock.Now += 1;
        Return();
        Assert.True(await last);
        Assert.False(Panel.IsFocused, "the agent acts in the user's app after a yes");
    }

    [Fact]
    public async Task TheFullStopWithdrawsTheQuestionAndAYesAfterResumingIsTooLate()
    {
        var (id, answer) = Ask("Move 14 files to the Recycle Bin?");
        Clock.Now += 1;
        Settings.Halted = true;
        Assert.False(Panel.HasPendingConfirmation);
        Assert.Null(Model.Confirmation);
        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        var meanwhile = Panel.AgentConfirmAsync("Delete it?"); // Nothing is asked while he is stopped.
        Assert.True(meanwhile.IsCompleted && !await meanwhile);
        Assert.False(Panel.HasPendingConfirmation);
        Settings.Halted = false;
        Press(InputKind.Click);
        Panel.AnswerConfirmation(id, true);
        Panel.AnswerByVoice(true);
        Assert.False(await answer);
        var (_, next) = Ask("Send it?");
        Clock.Now += 1;
        Panel.AnswerByVoice(true);
        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ASpokenAnswerCountsOnlyForTheCardOnShow()
    {
        Panel.AnswerByVoice(true); // Nothing is asked.
        var (_, answer) = Ask("Send it?");
        Panel.SetHearsAnswer(true);
        Assert.True(Model.ConfirmationHearsAnswer);
        Panel.AnswerByVoice(true); // Said before the card came.
        Assert.False(answer.IsCompleted);
        Clock.Now += 1;
        Panel.AnswerByVoice(true, 1.5);
        Assert.False(answer.IsCompleted);
        Panel.AnswerByVoice(true);
        Assert.True(await answer);
        Assert.False(Model.ConfirmationHearsAnswer);

        var (_, second) = Ask("Delete it?");
        Panel.AnswerByVoice(false);
        Assert.False(await second);

        var (_, late) = Ask("Pay?");
        Clock.Now += CommandPanel.ConfirmTimeout + 1;
        Panel.AnswerByVoice(true);
        Assert.False(await late);
        Panel.SetHearsAnswer(true);
        Assert.False(Model.ConfirmationHearsAnswer);
    }

    [Fact]
    public async Task AQuestionWaitsForSomeoneWhoIsAway()
    {
        bool away = true;
        Panel.QuestionMayWait = () => away;
        var (_, answer) = Ask("Send?");
        Clock.Advance(CommandPanel.ConfirmTimeout + 1);
        Assert.True(Panel.HasPendingConfirmation);
        Clock.Advance(600);
        Panel.AnswerByVoice(true);
        Assert.True(await answer);
        (_, answer) = Ask("Send?");
        Clock.Advance(CommandPanel.LongConfirmTimeout + 1);
        Assert.False(await answer);
        away = false;
        (_, answer) = Ask("Send?");
        Clock.Advance(CommandPanel.ConfirmTimeout + 1);
        Assert.False(await answer);
    }

    [Fact]
    public async Task StraySyntheticAndEarlyInputNeverApproves()
    {
        Panel.FocusInput();
        double shown = Clock.Now;
        var (id, answer) = Ask("Transfer 1 500 PLN?");
        void Refused(Action attempt)
        {
            Model.ConfirmationAttemptRefused = false;
            attempt();
            Assert.Equal(id, Model.ConfirmationId);
            Assert.True(Model.ConfirmationAttemptRefused);
        }
        void Button(InputStamp? i) => Refused(() => { Window.CurrentInput = i; Panel.AnswerConfirmation(id, true); });
        void Enter(InputStamp? i) => Refused(() => { Window.CurrentInput = i; Panel.HandleReturn(); });
        Clock.Now = shown + 0.1;
        Button(new(InputKind.Click, Clock.Now));
        Enter(new(InputKind.ReturnKey, Clock.Now));
        double now = Clock.Now = shown + 1;
        foreach (var i in new InputStamp?[] { new(InputKind.Click, now, IsSynthetic: true), null, new(InputKind.ReturnKey, now), new(InputKind.Space, now, true), new(InputKind.OtherKey, now), new(InputKind.Click, shown + 0.1), new(InputKind.Click, now - 0.9) }) Button(i);
        foreach (var i in new InputStamp?[] { new(InputKind.ReturnKey, now, IsSynthetic: true), null, new(InputKind.ReturnKey, shown - 0.05), new(InputKind.ReturnKey, shown + 0.1), new(InputKind.ReturnKey, now, true), new(InputKind.ReturnKey, now - 5), new(InputKind.OtherKey, now) }) Enter(i);
        Press(InputKind.OtherKey, synthetic: true);
        Panel.HandleEscape();
        Press(InputKind.Click, synthetic: true);
        Panel.AnswerConfirmation(id, false);
        Assert.Equal(id, Model.ConfirmationId);
        Panel.ResignKeyFocus();
        Enter(new(InputKind.ReturnKey, now));
        Press(InputKind.Click);
        Panel.AnswerConfirmation(id, false);
        Assert.False(await answer);
    }

    [Fact]
    public async Task ScreenReaderApprovesAfterTheDelayOnly()
    {
        Window.ScreenReaderRunning = true;
        var (id, answer) = Ask("Send?");
        Clock.Now += 0.1;
        Panel.AnswerConfirmation(id, true);
        Assert.Equal(id, Model.ConfirmationId);
        Clock.Now += 1;
        Panel.AnswerConfirmation(id, true);
        Assert.True(await answer);
    }

    [Fact]
    public async Task ANewerCardDeclinesTheOldOneAndOldAnswersNeverReplay()
    {
        var (first, a) = Ask("First?");
        var (second, b) = Ask("Second?");
        Assert.False(await a);
        Clock.Now += 1;
        Press(InputKind.Click);
        Panel.AnswerConfirmation(first, true);
        Assert.Equal(second, Model.ConfirmationId);
        Assert.False(Model.ConfirmationAttemptRefused);
        Panel.AnswerConfirmation(second, true);
        Assert.True(await b);
    }

    [Fact]
    public async Task CardsExpireAsDeclined()
    {
        var (id, timed) = Ask("Publish?");
        Clock.Advance(59.9);
        Assert.False(timed.IsCompleted);
        Clock.Advance(0.2);
        Assert.False(await timed);
        Panel.AnswerConfirmation(id, true);
        var (second, late) = Ask("Again?");
        Clock.Now += 60; // The timer hasn't run yet, the clock decides.
        Press(InputKind.Click);
        Panel.AnswerConfirmation(second, true);
        Assert.False(await late);
    }

    [Fact]
    public async Task CardsStayOutOfCapture()
    {
        Assert.True(Window.HiddenFromCapture);
        Studio.ShowBarInCapture = true;
        Assert.False(Window.HiddenFromCapture);
        var (id, answer) = Ask("Send 1 250 zł?");
        Assert.True(Window.HiddenFromCapture);
        Assert.True(Model.ConfirmationPrivateInCapture);
        Studio.ShowBarInCapture = false;
        Studio.ShowBarInCapture = true;
        Studio.IsManual = true;
        Preferences.HybridBar = true;
        Assert.True(Window.HiddenFromCapture);
        Press(InputKind.Click);
        Panel.AnswerConfirmation(id, false);
        Assert.False(await answer);
        Assert.False(Window.HiddenFromCapture);
        Assert.False(Model.ConfirmationPrivateInCapture);
    }

    [Fact]
    public async Task EscapeStopHideAndAConnectionChangeDecline()
    {
        var (_, a) = Ask("1"); Clock.Now += 0.05; Escape(); Assert.False(await a);
        var (_, b) = Ask("2"); Panel.Stop(); Assert.False(await b); Assert.Equal(1, App.Stops);
        var (_, c) = Ask("3"); Panel.Hide(); Assert.False(await c);
        var (_, d) = Ask("4"); Panel.AgentConnectionChanged(null); Assert.False(await d);
    }

    [Fact]
    public async Task TypedWordsDeclineAndSteer()
    {
        Panel.FocusInput();
        var (id, answer) = Ask("Send to Anna?");
        Clock.Now += 1;
        Model.Input = "   ";
        Return();
        Assert.Equal(id, Model.ConfirmationId);
        Assert.Equal("", Model.Input);
        Model.Input = "Wyślij do Jana";
        Return(synthetic: true);
        Assert.Empty(App.Submitted);
        Return();
        Assert.False(await answer);
        Assert.Equal(["Wyślij do Jana"], App.Submitted);
    }

    [Fact]
    public void AskingNeverTakesTheKeyboard()
    {
        _ = Panel.AgentConfirmAsync("Sure?");
        Assert.True(Panel.IsVisible);
        Assert.False(Panel.IsFocused);
        Assert.False(Panel.HandleGlobalEscape(), "Escape in another app doesn't answer");
        Panel.ToggleConversation();
        Assert.Equal(0, App.Toggles);
    }
}

public class PanelStateTests : PanelTest
{
    [Fact]
    public void RetryIgnoresSteers()
    {
        Start("open Edge");
        Panel.AgentSaid("Opening Edge.");
        Panel.VoiceCommitted("and search for the weather");
        Fail("Something went wrong.");
        Assert.Equal("open Edge", Model.RetryInstruction);
        Assert.Equal(BarSurface.Error, Model.Surface);
        Assert.Equal("Couldn't finish", Model.Headline.Text);
        Panel.Retry();
        Assert.Equal(["open Edge"], App.Submitted);
    }

    [Fact]
    public void ErrorWhileIdleHasNoRetry()
    {
        Panel.AgentError("The shortcut is taken.");
        Assert.Null(Model.RetryInstruction);
        Assert.Equal("Something needs attention", Model.Headline.Text);
        Model.ErrorDismissed = true;
        Assert.Equal(BarSurface.Resting, Model.Surface);
        Panel.AgentError("Another one.");
        Assert.Equal(BarSurface.Error, Model.Surface);
    }

    [Fact]
    public void SurfaceAndHeadlineFollowTheTask()
    {
        Panel.Show();
        Panel.AgentTaskStarted("open Mail");
        Panel.AgentPhaseChanged(AgentPhase.Starting);
        Assert.Equal("Starting…", Model.Headline.Text);
        Panel.AgentPhaseChanged(AgentPhase.Thinking);
        Assert.Equal(("Thinking…", false), Model.Headline);
        Panel.AgentPhaseChanged(AgentPhase.Acting);
        Panel.AgentActivity("Click #4 “New Message”");
        Assert.Equal(("Click “New Message”", true), Model.Headline);
        Assert.Equal(520, Model.Width);
        Assert.False(Model.SheetIsVisible);
        Panel.AgentSaid("Writing now.");
        Assert.True(Model.SheetIsVisible);
        Panel.NoteStopRequested();
        Finish();
        Assert.Equal((BarSurface.Finished, "Stopped"), (Model.Surface, Model.Headline.Text));
    }

    [Fact]
    public void FastActivityIsShownAtMostFourTimesASecond()
    {
        Panel.Show();
        Start("x");
        Panel.AgentActivity("a");
        Panel.AgentActivity("b");
        Panel.AgentActivity("c");
        Assert.Equal("a", Model.Activity);
        Clock.Advance(0.26);
        Assert.Equal("c", Model.Activity);
    }

    [Fact]
    public void DoubleEscapeStopsThenEscapeClearsThenHides()
    {
        Start("Open Edge");
        Panel.FocusInput();
        Escape();
        Assert.True(Model.EscapeArmed);
        Clock.Now += 0.3;
        Escape();
        Assert.Equal(1, App.Stops);
        Assert.False(Model.EscapeArmed);
        Finish();
        Type("draft");
        Escape();
        Assert.Equal("", Model.Input);
        Assert.True(Panel.IsVisible);
        Escape();
        Assert.False(Panel.IsVisible);
    }

    [Fact]
    public void ArmedEscapeExpires()
    {
        Start("x");
        Panel.FocusInput();
        Escape();
        Clock.Advance(1.05);
        Assert.False(Model.EscapeArmed);
        Escape();
        Assert.Equal(0, App.Stops);
    }

    [Fact]
    public void FinishedCollapsesUnlessHoveredAndAnAutoShownBarHides()
    {
        Start("x"); // Hidden: only the reply brings the bar back, without the keyboard.
        Finish("Done.");
        Assert.True(Panel.IsVisible);
        Assert.False(Panel.IsFocused);
        Model.IsHovered = true;
        Clock.Advance(20);
        Assert.Equal(BarSurface.Finished, Model.Surface);
        Model.IsHovered = false;
        Clock.Advance(7.5);
        Assert.Equal(BarSurface.Finished, Model.Surface);
        Clock.Advance(1);
        Assert.Equal(BarSurface.Resting, Model.Surface);
        Assert.False(Panel.IsVisible);
    }

    [Fact]
    public void HistoryKeepsTheNewest200()
    {
        for (int i = 0; i < 250; i++) Model.Append(MessageRole.User, $"m{i}");
        Assert.Equal(200, Model.Messages.Count);
        Assert.Equal("m249", Model.Messages[^1].Text);
    }

    [Fact]
    public void SendNeedsTextAndHandsTheKeyboardBack()
    {
        Panel.FocusInput();
        Type("   ");
        Return();
        Assert.Empty(App.Submitted);
        Type("open Notes");
        Return();
        Assert.Equal(["open Notes"], App.Submitted);
        Assert.Equal("", Model.Input);
        Assert.False(Panel.IsFocused);
    }

    [Fact]
    public void AMissingSetupKeepsTheDraftAndTheKeyboard()
    {
        Panel.FocusInput();
        Type("open Notes");
        App.OnSubmit = Panel.AgentNeedsAISetup;
        Return();
        Assert.Equal("open Notes", Model.Input);
        Assert.True(Panel.IsFocused);
    }

    [Fact]
    public void ToggleFocusesThenHides()
    {
        Panel.Toggle();
        Assert.True(Panel.IsFocused);
        Panel.Toggle();
        Assert.False(Panel.IsVisible);
        _ = Panel.AgentConfirmAsync("?");
        Panel.Toggle();
        Panel.Toggle();
        Assert.True(Panel.IsVisible, "a waiting question is never hidden by the shortcut");
    }

    [Fact]
    public void TheAgentsClicksUnderTheBarFallThrough()
    {
        Panel.Show();
        Window.Frame = new(-500, 8, 520, 44);
        AgentPointer.Announce(new(400, 400), 0.1);
        Assert.False(Window.ClickThrough);
        Assert.False(Panel.HoverAllowed, "no hover while the agent's pointer passes");
        AgentPointer.Announce(new(-250, 20), 0.1);
        Assert.True(Window.ClickThrough);
        Clock.Advance(0.75);
        Assert.False(Window.ClickThrough);
        Assert.True(Panel.HoverAllowed);
    }

    [Fact]
    public void DraggingStoresTheAnchorAndSettingsMoveTheBar()
    {
        Panel.DragEnded(BarAnchor.Trailing);
        Assert.Equal(BarAnchor.Trailing, Settings.BarAnchor);
        Settings.BarAnchor = BarAnchor.Leading;
        Assert.Equal(BarAnchor.Leading, Model.DisplayAnchor);
    }

    [Fact]
    public void WhatWasNotedShowsAfterTheTaskWithAWayBack()
    {
        int undone = 0;
        Panel.AgentTaskStarted("moim ulubionym jedzeniem jest pizza"); Panel.AgentPhaseChanged(AgentPhase.Thinking);
        Panel.ShowMemoryNote("Zapamiętane: pizza", () => undone++);
        Assert.False(Model.ShowsMemoryNote);
        Panel.AgentPhaseChanged(AgentPhase.Idle);
        Assert.True(Model.ShowsMemoryNote && Model.SheetIsVisible);
        Model.MemoryUndo!(); Assert.Equal(1, undone);
        Panel.AgentTaskStarted("coś innego"); Assert.Null(Model.MemoryNote);
    }

    [Fact]
    public void SetupHintButtonGoesAwayWithItsAction()
    {
        int done = 0;
        Panel.SetSetupHint("Problem", "Fix", () => done++);
        Model.SetupHintAction!();
        Assert.Equal((1, "Fix"), (done, Model.SetupHintActionTitle));
        Panel.SetSetupHint("Only text");
        Assert.Null(Model.SetupHintAction);
        Assert.Null(Model.SetupHintActionTitle);
        Panel.SetSetupHint("Choose", " ", () => { });
        Assert.Null(Model.SetupHintAction);
        Panel.SetSetupHint(null);
        Assert.Null(Model.SetupHint);
    }

    [Fact]
    public void NewThreadIsRefusedWhileBusyAndShowsANotice()
    {
        Start("x");
        Panel.RequestNewConversation();
        Assert.Equal(0, App.NewConversations);
        Finish();
        Panel.RequestNewConversation();
        Assert.Equal(1, App.NewConversations);
        Panel.ClearConversation();
        Assert.True(Model.NewThreadNotice);
        Assert.Empty(Model.Messages);
        Clock.Advance(2.6);
        Assert.False(Model.NewThreadNotice);
    }

    [Fact]
    public void KeyboardHooksFireOncePerFocus()
    {
        int will = 0, lost = 0;
        Panel.OnWillTakeKeyboard = () => will++;
        Panel.OnLostKeyboard = () => lost++;
        Panel.FocusInput();
        Panel.FocusInput();
        Assert.Equal((1, 0), (will, lost));
        Panel.ResignKeyFocus();
        Assert.Equal((1, 1), (will, lost));
    }
}

public class ComposerTests : PanelTest
{
    [Fact]
    public void SwitchingTheBarsLookTouchesNothingElse()
    {
        Panel.Show();
        Start("Jak zacząć?");
        Finish("Otwórz ustawienia.");
        Panel.FocusInput();
        Type("Szkic");
        var messages = Model.Messages.ToArray();
        Assert.True(Model.ShowsHistory);
        Preferences.HybridBar = true;
        Assert.True(Model.UsesHybridCard);
        Assert.False(Model.ShowsHistory);
        Assert.Equal("Jak zacząć?", Model.LatestQuestion?.Text);
        Model.HistoryExpanded = true;
        Assert.True(Model.ShowsHistory);
        Escape();
        Assert.False(Model.ShowsHistory);
        Assert.Equal("Szkic", Model.Input);
        Model.HistoryExpanded = true;
        Model.ShowsEffortDial = true;
        Preferences.HybridBar = false;
        Assert.False(Model.HistoryExpanded || Model.ShowsEffortDial);
        Assert.Equal(520, Model.Width);
        Panel.SetListening(true);
        Panel.SetLiveTranscript("Drugie");
        Preferences.HybridBar = true;
        Assert.Equal(474, Model.Width);
        Assert.Equal(messages[^1].Id, Model.VoiceReply?.Id);
        Assert.Equal(messages, Model.Messages);
        Assert.Empty(App.Submitted);
    }

    [Fact]
    public async Task HybridHoldIsSmallAndSafetyControlsTakePriority()
    {
        Preferences.HybridBar = true;
        Panel.Show();
        Panel.ShowLocalMessage("Zapisano.");
        Panel.SetListening(true, true);
        Assert.Equal(VoicePillShape.Size, Model.VoiceSize);
        Assert.False(Model.SheetIsVisible || Model.UsesHybridCard);
        var answer = Panel.AgentConfirmAsync("Zgoda?");
        Assert.Equal(BarSurface.Confirming, Model.Surface);
        Assert.True(Model.SheetIsVisible);
        Assert.False(Model.UsesHybridCard);
        Escape();
        Assert.False(await answer);
        Panel.SetListening(true);
        Assert.Equal("Zapisano.", Model.VoiceReply?.Text);
        Escape();
        Assert.Equal(1, App.VoiceCancels);
        Panel.SetListening(false);
        Panel.BeginVoiceTranscribing("Nowe zadanie");
        Assert.True(Model.UsesHybridCard);
        Start("Nowe zadanie");
        Assert.Null(Model.LatestReply);
        Assert.False(Model.UsesHybridCard);
        Fail("Brak dostępu");
        Assert.Equal("Nowe zadanie", Model.RetryInstruction);
    }

    [Fact]
    public void ACliNeverAnswersAnUnansweredInstruction()
    {
        Preferences.HybridBar = true;
        Panel.Show();
        Model.Append(MessageRole.User, "Pytanie");
        Model.Append(MessageRole.Agent, "Odpowiedź");
        Model.Append(MessageRole.User, "Otwórz aplikację");
        Panel.ShowClipResult("Astra: Klip", false);
        Assert.Null(Model.LatestQuestion);
        Assert.Equal("Klip", Model.LatestReply?.DisplayText);
        Model.Append(MessageRole.User, "Nowe pytanie");
        Model.Append(MessageRole.User, "Doprecyzowanie", true);
        Model.Append(MessageRole.Agent, "Wynik");
        Panel.ShowLocalMessage("Zapisano notatkę.");
        var turns = HybridTurn.Group(Model.Messages);
        Assert.Equal(["Pytanie", null, null, null, "Doprecyzowanie", null], turns.Select(t => t.Question?.Text));
        Assert.Equal(Model.Messages, turns.SelectMany(t => new[] { t.Question, t.Message }).OfType<BarMessage>());
    }

    [Fact]
    public void ATaskIsCompactOnlyWhileNothingNeedsToBeRead()
    {
        Preferences.HybridBar = true;
        Panel.Show();
        Settings.BarAnchor = BarAnchor.Leading;
        Panel.AgentTaskStarted("Sprawdź");
        Panel.AgentPhaseChanged(AgentPhase.Thinking);
        Assert.True(Model.CompactTask);
        Assert.Equal((BarAnchor.Leading, BarAnchor.Trailing), (Model.Anchor, Model.DisplayAnchor));
        Assert.True(Model.Width < 300);
        Assert.Equal("Thinking…", Model.TaskLabel);
        Panel.AgentActivity("Sprawdzam");
        Assert.Equal("Sprawdzam", Model.TaskLabel);
        Model.EscapeArmed = true;
        Assert.Contains("Esc", Model.TaskLabel);
        Model.EscapeArmed = false;
        Panel.FocusInput();
        Assert.False(Model.CompactTask);
        Assert.Equal(BarAnchor.Leading, Model.DisplayAnchor);
        Panel.ResignKeyFocus();
        Assert.True(Model.CompactTask);
        Panel.DragEnded(BarAnchor.Leading);
        Assert.Equal(BarAnchor.Leading, Model.DisplayAnchor);
        Panel.AgentSaid("Trwa.");
        Assert.False(Model.CompactTask);
        Finish();
        Assert.True(Model.UsesHybridCard);
    }

    [Fact]
    public void AStoppedTaskStaysExplicitInBothLooks()
    {
        foreach (bool hybrid in new[] { false, true })
        {
            Preferences.HybridBar = hybrid;
            Panel.Show();
            Start("Open Edge");
            Assert.Equal(hybrid, Model.CompactTask);
            Finish("Open.");
            Assert.Equal((BarOutcome.Done, hybrid), (Model.Outcome, Model.UsesHybridCard));
            Start("Close tab");
            Panel.NoteStopRequested();
            Finish();
            Assert.Equal((BarOutcome.Stopped, false), (Model.Outcome, Model.UsesHybridCard));
        }
    }

    [Fact]
    public void VoiceReplySurvivesAFollowUpWithoutBecomingItsAnswer()
    {
        Settings.VoiceCommitPause = 1.5;
        Assert.Equal("1.5 s", Model.PauseText);
        Panel.Show();
        Panel.SetListening(true);
        Start("Gdzie?");
        Panel.AgentTaskStarted("Gdzie?"); // A failed instant command retries through the model.
        Assert.Single(Model.Messages);
        Assert.Equal(BarSurface.Steering, Model.Surface);
        Panel.AgentSaid("Pod polem.");
        Panel.AgentSaid("Kliknij nazwę.");
        Finish();
        Panel.SetLiveTranscript("A jak?");
        Assert.Equal("Pod polem.\n\nKliknij nazwę.", Model.VoiceReply?.Text);
        Panel.SetListening(false);
        Panel.BeginVoiceTranscribing("A jak?");
        Assert.True(Model.SheetIsVisible);
        Start("A jak?");
        Assert.Null(Model.LatestReply);
        Assert.False(Model.SheetIsVisible);
        Finish("Obok.");
        Assert.Equal([MessageRole.User, MessageRole.Agent, MessageRole.User, MessageRole.Agent], Model.Messages.Select(m => m.Role));
        Assert.Empty(App.Submitted);
    }

    [Fact]
    public void LocalMessagesSettleVoiceAndAHiddenBarStaysHidden()
    {
        Panel.ShowLocalMessage("Pasek schowany.");
        Assert.False(Panel.IsVisible);
        Panel.Show();
        Panel.BeginVoiceTranscribing("Ustaw effort");
        Panel.ShowLocalMessage("Zmieniono.");
        Assert.Null(Model.SettlingTranscript);
        Assert.Equal((BarSurface.Finished, "Hyperglide"), (Model.Surface, Model.Headline.Text));
        Panel.FocusInput();
        Assert.Equal(BarSurface.Conversation, Model.Surface);
        Panel.Hide();
        Panel.ShowLocalMessage("Sprawdź połączenie", true);
        Assert.True(Panel.IsVisible);
        Assert.Equal(BarSurface.Error, Model.Surface);
    }

    [Fact]
    public void ATranscriptNobodyPicksUpFades()
    {
        Panel.Show();
        Panel.VoiceCommitted(" Otwórz ");
        Assert.Equal((BarSurface.Transcribing, "Otwórz"), (Model.Surface, Model.SettlingTranscript));
        Clock.Advance(3.1);
        Assert.Equal(BarSurface.Resting, Model.Surface);
    }

    [Fact]
    public void ModelAndLevelChangesKeepTheDraft()
    {
        Panel.FocusInput();
        Type("rename the file");
        Panel.SelectModel("codex/astra");
        Assert.Equal(("codex/astra", "low", 7), (Model.ModelId, Model.Effort, Model.EffortOptions.Count));
        Panel.SelectEffort("xhigh");
        Assert.Equal("xhigh", Model.Effort);
        Panel.SelectModel("openai/gpt");
        Assert.Empty(Model.EffortOptions);
        Panel.SelectModel("sonnet");
        Panel.SelectEffort("persistent"); // Not one of Claude's levels.
        Assert.Equal("medium", Model.Effort);
        Assert.Equal("rename the file", Model.Input);
        Settings.AiActivationState = AIActivationState.Unconfigured;
        Assert.Equal("", Model.ModelId);
    }
}

public class ModelCheckTests : PanelTest
{
    public ModelCheckTests() => App.ChecksModels = true;

    [Fact]
    public void NothingIsSentWhileAModelIsChecked()
    {
        foreach (bool hybrid in new[] { false, true })
        {
            Preferences.HybridBar = hybrid;
            Panel.FocusInput();
            Type("summarize");
            Panel.SelectModel("codex/astra");
            Return();
            Assert.Empty(App.Submitted);
            Assert.Equal(("codex/astra", "sonnet", "summarize"), (Model.CheckingModelId, Model.ModelId, Model.Input));
            Escape();
            Assert.Null(Model.CheckingModelId);
            Assert.True(Panel.IsVisible);
            Assert.Equal("summarize", Model.Input);
        }
        Return();
        Assert.Equal(["summarize"], App.Submitted);
    }

    [Fact]
    public void TryAgainWaitsForTheCheck()
    {
        Start("open Edge");
        Fail("down");
        Panel.SelectModel("codex/astra");
        Panel.Retry();
        Assert.Empty(App.Submitted);
        Assert.Equal("open Edge", Model.RetryInstruction);
        Panel.CancelCheck();
        Panel.Retry();
        Assert.Equal(["open Edge"], App.Submitted);
    }

    [Fact]
    public async Task EscapeOrderIsQuestionThenCheckThenVoice()
    {
        Panel.Show();
        Panel.SetListening(true);
        Panel.SelectModel("codex/astra");
        var answer = Panel.AgentConfirmAsync("Delete it?");
        Escape();
        Assert.False(await answer);
        Assert.Equal("codex/astra", Model.CheckingModelId);
        Escape();
        Assert.Null(Model.CheckingModelId);
        Assert.Equal(0, App.VoiceCancels);
        Escape();
        Assert.Equal(1, App.VoiceCancels);
    }

    [Fact]
    public void TheLevelWaitsForACheckATaskAndAClip()
    {
        Panel.SelectModel("codex/astra");
        Panel.SelectEffort("high");
        Assert.Equal("medium", Model.Effort);
        Panel.CancelCheck();
        Start("x");
        Panel.SelectEffort("high");
        Assert.Equal("medium", Model.Effort);
        Finish();
        Panel.SetClipStatus(new(ClipStage.Analyzing, "Astra", ""));
        Panel.SelectEffort("high");
        Assert.Equal("medium", Model.Effort);
        Panel.SetClipStatus(null);
        Panel.SelectEffort("high");
        Assert.Equal("high", Model.Effort);
    }

    [Fact]
    public void WordsArrivingDuringACheckWaitInTheField()
    {
        Assert.False(Panel.HoldDraftWhileCheckingModel("open Notes"));
        Panel.SelectModel("codex/astra");
        Assert.True(Panel.HoldDraftWhileCheckingModel("  open Notes  "));
        Assert.Equal("open Notes", Model.Input);
        Type("newer");
        Assert.True(Panel.HoldDraftWhileCheckingModel("open Mail"));
        Assert.Equal("newer", Model.Input);
    }

    [Fact]
    public void TheMenuFollowsTheCatalog()
    {
        Catalog.MenuSections = [new("codex", "Codex", [])];
        Catalog.Raise();
        Assert.Empty(Assert.Single(Model.ModelSections).Choices);
    }
}

public class ConnectionChangeTests : PanelTest
{
    private void EndTask(string? unsent)
    {
        Panel.AgentConnectionChanged(unsent);
        Fail("changed");
        if (unsent is not null) Panel.AgentInstructionNotSent(unsent);
    }
    public ConnectionChangeTests()
    {
        Start("SECRET question");
        Panel.AgentSaid("SECRET answer");
        Panel.AgentSaying("SECRET preview");
    }

    [Fact]
    public void NothingOfTheEarlierConversationStays()
    {
        EndTask(null);
        Assert.Equal(["changed"], Model.ShownMessages.Select(m => m.Text));
        Assert.Null(Model.RetryInstruction);
        Assert.Equal("", Model.Input);
    }

    [Fact]
    public void WordsThatWereNeverSentCanBeTriedAgain()
    {
        EndTask("my words");
        Assert.Equal(["my words", "changed"], Model.ShownMessages.Select(m => m.Text));
        Assert.Equal(("my words", "my words"), (Model.RetryInstruction, Model.Input));
        Panel.AgentConnectionChanged(null);
        Assert.Equal("", Model.Input); // Never offered to yet another account.
    }

    [Fact]
    public void ANewerDraftOrAnEditIsTheUsers()
    {
        Type("newer draft");
        EndTask("my words");
        Assert.Equal("newer draft", Model.Input);
        Type("");
        Panel.AgentInstructionNotSent("my words");
        Type("my word");
        Type("my words");
        Panel.AgentConnectionChanged(null);
        Assert.Equal("my words", Model.Input);
        Type("");
        Panel.PreserveDraftIfEmpty("for setup");
        Panel.AgentConnectionChanged(null);
        Assert.Equal("for setup", Model.Input);
    }

    [Fact]
    public void ReturnNeverSendsPutBackWordsToAnotherAccount()
    {
        Finish();
        ulong account = 5;
        Panel.CurrentConnection = () => new("codex", AccountRevision: account);
        Panel.AgentInstructionNotSent("my words");
        Return();
        Assert.Equal(["my words"], App.Submitted);
        Panel.AgentInstructionNotSent("my words");
        account = 6;
        Return();
        Assert.Single(App.Submitted);
        Assert.Equal("", Model.Input);
        Assert.Equal(MessageRole.Error, Model.Messages[^1].Role);
        Panel.AgentInstructionNotSent("my words");
        account = 7;
        Type("my words");
        Return();
        Assert.Equal(2, App.Submitted.Count);
    }
}

public class ClipTests : PanelTest
{
    [Fact]
    public void ADescriptionShowsAsFinishedAndIsNeverAnInstruction()
    {
        Panel.ShowClipResult("Astra: Film ma dwa ujęcia.", true);
        Assert.Equal(BarSurface.Finished, Model.Surface);
        Assert.True(Model.AutoShown);
        Clock.Advance(7);
        Assert.Equal(BarSurface.Finished, Model.Surface);
        Assert.Equal("", Model.Input);
        Assert.Null(Model.RetryInstruction);
        Assert.Empty(App.Submitted);
    }

    [Fact]
    public void ADescriptionReplacesAnErrorButNeverCoversATask()
    {
        Panel.Show();
        Panel.AgentError("Brak uprawnień.");
        Panel.ShowClipResult("Astra: Klip", false);
        Assert.Equal(BarSurface.Finished, Model.Surface);
        Assert.Null(Model.NewestError);
        Start("x");
        int count = Model.Messages.Count;
        Panel.ShowClipResult("Astra: Klip", false);
        Assert.Equal((count, BarSurface.Working), (Model.Messages.Count, Model.Surface));
    }

    [Fact]
    public void TheRowStaysThroughALongAnalysis()
    {
        Panel.Show();
        Panel.SetClipStatus(new(ClipStage.Recording, "Nagrywam", "", Clock.Now));
        Assert.Equal((BarSurface.Clip, false), (Model.Surface, Model.IsListening));
        Panel.SetClipStatus(new(ClipStage.Analyzing, "Analizuję", ""));
        Clock.Advance(30);
        Assert.Equal(BarSurface.Clip, Model.Surface);
        Panel.SetListening(true);
        Panel.SetClipStatus(null);
        Assert.Equal(BarSurface.Listening, Model.Surface);
    }

    [Fact]
    public void EscapeCancelsAClipAndHidingOnlyARecordingOne()
    {
        Panel.FocusInput();
        Panel.SetClipStatus(new(ClipStage.Analyzing, "", ""));
        Escape();
        Assert.Equal(1, App.VoiceCancels);
        Assert.True(Panel.IsVisible);
        Panel.Hide();
        Assert.Equal(1, App.VoiceCancels);
        Panel.Show();
        Panel.SetClipStatus(new(ClipStage.Recording, "", ""));
        Assert.True(Panel.HandleGlobalEscape());
        Panel.Hide();
        Assert.Equal(3, App.VoiceCancels);
    }
}

public class StudioTests
{
    [Fact]
    public void CuesFollowTheSettingAndPresentation()
    {
        var settings = new AppSettings();
        var studio = new StudioMode(settings, new());
        Assert.True(studio.ShouldPlayCues);
        studio.IsRecording = true;
        Assert.True(studio.IsActive);
        Assert.False(studio.ShouldPlayCues);
        studio.IsRecording = false;
        settings.PresentationMode = true;
        Assert.True(studio.IsManual && studio.IsActive);
        settings.PresentationMode = false;
        studio.SoundsEnabled = false;
        Assert.False(studio.ShouldPlayCues);
        Assert.False(studio.ShowBarInCapture);
    }

    [Fact]
    public void PreferencesPersistAndSurviveADamagedFile()
    {
        var folder = Directory.CreateTempSubdirectory("hyperglide-bar").FullName;
        try
        {
            var path = Path.Combine(folder, "bar.json");
            _ = new BarPreferences(path) { HybridBar = false, PushToTalkSounds = false };
            var again = new BarPreferences(path);
            Assert.False(again.HybridBar || again.PushToTalkSounds);
            File.WriteAllText(path, "{ broken");
            Assert.True(new BarPreferences(path).HybridBar);
            Assert.Null(again.AnimationsChoice); // Follows Windows until the user picks.
            again.Animations = false;
            Assert.False(new BarPreferences(path).Animations);
        }
        finally { Directory.Delete(folder, true); }
    }
}
