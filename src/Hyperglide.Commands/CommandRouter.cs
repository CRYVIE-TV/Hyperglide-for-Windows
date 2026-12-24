using System.ComponentModel;
namespace Hyperglide.Commands;

/// <summary>What a command does outside Hyperglide. Tests pass stand-ins.</summary>
internal sealed record CommandActions
{
    /// <summary>Opens T3 Code and, with a draft, prepares it there without sending.</summary>
    public required Func<string?, Func<Task>?, CancellationToken, Task<string>> OpenT3 { get; init; }
    public required Func<RecordingCommand, Func<Task>?, CancellationToken, Task<string>> Recording { get; init; }
    public required NoteAction Note { get; init; }
    public Func<NoteAction>? BindActiveT3 { get; init; }
    public Func<NoteCommand, NoteAction>? BindEntry { get; init; }
    /// <summary>bool: the window of T3 Code must stay the same too.</summary>
    public Func<CommandTargetReading?, bool, NoteAction>? BindPaste { get; init; }
    public Func<NoteAction?>? PrepareActiveT3 { get; init; }
    public Func<Task<ShelfContents>>? Contents { get; init; }
}

/// <summary>Limits of an interpretation, the reading of the Shelf included.</summary>
internal sealed record InterpretationLimits
{
    public TimeSpan Total { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan Place { get; init; } = TimeSpan.FromMilliseconds(1500);
    public Func<TimeSpan> Now { get; init; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);
    public Func<string> MakeRef { get; init; } = ShelfListEntry.MakeRef;
}

/// <summary>Runs local commands, one at a time. A recognized command that fails is reported and never handed to the model. A request for
/// the Shelf that the grammar doesn't know may be interpreted by the selected model first; whatever goes wrong there ends in the same
/// hint as without a model. UI thread.</summary>
internal sealed class CommandRouter(ILocalCommandHost host, CommandActions actions, IShelfModels? models = null, InterpretationLimits? limits = null,
    Func<string, string>? modelName = null)
{
    private enum Stage { Confirming, Running, Interpreting }

    /// <summary>One command from its start to its answer. Once it has an answer (also "stopped") nothing it still does is heard.</summary>
    private sealed class Attempt(Stage stage, string text, bool keepsText)
    {
        public Stage Stage = stage;
        public readonly TaskCompletionSource<LocalCommandResult> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Source = new();
        public CancellationToken Cancel => Source.Token;
        public string Text => text;
        /// <summary>What goes back into the field: the user's own words, when Text is what they stand for.</summary>
        public string Said { get; init; } = text;
        public bool KeepsText => keepsText;
        // Interpretation
        public ShelfChannel? Channel;
        public CommandFamily Family;
        public TimeSpan Deadline;
        public bool HasSent;
        public PropertyChangedEventHandler? Watch;
    }

    private readonly InterpretationLimits limits = limits ?? new();
    private Attempt? current, recordingMark;
    private AppSettings Settings => host.Settings;

    public bool IsBusy => current is not null;
    /// <summary>A recording is going on as far as Hyperglide knows. The mark stays while the outcome of a start is unknown.</summary>
    public bool IsRecording { get; private set; }
    public Action<bool>? OnRecording { get; set; }
    /// <summary>What to show while a command still runs.</summary>
    public Action<string>? OnProgress { get; set; }
    /// <summary>The words of a command that didn't run, to be put back into the field.</summary>
    public Action<string>? OnKeepText { get; set; }
    /// <summary>The bar stays in the recording, so it isn't hidden when one starts.</summary>
    public Func<bool> KeepsBarInRecording { get; set; } = () => false;

    private static LocalCommandResult Done(string? message) => new(LocalCommandOutcome.Handled, string.IsNullOrEmpty(message) ? null : message);
    private static LocalCommandResult Failed(string message) => new(LocalCommandOutcome.Failed, message);
    private static readonly LocalCommandResult NotACommand = new(LocalCommandOutcome.NotACommand, null);

    /// <summary>text is already expanded. target: where the user worked. fromAssistantShortcut: text is the prompt of the user's own shortcut to
    /// the assistant. The command starts before this returns; cancel ends it at once.</summary>
    public Task<LocalCommandResult> RunAsync(string text, CommandTargetReading? target = null, bool fromAssistantShortcut = false, CancellationToken cancel = default, string? said = null)
    {
        said ??= text;
        SupersedeInterpretation();
        bool agentBusy = host.IsTaskRunning;
        var recognized = LocalCommand.Recognize(text);
        if ((recognized is null || recognized == LocalCommand.UnclearShelf) && !IsBusy && !agentBusy
            && (recognized is not null || !(Settings.InstantCommands && InstantPhrases.Match(text)))
            && StartInterpretation(text, said, fromAssistantShortcut, target, cancel) is { } interpreted) return interpreted;
        if (recognized is not { } command)
            return Task.FromResult(!IsBusy ? NotACommand : Failed(L10n.Tr(current!.Stage == Stage.Confirming ? "local_cmd.msg.busy_confirming" : "local_cmd.msg.busy_free_text")));
        bool keeps = command is LocalCommand.Voice { Command: VoiceCommand.DraftT3 or VoiceCommand.ClarifyNote or VoiceCommand.ClarifyShelfTransfer or VoiceCommand.ClarifyShelfPaste
            or VoiceCommand.ClarifyPasteSource or VoiceCommand.Note { Command: NoteCommand.Save or NoteCommand.DraftT3 or NoteCommand.Paste } };
        LocalCommandResult Refuse(string message)
        {
            if (keeps) OnKeepText?.Invoke(said);
            return Failed(message);
        }
        if (command is LocalCommand.Help) return Task.FromResult(Done(L10n.Tr("local_cmd.msg.help")));
        if (IsBusy) return Task.FromResult(Refuse(BusyMessage));
        if (agentBusy && RefusalDuringTask(command) is { } reason) return Task.FromResult(Refuse(reason));
        return Start(command, said, keeps, Refuse, target, cancel);
    }

    private string BusyMessage => L10n.Tr(current?.Stage == Stage.Confirming ? "local_cmd.msg.busy_confirming" : "local_cmd.msg.busy");

    /// <summary>Stop. What already happened isn't undone, and a started recording goes on.</summary>
    public void Cancel()
    {
        if (current is not { } attempt) return;
        End(attempt, Done(L10n.Tr(attempt.Stage switch
        {
            Stage.Interpreting => "shelf.interpret.stopped", Stage.Confirming => "local_cmd.msg.cancelled", _ => "local_cmd.msg.stopped",
        })));
    }

    /// <summary>A newer request takes over: an answer still awaited is dropped without a word.</summary>
    public void SupersedeInterpretation() { if (current is { Stage: Stage.Interpreting } attempt) End(attempt, Done(null)); }

    private void End(Attempt attempt, LocalCommandResult result)
    {
        if (current == attempt) current = null;
        StopWatching(attempt);
        attempt.Result.TrySetResult(result);
        attempt.Source.Cancel();
    }

    private void Mark(bool on, Attempt attempt)
    {
        recordingMark = attempt;
        IsRecording = on;
        OnRecording?.Invoke(on);
    }

    /// <summary>What a status answer said. It is newer than any start, whose late failure can't take it back.</summary>
    public void NoteRecording(bool on)
    {
        recordingMark = null;
        IsRecording = on;
        OnRecording?.Invoke(on);
    }

    // ---- Commands

    private Task<LocalCommandResult> Start(LocalCommand command, string text, bool keeps, Func<string, LocalCommandResult> refuse, CommandTargetReading? target, CancellationToken cancel)
    {
        Task<LocalCommandResult> Answer(string? key = null) => Task.FromResult(Done(key is null ? null : L10n.Tr(key)));
        Task<LocalCommandResult> Run(Func<Attempt, Task<string>> body, Action<Attempt>? then = null) => RunAsync(new(Stage.Running, text, keeps), body, then, cancel);
        switch (command)
        {
            case LocalCommand.Settings: host.OpenSettings(null); return Answer();
            case LocalCommand.Recording { Command: RecordingCommand.Start }: return RunAsync(new(Stage.Confirming, text, keeps), StartRecordingAsync, null, cancel);
            case LocalCommand.Recording { Command: var recording }:
                return Run(a => actions.Recording(recording, Approve(a, recording switch
                {
                    RecordingCommand.Pause => "local_change.studio.pause", RecordingCommand.Resume => "local_change.studio.resume", RecordingCommand.Marker => "local_change.studio.marker",
                    RecordingCommand.Finish => "local_change.studio.finish", RecordingCommand.OpenControls => "local_change.studio.controls", _ => null,
                }), a.Cancel), a =>
                {
                    if (recording == RecordingCommand.Finish) Mark(false, a);
                    else if (recording is RecordingCommand.Pause or RecordingCommand.Resume or RecordingCommand.Marker) Mark(true, a);
                });
        }
        switch (((LocalCommand.Voice)command).Command)
        {
            case VoiceCommand.HideBar: host.HideBar(); return Answer("local_cmd.hide_bar");
            case VoiceCommand.ClearDrawings: host.ClearDrawings(); return Answer("local_cmd.clear_drawings");
            case VoiceCommand.NewConversation: host.NewConversation(); return Answer();
            case VoiceCommand.Conversation { On: var on }:
                host.SetConversation(on);
                return Answer(on ? null : "local_cmd.conversation_ended"); // Started, the bar shows that it listens.
            case VoiceCommand.SelectModel { Id: var id }: return Run(a => SelectModelAsync(id.Trim()));
            case VoiceCommand.Effort { Level: var level }:
                if (!Settings.IsAIActivated) return Task.FromResult(Failed(L10n.Tr("local_cmd.effort.no_ai")));
                return Task.FromResult(host.SelectEffort(level) is { } problem ? Failed(problem)
                    : Done(L10n.Format("local_cmd.effort.set", CommandMessages.EffortLabel(level), NameOf(Settings.Model))));
            case VoiceCommand.OpenT3:
                return Run(async a =>
                {
                    if (Approve(a, "local_change.t3.open") is { } approve) await approve();
                    return await actions.OpenT3(null, null, a.Cancel);
                });
            case VoiceCommand.DraftT3 { Text: var draft }:
                return Run(async a =>
                {
                    var approve = Settings.ConfirmEveryChange ? () => AskAsync(a, L10n.Format("local_change.t3.draft", draft)) : (Func<Task>?)null;
                    if (approve is not null) await AskAsync(a, L10n.Tr("local_change.t3.open"));
                    return await actions.OpenT3(draft, approve, a.Cancel);
                });
            case VoiceCommand.ClarifyShelfTransfer: return Task.FromResult(refuse(L10n.Tr("notes.transfer_help")));
            case VoiceCommand.ClarifyShelfPaste c: return Task.FromResult(refuse(CommandMessages.ShelfPasteHelp(c.Scope, c.Position, c.NewThread)));
            case VoiceCommand.ClarifyPasteSource: return Task.FromResult(refuse(L10n.Tr("notes.paste_source_help")));
            case VoiceCommand.ClarifyNote: return Task.FromResult(refuse(L10n.Tr("notes.clarify")));
            case VoiceCommand.Note { Command: var note }:
                // Bound now, before the bar hands the keyboard back.
                NoteAction action = note is NoteCommand.Paste && actions.BindPaste is { } bind ? bind(target, false)
                    : note.WithDestination() is NoteCommand.DraftT3 { ActiveOnly: true } ? actions.BindActiveT3?.Invoke() ?? ((_, _, _, _) => throw new T3Exception(T3Error.ShelfFieldUnavailable))
                    : actions.Note;
                return Run(a => action(note, null, Settings.ConfirmEveryChange ? question => AskAsync(a, question) : null, a.Cancel));
            default: throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    /// <summary>Runs a Shelf command made from a model's answer. Only paste, copy and show run, and those that are off don't. entry: the one the
    /// command was made for. With choice, pasting and copying ask in any case, and the question starts with it.</summary>
    internal Task<LocalCommandResult> RunShelfAsync(NoteCommand command, ClipNote? entry, CommandTargetReading? target = null, NoteAction? prepared = null, string? choice = null,
        string text = "", CancellationToken cancel = default)
    {
        var local = LocalCommand.Of(command);
        bool allowed = command switch { NoteCommand.Show => true, NoteCommand.Save => false, _ => entry is not null };
        var refusal = !allowed ? L10n.Tr("notes.transfer_help")
            : local.Family() is { } family && Settings.DisabledCommands.Contains(family) ? L10n.Tr("alias.disabled.message")
            : IsBusy ? BusyMessage : host.IsTaskRunning ? RefusalDuringTask(local) : null;
        if (refusal is not null)
        {
            OnKeepText?.Invoke(text);
            return Task.FromResult(Failed(refusal));
        }
        var action = prepared is not null && (command is NoteCommand.Paste || command.WithDestination() is NoteCommand.DraftT3 { ActiveOnly: true }) ? prepared
            : command is NoteCommand.Paste && target is not null && actions.BindPaste is { } bind ? bind(target, false)
            : actions.BindEntry?.Invoke(command) ?? actions.Note;
        return RunAsync(new(Stage.Running, text, true), async a =>
        {
            if (!Settings.ConfirmEveryChange && choice is null) return await action(command, entry, null, a.Cancel);
            // The Shelf itself asks about the others, with the entry in the question.
            if (command is NoteCommand.Show or NoteCommand.Select) await AskAsync(a, L10n.Tr("local_change.shelf.show"));
            return await action(command, entry, question => AskAsync(a, choice is null ? question : choice + "\n" + question), a.Cancel);
        }, null, cancel);
    }

    private Task<LocalCommandResult> RunAsync(Attempt attempt, Func<Attempt, Task<string>> body, Action<Attempt>? then, CancellationToken cancel)
    {
        current = attempt;
        var stop = cancel.Register(Context(() => { if (current == attempt) Cancel(); }));
        _ = attempt.Result.Task.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
        _ = Go();
        return attempt.Result.Task;

        async Task Go()
        {
            try
            {
                var message = await body(attempt);
                if (current != attempt) return;
                then?.Invoke(attempt);
                End(attempt, Done(message));
            }
            catch (Exception e)
            {
                if (current != attempt) return;
                if (attempt.KeepsText) OnKeepText?.Invoke(attempt.Said);
                End(attempt, e is OperationCanceledException ? Done(e is Declined d ? d.Message : L10n.Tr("local_change.cancelled")) : Failed(CommandMessages.Describe(e)));
            }
        }
    }

    /// <summary>A token may be cancelled on another thread.</summary>
    private static Action Context(Action action)
    {
        var context = SynchronizationContext.Current;
        return () => { if (context is null || context == SynchronizationContext.Current) action(); else context.Post(_ => action(), null); };
    }

    private sealed class Declined(string message) : OperationCanceledException(message);

    private async Task AskAsync(Attempt attempt, string question)
    {
        if (current != attempt) throw new OperationCanceledException();
        bool yes = await host.ConfirmAsync(question);
        if (current != attempt || !yes) throw new OperationCanceledException();
    }

    private Func<Task>? Approve(Attempt attempt, string? key) => key is null || !Settings.ConfirmEveryChange ? null : () => AskAsync(attempt, L10n.Tr(key));

    private string NameOf(string id) => modelName?.Invoke(id) ?? id;

    private async Task<string> SelectModelAsync(string id)
    {
        bool wasActive = Settings.IsAIActivated && Settings.Model == id;
        if (await host.SelectModelAsync(id) is { } problem) throw new Refusal(problem);
        var message = L10n.Format(wasActive ? "local_cmd.model_already" : "local_cmd.model_selected", NameOf(id));
        // Consent to clips stays the user's own choice in Settings.
        return id == AppSettings.AstraClipModelId && !Settings.AstraClipConsent ? message + L10n.Tr("local_cmd.astra_consent_hint") : message;
    }
    private sealed class Refusal(string message) : LocalCommandException(message);

    /// <summary>Asks, hides the bar and marks the recording before OBS starts. The mark is taken back only after a confirmed failure, also a
    /// late one of a stopped start, but never a newer mark.</summary>
    private async Task<string> StartRecordingAsync(Attempt attempt)
    {
        bool yes = await host.ConfirmAsync(L10n.Tr("local_cmd.msg.start_confirmation"));
        if (current != attempt) throw new OperationCanceledException();
        if (!yes) throw new Declined(L10n.Tr("local_cmd.recording_declined"));
        attempt.Stage = Stage.Running;
        if (!KeepsBarInRecording()) host.HideBar();
        Mark(true, attempt);
        try { return await actions.Recording(RecordingCommand.Start, null, attempt.Cancel); }
        catch (ObsException e) when (e.IsConfirmedFailure)
        {
            if (recordingMark == attempt) Mark(false, attempt);
            throw;
        }
    }

    private static string? RefusalDuringTask(LocalCommand command)
    {
        var key = command switch
        {
            LocalCommand.Settings => "local_cmd.refusal.settings",
            LocalCommand.Recording { Command: RecordingCommand.Start } => "local_cmd.refusal.ss_start",
            LocalCommand.Recording { Command: RecordingCommand.OpenControls } => "local_cmd.refusal.ss_window",
            LocalCommand.Voice { Command: var c } => c switch
            {
                VoiceCommand.SelectModel or VoiceCommand.Effort => "local_cmd.refusal.model_effort",
                VoiceCommand.NewConversation => "local_cmd.msg.busy_new_conversation",
                VoiceCommand.OpenT3 or VoiceCommand.DraftT3 or VoiceCommand.Note { Command: NoteCommand.DraftT3 } => "local_cmd.refusal.t3",
                VoiceCommand.Note { Command: NoteCommand.Paste } => "local_cmd.refusal.paste",
                VoiceCommand.Note { Command: not NoteCommand.Save } => "local_cmd.refusal.notes",
                _ => null,
            },
            _ => null, // Finishing in OBS opens no window.
        };
        return key is null ? null : L10n.Tr(key);
    }

    // ---- Interpretation

    /// <summary>Asks the model which Shelf command text means, when every condition holds. Null when one doesn't: nothing was sent or said.</summary>
    private Task<LocalCommandResult>? StartInterpretation(string text, string said, bool fromAssistantShortcut, CommandTargetReading? target, CancellationToken cancel)
    {
        if (models is null || actions.Contents is null || !Settings.ModelInterpretsCommands || CommandFamilyRules.ShelfInterpretation.IsSubsetOf(Settings.DisabledCommands)
            || CommandText.Length(text) > ShelfInterpretationRequest.MaxUtteranceLength || !VoiceGrammar.AssessShelfRequest(text, fromAssistantShortcut).AllowsInterpretation
            || VoiceGrammar.FactsOfShelfRequest(text) is not { } facts || models.Channel() is not { } channel) return null;
        Task<LocalCommandResult> Refuse(string key)
        {
            OnKeepText?.Invoke(said);
            return Task.FromResult(Failed(L10n.Tr(key)));
        }
        if (Settings.DisabledCommands.Contains(facts.Family)) return Refuse("alias.disabled.message");
        // The place is taken now: nothing that comes in front while the model answers can become it.
        NoteAction? paste = null;
        if (facts.Operation == ShelfOperation.Paste && (facts.Destination == ShelfDestination.Here || facts.IsCurrentThread))
        {
            paste = facts.IsCurrentThread ? actions.PrepareActiveT3?.Invoke() : target is null ? null : actions.BindPaste?.Invoke(target, true);
            if (paste is null) return Refuse("notes.transfer_help");
        }
        // Said once before the first list goes out. Sending the words again is the user's choice.
        if (!Settings.HasSeenInterpretationNotice)
        {
            Settings.HasSeenInterpretationNotice = true;
            return Refuse("shelf.interpret.notice");
        }

        var attempt = new Attempt(Stage.Interpreting, text, true) { Said = said, Channel = channel, Family = facts.Family, Deadline = limits.Now() + limits.Total };
        attempt.Watch = (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.Model) or nameof(AppSettings.AiActivationState) or nameof(AppSettings.ModelInterpretsCommands) or nameof(AppSettings.ProviderBaseUrls))
                InterpretationFailed(attempt);
        };
        Settings.PropertyChanged += attempt.Watch;
        OnProgress?.Invoke(L10n.Tr("shelf.interpret.working"));
        _ = TimeOut();
        async Task TimeOut()
        {
            // Its own task: a transport that ignores a cancel can't hold the hint back.
            try { await Task.Delay(limits.Total, attempt.Cancel); } catch (OperationCanceledException) { return; }
            InterpretationFailed(attempt);
        }
        current = attempt;
        var stop = cancel.Register(Context(() => { if (current == attempt) Cancel(); }));
        _ = attempt.Result.Task.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
        _ = InterpretAsync(attempt, facts, target, paste, cancel);
        return attempt.Result.Task;
    }

    private async Task InterpretAsync(Attempt attempt, ShelfRequestFacts facts, CommandTargetReading? target, NoteAction? paste, CancellationToken cancel)
    {
        try
        {
            if (facts is { Operation: ShelfOperation.Paste, Destination: ShelfDestination.Here })
            {
                // A place nobody could read takes no paste, so there is nothing to ask for.
                var place = await target!.ValueAsync(limits.Place, attempt.Cancel);
                if (place is null || place.IsT3 && place.Window is null) { InterpretationFailed(attempt); return; }
            }
            var contents = await actions.Contents!();
            if (current != attempt) return;
            if (ShelfInterpretationPlan.Create(attempt.Text, facts, contents, limits.MakeRef) is not { } plan) { InterpretationFailed(attempt); return; }
            var context = SynchronizationContext.Current;
            var reply = await attempt.Channel!.Interpreter.InterpretAsync(plan.Request, () => OnContext(context, () =>
            {
                if (current != attempt || !MayGoOn(attempt)) throw new ShelfInterpretationException(ShelfInterpretationFailure.ConnectionChanged);
                attempt.HasSent = true;
            }), attempt.Cancel);
            if (current != attempt) return;
            if (plan.AnswerTo(reply) is not { } answer || !MayGoOn(attempt)) { InterpretationFailed(attempt); return; }
            current = null;
            StopWatching(attempt);
            attempt.Source.Cancel();
            attempt.Result.TrySetResult(await RunShelfAsync(answer.Command, answer.Entry, target, paste, answer.Choice, attempt.Said, cancel));
        }
        catch (Exception e) { InterpretationFailed(attempt, (e as ShelfInterpretationException)?.Failure); }
    }

    /// <summary>A transport may ask from its own thread.</summary>
    private static Task OnContext(SynchronizationContext? context, Action action)
    {
        if (context is null || context == SynchronizationContext.Current)
        {
            action();
            return Task.CompletedTask;
        }
        var done = new TaskCompletionSource();
        context.Post(_ => { try { action(); done.SetResult(); } catch (Exception e) { done.SetException(e); } }, null);
        return done.Task;
    }

    private bool MayGoOn(Attempt a) => limits.Now() < a.Deadline && Settings.ModelInterpretsCommands && !Settings.DisabledCommands.Contains(a.Family) && a.Channel!.IsCurrent();

    private void StopWatching(Attempt attempt)
    {
        if (attempt.Watch is { } watch) Settings.PropertyChanged -= watch;
        attempt.Watch = null;
    }

    /// <summary>A hint, with the words back in the field. It says that nothing was sent only while that is true of the list too.</summary>
    private void InterpretationFailed(Attempt attempt, ShelfInterpretationFailure? failure = null)
    {
        if (current != attempt) return;
        current = null;
        StopWatching(attempt);
        // It may choose another model, which this attempt no longer listens to.
        var explanation = failure is { } f ? attempt.Channel!.Explain?.Invoke(f) : null;
        OnKeepText?.Invoke(attempt.Said);
        var hint = L10n.Tr(Settings.DisabledCommands.Contains(attempt.Family) ? "alias.disabled.message" : attempt.HasSent ? "shelf.interpret.failed" : "notes.transfer_help");
        End(attempt, Failed(explanation is null ? hint : hint + " " + explanation));
    }
}
