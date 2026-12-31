using System.Diagnostics;
namespace Hyperglide.Core;

// Observing, sending, and running what the model streams back.
public sealed partial class AgentController
{
    private abstract record Outgoing
    {
        public sealed record Task : Outgoing;
        public sealed record Steer : Outgoing;
        public sealed record Handoff : Outgoing;
        public sealed record Continuation(IReadOnlyList<string> ExtraFeedback) : Outgoing;
        public sealed record FormatReminder(IReadOnlyList<string> Problems) : Outgoing;
    }

    private sealed record SettleRun(SettlePlan Plan, long BatchEnded);
    private sealed record Settled(ScreenObservation Observation, int Reads, long LastReadStarted);

    private static Func<ScreenObservation, bool> ScreenshotPredicate(AgentSettings s, bool modelAsked)
    {
        var (policy, threshold) = (s.ScreenshotPolicy, s.SparseElementThreshold);
        return candidate => NeedsScreenshot(policy, modelAsked, candidate, threshold);
    }

    /// <summary>Observes and sends `outgoing`. With `settle`, a continuation looks again while the screen still matches the one its batch
    /// acted on (see SettleTracker), so a slow app isn't reported as unchanged.</summary>
    private async Task ObserveAndSendAsync(Outgoing outgoing, bool wantScreenshot, int gen, SettleRun? settle, CancellationToken cancel)
    {
        var current = settings();
        long started = Stopwatch.GetTimestamp(), readStarted = started;
        if (await ObserveOnceAsync(current, wantScreenshot, gen) is not { } observation) return;
        int? settleMs = null;
        if (settle is not null && outgoing is Outgoing.Continuation && pendingBatch.Count > 0)
        {
            // Each look again decides on the screenshot in its own pass, so the look that ends the settle already carries one under the same
            // policy and isn't read again.
            var settled = await SettleAsync(settle.Plan, lastScreenFingerprint, settle.BatchEnded, (observation, started), gen, null,
                ScreenshotPredicate(current, wantScreenshot), wantScreenshot, cancel);
            if (settled is null) return;
            if (settled.Reads > 1)
            {
                observation = settled.Observation;
                readStarted = settled.LastReadStarted;
                settleMs = Milliseconds(Stopwatch.GetElapsedTime(started, readStarted));
            }
        }
        Send(outgoing, observation, Milliseconds(Stopwatch.GetElapsedTime(readStarted)), settleMs);
    }

    /// <summary>One observation under the screenshot policy. Null when a stop or steer abandoned the task meanwhile. A screenshot the model
    /// asked for covers the whole display (not just the front window): what it looks for may be outside the window.</summary>
    private async Task<ScreenObservation?> ObserveOnceAsync(AgentSettings current, bool modelAsked, int gen)
    {
        bool upFront = ScreenshotUpFront(current.ScreenshotPolicy, modelAsked);
        // Auto: only pay for a screenshot once the element list turns out not to be enough. The perception layer decides that in the same
        // pass, right after reading the tree.
        var observation = upFront || current.ScreenshotPolicy == ScreenshotPolicy.Never
            ? await perception.ObserveAsync(upFront, modelAsked)
            : await perception.ObserveAsync(ScreenshotPredicate(current, false), false);
        if (gen != generation) return null;
        return current.ScreenshotPolicy == ScreenshotPolicy.Never ? observation with { ScreenshotJpeg = null } : observation;
    }

    /// <summary>Looks at the screen on the plan's schedule until it shows the batch's effect (or `goal` is met) or the plan runs out; the
    /// continuation and the done check share it. Looks after `first` carry a screenshot only when `screenshotIf` asks for one. Null when a
    /// stop or steer abandoned the task meanwhile.</summary>
    private async Task<Settled?> SettleAsync(SettlePlan plan, int? baseline, long batchEnded, (ScreenObservation Observation, long Started)? first, int gen,
        Func<ScreenObservation, bool>? goal, Func<ScreenObservation, bool>? screenshotIf, bool wholeDisplay, CancellationToken cancel)
    {
        var tracker = new SettleTracker(baseline, plan);
        var started = first?.Started ?? Stopwatch.GetTimestamp();
        var observation = first?.Observation ?? await perception.ObserveAsync(false);
        while (true)
        {
            if (gen != generation) return null;
            var step = tracker.Record(ScreenFingerprint.Of(observation), Stopwatch.GetElapsedTime(batchEnded), goal?.Invoke(observation));
            if (step.Wait is not { } pause) return new(observation, tracker.Reads, started);
            await Delay(pause, cancel);
            if (gen != generation) return null;
            started = Stopwatch.GetTimestamp();
            observation = await (screenshotIf is null ? perception.ObserveAsync(false, wholeDisplay) : perception.ObserveAsync(screenshotIf, wholeDisplay));
        }
    }

    /// <summary>The screen block for `observation`: the full element list, or a change list against the full list the model last saw. A new
    /// task or instruction, a format reminder and the screen after a failed or refused step (forceFull) always carry the full list.</summary>
    private string ScreenText(ScreenObservation observation, IReadOnlyList<string> feedback, bool forceFull)
    {
        bool full = forceFull || nextScreenInFull;
        nextScreenInFull = false;
        if (Interfaces is { } known) observation = observation with { Learned = known.Hints(observation, observation.Found?.Words ?? words.LastOrDefault()) };
        return screenLists.Render(observation, feedback, full, session.KeepsEarlierScreens && contextTokens < ChangeListTokenLimit).Text;
    }

    private void StopWith(string message, OutcomeKind kind, OutcomeCause cause)
    {
        ui.AgentSaid(message);
        FinishTask(new(kind, cause));
    }

    private void Send(Outgoing outgoing, ScreenObservation observation, int perceptionMs, int? settleMs = null)
    {
        // Looking at the screen took a while, and this is the last moment before it is shared.
        if (StopIfConnectionChanged(beforeSending: true)) return;
        string text;
        switch (outgoing)
        {
            case Outgoing.Task:
                if (unsentTaskInstruction is not { } instruction) return;
                // Nothing has gone out yet: the model may have stopped being ready while the screen was read.
                if (!ModelMayStart(settings()))
                {
                    RefuseModelRequest(instruction);
                    return;
                }
                // Check for local interface activation before sending to model.
                if (pendingLocalActivationInstruction is not null && Interfaces is not null)
                {
                    var localPlan = Interfaces.TryActivate(pendingLocalActivationInstruction, observation);
                    if (localPlan is not null && localPlan.Confidence >= 0.6)
                    {
                        pendingLocalActivationInstruction = null;
                        RunLocalPlan(localPlan, instruction);
                        return;
                    }
                }
                pendingLocalActivationInstruction = null;
                lastScreenFingerprint = ScreenFingerprint.Of(observation);
                text = TurnMessage.Facts(FactsToTell(conversationTurns == 0)) + TurnMessage.Context(Context(instruction)) + TurnMessage.Task(instruction, ScreenText(observation, executor.TakeFeedback(), true), conversationTurns == 0 ? Recall(instruction) : null) + Situation();
                break;
            case Outgoing.Steer:
                if (pendingSteer is not { } steer) return;
                lastScreenFingerprint = ScreenFingerprint.Of(observation);
                text = TurnMessage.Steer(steer, ScreenText(observation, executor.TakeFeedback(), true)) + Situation();
                break;
            case Outgoing.Handoff:
                if (!ModelMayStart(settings()))
                {
                    handoff = Handoff.None;
                    RefuseModelRequest(words[^1]);
                    return;
                }
                lastScreenFingerprint = ScreenFingerprint.Of(observation);
                text = TurnMessage.Facts(FactsToTell(true)) + TurnMessage.Handoff(words, ScreenText(observation, executor.TakeFeedback(), true), steps) + Situation();
                break;
            case Outgoing.Continuation continuation:
                // A step failed or was refused: the model may have misread the screen, so it gets the whole list.
                bool stepFailed = drainedFailure is not null;
                if (drainedFailure is { } failure && FailedTurnsExhausted(failure, observation))
                {
                    pendingBatch = [];
                    StopWith(L10n.Format("agent.stopped.failing", failure.Command, failure.Error), OutcomeKind.Failed, OutcomeCause.StepsFailing);
                    return;
                }
                // After a takeover the change on the screen is the user's.
                if (!stepFailed && !continuation.ExtraFeedback.Contains(TakeoverFeedback)) LearnFrom(pendingBatch, observation);
                var progress = ProgressNotes(observation, pendingBatch);
                pendingBatch = [];
                if (progress.Stop)
                {
                    StopWith(L10n.Tr("agent.stopped.repeating"), OutcomeKind.Failed, OutcomeCause.Repeating);
                    return;
                }
                text = TurnMessage.Continuation(ScreenText(observation, [.. executor.TakeFeedback(), .. continuation.ExtraFeedback, .. progress.Notes], stepFailed));
                break;
            default:
                // The next batch acts on this screen: the done check and the settle compare with it.
                lastScreenFingerprint = ScreenFingerprint.Of(observation);
                text = TurnMessage.FormatReminder(ScreenText(observation, executor.TakeFeedback(), true), ((Outgoing.FormatReminder)outgoing).Problems);
                break;
        }

        if (executor.TakeMail() is { } mail) text = TurnMessage.Mail(mail) + text;
        if (executor.TakeToolAnswers() is { } answers) text = TurnMessage.Tool(answers) + text;
        try { session.Send(text, observation.ScreenshotJpeg, null); }
        catch (Exception e) when (ClassifyError(e) == ModelSessionErrorKind.AccountChanged)
        {
            EndTaskAfterConnectionChange();
            return;
        }
        catch (Exception e)
        {
            screenLists.Reset(); // The model never got this screen.
            EndTaskWithError(e.Message);
            return;
        }
        screenForGate = observation with { ScreenshotJpeg = null };
        watch = Interfaces is { } known ? new(known, screenForGate) : null;
        NoteOpenChat(observation);
        handoff = Handoff.None;
        returnableInstruction = null;
        if (outgoing is Outgoing.Task) (returnableInstruction, unsentTaskInstruction) = (unsentTaskInstruction, null);
        else if (outgoing is Outgoing.Steer) (returnableInstruction, pendingSteer) = (pendingSteer, null);
        shown = new(launchSettings?.Connection, false);
        parser.Reset();
        turn = new() { SentAt = Stopwatch.GetTimestamp(), PerceptionMs = perceptionMs, SettleMs = settleMs };
        var running = launchSettings ?? settings();
        Perf.Sent(running.Model, EffectiveEffort() ?? running.Effort, perceptionMs);
        batchFailure = null; // TakeFeedback above also ended the executor's dropping.
        outstandingTurns++;
        conversationTurns++;
        taskTurns++;
        lastActivity = DateTimeOffset.Now;
        SetWorkingPhase(AgentPhase.Thinking);
    }

    /// <summary>Set while a batch runs: what each step of it did.</summary>
    private StepWatch? watch;
    private static readonly TimeSpan LongestGlance = TimeSpan.FromMilliseconds(400);

    public async Task ExecutorIsNextAsync(AgentAction action)
    {
        if (watch is not { } w || runsInstantly) return;
        ScreenObservation? now = null;
        if (w.Needs(action))
        {
            var glance = perception.GlanceAsync();
            if (await Task.WhenAny(glance, Task.Delay(LongestGlance)) == glance) now = await glance;
        }
        if (watch == w) w.Starts(action, now);
    }

    private void LearnFrom(IReadOnlyList<AgentAction> batch, ScreenObservation after)
    {
        var w = watch;
        watch = null;
        if (batch.Count(a => a.TouchesUI && a is not AgentAction.Move) == 1) Interfaces?.Learn(batch, screenForGate, after);
        else w?.Ends(after);
    }

    /// <summary>In Auto mode a screenshot is taken up front only when the model asked for one.</summary>
    public static bool ScreenshotUpFront(ScreenshotPolicy policy, bool modelAsked) =>
        policy == ScreenshotPolicy.Always || (policy == ScreenshotPolicy.Auto && modelAsked);

    /// <summary>Whether the message for `observation` should carry a screenshot. Auto: when the model asked, the window can't be read, or
    /// the element list (menu bar excluded) is sparser than the threshold: typical of games, canvases and some web apps. Pure.</summary>
    public static bool NeedsScreenshot(ScreenshotPolicy policy, bool modelAsked, ScreenObservation observation, int sparseThreshold) => policy switch
    {
        ScreenshotPolicy.Always => true,
        ScreenshotPolicy.Never => false,
        _ => modelAsked || !observation.AccessibilityAvailable || observation.Elements.Count(e => !e.IsMenuBarItem && !e.IsFromPicture) < sparseThreshold,
    };

    // ---- Stream events

    private sealed class TurnState
    {
        public long? SentAt;
        public int? PerceptionMs;
        /// <summary>Time spent looking again after the first look, until the screen showed the last batch's effect.</summary>
        public int? SettleMs;
        public int? FirstTokenMs, FirstActionMs;
        /// <summary>Text deltas arrived for the current message (so its full copy must not run again).</summary>
        public bool DeltasInMessage;
        public bool SawDone, SawLook, WantScreenshot, SawUIAction;
        /// <summary>The words of a `find`.</summary>
        public string? Find;
        /// <summary>A tool that only notes something ran (IsNote): the task goes on, also without another command.</summary>
        public bool SawNote;
        public AgentAction.Done? Claim;
        /// <summary>A step ran that isn't on the screen: a tool or mail.</summary>
        public bool SawOther;
        /// <summary>The first line meant as a command that could not be read.</summary>
        public Failure? Lost;
        /// <summary>Any command or prose (anything but invalid lines).</summary>
        public bool HadValidOutput;
        public readonly List<string> Invalid = [];
        /// <summary>Text of a message the CLI made up itself, usually an error notice.</summary>
        public string? SyntheticText;
        /// <summary>The service said that the plan is used up.</summary>
        public ModelEvent.UsageLimit? Limit;
        /// <summary>The text of a `confirm` that is the latest command touching the UI: it stands in for the risk gate's question about the
        /// next command when it names the same step (RiskGate.Covers).</summary>
        public string? LastConfirm;
        /// <summary>A `confirm` that waits for the next line, the step it is about: only with that at hand can the two questions become one.</summary>
        public AgentAction.Confirm? Held;
        /// <summary>`done` or `look` ended the batch: later lines are not run (`look` means "show me first").</summary>
        public string? ClosedBy;
        public int IgnoredAfterEnd;
        /// <summary>A line was refused before it ran (a missing id, an unterminated quote, an invalid line after commands): later lines are
        /// not run, since they were planned on it.</summary>
        public bool Halted;
        /// <summary>Short descriptions of the lines not run because of Halted.</summary>
        public readonly List<string> NotRun = [];
        /// <summary>The target of an `open` in this batch: later commands probably go to that app.</summary>
        public string? OpenedApp;
        /// <summary>No command touching the UI came after that `open`. A later click or key may hand off to another app on purpose
        /// (Calendar's Join opens Teams), so only then must the opened app be in front.</summary>
        public bool OpenIsLastUI;
        /// <summary>The opened app the done check expects in front.</summary>
        public string? DoneCheckApp => OpenIsLastUI ? OpenedApp : null;
        /// <summary>The commands of this turn that touch the UI (for spotting a batch that repeats without effect).</summary>
        public readonly List<AgentAction> UIActions = [];
    }

    private void Handle(ModelEvent e)
    {
        // A reply to what the earlier account was sent: neither its text nor its commands count any more. (A failure says itself what
        // happened.) MessageStop completes the last line.
        if (e is ModelEvent.TextDelta or ModelEvent.MessageStop or ModelEvent.Assistant { Synthetic: false } or ModelEvent.Result { Turn.IsError: false }
            && AcceptingStream && StopIfConnectionChanged()) return;
        if (e is ModelEvent.Result result)
        {
            HandleResult(result.Turn);
            return;
        }
        if (!AcceptingStream) return;
        switch (e)
        {
            case ModelEvent.UsageLimit limit: turn.Limit = limit; break;
            case ModelEvent.MessageStart:
                DropOpenSay();
                parser.Reset();
                turn.DeltasInMessage = false;
                break;
            case ModelEvent.TextDelta delta:
                turn.DeltasInMessage = true;
                NoteFirstToken();
                Process(parser.Stream(delta.Text));
                break;
            case ModelEvent.MessageStop:
                Process(parser.FinishStream());
                break;
            case ModelEvent.Assistant { Synthetic: true } notice:
                turn.SyntheticText = notice.Text;
                break;
            case ModelEvent.Assistant message when !turn.DeltasInMessage && message.Text.Length > 0:
                // Partial messages are missing: run the complete message instead.
                NoteFirstToken();
                Process(parser.Stream(message.Text));
                Process(parser.FinishStream());
                break;
            case ModelEvent.ThinkingDelta or ModelEvent.BlockStart { Type: "thinking" or "redacted_thinking" }:
                // The block's start counts too: a model may send a thinking block without showing any of it.
                Perf.Mark(PerfMark.FirstThinking);
                break;
        }
    }

    private void NoteFirstToken()
    {
        turn.FirstTokenMs ??= MillisecondsSince(turn.SentAt);
        Perf.Mark(PerfMark.FirstText);
    }

    /// <summary>Shows the reply being written, unless something before it in the turn hasn't happened yet (a queued click, a question) or
    /// the line won't run: then it appears when its turn comes, as a whole.</summary>
    private void ShowOpenSay(string delta)
    {
        openSay.Text += delta;
        if (!openSay.IsShown && (turn.ClosedBy is not null || turn.Halted || batchFailure is not null || turn.Held is not null || !executor.IsIdle)) return;
        if (string.IsNullOrWhiteSpace(openSay.Text)) return;
        openSay.IsShown = saidEarly = true;
        ui.AgentSaying(openSay.Text);
        Perf.Mark(PerfMark.FirstVisibleSay);
    }

    /// <summary>The line being written will not run: takes its text off the screen.</summary>
    private void DropOpenSay()
    {
        if (openSay.IsShown)
        {
            saidEarly = false;
            ui.AgentSaying(null);
        }
        openSay = ("", false);
    }

    /// <summary>Nothing more of this turn runs: takes a reply that only showed early off the screen.</summary>
    private void DropSayPreview()
    {
        DropOpenSay();
        if (!saidEarly) return;
        saidEarly = false;
        ui.AgentSaying(null);
    }

    private void Process(IEnumerable<ParserEvent> events)
    {
        foreach (var e in events)
        {
            if (!AcceptingStream) return; // A callback may have stopped or steered us.
            switch (e)
            {
                case ParserEvent.SayDelta delta: ShowOpenSay(delta.Text); break;
                case ParserEvent.SayDropped: DropOpenSay(); break;
                case ParserEvent.Result result:
                    openSay = ("", false); // Complete: the executor says it next.
                    if (!Process(result.Value)) return;
                    break;
            }
        }
    }

    /// <summary>False when the line ended the attempt.</summary>
    private bool Process(ParseResult result)
    {
        // Block unknown effects before anything else (a `done` before it, a failed or refused line, the risk gate).
        if (result is ParseResult.Command command && RefuseIfBlocked(command.Action)) return false;
        if (turn.ClosedBy is not null)
        {
            turn.IgnoredAfterEnd++;
            return true;
        }
        switch (result)
        {
            case ParseResult.Command { Action: AgentAction.Done claim }:
                turn.HadValidOutput = turn.SawDone = true;
                turn.Claim = claim;
                turn.ClosedBy = "done";
                break;
            case ParseResult.Command { Action: AgentAction.Remember note } when !turn.Halted:
                turn.HadValidOutput = true;
                OnRemember?.Invoke(note);
                break;
            case ParseResult.Command { Action: AgentAction.Look look }:
                turn.HadValidOutput = turn.SawLook = true;
                turn.WantScreenshot |= look.Screenshot;
                turn.Find = look.Find;
                turn.ClosedBy = "look";
                break;
            case ParseResult.Command { Action: var action }:
                if (turn.Halted) turn.NotRun.Add(action.ShortDescription());
                else if (batchFailure is null && ElementTargetCheck.Problem(action, screenForGate) is { } problem)
                {
                    turn.HadValidOutput = true; // A command, just not one that can run: no format reminder.
                    turn.Invalid.Add($"could not run '{action.ShortDescription()}': {problem}");
                    Halt(action.ShortDescription(), problem, IsChange(action));
                }
                else
                {
                    Enqueue(action);
                    // The model has to see it before anything else makes sense, its `done` included.
                    if (action is AgentAction.Use { Tool: var tool } && IsNote(tool)) turn.SawNote = true;
                    else if (action is AgentAction.ListMail or AgentAction.ReadMail or AgentAction.Use) (turn.SawLook, turn.ClosedBy) = (true, "look");
                }
                break;
            case ParseResult.Prose prose:
                if (turn.Halted) turn.NotRun.Add(prose.Text.TruncatedForDisplay(40));
                else Enqueue(new AgentAction.Say(prose.Text));
                break;
            case ParseResult.Invalid invalid:
                turn.Invalid.Add($"could not run '{invalid.Line}': {invalid.Reason}");
                if (invalid.Line.Any(char.IsWhiteSpace)) turn.Lost ??= new(invalid.Line.TruncatedForDisplay(40), invalid.Reason); // A lone word is chatter.
                // Later lines may depend on this one: a half-typed message must not be sent by the next `key enter`, and a step missing from
                // the middle of a batch leaves the rest aimed wrong.
                if (!turn.Halted && (turn.SawUIAction || invalid.Reason == ActionParser.UnterminatedQuoteReason)) Halt(invalid.Line.TruncatedForDisplay(40), invalid.Reason);
                break;
        }
        return true;
    }

    /// <summary>Stops running the rest of the turn's lines and refuses its `done`.</summary>
    private void Halt(string command, string error, bool isChange = true)
    {
        turn.Halted = true;
        turn.Held = null; // Its step will not run.
        batchFailure ??= new(command, error, isChange);
    }

    /// <summary>Lets the `confirm` that waited be asked, or left to the action that comes right after it (ActionExecutor).</summary>
    private void ReleaseConfirm()
    {
        if (turn.Held is not { } held) return;
        turn.Held = null;
        executor.Enqueue(held);
    }

    private void Enqueue(AgentAction action)
    {
        turn.HadValidOutput = true;
        if (batchFailure is not null)
        {
            ReleaseConfirm();
            // A command failed: the executor drops this one and reports it with the rest of the batch.
            executor.Enqueue(action);
            return;
        }
        turn.FirstActionMs ??= MillisecondsSince(turn.SentAt);
        if (action is AgentAction.Confirm asks)
        {
            ReleaseConfirm();
            (turn.Held, turn.LastConfirm) = (asks, asks.Question);
            return;
        }
        NoteWork(action);
        turn.SawOther |= action.IsMail || action is AgentAction.Use { Tool: var named } && !IsNote(named);
        // The prompt asks for `confirm` right before anything outward-facing or destructive; when the model left it out, or its confirm names
        // something else, ask the user anyway.
        if (RiskGate.Assess(action, screenForGate, turn.OpenedApp) is { } question && !(turn.LastConfirm is { } said && RiskGate.Covers(said, question)))
        {
            if (turn.Held is { } own && RiskGate.IsSameStep(own.Question, question)) turn.Held = new(own.Question + "\n" + question.Text);
            else { ReleaseConfirm(); executor.Enqueue(new AgentAction.Confirm(question.Text)); }
        }
        if (action is not AgentAction.Use { Tool: var noted } || !IsNote(noted)) ReleaseConfirm();
        HasReadForeignText |= ReadsForeignText(action);
        // What strangers wrote reaches a model only when the user spoke of it.
        if (action is AgentAction.ListMail or AgentAction.ReadMail && !MailAccount.IsMentioned(words)) executor.Enqueue(new AgentAction.Confirm(L10n.Tr("agent.mail.ask")));
        if (action.IsMail || action is AgentAction.Use { Tool: var tool } && !IsNote(tool)) turn.LastConfirm = null;
        if (action.TouchesUI)
        {
            turn.SawUIAction = true;
            turn.UIActions.Add(action);
            turn.LastConfirm = null;
            turn.OpenIsLastUI = action is AgentAction.Open;
            if (action is AgentAction.Open open) turn.OpenedApp = open.What;
        }
        executor.Enqueue(action);
        SetWorkingPhase(AgentPhase.Acting);
    }

    private void HandleResult(TurnResult result)
    {
        if (outstandingTurns == 0) return;
        lastActivity = DateTimeOffset.Now;
        if (result.ConversationTokens is > 0 and var tokens) contextTokens = tokens;
        if (ignoredTurns > 0)
        {
            // The result of a turn we interrupted.
            outstandingTurns--;
            ignoredTurns--;
            if (ignoredTurns == 0 && steerAwaitsInterruptedResult) SendPendingSteer();
            return;
        }
        Perf.TurnEnded(result);
        if (result.TerminalReason == TurnResult.OutputLimitReason)
        {
            // The reply stopped at the output limit mid-line: running that line would run a cut-off command (`click #1` of `click #12`).
            var cutOff = parser.Pending.Trim();
            DropOpenSay();
            parser.Reset();
            if (cutOff.Length > 0) turn.Invalid.Add($"your reply was cut off at the output limit, so its last line '{cutOff}' was not run; keep replies short");
        }
        else if (result.IsError)
        {
            // The task ends: a half-received last line must not run.
            DropOpenSay();
            parser.Reset();
        }
        else
        {
            int tailGeneration = generation;
            Process(parser.FinishStream());
            if (generation == tailGeneration) ReleaseConfirm();
            if (generation != tailGeneration)
            {
                // A blocked action: its stop took this turn for one still running and counted it as interrupted. This is its result: nothing
                // more of it counts.
                outstandingTurns = Math.Max(0, outstandingTurns - 1);
                ignoredTurns = Math.Max(0, ignoredTurns - 1);
                return;
            }
        }
        outstandingTurns--;
        var finished = turn;
        int gen = generation;

        // A CLI notice (e.g. "API Error: …") instead of any model output is a failure even if the result isn't flagged as one.
        bool onlyCliNotice = !string.IsNullOrEmpty(finished.SyntheticText) && !finished.HadValidOutput && finished.Invalid.Count == 0;
        if (result.IsError || onlyCliNotice)
        {
            if (result.EndedWithTheConnection)
                EndTaskAfterConnectionChange(result.Text, result.TerminalReason == TurnResult.ConnectionLostReason ? null : returnableInstruction,
                    saysSo: result.TerminalReason != TurnResult.ConnectionUnavailableReason);
            else if (OnUsageLimit is not null && (finished.Limit is not null
                || result.TerminalReason != TurnResult.ModelApiErrorReason && (TurnResult.LooksLikeUsageLimit(result.Text) || TurnResult.LooksLikeUsageLimit(finished.SyntheticText))))
            {
                limitReached = (finished.Limit?.ResetsAt, result, finished.SyntheticText);
                handoff = Handoff.Switching;
                SetWorkingPhase(AgentPhase.Thinking);
                ContinueHandoff();
            }
            else FailTurn(result, finished.SyntheticText);
            return;
        }

        LastMetrics = new(finished.FirstTokenMs, finished.FirstActionMs, MillisecondsSince(finished.SentAt), finished.PerceptionMs, finished.SettleMs);
        ui.AgentMetrics(LastMetrics);
        Launch(gen, async () =>
        {
            await executor.DrainAsync();
            if (gen == generation) TurnDrained(finished, gen);
        });
    }

    /// <summary>Every command of the finished turn ran: decide whether to finish, pause or continue.</summary>
    private void TurnDrained(TurnState finished, int gen)
    {
        // Read now: a command can fail during the drain.
        var failure = batchFailure;
        // A line that could not be read is a step that never ran: the task isn't done without it.
        if (finished.Claim is { Outcome: OutcomeKind.Done }) failure ??= finished.Lost;
        drainedFailure = null;
        if (failure is { IsChange: true }) badStep = failure;
        else if (failure is null && (finished.SawOther || finished.UIActions.Any(ChangesScreen))) badStep = null;
        if (failure is null && finished.SawUIAction)
        {
            consecutiveFailedTurns = 0;
            lastFailure = null;
        }
        var current = settings();
        List<string> notYet = [];
        // Who says that it failed is believed.
        if (finished.Claim is { } claim && (failure is null || claim.Outcome != OutcomeKind.Done))
        {
            bool unseen = failure is null && claim.Outcome != OutcomeKind.Failed && finished.UIActions.Any(ChangesScreen);
            if (failure is null && claim.Outcome == OutcomeKind.Done && finished.SawUIAction
                && (IsLoneOpen(finished) || DoneCheck.NeedsCheck(finished.UIActions[^1], finished.DoneCheckApp, screenForGate?.FocusedElement))) { VerifyDone(finished, gen); return; }
            if (stepCount < current.MaxStepsPerTask) notYet = NotYet(unseen, claim);
            else if (unseen && !lookedAgain && claim.Outcome == OutcomeKind.Done) { FinishTask(new(OutcomeKind.Unsure, OutcomeCause.NotSeen)); return; }
            if (notYet.Count == 0) { FinishAsClaimed(claim); return; }
        }
        List<string> problems = [.. notYet, .. finished.Invalid, .. SkippedLineNotes(finished, failure)];
        bool onlyInvalid = finished.Invalid.Count > 0 && !finished.HadValidOutput;
        if (!((failure is not null && !onlyInvalid) || finished.SawUIAction || finished.SawLook || finished.SawNote || notYet.Count > 0 || (onlyInvalid && formatRetries < 1)))
        {
            if (onlyInvalid) StopWith(L10n.Tr("agent.error.invalid_commands"), OutcomeKind.Failed, OutcomeCause.BadFormat);
            else FinishAsClaimed(null); // Only say, annotations or prose: the model answered.
            return;
        }
        if (stepCount >= current.MaxStepsPerTask)
        {
            ui.AgentSaid(L10n.Format("agent.paused.max_steps", stepCount.ToString(CultureInfo.InvariantCulture)));
            lastTaskHitStepLimit = true;
            FinishTask(new(OutcomeKind.Failed, OutcomeCause.StepLimit), keepFeedback: true); // "keep going" should still hear what the last batch did.
            return;
        }
        stepCount++;
        Outgoing outgoing;
        if (onlyInvalid)
        {
            formatRetries++;
            outgoing = new Outgoing.FormatReminder(problems);
        }
        else
        {
            outgoing = new Outgoing.Continuation(problems);
            drainedFailure = failure; // Judged with the screen read after the batch (FailedTurnsExhausted), when it goes out.
        }
        pendingBatch = finished.UIActions;
        long batchEnded = Stopwatch.GetTimestamp();
        int firstLookMs = finished.SawUIAction ? Math.Max(0, current.SettleDelayMs) : 0;
        // Look again while the screen looks unchanged, unless nothing in the batch would show, a command failed (the model hears about that
        // anyway), or the element tree can't show the effect: those looks would only run to the cap.
        bool sparse = screenForGate is null || NeedsScreenshot(ScreenshotPolicy.Auto, false, screenForGate, current.SparseElementThreshold);
        var settle = !onlyInvalid && failure is null && SettleTracker.ExpectsVisibleChange(finished.UIActions) && SettleTracker.TreeCanShowEffect(finished.UIActions, sparse)
            ? new SettleRun(new(SettleRechecks, SettleQuiet, finished.UIActions.Any(a => a is AgentAction.Open) ? SettleCapAfterOpen : SettleCap), batchEnded) : null;
        LaunchLook(gen, async cancel =>
        {
            // Let the UI catch up before looking; a stop or steer abandons this via the generation.
            if (firstLookMs > 0) await Delay(TimeSpan.FromMilliseconds(firstLookMs), cancel);
            if (gen != generation) return;
            perception.Wanted = finished.Find;
            try { await ObserveAndSendAsync(outgoing, finished.WantScreenshot, gen, settle, cancel); }
            finally { perception.Wanted = null; }
        });
    }

    /// <summary>Feedback about lines of the turn that were not run: after a refused line, and after `done` or `look`.</summary>
    private static List<string> SkippedLineNotes(TurnState finished, Failure? failure)
    {
        var notes = new List<string>();
        if (finished.NotRun.Count > 0)
            notes.Add($"{finished.NotRun.Count} later line(s) were not run because an earlier one could not run: {string.Join("; ", finished.NotRun.Take(5))}");
        if (finished.IgnoredAfterEnd > 0)
            notes.Add($"{finished.IgnoredAfterEnd} line(s) after {finished.ClosedBy} were not run{(finished.ClosedBy == "look" ? ": write commands after you see the new screen" : "")}");
        if (finished.SawDone && failure is not null)
            notes.AddRange([$"your done was not accepted because “{failure.Command}” did not run; compare the screen with what was asked", IfNot]);
        return notes;
    }

    // ---- Checking done

    /// <summary>A `done` after a click, Return or `open`: look until the screen shows the effect (or a short timeout), then show it to the
    /// model, which hasn't seen it, or tell it why the done was not accepted: one of the two, once in a task (NotYet). A lone `open` that
    /// worked finishes at once. This is the turn's only settle: the first look comes SettleDelayMs after the batch, and the timeout counts from there too.</summary>
    private void VerifyDone(TurnState finished, int gen)
    {
        var current = settings();
        var before = lastScreenFingerprint;
        long batchEnded = Stopwatch.GetTimestamp();
        var openedApp = finished.DoneCheckApp;
        // The app the executor's `open` actually brought forward: matched by process, whatever its localized name.
        var openedPid = openedApp is null ? null : executor.OpenedAppPid;
        var focused = screenForGate?.FocusedElement;
        var plan = new SettlePlan([DoneCheckInterval], null, DoneCheckTimeout);
        string? Refusal(ScreenObservation o) => DoneCheck.Refusal(finished.UIActions[^1], before, o, openedApp, openedPid, focused, current.SparseElementThreshold);
        bool isLone = IsLoneOpen(finished);
        bool IsShown(ScreenObservation o) => Refusal(o) is null && (!isLone || ShowsOpened(finished, before, o));
        LaunchLook(gen, async cancel =>
        {
            if (current.SettleDelayMs > 0) await Delay(TimeSpan.FromMilliseconds(current.SettleDelayMs), cancel);
            if (gen != generation || await SettleAsync(plan, before, batchEnded, null, gen, IsShown, null, false, cancel) is not { } check) return;
            LearnFrom(finished.UIActions, check.Observation);
            List<string> notes;
            if (Refusal(check.Observation) is { } refusal)
            {
                if (lookedAgain)
                {
                    StopWith(L10n.Tr("agent.done.uncertain"), OutcomeKind.Unsure, OutcomeCause.NoEffect); // Also drops the batch's feedback, so it can't reach the next task.
                    return;
                }
                lookedAgain = true;
                notes = [$"You wrote done, but {refusal}. Look at the screen: if the task already took effect, reply with done alone; otherwise try another way.", IfNot];
            }
            else if (!lookedAgain && stepCount >= current.MaxStepsPerTask && !(isLone && IsShown(check.Observation)))
            {
                FinishTask(new(OutcomeKind.Unsure, OutcomeCause.NotSeen));
                return;
            }
            else if ((notes = NotYet(!(isLone && IsShown(check.Observation)), finished.Claim!)).Count == 0)
            {
                FinishAsClaimed(finished.Claim);
                return;
            }
            stepCount++;
            pendingBatch = []; // What it did is learned from above, and a refusal already says that nothing changed.
            var outgoing = new Outgoing.Continuation([.. notes, .. finished.Invalid, .. SkippedLineNotes(finished, null)]);
            // The check looked without a screenshot; this message may need one.
            if (NeedsScreenshot(current.ScreenshotPolicy, false, check.Observation, current.SparseElementThreshold)) await ObserveAndSendAsync(outgoing, false, gen, null, cancel);
            else Send(outgoing, check.Observation, Milliseconds(Stopwatch.GetElapsedTime(check.LastReadStarted)));
        });
    }
}
