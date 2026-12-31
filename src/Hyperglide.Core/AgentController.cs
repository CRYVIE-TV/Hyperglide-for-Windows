using System.Diagnostics;
namespace Hyperglide.Core;

/// <summary>The agent loop: observe the screen → send it to the model → run each streamed command the moment its line arrives → observe
/// again, until the model writes `done` (or answers, or the user stops it).
/// Everything runs on one SynchronizationContext (the WPF dispatcher). Asynchronous steps (observing, draining the executor, waiting for
/// a confirmation, settling) are tagged with a task generation; Stop, steering and errors bump it, so work belonging to an older task can
/// never act on a newer one.</summary>
public sealed partial class AgentController : IActionExecutorDelegate
{
    private AgentPhase phase = AgentPhase.Idle;
    /// <summary>Every change is reported to IAgentUI.AgentPhaseChanged and OnPhaseChange.</summary>
    public AgentPhase Phase
    {
        get => phase;
        private set
        {
            if (phase == value) return;
            phase = value;
            ui.AgentPhaseChanged(value);
            OnPhaseChange?.Invoke(value);
        }
    }

    public Action<AgentPhase>? OnPhaseChange { get; set; }
    public TurnMetrics? LastMetrics { get; private set; }

    private readonly IModelSession session;
    private readonly IPerceiving perception;
    private readonly IActionExecuting executor;
    private readonly IAgentUI ui;
    private readonly Func<AgentSettings> settings;
    private readonly Func<AgentSettings, ModelLaunchConfig?>? launchConfig;

    // ---- Task state

    /// <param name="IsChange">The step was to change something: without it the task may not be done.</param>
    private sealed record Failure(string Command, string Error, bool IsChange = true);

    private int generation;
    private int stepCount;
    private int formatRetries;
    /// <summary>Progress tracking within a task: the screen the last commands acted on, those commands, and how many batches in a row
    /// repeated the previous one without changing the screen.</summary>
    private int? lastScreenFingerprint;
    private IReadOnlyList<AgentAction> lastBatch = [], pendingBatch = [];
    private int repeatStreak;
    /// <summary>The task's first message, until it has been sent (a steer before then folds into it).</summary>
    private string? unsentTaskInstruction;
    private string? pendingSteer;
    /// <summary>A steer is waiting for the interrupted turn's result before it is sent.</summary>
    private bool steerAwaitsInterruptedResult;
    private CancellationTokenSource? steerTimeout;
    private AgentPhase? phaseBeforeConfirm;
    /// <summary>A background lookup for the CLI is running.</summary>
    private bool resolvingCli;
    /// <summary>The task's first message waits for that lookup.</summary>
    private bool taskAwaitsCli;
    /// <summary>The screen the live turn's commands refer to (for the risk gate; no screenshot kept).</summary>
    private ScreenObservation? screenForGate;
    /// <summary>The first command of the live turn that failed or was refused before it ran, and why. The rest of the batch is dropped (by
    /// the executor, see BatchDrop, or here for refused lines), and a `done` in that turn doesn't count. Reset when the next message goes out.</summary>
    private Failure? batchFailure;
    /// <summary>Turns in a row that had a failure and made no progress; the task stops at MaxFailedTurns.</summary>
    private int consecutiveFailedTurns;
    /// <summary>The failure of the last turn that had one, to tell a repeat from a new problem.</summary>
    private Failure? lastFailure;
    /// <summary>The failure of the batch whose continuation is being prepared; judged once its screen is read.</summary>
    private Failure? drainedFailure;
    /// <summary>Ends the waits of the look (and settle) after a batch, a done check, or the first look of a task or steer. A look already
    /// under way finishes on its own and is dropped by its generation.</summary>
    private CancellationTokenSource? look;

    /// <summary>The last instant scroll, so "again" can repeat it.</summary>
    private (DateTimeOffset At, int Dy)? lastInstantScroll;
    /// <summary>The full element list the model last saw, so later screens can go out as change lists.</summary>
    private readonly ScreenListMemory screenLists = new();
    /// <summary>The next screen goes out with its full element list (after the user took over).</summary>
    private bool nextScreenInFull;
    /// <summary>An action failed during an instant command, so the task falls back to the model.</summary>
    private bool instantRunFailed;

    // ---- Turn bookkeeping
    // A session handles messages strictly in order, so stream events always belong to the oldest turn that has no result yet. Interrupted
    // turns stay counted until their result arrives; while the oldest outstanding turn is an ignored one, every stream event is dropped.

    private int outstandingTurns, ignoredTurns;
    /// <summary>A turn whose output we act on is running.</summary>
    private bool TurnInFlight => outstandingTurns > ignoredTurns;
    /// <summary>Stream events currently belong to the live turn.</summary>
    private bool AcceptingStream => outstandingTurns > 0 && ignoredTurns == 0;

    private readonly StreamingActionParser parser = new();
    private TurnState turn = new();
    /// <summary>The `say` line being written, and whether its text is on show.</summary>
    private (string Text, bool IsShown) openSay = ("", false);
    /// <summary>A `say` shown while it was written hasn't run yet (ExecutorDidSay).</summary>
    private bool saidEarly;

    // ---- Conversation state

    private int conversationTurns;
    /// <summary>Size of the conversation after the latest turn, from the usage report (0 if unknown).</summary>
    private int contextTokens;
    /// <summary>The last task stopped at the step limit, so the next one is probably "keep going".</summary>
    private bool lastTaskHitStepLimit;
    private DateTimeOffset? lastActivity;
    /// <summary>Launch-relevant settings changed while busy; restart before the next task.</summary>
    private bool needsRestart;
    /// <summary>The settings the current process was launched with (null if unknown).</summary>
    private AgentSettings? launchSettings;
    /// <summary>The user's words in the newest message handed to the session: if it refuses them because the account changed, the user gets
    /// the text back. They are never sent to the new account by themselves.</summary>
    private string? returnableInstruction;
    /// <summary>The connection there was when the task started, the one its instruction was meant for.</summary>
    private ConnectionIdentity? taskConnection;

    /// <summary>IsForeign: that account is gone, or its process is and nothing proves whose the next one will be, whatever the identity says.</summary>
    private sealed record Shown(ConnectionIdentity? Connection, bool IsForeign);
    /// <summary>What the UI still shows of the conversation was said on this connection; null once there is nothing.</summary>
    private Shown? shown;

    /// <summary>IsProven: a later change of account would be noticed. MayReturn: the words haven't been given back yet and weren't seen meant
    /// for an account that is gone; they come back to the user at most once (MayRepeatWhatIsShown).</summary>
    private sealed record Unsent(string Text, ConnectionIdentity? Connection, bool IsProven, bool MayReturn);
    /// <summary>The last task's instruction, when it ended with an error before that was sent, and the connection it was meant for.</summary>
    private Unsent? lastUnsent;
    /// <summary>How often the session's process ended by itself.</summary>
    private int processLosses;
    /// <summary>The executor still holds the last batch's results for "keep going" (the step limit).</summary>
    private bool keepsFeedback;
    /// <summary>The commands of a request that needed no model are running: the model's connection has no part in it.</summary>
    private bool runsInstantly;

    /// <summary>The connection a running task was started with; its key and address must not change until it ends.</summary>
    public ConnectionIdentity? ConnectionInUse => Phase.IsBusy ? launchSettings?.Connection : null;

    // ---- Limits

    internal static readonly TimeSpan StaleConversationInterval = TimeSpan.FromMinutes(15);
    /// <summary>Every turn re-reads the whole conversation (a full screen per turn), so a long one slows down the first token. A new task
    /// starts a fresh conversation past these limits.</summary>
    internal const int MaxConversationTurns = 20, MaxConversationTokens = 50_000;
    /// <summary>Even "keep going" after the step limit starts afresh past this, well before the context window fills up.</summary>
    internal const int HardConversationTokens = 150_000;
    internal const int MaxFailedTurns = 3;
    /// <summary>Past this conversation size every screen goes out in full: a CLI may compact the conversation as it nears its context window,
    /// and a change list must never build on a full list that was summarized away.</summary>
    internal const int ChangeListTokenLimit = 100_000;
    /// <summary>How long a steer waits for the interrupted turn's result before it is sent anyway.</summary>
    internal TimeSpan SteerResultTimeout { get; set; } = TimeSpan.FromMilliseconds(1500);
    /// <summary>How long a done check waits for the screen to show the last command's effect, and how often it looks. Both count from the
    /// end of the batch, first look (SettleDelayMs) included: the check is the settle.</summary>
    internal TimeSpan DoneCheckTimeout { get; set; } = TimeSpan.FromMilliseconds(1500);
    internal TimeSpan DoneCheckInterval { get; set; } = TimeSpan.FromMilliseconds(150);
    /// <summary>When the first look after a batch still shows the screen the batch acted on, look again after these waits (the last
    /// repeats) until it changes, then until two looks match, within the cap (see SettleTracker).</summary>
    internal IReadOnlyList<TimeSpan> SettleRechecks { get; set; } = [TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500)];
    internal TimeSpan SettleQuiet { get; set; } = TimeSpan.FromMilliseconds(100);
    internal TimeSpan SettleCap { get; set; } = TimeSpan.FromMilliseconds(1000);
    /// <summary>An app being opened or brought to the front can take longer.</summary>
    internal TimeSpan SettleCapAfterOpen { get; set; } = TimeSpan.FromMilliseconds(1500);

    // ---- Set by the app

    /// <summary>The AppId of the app that would get an instant command's keys: null when unknown or when Hyperglide itself is in front, so
    /// app-specific shortcuts go to the model.</summary>
    public Func<string?> FrontmostAppId { get; set; } = () => null;
    /// <summary>Whether Hyperglide itself is the foreground app (after Settings, say): instant key shortcuts would land in its own windows,
    /// so those requests go to the model.</summary>
    public Func<bool> FrontmostIsSelf { get; set; } = () => false;
    /// <summary>The reasoning level the selected model really runs with, for Perf (Codex models have their own). Null: the settings' effort.</summary>
    public Func<string?> EffectiveEffort { get; set; } = () => null;
    /// <summary>Whether the model may be used now, besides an activated AI; synchronous, no I/O. Asked after local and instant commands,
    /// again right before a task's first message, and before any process is launched. A running task is not asked again.</summary>
    public Func<AgentSettings, bool> MayStartAI { get; set; } = _ => true;
    /// <summary>Finds the CLI in the background, so the session's next Start finds it. Returns whether it was found.</summary>
    public Func<AgentSettings, Task<bool>> LocateCli { get; set; } = _ => Task.FromResult(false);
    /// <summary>Tells the session's exceptions apart. The default knows ModelSessionException only.</summary>
    public Func<Exception, ModelSessionErrorKind> ClassifyError { get; set; } = e => (e as ModelSessionException)?.Kind ?? ModelSessionErrorKind.Other;
    /// <summary>Hears what went wrong where the user isn't told (a failed prewarm). Never carries typed text or screen contents.</summary>
    public Action<string>? Log { get; set; }
    /// <summary>The model's plan is used up (until then, when known): changes the settings to another model. Null once that is done; else why not, "" when
    /// none is wanted. The task then goes on there.</summary>
    public Func<DateTimeOffset?, Task<string?>>? OnUsageLimit { get; set; }
    /// <summary>What was said in earlier conversations, given the request that opens a new one.</summary>
    public Func<string, string?> Recall { get; set; } = _ => null;
    /// <summary>What the user had him remember for good: told once in a conversation, and again when it has changed.</summary>
    public Func<string?> Facts { get; set; } = () => null;
    /// <summary>What the assistant's other parts tell the model about a task that begins.</summary>
    public Func<string, string?> Context { get; set; } = _ => null;
    /// <summary>The model proposes something to remember; whether it is kept is decided there.</summary>
    public Action<AgentAction.Remember>? OnRemember { get; set; }
    private string? toldFacts;
    private string? FactsToTell(bool anew)
    {
        var known = Facts();
        if (!anew && known == toldFacts) return null;
        bool gone = !anew && known is null;
        toldFacts = known;
        return gone ? "Nothing any more: forget what stood here before." : known;
    }
    /// <summary>A tool that only notes something: its line doesn't end the batch, for nothing depends on its answer.</summary>
    public Func<string, bool> IsNote { get; set; } = _ => false;
    /// <summary>A tool that changes nothing: when it fails, the answer is all there is to the task.</summary>
    public Func<string, bool> OnlyReads { get; set; } = _ => false;
    /// <summary>For the log of all actions.</summary>
    public Action<LogKind, string>? OnLog { get; set; }
    /// <summary>What controls turned out to do. Null: nothing is learned.</summary>
    public InterfaceMemory? Interfaces { get; set; }
    /// <summary>Times each request.</summary>
    public PerfTrace Perf { get; set; } = PerfTrace.Shared;

    internal const string TakeoverFeedback = "The user took over the mouse and keyboard: your commands that hadn't run yet were dropped, "
        + "and the screen may have changed. Check it before you continue.";

    /// <param name="settings">Read live, whenever they are needed.</param>
    /// <param name="launchConfig">What a restarted session is launched with; null (or a null result) leaves it to the session.</param>
    public AgentController(IModelSession session, IPerceiving perception, IActionExecuting executor, IAgentUI ui, Func<AgentSettings> settings,
        Func<AgentSettings, ModelLaunchConfig?>? launchConfig = null)
    {
        (this.session, this.perception, this.executor, this.ui, this.settings, this.launchConfig) = (session, perception, executor, ui, settings, launchConfig);
        executor.Delegate = this;
        session.EventHandler = Handle;
        session.TerminationHandler = _ => SessionTerminated();
    }

    // ---- Public API

    /// <summary>Starts the model's process ahead of the first task (costs no tokens).</summary>
    public void Prewarm()
    {
        // Never under a running task: one whose process just died must not go on in a new one.
        if (!ModelMayStart(settings()) || Phase.IsBusy || session.IsRunning) return;
        try { StartPrewarmed(); }
        catch (Exception e) when (ClassifyError(e) == ModelSessionErrorKind.CliNotFound) { ResolveCliInBackground(); }
        catch (Exception e) { Log?.Invoke("Prewarm failed: " + e.Message); }
    }

    private void StartPrewarmed()
    {
        MarkShownForeign(); // Said to a process that is gone; the new one can't tell any more.
        session.Start();
        ResetConversation();
        launchSettings = settings();
        needsRestart = false;
    }

    /// <summary>What the model has to know about how the user gives the instruction; goes along with it.</summary>
    public Func<string?>? OnInstruction { get; set; }
    private string Situation() => OnInstruction?.Invoke() is { } note ? "\n\n" + note : "";

    /// <summary>A new task when idle; otherwise steers the running task toward the new instruction.</summary>
    public void Submit(string instruction, InputSource source)
    {
        var text = instruction.Trim();
        if (text.Length == 0) return;
        Perf.AgentAccepted(source == InputSource.Voice, text.Length);
        if (Phase.IsBusy) Steer(text); else StartTask(text);
    }

    public void Stop() => Stop(new(OutcomeKind.Stopped, OutcomeCause.User));
    private void Stop(TaskOutcome outcome)
    {
        if (Phase.IsBusy) Over(outcome);
        generation++;
        CancelLook();
        DropSayPreview();
        executor.CancelAll();
        // Results and skip notes of the stopped batch must not reach the next task's first screen.
        executor.TakeFeedback();
        executor.TaskEnded();
        executor.IsPaused = false;
        batchFailure = null;
        ClearSteer();
        unsentTaskInstruction = returnableInstruction = null;
        pendingLocalActivationInstruction = null;
        taskAwaitsCli = false;
        phaseBeforeConfirm = null;
        handoff = Handoff.None;
        InterruptLiveTurn();
        Phase = AgentPhase.Idle;
        ui.AgentActivity(null);
        Perf.FinishAgent(PerfOutcome.Stopped);
    }

    private bool InterruptLiveTurn()
    {
        if (!TurnInFlight) return false;
        ignoredTurns++;
        session.Interrupt();
        return true;
    }

    /// <summary>Stops and continues with a fresh process (pre-warmed when possible), or none while the model may not start.</summary>
    public void NewConversation()
    {
        Stop();
        bool restarted = false;
        var current = settings();
        if (ModelMayStart(current))
        {
            try
            {
                Restart(current);
                launchSettings = current;
                restarted = true;
            }
            catch (Exception e) { Log?.Invoke("Restart failed: " + e.Message); }
        }
        if (!restarted)
        {
            // Never keep the old conversation alive by accident; the next task launches anew.
            session.Shutdown();
            launchSettings = null;
        }
        ResetConversation();
        needsRestart = false;
        shown = null;
    }

    private void Restart(AgentSettings current) => session.Restart(launchConfig?.Invoke(current));

    /// <summary>The user grabbed the mouse or keyboard. Everything queued or still streaming was planned for the screen as it was, so it is
    /// dropped, the live turn is interrupted, and the task carries on from a fresh look at the screen in UserResumed. Ignored while
    /// confirming (the user is answering the prompt) or when not busy.</summary>
    public void UserTookOver()
    {
        if (!Phase.IsBusy || Phase.Kind is AgentPhaseKind.Paused or AgentPhaseKind.Confirming) return;
        generation++;
        CancelLook();
        DropSayPreview();
        executor.CancelAll();
        watch = null; // From here on the changes are the user's.
        executor.IsPaused = true;
        batchFailure = drainedFailure = badStep = null; // What failed may be what the user does now.
        InterruptLiveTurn();
        // A steer waiting for its interrupted turn goes out on resume instead, with a fresh look.
        steerAwaitsInterruptedResult = false;
        CancelSteerTimeout();
        // The interrupted turn may not have been kept whole: the screen after the takeover goes out in full.
        nextScreenInFull = true;
        Phase = AgentPhase.Paused;
    }

    /// <summary>The user let go: look at the screen again and continue from there.</summary>
    public void UserResumed()
    {
        if (Phase.Kind != AgentPhaseKind.Paused) return;
        executor.IsPaused = false;
        if (runsInstantly)
        {
            FinishTask(new(OutcomeKind.Stopped, OutcomeCause.User)); // Its commands were dropped, and the model's conversation is about something else.
            return;
        }
        if (taskAwaitsCli)
        {
            Phase = AgentPhase.Starting; // The first message goes out once the CLI is found.
            return;
        }
        if (handoff != Handoff.None) { Phase = AgentPhase.Thinking; ContinueHandoff(); return; }
        Outgoing outgoing = unsentTaskInstruction is not null ? new Outgoing.Task() : pendingSteer is not null ? new Outgoing.Steer() : new Outgoing.Continuation([TakeoverFeedback]);
        Phase = session.IsRunning ? AgentPhase.Thinking : AgentPhase.Starting;
        LookAndSend(outgoing);
    }

    /// <summary>Applies new settings: restarts the process right away when idle, or before the next task when busy. Settings that don't
    /// affect the process (steps, screenshots…) take effect on the next turn without dropping the conversation.</summary>
    public void SettingsChanged()
    {
        var current = settings();
        if (launchSettings is { } launched && SameLaunchSettings(launched, current)) { needsRestart = false; return; }
        needsRestart = Phase.IsBusy;
        if (needsRestart || !session.IsRunning) return; // The next Start reads the new configuration.
        // The new conversation can't tell any more that the account changed during this one.
        if (session.AccountMayHaveChanged)
        {
            MarkShownForeign();
            // MayReturn: seen meant for an account that is gone.
            lastUnsent = lastUnsent is { } u ? u with { IsProven = false, MayReturn = u.MayReturn && !session.AccountHasChanged } : null;
        }
        if (!ModelMayStart(current))
        {
            needsRestart = true; // Nothing is launched for a model that may not start; the next task restarts.
            return;
        }
        try
        {
            Restart(current);
            launchSettings = current;
        }
        catch (Exception e)
        {
            session.Shutdown();
            launchSettings = null;
            Log?.Invoke("Restart after a settings change failed: " + e.Message);
        }
        ResetConversation();
    }

    // ---- IActionExecutorDelegate

    public void ExecutorWillPerform(AgentAction action, string description)
    {
        // The last moment before the effect, after any wait. Refusing cancels the queue, this action included.
        if (RefuseIfBlocked(action) || StopIfConnectionChanged()) return;
        if ((action.TouchesUI || action is AgentAction.SendMail or AgentAction.Use) && !runsInstantly) steps.Add(description);
        if (action.TouchesUI || action.IsMail || action is AgentAction.Use) OnLog?.Invoke(LogKind.Step, action is AgentAction.Type or AgentAction.Set or AgentAction.Key ? action.UiDescriptionWithoutText() : description);
        ui.AgentActivity(description);
    }

    public void ExecutorDidFail(AgentAction action, string error)
    {
        OnLog?.Invoke(LogKind.Failed, action.UiDescriptionWithoutText() + " – " + error);
        if (ConsentGuard.IsConsentStop(error))
        {
            instantRunFailed = false;
            Stop(new(OutcomeKind.Failed, OutcomeCause.Changed, error));
            ui.AgentSaid(error);
            return;
        }
        instantRunFailed = true;
        if ((action.TouchesUI || action is AgentAction.SendMail or AgentAction.Use) && !runsInstantly && steps.Count > 0) steps[^1] += " (failed)";
        // The executor drops the rest of the batch; the model hears about it through TakeFeedback in the next screen, and this turn's
        // `done` doesn't count.
        if (BatchDrop.FailureDropsRest(action)) batchFailure ??= new(action.ShortDescription(), error, IsChange(action));
        var what = action.UiDescriptionWithoutText();
        ui.AgentActivity(L10n.Format("agent.activity.failed", what.Length == 0 ? "" : what[..1].ToLowerInvariant() + what[1..], error));
    }

    public async Task<bool> ExecutorNeedsConfirmationAsync(string message)
    {
        if (!Phase.IsBusy) return false; // The task ended as the question came up.
        int gen = generation;
        if (Phase != AgentPhase.Confirming) phaseBeforeConfirm = Phase;
        Phase = AgentPhase.Confirming;
        OnLog?.Invoke(LogKind.Question, message);
        bool approved = await ui.AgentConfirmAsync(message);
        OnLog?.Invoke(approved ? LogKind.Approved : LogKind.Declined, "");
        if (gen != generation) return false;
        var restored = phaseBeforeConfirm ?? AgentPhase.Acting;
        phaseBeforeConfirm = null;
        if (!approved)
        {
            // Ends the task now, even if the model is still streaming more commands.
            Stop(new(OutcomeKind.Stopped, OutcomeCause.Declined));
            ui.AgentSaid(L10n.Tr("agent.confirm.stopped"));
            return false;
        }
        // The answer was about a step the earlier account's model asked for.
        if (StopIfConnectionChanged()) return false;
        Phase = restored;
        return true;
    }

    public void ExecutorDidSay(string text)
    {
        if (!Phase.IsBusy) return; // The task ended just before the reply's turn came.
        saidEarly = false;
        steps.Add($"told the user: {text.TruncatedForDisplay(300)}");
        (endedWithQuestion, saidAt) = (text.TrimEnd().EndsWith('?'), Stopwatch.GetTimestamp());
        ui.AgentSaid(text);
        Perf.Mark(PerfMark.FirstVisibleSay);
    }

    // ---- Starting and steering

    /// <summary>Starts `work` later on this SynchronizationContext, never inside the current call. An unexpected error ends the task it
    /// belongs to instead of leaving it hanging.</summary>
    private async void Launch(int gen, Func<Task> work)
    {
        await Task.Yield();
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log?.Invoke($"The agent loop failed: {e.GetType().Name}");
            if (gen == generation && Phase.IsBusy) EndTaskWithError(e.Message);
        }
    }

    private static async Task Delay(TimeSpan time, CancellationToken cancel)
    {
        try { await Task.Delay(time, cancel); } catch (OperationCanceledException) { }
    }

    private void LaunchLook(int gen, Func<CancellationToken, Task> work)
    {
        CancelLook();
        look = new();
        var token = look.Token;
        Launch(gen, () => work(token));
    }

    private void LookAndSend(Outgoing outgoing)
    {
        int gen = generation;
        LaunchLook(gen, cancel => gen == generation ? ObserveAndSendAsync(outgoing, false, gen, null, cancel) : Task.CompletedTask);
    }

    /// <summary>Runs a request the instant-command grammar understood, without a model turn. If any command fails (an app name that isn't
    /// installed, say), the request goes to the model with that feedback.</summary>
    private void RunInstant(IReadOnlyList<AgentAction> actions, string instruction)
    {
        pendingLocalActivationInstruction = null;
        Perf.AgentRunsInstantly();
        int gen = ++generation;
        CancelLook();
        ResetProgressTracking();
        ClearSteer();
        ResetOutcome();
        foreach (var action in actions) NoteWork(action);
        phaseBeforeConfirm = null;
        executor.IsPaused = false;
        instantRunFailed = false;
        runsInstantly = true;
        // Ends any dropping left from a task that ended on a failure, so these commands run. From here on the feedback is about this
        // request alone: if a command fails, that is all the model hears of it.
        executor.TakeFeedback();
        keepsFeedback = false;
        ui.AgentTaskStarted(instruction);
        Phase = AgentPhase.Acting;
        string? openedApp = null;
        foreach (var action in actions)
        {
            if (RiskGate.Question(action, screenForGate, openedApp) is { } question) executor.Enqueue(new AgentAction.Confirm(question));
            if (action is AgentAction.Open open) openedApp = open.What;
            executor.EnqueueInstant(action);
        }
        // "again" repeats a scroll, and nothing else.
        int? scrollLines = actions.All(a => a is AgentAction.Scroll) ? (actions[^1] as AgentAction.Scroll)?.Dy : null;
        var connection = settings().Connection;
        bool accountHadChanged = session.AccountHasChanged;
        int losses = processLosses;
        Launch(gen, async () =>
        {
            await executor.DrainAsync();
            if (gen != generation) return;
            if (!instantRunFailed)
            {
                executor.TakeFeedback();
                lastInstantScroll = scrollLines is { } lines ? (DateTimeOffset.Now, lines) : null;
                FinishTask(new(OutcomeKind.Done));
            }
            else if (!ConnectionIdentity.Continues(connection, settings().Connection) || (session.AccountHasChanged && !accountHadChanged) || processLosses != losses)
            {
                // The request was made for the connection there was then: the user decides about this one.
                unsentTaskInstruction = instruction;
                EndTaskAfterConnectionChange();
            }
            else StartTask(instruction, allowInstant: false); // The failure (and what it made the executor skip) reaches the model as feedback.
        });
    }

    /// <summary>Runs a plan derived from local interface knowledge, without a model turn. Every step still goes through RiskGate.
    /// If any step fails, the task falls back to the model with that feedback.</summary>
    private void RunLocalPlan(InterfaceMemory.LocalPlan plan, string instruction)
    {
        pendingLocalActivationInstruction = null;
        Perf.AgentRunsInstantly(); // Same perf category: no model tokens
        int gen = ++generation;
        CancelLook();
        ResetProgressTracking();
        ClearSteer();
        ResetOutcome();
        foreach (var action in plan.Actions) NoteWork(action);
        phaseBeforeConfirm = null;
        executor.IsPaused = false;
        instantRunFailed = false;
        runsInstantly = true; // Runs without model
        executor.TakeFeedback();
        keepsFeedback = false;
        ui.AgentTaskStarted(instruction);
        OnLog?.Invoke(LogKind.Step, $"Local plan ({plan.Confidence:P0} confidence): {string.Join(" → ", plan.Descriptions)}");
        Phase = AgentPhase.Acting;
        string? openedApp = null;
        foreach (var action in plan.Actions)
        {
            if (RiskGate.Question(action, screenForGate, openedApp) is { } question) executor.Enqueue(new AgentAction.Confirm(question));
            if (action is AgentAction.Open open) openedApp = open.What;
            executor.EnqueueInstant(action);
        }
        var connection = settings().Connection;
        bool accountHadChanged = session.AccountHasChanged;
        int losses = processLosses;
        Launch(gen, async () =>
        {
            await executor.DrainAsync();
            if (gen != generation) return;
            if (!instantRunFailed)
            {
                executor.TakeFeedback();
                FinishTask(new(OutcomeKind.Done));
            }
            else if (!ConnectionIdentity.Continues(connection, settings().Connection) || (session.AccountHasChanged && !accountHadChanged) || processLosses != losses)
            {
                unsentTaskInstruction = instruction;
                EndTaskAfterConnectionChange();
            }
            else StartTask(instruction, allowInstant: false); // Fall back to model
        });
    }

    private void StartTask(string instruction, bool allowInstant = true)
    {
        var current = settings();
        if (allowInstant && current.InstantCommands)
        {
            var parse = Perf.Begin(PerfStage.InstantParse);
            var actions = InstantCommands.Actions(instruction, FrontmostAppId(), FrontmostIsSelf(), lastInstantScroll);
            Perf.End(parse);
            if (actions is not null)
            {
                RunInstant(actions, instruction);
                return;
            }
        }
        lastInstantScroll = null; // "again" after a model task is not about the old scroll.
        runsInstantly = false;

        if (!ModelMayStart(current))
        {
            RefuseModelRequest(instruction);
            return;
        }
        generation++;
        CancelLook();
        stepCount = formatRetries = 0;
        ResetProgressTracking();
        ResetOutcome();
        ClearSteer();
        phaseBeforeConfirm = null;
        taskAwaitsCli = false;
        executor.IsPaused = false;
        unsentTaskInstruction = instruction;
        returnableInstruction = null;
        lastUnsent = null;
        // "Keep going" after the step limit is still the task before, also for another model that has to finish it.
        bool answers = IsAnswer(instruction);
        endedWithQuestion = false;
        if (!lastTaskHitStepLimit) { words.Clear(); steps.Clear(); if (!answers || TakesOrders?.Invoke() == false) orders.Clear(); }
        else if (TakesOrders?.Invoke() == false) orders.Clear(); // Whoever begins this one can't use up what was ordered for that.
        words.Add(instruction);
        int before = orders.Count;
        NoteOrders(instruction);
        earlierOrders = answers ? 0 : Math.Min(before, orders.Count); // What was asked back belongs to the newest request.
        (handoff, switching) = (Handoff.None, null);
        taskConnection = current.Connection;
        if (ShownIsForeignTo(current.Connection))
        {
            shown = null;
            ui.AgentConnectionChanged(null);
        }
        ui.AgentTaskStarted(instruction);

        Phase = session.IsRunning ? AgentPhase.Thinking : AgentPhase.Starting;
        try { LaunchForTask(current); }
        catch (Exception e) when (ClassifyError(e) == ModelSessionErrorKind.CliNotFound)
        {
            // Not at any of the usual install locations: the first message goes out once a slower lookup is done.
            taskAwaitsCli = true;
            ResolveCliInBackground();
            return;
        }
        catch (Exception e)
        {
            EndTaskWithError(e.Message);
            return;
        }
        if (TurnInFlight)
        {
            // Not expected (a live turn means we were busy), but never mix two turns' output.
            ignoredTurns = outstandingTurns;
            session.Interrupt();
        }
        // Instruction is stored for potential local activation check after observation.
        pendingLocalActivationInstruction = instruction;
        LookAndSend(new Outgoing.Task());
    }

    /// <summary>Instruction pending local activation check after observation. Null when none pending.</summary>
    private string? pendingLocalActivationInstruction;

    /// <summary>Launches the session for a new task, or restarts it for a fresh conversation when the current one is stale, too long, may
    /// belong to another account, or runs with other launch settings than `current` (e.g. a model picked just before submitting).</summary>
    private void LaunchForTask(AgentSettings current)
    {
        bool wasRunning = session.IsRunning;
        bool stale = lastActivity is { } last && DateTimeOffset.Now - last > StaleConversationInterval;
        // Unknown launch settings: nothing says the running conversation was held with this connection.
        bool launchedDifferently = launchSettings is not { } launched || !SameLaunchSettings(launched, current);
        if (wasRunning && (needsRestart || stale || launchedDifferently || ConversationIsTooLong || session.AccountMayHaveChanged))
        {
            Restart(current);
            ResetConversation();
            ForgetEarlierTask();
        }
        else
        {
            if (!wasRunning) { ResetConversation(); ForgetEarlierTask(); }
            session.Start();
        }
        needsRestart = false;
        launchSettings = current;
        lastTaskHitStepLimit = false;
        keepsFeedback = false; // The same conversation goes on and may hear it; a new one has dropped it.
    }

    /// <summary>In a new conversation only the newest request counts.</summary>
    private void ForgetEarlierTask()
    {
        if (words.Count > 1) words.RemoveRange(0, words.Count - 1);
        orders.RemoveRange(0, Math.Min(earlierOrders, orders.Count));
        earlierOrders = 0;
        steps.Clear();
    }

    // ---- Unknown effects

    /// <summary>Ends the attempt if `action` has a blocked (Unknown) effect, without falling back to the model or replaying anything.
    /// Without a task under way, it is cancelled without a word.</summary>
    private bool RefuseIfBlocked(AgentAction action)
    {
        if (action.EffectKind.Decision() != Hyperglide.EffectDecision.Block) return false;
        // No command text in the log: it can carry typed text or a URL.
        Log?.Invoke("Blocked an action with an unknown effect; ending the attempt");
        bool wasBusy = Phase.IsBusy;
        instantRunFailed = false;
        Stop(new(OutcomeKind.Failed, OutcomeCause.BadFormat));
        if (wasBusy) ui.AgentSaid(L10n.Tr("agent.error.invalid_commands"));
        return true;
    }

    // ---- A model that may not start

    private bool ModelMayStart(AgentSettings current) => current.AiActivated && MayStartAI(current);

    /// <summary>Nothing of a request was sent because the model may not start. AgentNeedsAISetup comes before the phase leaves a request
    /// under way, so its end can't read as done; the app keeps the words. What another connection said goes.</summary>
    private void RefuseModelRequest(string instruction)
    {
        if (Phase.IsBusy)
        {
            generation++;
            CancelLook();
            DropSayPreview();
            executor.CancelAll();
            executor.TaskEnded();
            executor.IsPaused = false;
            ClearSteer();
            unsentTaskInstruction = returnableInstruction = null;
            taskAwaitsCli = false;
            phaseBeforeConfirm = null;
        }
        executor.TakeFeedback();
        var connection = settings().Connection;
        if (ShownIsForeignTo(connection) || UnsentIsForeignTo(connection))
        {
            shown = null;
            lastUnsent = null;
            ui.AgentConnectionChanged(null);
        }
        ui.AgentNeedsAISetup(instruction);
        if (Phase != AgentPhase.Idle)
        {
            if (Phase.IsBusy) Over(new(OutcomeKind.Failed, OutcomeCause.NoModel));
            Phase = AgentPhase.Idle;
            ui.AgentActivity(null);
        }
        Perf.FinishAgent(PerfOutcome.Refused);
    }

    // ---- A connection that changes

    private void MarkShownForeign() => shown = shown is { } s ? s with { IsForeign = true } : null;

    /// <summary>Whether what the UI shows was said on another connection than `connection`, or may have been: without the process it was
    /// said to, nothing tells.</summary>
    private bool ShownIsForeignTo(ConnectionIdentity? connection) =>
        shown is { } s && (s.IsForeign || !session.IsRunning || session.AccountMayHaveChanged || !ConnectionIdentity.Continues(s.Connection, connection));

    /// <summary>The same for an instruction that was never sent to anyone.</summary>
    private bool UnsentIsForeignTo(ConnectionIdentity? connection) =>
        lastUnsent is { } u && (!u.IsProven || session.AccountMayHaveChanged || !ConnectionIdentity.Continues(u.Connection, connection));

    /// <summary>Whether `now` is an account told apart from `earlier`'s: not the first one read (0 → 1), another service or key.</summary>
    private static bool IsAnotherAccount(ConnectionIdentity? earlier, ConnectionIdentity? now) =>
        earlier is not null && now is not null && earlier.Provider == now.Provider && earlier.AccountRevision > 0 && earlier.AccountRevision != now.AccountRevision;

    /// <summary>Asked before an instruction the UI still shows is sent again as it is ("Try again"). False: it went to, or was meant for, a
    /// connection that is gone or may be. The UI has then been told to drop the conversation; only words that had never been sent come back
    /// (AgentInstructionNotSent), once, for the user to send on their own, and never when they were meant for an account known to be another
    /// one than there is now. True does not let the repeat past anything: it goes through Submit like new words.</summary>
    public bool MayRepeatWhatIsShown()
    {
        var connection = settings().Connection;
        if (Phase.IsBusy || !(ShownIsForeignTo(connection) || UnsentIsForeignTo(connection))) return true;
        shown = null;
        var unsent = lastUnsent is { MayReturn: true } u && !session.AccountHasChanged && !IsAnotherAccount(u.Connection, connection) ? u.Text : null;
        lastUnsent = null;
        ui.AgentConnectionChanged(unsent);
        if (unsent is not null) ui.AgentInstructionNotSent(unsent);
        return false;
    }

    /// <summary>Whether the running conversation was launched with another connection than there is now. A different service picked during a
    /// task isn't one: the task keeps its own, and the next one uses the new.</summary>
    /// <param name="beforeSending">Something is about to be added to the conversation, which takes more than no sign of a change: without
    /// any way to tell the account, nothing may follow the first message.</param>
    private bool ConnectionHasChanged(bool beforeSending)
    {
        if (runsInstantly || launchSettings is not { } launched) return false;
        if (beforeSending ? session.AccountMayHaveChanged : session.AccountHasChanged) return true;
        var now = settings().Connection;
        if (launched.Connection is not { } before || now is null) return launched.Connection != now;
        // The session knows better about the account: reading one that can't be identified raises the revision by itself.
        return now.Provider == before.Provider && !ConnectionIdentity.Continues(before, now with { AccountRevision = before.AccountRevision });
    }

    /// <summary>Ends the running task if its connection changed. Returns whether it did.</summary>
    private bool StopIfConnectionChanged(bool beforeSending = false)
    {
        if (!Phase.IsBusy || !ConnectionHasChanged(beforeSending)) return false;
        Log?.Invoke("The task's connection changed; ending the task");
        EndTaskAfterConnectionChange();
        return true;
    }

    /// <summary>The task can't go on: its conversation belongs to a connection that is gone. Drops everything that came from it (the
    /// session's history, replies on their way, commands not run yet, what the UI shows) and gives the user back the words that were never
    /// sent, to send again if they want to.</summary>
    /// <param name="saysSo">The message tells the user that the connection changed, so that Try again is their decision about the current
    /// one. Not when the process just died.</param>
    private void EndTaskAfterConnectionChange(string? message = null, string? refused = null, bool saysSo = true)
    {
        var unsent = unsentTaskInstruction ?? pendingSteer ?? refused;
        session.Shutdown();
        launchSettings = null;
        needsRestart = false;
        shown = null;
        ui.AgentConnectionChanged(unsent);
        EndTaskWithError(message ?? L10n.Tr("agent.error.connection_changed"), OutcomeCause.Connection);
        ResetConversation();
        screenForGate = null;
        lastUnsent = unsent is null ? null : new(unsent, settings().Connection, IsProven: saysSo, MayReturn: false);
        if (unsent is not null) ui.AgentInstructionNotSent(unsent);
    }

    /// <summary>Checked between tasks, where switching to a fresh (pre-warmed) process costs nothing. "keep going" needs the history: it
    /// starts over only before the context would overflow.</summary>
    private bool ConversationIsTooLong => lastTaskHitStepLimit ? contextTokens > HardConversationTokens
        : conversationTurns > MaxConversationTurns || contextTokens > MaxConversationTokens;

    /// <summary>Looks for the CLI in the background, then launches it for the waiting task, or as a prewarm.</summary>
    private void ResolveCliInBackground()
    {
        if (resolvingCli) return;
        resolvingCli = true;
        var current = settings();
        Launch(generation, async () =>
        {
            bool found = false;
            try { found = await LocateCli(current); }
            catch (Exception e) { Log?.Invoke("Looking for the CLI failed: " + e.GetType().Name); }
            finally { resolvingCli = false; }
            CliResolved(found);
        });
    }

    private void CliResolved(bool found)
    {
        var current = settings();
        if (!taskAwaitsCli)
        {
            // A prewarm: launch now unless something else already did.
            if (!found || Phase.IsBusy || session.IsRunning || !ModelMayStart(current)) return;
            try { StartPrewarmed(); } catch (Exception e) { Log?.Invoke("Prewarm failed: " + e.Message); }
            return;
        }
        taskAwaitsCli = false;
        if (!Phase.IsBusy || unsentTaskInstruction is not { } instruction) return;
        if (!ConnectionIdentity.Continues(taskConnection, current.Connection))
        {
            EndTaskAfterConnectionChange(); // Another service was picked while the task waited for this one.
            return;
        }
        if (!ModelMayStart(current))
        {
            RefuseModelRequest(instruction); // Nothing is launched for it either.
            return;
        }
        try
        {
            if (!found) throw new ModelSessionException(ModelSessionErrorKind.CliNotFound);
            LaunchForTask(current);
        }
        catch (Exception e)
        {
            EndTaskWithError(e.Message);
            return;
        }
        if (Phase != AgentPhase.Paused) LookAndSend(new Outgoing.Task()); // UserResumed sends it otherwise.
    }

    private void ResetProgressTracking()
    {
        lastScreenFingerprint = null;
        lastBatch = pendingBatch = [];
        repeatStreak = 0;
        batchFailure = lastFailure = drainedFailure = null;
        consecutiveFailedTurns = 0;
    }

    /// <summary>Feedback about progress for the next message, and whether to stop: compares the new screen with the one the last commands
    /// acted on. Only for screens with an element list (a screenshot-only screen can change without its elements changing).</summary>
    internal (IReadOnlyList<string> Notes, bool Stop) ProgressNotes(ScreenObservation observation, IReadOnlyList<AgentAction> batch)
    {
        var fingerprint = ScreenFingerprint.Of(observation);
        bool unchanged = fingerprint is not null && batch.Count > 0 && fingerprint == lastScreenFingerprint;
        repeatStreak = unchanged && batch.SequenceEqual(lastBatch) ? repeatStreak + 1 : 0;
        lastScreenFingerprint = fingerprint;
        if (batch.Count > 0) lastBatch = batch;
        if (!unchanged) return ([], false);
        if (repeatStreak >= 2) return ([], true);
        const string same = "the screen looks the same as before your last commands: they may not have worked";
        return (repeatStreak == 1 ? [same, "you repeated the same commands and nothing changed: don't repeat them; try another way or say what is blocking you"] : [same], false);
    }

    /// <summary>Counts a failed turn toward MaxFailedTurns when it made no progress: it failed the same way as the turn before, or the
    /// screen read after it still matches the one it acted on. A turn that failed differently and changed the screen resets the count.
    /// Returns whether the task should stop.</summary>
    private bool FailedTurnsExhausted(Failure failure, ScreenObservation observation)
    {
        drainedFailure = null;
        // Screens without a fingerprint can't be compared: count them, as a repeat.
        bool unchanged = ScreenFingerprint.Of(observation) is not { } fingerprint || fingerprint == lastScreenFingerprint;
        consecutiveFailedTurns = failure == lastFailure || unchanged ? consecutiveFailedTurns + 1 : 0;
        lastFailure = failure;
        return consecutiveFailedTurns >= MaxFailedTurns;
    }

    private void Steer(string instruction)
    {
        CancelLook();
        DropSayPreview();
        executor.CancelAll();
        if (Phase == AgentPhase.Paused) executor.IsPaused = false;
        phaseBeforeConfirm = null;
        int gen = ++generation;
        if (runsInstantly)
        {
            // There is no model task to steer: whatever conversation is open is an earlier one, maybe with a connection that isn't used any
            // more. The new words are a request of their own.
            executor.TaskEnded();
            StartTask(instruction);
            return;
        }
        stepCount = formatRetries = 0;
        ResetProgressTracking();
        (lookedAgain, badStep) = (false, null); // Other words, another result to be seen.
        words.Add(instruction);
        NoteOrders(instruction);
        if (handoff != Handoff.None)
        {
            Phase = AgentPhase.Thinking;
            ContinueHandoff();
            return;
        }

        if (unsentTaskInstruction is { } unsent)
        {
            // The task's first message hasn't gone out yet (still observing): fold the new words into it.
            unsentTaskInstruction = $"{unsent}; {instruction}";
            Phase = taskAwaitsCli ? AgentPhase.Starting : AgentPhase.Thinking; // Starting: it goes out once the CLI is found.
            if (!taskAwaitsCli) LookAndSend(new Outgoing.Task());
            return;
        }
        Phase = AgentPhase.Thinking;
        pendingSteer = pendingSteer is { } earlier ? $"{earlier}; {instruction}" : instruction;
        if (InterruptLiveTurn())
        {
            steerAwaitsInterruptedResult = true;
            ScheduleSteerTimeout(gen);
        }
        else if (!steerAwaitsInterruptedResult) LookAndSend(new Outgoing.Steer());
        // Otherwise the combined steer goes out when the interrupted turn's result arrives.
    }

    /// <summary>Safety net in case the interrupted turn's result never shows up.</summary>
    private void ScheduleSteerTimeout(int gen)
    {
        if (steerTimeout is not null) return;
        var cancel = steerTimeout = new();
        Launch(gen, async () =>
        {
            await Delay(SteerResultTimeout, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            steerTimeout = null;
            if (steerAwaitsInterruptedResult) SendPendingSteer();
        });
    }

    private void SendPendingSteer()
    {
        steerAwaitsInterruptedResult = false;
        CancelSteerTimeout();
        if (pendingSteer is not null) LookAndSend(new Outgoing.Steer());
    }

    private void CancelLook()
    {
        look?.Cancel();
        look = null;
    }

    private void CancelSteerTimeout()
    {
        steerTimeout?.Cancel();
        steerTimeout = null;
    }

    private void ClearSteer()
    {
        pendingSteer = null;
        steerAwaitsInterruptedResult = false;
        CancelSteerTimeout();
    }

    /// <summary>Ends the task. The executor's leftover feedback (results, failures, skip notes) is dropped so it can't reach an unrelated
    /// next task's first screen, unless keepFeedback (the step-limit pause, where "keep going" continues the same work).</summary>
    private void FinishTask(TaskOutcome outcome, bool keepFeedback = false)
    {
        Over(outcome);
        if (!keepFeedback) executor.TakeFeedback();
        executor.TaskEnded();
        keepsFeedback = keepFeedback;
        executor.IsPaused = false;
        Phase = AgentPhase.Idle;
        ui.AgentActivity(null);
        Perf.FinishAgent(PerfOutcome.Done);
    }

    // ---- Failures

    private void FailTurn(TurnResult result, string? syntheticText)
    {
        var synthetic = syntheticText?.Trim() ?? "";
        var text = result.Text?.Trim() ?? "";
        var cause = turn.Limit is not null || handoff == Handoff.Switching || TurnResult.LooksLikeUsageLimit(text) || TurnResult.LooksLikeUsageLimit(synthetic) ? OutcomeCause.UsageLimit : OutcomeCause.Error;
        // An API model: its message names the provider and what to fix. Provider details in it ("requested 140123 tokens",
        // "authorization") must not turn it into a Claude Code sign-in error.
        if (result.TerminalReason is TurnResult.ModelApiErrorReason or TurnResult.DataRetentionRefusalReason)
        {
            EndTaskWithError(text.Length > 0 ? text : synthetic.Length > 0 ? synthetic : L10n.Tr("agent.error.generic_model"), cause);
            return;
        }
        var lowered = synthetic.ToLowerInvariant();
        bool isAuth = result.LooksLikeAuthError || lowered.Has("login") || lowered.Has("log in") || lowered.Has("authentic") || lowered.Has("unauthorized") || lowered.Has("oauth");
        // An API model (MiniMax, …): its own message names the provider and where to fix the key.
        var apiKeyText = new[] { text, synthetic }.FirstOrDefault(t => t.Contains("api key", StringComparison.OrdinalIgnoreCase));
        EndTaskWithError(isAuth ? apiKeyText ?? L10n.Tr("agent.error.claude_auth")
            : text.Length > 0 ? text : synthetic.Length > 0 ? synthetic : L10n.Tr("agent.error.claude_generic"), cause);
    }

    private void EndTaskWithError(string message, OutcomeCause cause = OutcomeCause.Error)
    {
        Over(new(OutcomeKind.Failed, cause, message));
        generation++;
        CancelLook();
        DropSayPreview();
        executor.CancelAll();
        executor.TakeFeedback();
        executor.TaskEnded();
        executor.IsPaused = false;
        ClearSteer();
        lastUnsent = unsentTaskInstruction is { } unsent ? new(unsent, taskConnection, IsProven: session.IsRunning, MayReturn: true) : null;
        unsentTaskInstruction = returnableInstruction = null;
        taskAwaitsCli = false;
        phaseBeforeConfirm = null;
        handoff = Handoff.None;
        ui.AgentError(message);
        Phase = AgentPhase.Error(message);
        ui.AgentActivity(null);
        Perf.FinishAgent(PerfOutcome.Error);
    }

    /// <summary>The process is gone, and the conversation and the proof of its account with it. What is on show goes when the next task
    /// starts, or at once with a running one. What the process wrote to stderr isn't shown: it can quote that conversation.</summary>
    private void SessionTerminated()
    {
        processLosses++;
        ResetConversation();
        launchSettings = null;
        MarkShownForeign();
        lastUnsent = lastUnsent is { } u ? u with { IsProven = false } : null;
        if (handoff == Handoff.Switching && Phase.IsBusy) return; // It isn't needed any more.
        if (!Phase.IsBusy || runsInstantly) return; // Commands without the model don't need it.
        EndTaskAfterConnectionChange(L10n.Tr("agent.error.claude_exited"), saysSo: false);
    }

    // ---- Helpers

    /// <summary>Forget the turn counters of the previous process (after a restart or exit). Callers only do this while no task is
    /// mid-flight (it is ending, or a new one is starting).</summary>
    private void ResetConversation()
    {
        if (keepsFeedback)
        {
            executor.TakeFeedback(); // Results of the conversation that ended: a new one must not hear them.
            keepsFeedback = false;
        }
        screenLists.Reset();
        nextScreenInFull = lastTaskHitStepLimit = false;
        conversationTurns = contextTokens = outstandingTurns = ignoredTurns = 0;
        lastActivity = null;
        HasReadForeignText = handoff != Handoff.None && HasReadForeignText; // Whoever finishes a task is told what was done in it.
    }

    /// <summary>Sets a working phase, or records it to restore after a confirmation. A pause stays until UserResumed (or a steer).</summary>
    private void SetWorkingPhase(AgentPhase newPhase)
    {
        if (Phase == AgentPhase.Confirming) phaseBeforeConfirm = newPhase;
        else if (Phase != AgentPhase.Paused) Phase = newPhase;
    }

    /// <summary>Whether a conversation launched with `a` may go on with `b`.</summary>
    public static bool SameLaunchSettings(AgentSettings a, AgentSettings b) =>
        a.Model == b.Model && a.Effort == b.Effort && a.CustomInstructions == b.CustomInstructions && a.JarvisMode == b.JarvisMode && a.ClaudePath == b.ClaudePath
        && ConnectionIdentity.Continues(a.Connection, b.Connection);

    private static int? MillisecondsSince(long? start) => start is { } s ? Milliseconds(Stopwatch.GetElapsedTime(s)) : null;
    private static int Milliseconds(TimeSpan time) => (int)time.TotalMilliseconds;
}
