using Hyperglide.Core;
namespace Hyperglide.Platform;

/// <summary>Runs the model's actions strictly in order, one at a time, on the UI thread.
/// <para>A failure of a command that touches the UI, or a "no" from the user, drops the rest of the queue and everything enqueued later until the agent loop
/// has read the feedback (TakeFeedback) or called CancelAll: the batch was planned on that command.</para>
/// <para>An approval covers ONE live effect (ConsentSnapshot): operation, app, window and element, recipient, amount, content, warning and other fields. Right before
/// the effect, also after the glide and before each of several shortcuts, all of it is read again; any change, or anything that can't be verified, stops the action
/// and drops the queue. A `confirm` the model wrote never stands in for that, but for
/// one case: "Don't save" for a document that the user has just agreed by name to close without saving (DiscardConsent).</para>
/// <para>Text never goes into a password field, by `type`, `set`, keys or paste, whatever the user approved. Clicking such a field is fine.</para></summary>
public sealed partial class ActionExecutor : IActionExecuting
{
    /// <summary>Seconds an approval stays valid.</summary>
    internal const double ApprovalWindow = 15, FocusReturnTimeout = 1.5, ReadAgainTimeout = 1.2;
    /// <summary>How often in a row the model may look again for a target that can't be read.</summary>
    internal const int LooksAgain = 2;
    private const int MaxFeedback = 20, MaxWait = 15_000;
    /// <summary>Half the side of the square drawn around a point target.</summary>
    private const double PointRadius = 22;
    private static readonly TimeSpan ClickSettle = Ms(35), LeaveSettle = Ms(20), KeySettle = Ms(15), TypeSettle = Ms(10), FocusSettle = Ms(40), PassThroughSettle = Ms(50),
        FocusPoll = Ms(15), ReadAgainPoll = Ms(150), LandPoll = Ms(25), KeyboardPoll = Ms(25);
    /// <summary>Longest waits, in seconds: for the focus to move after Tab or Return, for it to land on a clicked field, for an opened app to come to the front.</summary>
    private const double FocusMoveTimeout = 0.25, LandTimeout = 0.25, KeyboardTimeout = 0.5;
    private static TimeSpan Ms(int n) => TimeSpan.FromMilliseconds(n);

    /// <summary>About a key that may have moved the focus while the app still reports the old field. Whatever they say, the focus is read after every Tab and
    /// Return, and a password field is refused. The two questions are off: chat, search and table fields keep the focus all the time. The price is that an app that
    /// reports a password field only after FocusMoveTimeout may get the first piece of text in it.</summary>
    /// <param name="InsertedTabNeedsNoQuestion">An indent in a text area needs no question when the area shows that exactly the typed text went in.</param>
    internal sealed record FocusRules(bool AsksAfterReturnThatKeptFocus = false, bool AsksAfterTabThatKeptFocus = false, bool InsertedTabNeedsNoQuestion = true);
    internal FocusRules Rules { get; set; } = new();
    /// <summary>Called when an action is over, whichever way.</summary>
    internal Action? ActionEnded { get; set; }
    /// <summary>Why something was stopped, for the log: kinds and states, never names, titles or texts.</summary>
    public Action<string>? Log { get; set; }
    private string? lastRead;
    /// <summary>Jarvis's mailbox.</summary>
    public IMailing? Mail { get; set; }
    /// <summary>What was read in the mailbox, for the model's next message.</summary>
    private string? readMail;
    /// <summary>Targets in a row that couldn't be read at all before a question.</summary>
    private int unreadTargets;

    private readonly IElementResolving resolver;
    private readonly IOverlayPresenting overlay;
    private readonly AppSettings settings;
    private readonly IActuationAccess access;
    private readonly IAgentInput input;
    private readonly IAppOpener launcher;

    /// <param name="InstantTarget">Only for keys of the user's own instant command: the app that was in front when it was given.</param>
    private sealed record Queued(AgentAction Action, (int Pid, string? AppId)? InstantTarget);
    private readonly List<Queued> queue = [];
    private bool working;
    private CancellationTokenSource stop = new();
    private int generation;
    private bool paused;
    private TaskCompletionSource? resumed, idle;
    private readonly List<string> feedback = [];
    private readonly BatchDrop drop = new();
    /// <summary>Set when `open` returned before its app came to the front: keys wait for that app.</summary>
    private KeyboardHold? hold;
    private (int Pid, string? AppId)? instantTarget;

    /// <summary>The focus just before a Tab or Return, to tell whether that key has landed.</summary>
    /// <param name="Key">"\t" or "\n".</param>
    /// <param name="Text">The text area's state before the text that ends with this Tab, and that text's length.</param>
    /// <param name="HasWaited">The full wait for the focus to move is over; later looks take one reading.</param>
    private sealed record FocusNote(FocusedField Field, string Key, TextState? Text = null, int Inserted = 1, bool HasWaited = false);
    /// <summary>The last Tab or Return whose effect hasn't been seen yet. It outlives the batch.</summary>
    private FocusNote? focusBeforeKey;
    /// <summary>A `confirm` that was left to the next action, which seemed certain to ask by itself. That was judged by the screen the model saw; when the live
    /// screen gives no reason to ask, the action asks this instead, before its effect.</summary>
    private string? owedQuestion;
    /// <summary>The owed question is the agent loop's own about that very step, not one that the model wrote.</summary>
    private bool owesGates;
    private readonly DiscardConsent discards = new();
    /// <summary>The running action has already sent some text.</summary>
    private bool hasSentText;

    public ActionExecutor(IElementResolving resolver, IOverlayPresenting overlay, AppSettings settings, ForegroundTracker tracker, AppLauncher? launcher = null)
    {
        var live = new UiaAccess(tracker);
        (this.resolver, this.overlay, this.settings, access, this.launcher) = (resolver, overlay, settings, live, launcher ?? new AppLauncher());
        input = new InputController(new SystemClipboard(), live.PasteProbeAsync);
        this.launcher.Prewarm();
    }

    internal ActionExecutor(IElementResolving resolver, IOverlayPresenting overlay, AppSettings settings, IActuationAccess access, IAgentInput input, IAppOpener launcher) =>
        (this.resolver, this.overlay, this.settings, this.access, this.input, this.launcher) = (resolver, overlay, settings, access, input, launcher);

    // ---- IActionExecuting

    public IActionExecutorDelegate? Delegate { get; set; }
    public int? OpenedAppPid { get; private set; }
    public bool IsIdle => !working && queue.Count == 0;
    public bool IsPaused
    {
        get => paused;
        set
        {
            paused = value;
            if (!value) Interlocked.Exchange(ref resumed, null)?.TrySetResult();
        }
    }

    public void Enqueue(AgentAction action) => Enqueue(action, null);
    public void EnqueueInstant(AgentAction action) =>
        Enqueue(action, action is not AgentAction.Key ? null : access.Front is { } app ? (app.Pid, app.AppId) : (access.OwnPid, null));

    private void Enqueue(AgentAction action, (int, string?)? instant)
    {
        if (action.IsControl) return;
        if (drop.IsDropping) { drop.Drop(action); return; }
        queue.Add(new(action, instant));
        if (working) return;
        working = true;
        _ = RunQueueAsync(stop.Token);
    }

    public Task DrainAsync() => IsIdle ? Task.CompletedTask : (idle ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    public void CancelAll()
    {
        instantTarget = null;
        owedQuestion = readMail = toolAnswers = null;
        discards.Clear();
        allowedPlaces = null;
        generation++;
        queue.Clear();
        working = false;
        drop.Reset();
        OpenedAppPid = null;
        var old = stop;
        stop = new();
        old.Cancel();
        Interlocked.Exchange(ref resumed, null)?.TrySetResult(); // A paused, now stale worker wakes up and ends.
        Interlocked.Exchange(ref idle, null)?.TrySetResult();
    }

    public IReadOnlyList<string> TakeFeedback()
    {
        List<string> items = [.. feedback, .. drop.TakeNote() is { } note ? [note] : Array.Empty<string>()];
        feedback.Clear();
        hold = null; // The batch is over; the next one starts from a fresh look.
        OpenedAppPid = null;
        return items;
    }

    public IToolRunner? Tools { get; set; }
    private string? toolAnswers;
    public string? TakeToolAnswers() => Interlocked.Exchange(ref toolAnswers, null);
    public string? TakeMail() => Interlocked.Exchange(ref readMail, null);
    public void TaskEnded() { (focusBeforeKey, typedLine, readMail, toolAnswers, allowedPlaces) = (null, default, null, null, null); discards.Clear(); }

    // ---- Queue

    private async Task RunQueueAsync(CancellationToken cancel)
    {
        await Task.Yield(); // Enqueue returns first, and the rest of the batch is in the queue.
        object? announced = null;
        while (!cancel.IsCancellationRequested)
        {
            if (paused) { await (resumed ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task; continue; }
            if (queue.Count == 0) break;
            var next = queue[0];
            if (next.InstantTarget is null && next.Action.TouchesUI && !ReferenceEquals(announced, next) && Delegate is { } d)
            {
                announced = next;
                try { await d.ExecutorIsNextAsync(next.Action); }
                catch (Exception e) { Log?.Invoke($"looking between steps: {e.GetType().Name}"); }
                continue; // A stop or a pause may have come meanwhile.
            }
            queue.RemoveAt(0);
            instantTarget = next.InstantTarget;
            await PerformAsync(next.Action, next.InstantTarget is not null, cancel);
        }
        if (cancel.IsCancellationRequested) return; // CancelAll already released everybody.
        instantTarget = null;
        working = false;
        Interlocked.Exchange(ref idle, null)?.TrySetResult();
    }

    private sealed class FailedException(string message) : Exception(message);
    private sealed class DeclinedException : Exception;
    /// <summary>The target changed or could not be verified.</summary>
    private sealed class StoppedException(ConsentStopReason reason) : Exception { public ConsentStopReason Reason => reason; }
    /// <summary>A button or field is disabled; it gets a moment before that counts.</summary>
    private sealed class DisabledException(string message) : Exception(message);

    private static StoppedException Changed => new(ConsentStopReason.Changed);
    private static StoppedException Unverifiable => new(ConsentStopReason.Unverifiable);

    private async Task PerformAsync(AgentAction action, bool byUser, CancellationToken cancel)
    {
        hasSentText = false;
        bool owes = owedQuestion is not null;
        try { await ExecuteAsync(action, byUser, cancel); }
        catch (Exception e) when (cancel.IsCancellationRequested || e is OperationCanceledException) { }
        catch (DeclinedException)
        {
            AddFeedback("User declined");
            if (PartialText is { } note) AddFeedback(note);
            DropRest(() => drop.StartDeclined(queue.Select(q => q.Action)));
        }
        catch (StoppedException e)
        {
            var message = WithPartialText(ConsentGuard.StopMessage(e.Reason));
            Log?.Invoke($"stopped before {action.GetType().Name.ToLowerInvariant()}: {e.Reason}, app {access.Front?.AppId ?? "?"}, last read: {lastRead ?? "none"}");
            AddFeedback(message);
            DropRest(() => drop.StartDeclined(queue.Select(q => q.Action)));
            Delegate?.ExecutorDidFail(action, message);
        }
        catch (Exception e)
        {
            // Nothing else is expected, but one bad call into another app must not end the worker.
            var message = WithPartialText(e is FailedException or InputException or LaunchException or MailException or ToolException ? e.Message : $"{e.GetType().Name}: {e.Message}");
            AddFeedback(message);
            if (BatchDrop.FailureDropsRest(action)) DropRest(() => drop.StartFailed(action.ShortDescription(), queue.Select(q => q.Action)));
            Delegate?.ExecutorDidFail(action, message);
        }
        if (owes && !cancel.IsCancellationRequested) owedQuestion = null;
        ActionEnded?.Invoke();
    }

    private void DropRest(Action start) { start(); queue.Clear(); }
    /// <summary>Nothing is taken back: by then the app or the user may have changed the field.</summary>
    private string? PartialText => hasSentText ? L10n.Tr("executor.partial_text") : null;
    private string WithPartialText(string message) => PartialText is { } note ? $"{message}\n{note}" : message;
    private void AddFeedback(string text)
    {
        feedback.Add(text);
        if (feedback.Count > MaxFeedback) feedback.RemoveAt(0);
    }

    private async Task ExecuteAsync(AgentAction action, bool byUser, CancellationToken cancel)
    {
        switch (action)
        {
            case AgentAction.Click click:
            {
                var mods = click.Modifiers == 0 ? "" : L10n.Format("executor.activity.with_mods", click.Modifiers.DisplayName());
                Announce(action, L10n.Format("executor.activity.click_format", ClickVerb(click), Phrase(click.Target), mods), cancel);
                await ClickAsync(click, await ResolveEnabledAsync(click.Target, cancel), cancel);
                break;
            }
            case AgentAction.Move move:
            {
                Announce(action, L10n.Format("executor.activity.move", Phrase(move.Target)), cancel);
                var point = (await ResolveAsync(move.Target, false, cancel)).Point;
                await PassThroughAsync([point], () => GlideAsync(point, cancel), cancel);
                break;
            }
            case AgentAction.Drag drag: await DragAsync(drag, cancel); break;
            case AgentAction.Scroll scroll: await ScrollAsync(scroll, cancel); break;
            case AgentAction.Type type:
            {
                await PrepareKeyboardAsync(cancel);
                var field = await FocusForTextAsync(cancel);
                RefusePassword(field);
                Announce(action, TypeDescription(FirstPart(type.Text), field), cancel);
                await TypeGuardedAsync(type.Text, field, action, null, cancel);
                break;
            }
            case AgentAction.Set set: await SetAsync(set, cancel); break;
            case AgentAction.Key key:
            {
                var unknown = input.UnknownKeys(key.Combos);
                Announce(action, await KeyDescriptionAsync(key.Combos, unknown.Count == 0, cancel), cancel);
                if (unknown.Count > 0) throw new FailedException("unknown key " + string.Join(", ", unknown.Select(k => $"\"{k}\"")));
                await PrepareKeyboardAsync(cancel);
                await PressCheckedAsync(key.Combos, byUser, cancel);
                await SettleAsync(KeySettle, cancel);
                break;
            }
            case AgentAction.Open open: await OpenAsync(open, cancel); break;
            case AgentAction.Wait wait:
                Announce(action, action.UiActivityDescription(), cancel);
                await Task.Delay(Math.Clamp(wait.Milliseconds, 0, MaxWait), cancel);
                break;
            case AgentAction.Say say:
                Announce(action, say.Text.TruncatedForDisplay(60), cancel);
                Delegate?.ExecutorDidSay(say.Text);
                break;
            case AgentAction.Annotate annotate:
                Announce(action, action.UiActivityDescription(), cancel);
                overlay.ShowAnnotation(await ResolveAnnotationAsync(annotate.Annotation, cancel));
                break;
            case AgentAction.ClearAnnotations:
                Announce(action, action.UiActivityDescription(), cancel);
                overlay.ClearAnnotations();
                break;
            case AgentAction.SendMail mail:
            {
                Announce(action, action.UiActivityDescription(), cancel);
                var ready = await Now(Mailbox.PrepareAsync(mail, cancel), cancel);
                owedQuestion = null; // This one says more.
                if (!IsOrdered(ready)) await AskAsync(ready.Question, cancel);
                await Mailbox.SendAsync(ready);
                AddFeedback("the email was sent");
                break;
            }
            case AgentAction.Use use:
            {
                Announce(action, action.UiActivityDescription(), cancel);
                var runner = Tools ?? throw new FailedException("there are no tools");
                var answer = $"{use.Tool}:\n{await Now(runner.RunAsync(use.Tool, use.Arguments, q => AskAsync(q, cancel), cancel), cancel)}";
                toolAnswers = toolAnswers is null ? answer : toolAnswers + "\n\n" + answer;
                break;
            }
            case AgentAction.ListMail list:
                Announce(action, action.UiActivityDescription(), cancel);
                KeepMail(await Now(Mailbox.ListAsync(list.Query, cancel), cancel));
                break;
            case AgentAction.ReadMail read:
                Announce(action, action.UiActivityDescription(), cancel);
                KeepMail(await Now(Mailbox.ReadAsync(read.Number, cancel), cancel));
                break;
            case AgentAction.Confirm confirm:
                Announce(action, action.UiActivityDescription(), cancel);
                // The next action asks by itself, with everything it is about: one question is enough.
                if (queue.FirstOrDefault()?.Action is { } next && NextActionAsks(next)) (owedQuestion, owesGates) = (confirm.Question, confirm.Question == RiskGate.Question(next, resolver.LastObservation, null));
                else { await AskAsync(confirm.Question, cancel); discards.Approved(confirm.Question, access.Uptime); }
                break;
        }
    }

    private IMailing Mailbox => Mail ?? throw new FailedException("there is no mailbox");
    private void KeepMail(string text) => readMail = readMail is null ? text : readMail + "\n\n" + text;

    /// <summary>The delegate may cancel the queue in answer: then the action must not happen.</summary>
    private void Announce(AgentAction action, string description, CancellationToken cancel)
    {
        Delegate?.ExecutorWillPerform(action, description);
        cancel.ThrowIfCancellationRequested();
    }

    private async Task SettleAsync(TimeSpan time, CancellationToken cancel)
    {
        await access.WaitAsync(time, cancel);
        cancel.ThrowIfCancellationRequested();
    }

    /// <summary>The answer to a read, unless the action was stopped meanwhile.</summary>
    private static async Task<T> Now<T>(Task<T> read, CancellationToken cancel)
    {
        var answer = await read;
        cancel.ThrowIfCancellationRequested();
        return answer;
    }

    // ---- Approval

    private sealed record Approval(ConsentSnapshot Snapshot, ConsentRequest Request, double At);

    /// <summary>Whether the action after a `confirm` will probably ask with live details. If it doesn't after all, it owes the question (AskOwedAsync).</summary>
    private bool NextActionAsks(AgentAction? next)
    {
        if (next is null) return false;
        if (next is AgentAction.SendMail) return true;
        if (next is AgentAction.Click { Target: Target.Point, Button: MouseButton.Left }) return true; // What is there shows only then. If it needs no question, this one is owed.
        if (settings.ConfirmEveryChange && next.IsExternalChange()) return true;
        var front = access.Front; // An app opened in this batch isn't the one the model saw.
        if (RiskGate.Question(next, resolver.LastObservation, null) is not null || front?.Name is { Length: > 0 } app && RiskGate.Question(next, resolver.LastObservation, app) is not null) return true;
        return next is AgentAction.Key key && key.Combos.Any(c => RiskGate.RiskyShortcut(c, front?.AppId, front?.Name) is not null);
    }

    private bool ShouldConfirm(AgentAction action, bool isRisky) => ConsentGuard.ShouldConfirm(action, isRisky, settings.ConfirmEveryChange);

    /// <summary>Reads the live target and fields, stops when they can't be verified, and asks the user once.</summary>
    private async Task<Approval> RequestAsync(ConsentRequest request, CancellationToken cancel)
    {
        var read = await ReadAgainAsync(request, cancel);
        lastRead = Describe(request, read);
        if (read.Snapshot is not { } snapshot)
        {
            // Pages replace their elements while they load. Nothing was asked or done yet, so the model may look again and find the target anew, but not forever.
            if (read.Problem is null or ConsentStopReason.Unverifiable && request.ElementId is { } id && request.Element is not null && unreadTargets++ < LooksAgain)
                throw new FailedException($"#{id} can't be read any more; look again");
            throw new StoppedException(read.Problem ?? ConsentStopReason.Unverifiable);
        }
        if (snapshot.IsUnverifiable) throw Unverifiable;
        unreadTargets = 0;
        if (request is { IsKeyAction: true, Operation: ConsentOperation.Send }) snapshot = await SettledAsync(request, snapshot, cancel);
        if (!IsOrdered(request, snapshot) && !await IsAgreedDiscardAsync(request, snapshot, cancel)) await AskAsync(ConsentGuard.FormatPrompt(snapshot), cancel);
        if (request.Operation != ConsentOperation.Password) owedQuestion = null; // About what goes into a field, not about the step.
        return new(snapshot, request, access.Uptime);
    }

    /// <summary>Whether the user's own order is the approval: a message to the very person they named, or only the way to where it is written. It is
    /// verified again before the effect like any other approval.</summary>
    private bool IsOrdered(ConsentRequest request, ConsentSnapshot live)
    {
        if (settings.ConfirmEveryChange || request.Operation != ConsentOperation.Send || Delegate is not { } d || live.DialogWarning is not null || live.Fields.Any(f => f.IsSensitive || f.Kind == ConsentFieldKind.Amount)) return false;
        var recipients = live.Fields.Where(f => f.Kind == ConsentFieldKind.Recipient).Select(f => f.DisplayValue ?? "").ToList();
        return live.Operation switch
        {
            ConsentOperation.Send => d.ExecutorHasOrder(recipients),
            ConsentOperation.Open => true, // The quick switcher only goes to a conversation.
            ConsentOperation.Click => recipients.Count == 0 && d.ExecutorHasOrder(), // Nothing is written yet, and nobody is invited. Without an order it asks: a ready answer ("Reply Yes") is named like a way to write one.
            _ => false,
        };
    }

    /// <summary>Whether a mail needs no question: it goes only to the user's own address, or to addresses the user said themself. An address the model or a mail came up
    /// with is asked about, also under a name the user said, and so is every file that would leave the PC.</summary>
    private bool IsOrdered(PreparedMail mail)
    {
        if (settings.ConfirmEveryChange || mail.HasFiles || mail.Recipients is not { Count: > 0 } to || Delegate is not { } d || !d.ExecutorTakesOrders()) return false;
        var others = to.Where(a => !a.Equals(settings.UserMailAddress, StringComparison.OrdinalIgnoreCase)).ToList();
        return others.Count == 0 || d.ExecutorHasOrder(others);
    }

    /// <summary>Whether the user has just said yes to closing this very document without saving. Verified again before the click like any other approval.</summary>
    private async Task<bool> IsAgreedDiscardAsync(ConsentRequest request, ConsentSnapshot live, CancellationToken cancel) =>
        !settings.ConfirmEveryChange && request is { Operation: ConsentOperation.Delete, IsKeyAction: false, Element: { } button } && (owedQuestion is null || owesGates)
        && discards.Covers(live.Target.ElementLabel, await Now(access.DialogTextAsync(button), cancel), access.Uptime);

    /// <summary>Reads until the target can be verified or the time is up. What was read last counts, with every check.</summary>
    private async Task<ConsentRead> ReadAgainAsync(ConsentRequest request, CancellationToken cancel)
    {
        for (double deadline = access.Uptime + ReadAgainTimeout; ; await SettleAsync(ReadAgainPoll, cancel))
        {
            var read = await Now(access.CaptureAsync(request), cancel);
            bool unclear = read.Snapshot is { } s ? s.IsUnverifiable : read.Problem is null or ConsentStopReason.Unverifiable;
            if (!unclear || access.Uptime >= deadline) return read;
        }
    }

    /// <summary>Discord and other web apps tell a typed text a moment late. What is approved must be the whole of it: else the check right before the key finds the rest
    /// of the text, takes it for a change and stops. Reads until two reads in a row agree and hold what was just typed. When the time is up (the app may have made a
    /// picture of a smiley, or the user rewrote it) the last read counts: it is still compared before the key.</summary>
    private async Task<ConsentSnapshot> SettledAsync(ConsentRequest request, ConsentSnapshot first, CancellationToken cancel)
    {
        static string Plain(string? text) => string.Concat((text ?? "").Where(c => !ChatField.IsBlank(c.ToString())));
        var typed = typedLine.Pid == first.Target.Pid ? Plain(typedLine.Text) : "";
        bool HoldsTyped(ConsentSnapshot s) => typed.Length == 0 || s.Fields.Any(f => f.IsSensitive || Plain(f.DisplayValue).Contains(typed, StringComparison.Ordinal));
        var last = first;
        for (double deadline = access.Uptime + ReadAgainTimeout; access.Uptime < deadline;)
        {
            await SettleAsync(ReadAgainPoll, cancel);
            if ((await Now(access.CaptureAsync(request), cancel)).Snapshot is not { IsUnverifiable: false } next) continue;
            bool same = last.Matches(next);
            last = next;
            if (same && HoldsTyped(next)) break;
        }
        return last;
    }

    private static string Describe(ConsentRequest request, ConsentRead read) => $"{request.Operation} " + (read.Snapshot is not { } s ? $"unreadable ({read.Problem})"
        : $"as {s.Operation}, {s.Target}, {(s.IsComplete ? "complete" : "cut short")}, fields {string.Join('+', s.Fields.Select(f => f.IsReadable ? f.Kind.ToString() : f.Kind + "?").Distinct())}");

    private async Task VerifyAsync(Approval approved, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var live = await ReadAgainAsync(approved.Request with { Salt = approved.Snapshot.Salt }, cancel);
        lastRead = "again, " + Describe(approved.Request, live);
        if (live.Snapshot is { } now && approved.Snapshot.Differences(now) is { Length: > 0 } differences) lastRead += $", differs: {differences}";
        if (ConsentGuard.Verify(approved.Snapshot, live, approved.At, access.Uptime, ApprovalWindow) is { } reason) throw new StoppedException(reason);
    }

    /// <summary>For keys: hands the keyboard back, then checks that the approved app is in front and nothing changed.</summary>
    private async Task VerifyForKeysAsync(Approval approved, CancellationToken cancel)
    {
        // Apps report the focus a little after they come back to the front from under the question. Nothing is sent until everything matches.
        for (double deadline = access.Uptime + FocusReturnTimeout; ; await SettleAsync(FocusPoll, cancel))
        {
            await PrepareKeyboardAsync(cancel);
            try
            {
                var front = access.Front ?? throw Unverifiable;
                ThrowUnlessMatch(KeyboardTarget.MatchLiveApp(approved.Snapshot.Target.Pid, approved.Snapshot.Target.AppId, front.Pid, front.AppId, access.OwnPid));
                await VerifyAsync(approved, cancel);
                return;
            }
            catch (StoppedException e) when (e.Reason is ConsentStopReason.Changed or ConsentStopReason.Unverifiable && access.Uptime < deadline) { }
        }
    }

    private static void ThrowUnlessMatch(KeyboardTarget.LiveAppMatch match)
    {
        if (match == KeyboardTarget.LiveAppMatch.Changed) throw Changed;
        if (match == KeyboardTarget.LiveAppMatch.Unverifiable) throw Unverifiable;
    }

    private async Task AskAsync(string question, CancellationToken cancel)
    {
        bool yes = Delegate is { } d && await d.ExecutorNeedsConfirmationAsync(question);
        cancel.ThrowIfCancellationRequested();
        if (!yes) throw new DeclinedException();
    }

    /// <summary>Asks what an earlier `confirm` left to this action. True when it asked: the screen may have changed meanwhile, so everything is read again.</summary>
    private async Task<bool> AskOwedAsync(CancellationToken cancel)
    {
        if (owedQuestion is not { } question) return false;
        owedQuestion = null;
        await AskAsync(question, cancel);
        return true;
    }

    // ---- Pointer

    private async Task ClickAsync(AgentAction.Click action, Resolved target, CancellationToken cancel)
    {
        Approval? approved = null;
        UnknownPlace? blind = null;
        bool isAllowedPlace = false;
        var risk = await ClickRiskAsync(action, target, cancel);
        bool starts = action.Count > 1 && risk == ConsentOperation.Open;
        if (ShouldConfirm(action, risk is not null))
        {
            if (action.Count != 1 && !starts) throw Unverifiable;
            approved = await RequestAsync(new(risk ?? ConsentOperation.Click, $"click:{action.Button}|{action.Count}|{action.Modifiers}|{action.Target.ShortDescription}", risk is not null)
            {
                ElementId = IdOf(action.Target), Element = target.Native, Point = target.Native is null ? target.Point : null, AllowMissingWindow = starts,
            }, cancel);
        }
        else if (action.Button == MouseButton.Left && target.Element is null && await UnknownAtAsync(action.Target, target.Point, cancel) is { } unknown && !(isAllowedPlace = allowedPlaces is { } free && free == unknown.Pid && IsPlain(resolver.LastObservation, free))) blind = await AskUnknownAsync(action, unknown, cancel);
        else if (await AskOwedAsync(cancel))
        {
            await ClickAsync(action, await ResolveEnabledAsync(action.Target, cancel), cancel);
            return;
        }
        await VerifyPictureAsync(target, isAllowedPlace, cancel);
        System.Diagnostics.Debug.WriteLine($"[ActionExecutor.ClickAsync] Before PassThrough: target={target.Point}, action={action.Button}x{action.Count} mods={action.Modifiers}");
        await PassThroughAsync([target.Point], async () =>
        {
            RefuseBlocked(target.Point);
            await LeaveAsync(target, cancel);
            await GlideAsync(target.Point, cancel);
            if (approved is not null) await VerifyAsync(approved, cancel);
            if (blind is not null && await UnknownAtAsync(action.Target, target.Point, cancel) != blind) throw Changed;
            if (approved is null && blind is null) target = await FollowAsync(action.Target, target, cancel);
            else await VerifyClickPointAsync(action.Target, target, approved is not null, cancel);
            bool plain = action is { Button: MouseButton.Left, Count: 1, Modifiers: KeyModifiers.None };
            // A menu item reacts reliably to Invoke, without hover delays.
            bool pressed = plain && target.Element is { } e && target.Native is { } native && (e.Info.IsMenuBarItem || e.Info.Role is "AXMenuItem" or "AXMenuBarItem")
                && await Now(access.PressAsync(native), cancel) == PressOutcome.Performed;
            System.Diagnostics.Debug.WriteLine($"[ActionExecutor.ClickAsync] Calling input.ClickAsync: pressed={pressed}, target={target.Point}, action={action.Button}x{action.Count} mods={action.Modifiers}");
            if (!pressed) await input.ClickAsync(target.Point, action.Button, action.Count, action.Modifiers, cancel);
            cancel.ThrowIfCancellationRequested(); // A click cut short shows no ripple.
            overlay.ShowClickRipple(target.Point);
            await SettleAsync(ClickSettle, cancel);
            await SettleNoteAsync(action, target, cancel);
        }, cancel);
    }

    /// <summary>Where a click would land when nothing there says what it is: a window that draws everything itself, or a picture without a name.</summary>
    private sealed record UnknownPlace(int? Pid, string App, string Key);

    /// <summary>Null when the screen tells what is at the point, so that the risk could be judged.</summary>
    private async Task<UnknownPlace?> UnknownAtAsync(Target target, PointD point, CancellationToken cancel)
    {
        if (resolver.LastObservation is { } screen && RiskGate.ElementAt(target, screen) is { } seen && RiskGate.SaysWhatItIs(seen)) return null;
        var hit = await Now(access.HitAsync(point), cancel);
        return hit is not null && RiskGate.SaysWhatItIs(hit.Info) ? null : new(access.Front?.Pid, access.Front?.Name ?? L10n.Tr("risk.app_fallback"), hit?.Element.Key ?? "");
    }

    /// <summary>Nobody can tell what the click does, so it can't be called harmless either. What the model wrote in its own `confirm` is part of the one question.</summary>
    private async Task<UnknownPlace> AskUnknownAsync(AgentAction.Click action, UnknownPlace place, CancellationToken cancel)
    {
        bool forAll = place.Pid is { } pid && IsPlain(resolver.LastObservation, pid);
        var question = L10n.Format(forAll ? "risk.click_unknown_task" : "risk.click_unknown", place.App, action.Target.ShortDescription);
        if (owedQuestion is { } owed) question = owed + "\n" + question;
        owedQuestion = null;
        await AskAsync(question, cancel);
        if (forAll) allowedPlaces = place.Pid;
        return place;
    }

    /// <summary>The app in which the user has allowed places nobody can read, until the task ends.</summary>
    private int? allowedPlaces;
    /// <summary>The window's texts were read, and none of them pays, sends or deletes. Without that every place is asked about.</summary>
    private static bool IsPlain(ScreenObservation? screen, int pid) => screen is { PictureMark: not null } && screen.Pid == pid
        && !screen.Elements.Any(e => RiskGate.RiskyLabel(e) is not null || RiskGate.LooksLikeRiskyButton(e) || RiskGate.ConfirmsWarning(e, screen) is not null);

    /// <summary>A window that draws itself can't be asked what is at a place. It has to look as it did when the model saw it.</summary>
    /// <param name="isAllowedPlace">Nobody was asked about this very place: only the picture speaks for it, as for a text read from one.</param>
    private async Task VerifyPictureAsync(Resolved target, bool isAllowedPlace, CancellationToken cancel)
    {
        if (target.Native is not null || target.Element is { Info.IsFromPicture: false }) return;
        var place = target.Element?.Info.Frame ?? new RectD(target.Point.X - 20, target.Point.Y - 20, 40, 40);
        var same = await Now(resolver.LooksSameAsync(place), cancel);
        if (same == false) throw Changed;
        // Nothing was done yet, so the model may look again.
        if (same is null && (target.Element is not null || isAllowedPlace)) throw new FailedException("that place can't be compared with the picture it was read from; look again");
        // The text was read in this app's window: the click has to go there too.
        if (target.Element is { } text && await Now(access.HitAsync(target.Point), cancel) is { } hit && hit.Element.Pid is { } pid && pid != text.Pid) throw Changed;
    }

    /// <summary>A plain left click on a text field that then has the focus ends the wait for an earlier Tab or Return. After any other click the
    /// next text still waits.</summary>
    private async Task SettleNoteAsync(AgentAction.Click action, Resolved target, CancellationToken cancel)
    {
        if (focusBeforeKey is null || action.Button != MouseButton.Left || action.Modifiers != 0) return;
        object? clicked = target.Native;
        var role = target.Element?.Info.Role;
        if (target.Element is null && await access.HitAsync(target.Point) is { } hit) (clicked, role) = (hit.Element, hit.Info.Role);
        if (clicked is null || role is null || !UIElementInfo.TextInputRoles.Contains(role)) return;
        var field = await access.FocusedFieldAsync();
        if (SetFocusCheck.FocusLanded(field.Role, await Now(access.RelationAsync(field.Element, clicked), cancel))) focusBeforeKey = null;
    }

    /// <summary>A click nobody had to be asked about: a control that is still sliding into place (a window that opens) is followed until it stands still.
    /// Every look checks it anew, as the first one did.</summary>
    private async Task<Resolved> FollowAsync(Target target, Resolved resolved, CancellationToken cancel)
    {
        if (target is not Target.Element { Id: var id }) return resolved;
        for (int look = 0; look < LooksWhileMoving; look++)
        {
            var now = await ResolveAsync(target, true, cancel);
            if (now.Point == resolved.Point) return now;
            resolved = now;
            RefuseBlocked(resolved.Point);
            await GlideAsync(resolved.Point, cancel);
            await SettleAsync(FocusSettle, cancel);
        }
        throw new FailedException($"#{id} keeps moving; look again");
    }
    private const int LooksWhileMoving = 15;

    private async Task VerifyClickPointAsync(Target target, Resolved resolved, bool requireHit, CancellationToken cancel)
    {
        if (target is not Target.Element) return;
        try { if ((await ResolveAsync(target, true, cancel)).Point != resolved.Point) throw Changed; }
        catch (Exception e) when (e is FailedException or DisabledException) { throw Changed; }
        if (requireHit && resolved.Native is { } native && !await Now(access.HitsAsync(native, resolved.Point), cancel)) throw Changed;
    }

    /// <summary>What a click would do, judged by the live element (or what is under the point); null when harmless.</summary>
    private async Task<ConsentOperation?> ClickRiskAsync(AgentAction.Click action, Resolved target, CancellationToken cancel)
    {
        if (action.Button != MouseButton.Left) return null;
        UIElementInfo? info = null;
        if (target.Element is { } element)
        {
            info = element.Info;
            if (target.Native is { } native)
            {
                if (await Now(access.IdentityAsync(native), cancel) is { } live) info = info with { Role = live.Role ?? info.Role, Label = string.IsNullOrEmpty(live.Label) ? info.Label : live.Label };
                if (RiskGate.RiskyLabel(info) is null && RiskGate.AcceptsDialogWarning(info.Label) && await Now(access.DialogTextAsync(native), cancel) is { } dialog) info = info with { Dialog = dialog };
            }
        }
        else info = (await Now(access.HitAsync(target.Point), cancel))?.Info;

        if (action.Count > 1 && access.Front?.AppId is { } app)
        {
            var shown = resolver.LastObservation is { } s ? RiskGate.ElementAt(action.Target, s, anyRole: true) : null;
            if (new[] { info, shown }.Any(e => e is not null && RiskGate.IsProgramFile(app, e.Label))) return ConsentOperation.Open;
        }
        // Its name may hide what it is; when nobody can tell, the user is asked.
        if (action.Count > 1 && await Now(access.StartsProgramAsync(target.Point), cancel) is not false) return ConsentOperation.Open;
        ConsentOperation? Judge(UIElementInfo e) => RiskGate.RiskyLabel(e) is { } label ? RiskGate.ClassifyOperation(label)
            : RiskGate.ConfirmsWarning(e, resolver.LastObservation) is not null ? ConsentOperation.Submit : action.Count == 1 && RiskGate.LooksLikeRiskyButton(e) ? ConsentOperation.Click : null;
        // A hit on an icon inside a risky button must not lower the risk that was seen.
        if ((info is null || RiskGate.RiskyLabel(info) is null) && resolver.LastObservation is { } screen && RiskGate.ElementAt(action.Target, screen) is { } seen && Judge(seen) is { } observed) return observed;
        return info is null ? null : Judge(info);
    }

    private async Task DragAsync(AgentAction.Drag drag, CancellationToken cancel)
    {
        Announce(drag, L10n.Format("executor.activity.drag", Phrase(drag.From), Phrase(drag.To)), cancel);
        var start = await ResolveAsync(drag.From, false, cancel);
        var end = await ResolveAsync(drag.To, false, cancel);
        bool toTrash = end.Element is { } e ? RiskGate.IsTrash(e.Info.Label) || end.Native is { } native && (await Now(access.IdentityAsync(native), cancel))?.Label is { } label && RiskGate.IsTrash(label)
            : (await Now(access.HitAsync(end.Point), cancel)) is { } hit && RiskGate.IsTrash(hit.Info.Label);
        Approval? approved = null;
        if (ShouldConfirm(drag, toTrash))
            approved = await RequestAsync(new(toTrash ? ConsentOperation.Delete : ConsentOperation.Drag, $"drag:{Phrase(drag.From)}->{Phrase(drag.To)}", toTrash)
            {
                Detail = Phrase(drag.To), ElementId = IdOf(drag.To), Element = end.Native, Point = end.Native is null ? end.Point : null, AllowMissingWindow = toTrash,
            }, cancel);
        else if (await AskOwedAsync(cancel)) { await DragAsync(drag, cancel); return; }
        await PassThroughAsync([start.Point, end.Point], async () =>
        {
            RefuseBlocked(start.Point);
            await GlideAsync(start.Point, cancel);
            if (approved is not null) await VerifyAsync(approved, cancel);
            var duration = TimeSpan.FromSeconds(Math.Max(0.2, AppSettings.GlideDuration(settings.MouseSpeed).TotalSeconds * 1.5));
            overlay.MoveAgentCursor(end.Point, duration);
            await input.DragAsync(start.Point, end.Point, duration, cancel);
            overlay.AgentPointerMoved(end.Point);
            await SettleAsync(ClickSettle, cancel);
        }, cancel);
    }

    private async Task ScrollAsync(AgentAction.Scroll scroll, CancellationToken cancel)
    {
        var what = ScrollDescription(scroll.Dx, scroll.Dy);
        Announce(scroll, scroll.Target is { } t ? L10n.Format("executor.activity.scroll_in", what, Phrase(t)) : what, cancel);
        var target = scroll.Target is null ? null : await ResolveAsync(scroll.Target, false, cancel);
        Approval? approved = null;
        if (ShouldConfirm(scroll, false))
            approved = await RequestAsync(new(ConsentOperation.Scroll, $"scroll:{scroll.Dx},{scroll.Dy}|{scroll.Target?.ShortDescription ?? "cursor"}", false)
            {
                Detail = what, ElementId = IdOf(scroll.Target), Element = target?.Native, Point = target is not null && target.Native is null ? target.Point : null,
            }, cancel);
        // Without a target the wheel turns wherever the pointer is, which may be the panel the user just clicked into.
        await PassThroughAsync([target?.Point ?? input.MouseLocation], async () =>
        {
            RefuseBlocked(target?.Point ?? input.MouseLocation);
            if (target is not null) await GlideAsync(target.Point, cancel);
            if (approved is not null) await VerifyAsync(approved, cancel);
            await input.ScrollAsync(target?.Point, scroll.Dx, scroll.Dy, cancel);
        }, cancel);
    }

    /// <summary>Hyperglide's windows let the mouse through during a pointer action: the model aims at what is under them.</summary>
    private async Task PassThroughAsync(IReadOnlyList<PointD> points, Func<Task> body, CancellationToken cancel)
    {
        System.Diagnostics.Debug.WriteLine($"[ActionExecutor.PassThroughAsync] Entering for points: {string.Join(", ", points)}");
        using var opened = access.LetMouseThrough(points);
        if (opened is not null)
        {
            System.Diagnostics.Debug.WriteLine($"[ActionExecutor.PassThroughAsync] Windows opened, waiting {PassThroughSettle.TotalMilliseconds}ms");
            await SettleAsync(PassThroughSettle, cancel);
        }
        else
        {
            System.Diagnostics.Debug.WriteLine($"[ActionExecutor.PassThroughAsync] No windows to make transparent");
        }
        try
        {
            await body();
        }
        finally
        {
            if (opened is not null)
            {
                System.Diagnostics.Debug.WriteLine($"[ActionExecutor.PassThroughAsync] Body done, waiting {PassThroughSettle.TotalMilliseconds}ms for events to arrive before restore");
                await SettleAsync(PassThroughSettle, cancel); // The last events must arrive before the panel takes the mouse back.
                System.Diagnostics.Debug.WriteLine($"[ActionExecutor.PassThroughAsync] Restore complete");
            }
        }
    }

    /// <summary>A second click on one button: apps made with WinUI (File Explorer, Settings) swallow it when their menu was closed with Escape and the
    /// pointer never left the button. So it leaves first, by the nearest way. Not in a menu: that would close with it.</summary>
    private async Task LeaveAsync(Resolved target, CancellationToken cancel)
    {
        if (target.Element is not { Info: { Layer: null, IsFromPicture: false, Frame: var f } } || !f.Contains(target.Point) || input.MouseLocation.DistanceTo(target.Point) >= 1) return;
        var p = target.Point;
        var outside = new[] { new PointD(p.X, f.MinY - Leave), new PointD(p.X, f.MaxY + Leave), new PointD(f.MinX - Leave, p.Y), new PointD(f.MaxX + Leave, p.Y) }
            .Where(o => o.DistanceTo(p) <= LongestLeave && resolver.CurrentCanvas.DisplayFrame.Contains(o)).OrderBy(o => o.DistanceTo(p)).ToList();
        if (outside.Count == 0) return;
        await input.MoveAsync(outside[0], TimeSpan.Zero, cancel);
        await SettleAsync(LeaveSettle, cancel);
    }
    private const double Leave = 8, LongestLeave = 200;

    /// <summary>The real pointer and the overlay's badge together. Short hops are quicker (40 % at least, full length from 600 px).</summary>
    private async Task GlideAsync(PointD point, CancellationToken cancel)
    {
        double distance = input.MouseLocation.DistanceTo(point);
        var duration = distance < 1 ? TimeSpan.Zero : AppSettings.GlideDuration(settings.MouseSpeed) * Math.Clamp(distance / 600, 0.4, 1);
        overlay.MoveAgentCursor(point, duration);
        await input.MoveAsync(point, duration, cancel);
        cancel.ThrowIfCancellationRequested();
        overlay.AgentPointerMoved(point);
    }

    /// <summary>Windows drops such input without an error, so say it instead of pretending.</summary>
    private void RefuseBlocked(PointD? point)
    {
        if (access.BlockedApp(point) is { } app)
            throw new FailedException($"{app} runs as administrator, so Windows blocks clicks and keys from Hyperglide there; the user can restart Hyperglide as administrator in Settings > Permissions, or do this step");
    }

    // ---- open

    private async Task OpenAsync(AgentAction.Open open, CancellationToken cancel)
    {
        Announce(open, L10n.Format("executor.activity.open", open.What.TruncatedForDisplay(48)), cancel);
        // While keys are held for another app the page opens through the launcher, without keys.
        if (AppLauncher.WebUrl(open.What) is { } url && ActiveHold() is null && access.BlockedApp(null) is null && AppLauncher.BrowserInFront(access.Front) is { } browser)
        {
            var text = url.OriginalString;
            Approval? approvedTab = null;
            if (ShouldConfirm(open, false))
            {
                approvedTab = await RequestAsync(new(ConsentOperation.Open, "open-tab:" + text, false) { Detail = L10n.Format("risk.consent.open_current_tab", text.TruncatedForDisplay(100)), ExpectedApp = access.Front }, cancel);
                if (access.Front?.Pid != browser.Pid) throw Changed;
                await VerifyAsync(approvedTab, cancel);
            }
            // The same tab, as a person would: "open YouTube", then "play a video" must not leave two YouTube tabs.
            if (await OpenInCurrentTabAsync(text, browser, cancel))
            {
                AddFeedback($"opened {text.TruncatedForDisplay(80)} in the current {browser.Name} tab");
                return;
            }
            if (approvedTab is not null) throw Changed;
            Adopt(await Now(launcher.OpenWebPageAsync(url, browser, cancel), cancel), "the address bar didn't take focus, so it opened in a new tab");
            return;
        }

        bool preapproved = false;
        if (ShouldConfirm(open, false))
        {
            await VerifyAsync(await RequestAsync(new(ConsentOperation.Open, "open:" + open.What, false) { Detail = open.What.TruncatedInTheMiddle(100), AllowMissingWindow = true }, cancel), cancel);
            preapproved = true;
        }
        Adopt(await Now(launcher.OpenAsync(open.What, async prompt =>
        {
            if (preapproved) { preapproved = false; return; }
            await VerifyAsync(await RequestAsync(new(ConsentOperation.Open, $"open-prompt:{open.What}|{prompt}", true) { Detail = prompt.TruncatedInTheMiddle(120), AllowMissingWindow = true }, cancel), cancel);
        }, cancel), cancel), null);
    }

    /// <summary>When the opened app isn't in front yet, keys wait for it, so they don't land in the previous app.</summary>
    private void Adopt(OpenResult result, string? note)
    {
        var message = note is null ? result.Message : $"{result.Message} ({note})";
        OpenedAppPid = result.Pid;
        if (result.NotInFront is { } pending)
        {
            hold = new(pending.Pid, pending.Name, resolver.LastObservation?.Timestamp, generation, access.Uptime);
            message += "; keys wait for it and are refused if another app stays in front";
        }
        else hold = null;
        AddFeedback(message);
    }

    /// <summary>Ctrl+L, the address and Return, but only once the focus is in the address bar and not in a field of the page. False when it never
    /// got there; then nothing was typed.</summary>
    private async Task<bool> OpenInCurrentTabAsync(string url, FrontBrowser browser, CancellationToken cancel)
    {
        await PrepareKeyboardAsync(cancel);
        await input.PressAsync([new(KeyModifiers.Control, "l")], cancel);
        await SettleAsync(KeySettle, cancel);
        for (double deadline = access.Uptime + LandTimeout; await AddressBarAsync(browser.Pid, cancel) is null;)
        {
            if (access.Uptime >= deadline) return false;
            await SettleAsync(LandPoll, cancel);
        }
        if (access.Front?.Pid != browser.Pid || await AddressBarAsync(browser.Pid, cancel) is not { } bar) throw Changed;
        await TypeInputAsync(url, bar, false, browser.Pid, cancel);
        // A completion the browser appended ("wp.pl" → "wp.pl/pogoda") is still selected: remove it.
        await RequireSameFocusAsync(bar, cancel);
        await input.PressAsync([new(0, "delete"), new(0, "return")], cancel);
        await SettleAsync(KeySettle, cancel);
        return true;
    }

    private async Task<FocusedField?> AddressBarAsync(int browser, CancellationToken cancel)
    {
        var field = await Now(access.FocusedFieldAsync(), cancel);
        if (field is not { Element: { } element, Role: { } role } || element.Pid != browser || !AddressBarCheck.Roles.Contains(role)) return null;
        return AddressBarCheck.Accepts(role, await Now(access.IsInsideWebPageAsync(element), cancel), true) ? field : null;
    }
}
