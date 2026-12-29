using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
namespace Hyperglide.Core.Tests;

/// <summary>Runs an async test on one thread, as the WPF dispatcher does for the agent loop.</summary>
internal static class UiThread
{
    private sealed class Pump : SynchronizationContext
    {
        public readonly BlockingCollection<(SendOrPostCallback, object?)> Queue = [];
        public override void Post(SendOrPostCallback d, object? state) => Queue.Add((d, state));
        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();
        public override SynchronizationContext CreateCopy() => this;
    }

    public static void Run(Func<Task> body)
    {
        var before = SynchronizationContext.Current;
        var pump = new Pump();
        SynchronizationContext.SetSynchronizationContext(pump);
        try
        {
            var task = body();
            while (!task.IsCompleted)
                if (pump.Queue.TryTake(out var work, 20)) work.Item1(work.Item2);
            ExceptionDispatchInfo.Capture(task.Exception?.InnerException ?? new InvalidOperationException()).ThrowIf(task.IsFaulted);
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    private static void ThrowIf(this ExceptionDispatchInfo info, bool failed) { if (failed) info.Throw(); }

    /// <summary>Lets the loop's work run until `condition` holds.</summary>
    public static async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string what = "", [CallerLineNumber] int line = 0)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail($"line {line}: timed out waiting for {what}");
            await Task.Delay(1);
        }
    }

    /// <summary>Lets queued work run, to check that something did not happen.</summary>
    public static Task Settle(int milliseconds = 30) => Task.Delay(milliseconds);
}

internal sealed class MockSession : IModelSession
{
    public Action<ModelEvent>? EventHandler { get; set; }
    public Action<string?>? TerminationHandler { get; set; }
    public bool IsRunning { get; set; }
    public Exception? StartError;
    public bool KeepsEarlierScreens { get; set; } = true;
    /// <summary>Another account than the conversation was launched with, until the next launch.</summary>
    public bool AccountHasChanged { get; set; }
    /// <summary>Nothing tells the account: it only may have changed once something was sent.</summary>
    public bool AccountIsUnknown;
    private bool hasMessages;
    public bool AccountMayHaveChanged => AccountHasChanged || (AccountIsUnknown && hasMessages);
    public readonly List<(string Text, byte[]? Image)> Sent = [];
    public int Interrupts, Restarts, Starts;

    public string Last => Sent[^1].Text;
    public string this[int i] => Sent[i].Text;

    public void Start()
    {
        if (StartError is { } e) throw e;
        if (!IsRunning) Starts++;
        IsRunning = true;
    }

    public void Send(string text, byte[]? imageJpeg, MessagePriority? priority)
    {
        Start();
        Sent.Add((text, imageJpeg));
        hasMessages = true;
    }

    public void Interrupt() => Interrupts++;

    public void Restart(ModelLaunchConfig? config)
    {
        if (StartError is { } e) throw e;
        Restarts++;
        IsRunning = true;
        AccountHasChanged = hasMessages = false;
    }

    public void Shutdown() => IsRunning = AccountHasChanged = hasMessages = false;

    public static readonly TurnResult Ok = new() { IsError = false, Subtype = "success", Text = "", DurationMs = 10 };
    public static readonly TurnResult Interrupted = new() { IsError = true, Subtype = "error_during_execution", TerminalReason = "interrupted" };
    public static TurnResult Error(string text, string? reason = null) => new() { IsError = true, Subtype = "error", Text = text, TerminalReason = reason };

    public void Push(params ModelEvent[] events) { foreach (var e in events) EventHandler?.Invoke(e); }
    public void Begin(string text) => Push(new ModelEvent.MessageStart(), new ModelEvent.TextDelta(text));
    public void Text(string text) => Push(new ModelEvent.TextDelta(text));
    public void Stop() => Push(new ModelEvent.MessageStop());
    public void End(TurnResult? result = null) => Push(new ModelEvent.Result(result ?? Ok));

    /// <summary>A complete streamed reply.</summary>
    public void Reply(string text, TurnResult? result = null)
    {
        Begin(text);
        Push(new ModelEvent.MessageStop(), new ModelEvent.Assistant(text, false));
        End(result);
    }
}

internal sealed class MockPerception : IPerceiving
{
    public int ElementCount = 20, MenuItems;
    public readonly Dictionary<int, string> Labels = [];
    public readonly HashSet<int> Disabled = [];
    public bool AccessibilityAvailable = true, ScreenRecordingAvailable = true;
    public string AppName = "TestApp";
    public int Pid;
    /// <summary>When set, every observation has this window title (so a screen can look unchanged).</summary>
    public string? Title;
    /// <summary>The window title of the nth observation (1-based).</summary>
    public Func<int, string>? TitleForCall;
    /// <summary>What every observation shows instead of the numbered buttons.</summary>
    public ScreenObservation? Fixed;
    /// <summary>Whether each call took a screenshot.</summary>
    public readonly List<bool> Calls = [];
    public readonly List<bool> WholeDisplay = [];
    /// <summary>Decide on the screenshot within one pass, as the real layer does; otherwise look twice.</summary>
    public bool SinglePass;
    /// <summary>The next look waits until Release.</summary>
    public bool HoldNext;
    private TaskCompletionSource? held;
    public bool IsHolding => held is not null;
    public void Release() { var h = held; held = null; h?.TrySetResult(); }

    public async Task<ScreenObservation> ObserveAsync(bool includeScreenshot, bool wholeDisplay = false)
    {
        WholeDisplay.Add(wholeDisplay);
        return await Look(includeScreenshot);
    }

    public async Task<ScreenObservation> ObserveAsync(Func<ScreenObservation, bool> needsScreenshot, bool wholeDisplay = false)
    {
        WholeDisplay.Add(wholeDisplay);
        var first = await Look(false);
        if (!first.ScreenRecordingAvailable || !needsScreenshot(first)) return first;
        if (!SinglePass) return await Look(true);
        Calls[^1] = true;
        return first with { ScreenshotJpeg = [0xFF, 0xD8, 0xFF] };
    }

    /// <summary>What a glance between two steps sees. Null: nothing.</summary>
    public Func<ScreenObservation?>? Glance;
    public int Glances;
    public Task<ScreenObservation?> GlanceAsync() { Glances++; return Task.FromResult(Glance?.Invoke()); }

    private async Task<ScreenObservation> Look(bool screenshot)
    {
        Calls.Add(screenshot);
        int n = Calls.Count;
        if (HoldNext)
        {
            HoldNext = false;
            held = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await held.Task;
        }
        else await Task.Yield();
        if (Fixed is not null) return Fixed;
        return new()
        {
            AppName = AppName, Pid = Pid, WindowTitle = TitleForCall?.Invoke(n) ?? Title ?? $"Window {n}", Canvas = Canvas.Unknown,
            Elements =
            [
                .. Enumerable.Range(0, MenuItems).Select(i => Element(100 + i, $"Menu{i}", "AXMenuBarItem", new(10 * i, 0, 10, 10)) with { IsMenuBarItem = true }),
                .. Enumerable.Range(1, ElementCount).Select(id => Element(id, Labels.GetValueOrDefault(id, $"Button {id}"), frame: new(20, 30 * (id - 1), 40, 20)) with { Enabled = !Disabled.Contains(id) }),
            ],
            ScreenshotJpeg = screenshot && ScreenRecordingAvailable ? [0xFF, 0xD8, 0xFF] : null,
            AccessibilityAvailable = AccessibilityAvailable, ScreenRecordingAvailable = ScreenRecordingAvailable,
        };
    }
}

internal sealed class MockExecutor : IActionExecuting
{
    public IActionExecutorDelegate? Delegate { get; set; }
    public bool IsPaused { get; set; }
    public readonly List<AgentAction> Enqueued = [], Performed = [], Instant = [];
    public int CancelCount, TaskEndedCount;
    private readonly List<AgentAction> queue = [];
    private readonly BatchDrop drop = new();
    public bool IsIdle => queue.Count == 0;
    public List<string> Feedback = [];
    public int? OpenedAppPid { get; set; }
    /// <summary>The next action that touches the UI fails with this message, and the rest of the batch is dropped as the real executor does.</summary>
    public string? FailNext;
    public Action<AgentAction>? DidPerform;

    public void EnqueueInstant(AgentAction action) { Instant.Add(action); Enqueue(action); }

    public void Enqueue(AgentAction action)
    {
        Enqueued.Add(action);
        if (drop.IsDropping) drop.Drop(action);
        else queue.Add(action);
    }

    public async Task DrainAsync()
    {
        while (queue.Count > 0)
        {
            var action = queue[0];
            queue.RemoveAt(0);
            int cancels = CancelCount;
            if (action.TouchesUI && Delegate is { } next) await next.ExecutorIsNextAsync(action);
            Delegate?.ExecutorWillPerform(action, action.ShortDescription());
            if (CancelCount != cancels) return; // As the app's executor: the action is abandoned.
            if (action is Confirm confirm)
            {
                if (Delegate is null || !await Delegate.ExecutorNeedsConfirmationAsync(confirm.Question)) { queue.Clear(); return; }
            }
            else if (action is Say say) Delegate?.ExecutorDidSay(say.Text);
            else if (action.TouchesUI && FailNext is { } message)
            {
                FailNext = null;
                Feedback.Add(message);
                drop.StartFailed(action.ShortDescription(), queue);
                queue.Clear();
                Delegate?.ExecutorDidFail(action, message);
                continue;
            }
            Performed.Add(action);
            DidPerform?.Invoke(action);
        }
    }

    public void CancelAll() { CancelCount++; queue.Clear(); drop.Reset(); }
    public void TaskEnded() => TaskEndedCount++;
    public string? Mail;
    public string? TakeMail() { var m = Mail; Mail = null; return m; }

    public IReadOnlyList<string> TakeFeedback()
    {
        if (drop.TakeNote() is { } note) Feedback.Add(note);
        var all = Feedback;
        Feedback = [];
        return all;
    }
}

internal sealed class MockUI : IAgentUI
{
    public readonly List<AgentPhase> Phases = [];
    public readonly List<string?> Activities = [], Saying = [], ConnectionChanges = [];
    public readonly List<string> Said = [], Errors = [], Tasks = [], Questions = [], NotSent = [], Setups = [];
    /// <summary>For every AgentNeedsAISetup: whether the last phase reported was a busy one.</summary>
    public readonly List<bool> BusyAtSetup = [];
    public readonly List<TurnMetrics> Metrics = [];
    /// <summary>What of a reply is still on show.</summary>
    public string? Preview;
    public bool Answer = true;
    public Action? OnConfirm;
    public Task? ConfirmGate;

    public void AgentPhaseChanged(AgentPhase phase) => Phases.Add(phase);
    public void AgentActivity(string? text) => Activities.Add(text);
    public void AgentSaid(string text) { Said.Add(text); Preview = null; }
    public void AgentSaying(string? text) { Saying.Add(text); Preview = text; }
    public void AgentError(string text) => Errors.Add(text);
    public async Task<bool> AgentConfirmAsync(string question)
    {
        Questions.Add(question);
        OnConfirm?.Invoke();
        if (ConfirmGate is not null) await ConfirmGate;
        return Answer;
    }
    public void AgentMetrics(TurnMetrics metrics) => Metrics.Add(metrics);
    public void AgentTaskStarted(string instruction) => Tasks.Add(instruction);
    public void AgentNeedsAISetup(string instruction) { Setups.Add(instruction); BusyAtSetup.Add(Phases.Count > 0 && Phases[^1].IsBusy); }
    public void AgentInstructionNotSent(string instruction) => NotSent.Add(instruction);
    public void AgentConnectionChanged(string? unsent) => ConnectionChanges.Add(unsent);
    public readonly List<TaskOutcome> Outcomes = [];
    public void AgentOutcome(TaskOutcome outcome) => Outcomes.Add(outcome);
}

/// <summary>An agent loop on mocks.</summary>
internal sealed class AgentLoop
{
    public readonly MockSession Session = new();
    public readonly MockPerception Look = new();
    public readonly MockExecutor Exec = new();
    public readonly MockUI UI = new();
    public readonly AgentController Agent;
    public AgentSettings Settings = new() { SettleDelayMs = 0, SparseElementThreshold = 5, InstantCommands = false };

    public AgentLoop()
    {
        Agent = new(Session, Look, Exec, UI, () => Settings)
        {
            // Short looks again, so an unchanged screen doesn't cost a second per step.
            SettleRechecks = [Ms(5), Ms(10)], SettleQuiet = Ms(5), SettleCap = Ms(40), SettleCapAfterOpen = Ms(40),
        };
    }

    public static void Run(Func<AgentLoop, Task> test) => UiThread.Run(async () =>
    {
        var loop = new AgentLoop();
        await test(loop);
        loop.Agent.Stop();
    });

    public bool Idle => Agent.Phase == AgentPhase.Idle;
    public int Sent => Session.Sent.Count;

    public async Task Task(string text = "open edge")
    {
        int count = Sent;
        Agent.Submit(text, InputSource.Typed);
        await UiThread.Until(() => Sent == count + 1);
    }

    public Task UntilSent(int count) => UiThread.Until(() => Sent == count, $"message {count}");
    public Task UntilIdle() => UiThread.Until(() => Idle);

    /// <summary>A reply and the next message it leads to.</summary>
    public async Task<string> Step(string reply, TurnResult? result = null)
    {
        int count = Sent;
        Session.Reply(reply, result);
        await UntilSent(count + 1);
        return Session.Last;
    }

    /// <summary>The task ends as soon as the model has seen its result, however many turns that takes: a "done" after a change is shown the screen first.</summary>
    public async Task Finish(string reply = "done", TurnResult? result = null)
    {
        int count = Sent;
        Session.Reply(reply, result);
        await UiThread.Until(() => Idle || Sent > count, "the end or the look before it");
        if (!Idle && Session.Last.Contains(LookFirst)) { Session.Reply("done"); await UntilIdle(); }
        else await UntilIdle();
    }
    public const string LookFirst = "before you saw the screen after your last change";
    /// <summary>A reply that ends the task by itself, without another turn.</summary>
    public async Task End(string reply = "done") { int count = Sent; Session.Reply(reply); await UntilIdle(); Assert.Equal(count, Sent); }
}
