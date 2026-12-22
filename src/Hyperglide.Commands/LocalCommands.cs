namespace Hyperglide.Commands;

/// <summary>What the app supplies besides the host. Everything else has a complete default.</summary>
public sealed record LocalCommandServices
{
    public required ISecretStore Secrets { get; init; }
    /// <summary>One JPEG of the display under the pointer, null when it failed (IPerceptionEngine.CaptureStillAsync(false, false)).</summary>
    public required Func<Task<byte[]?>> CaptureScreen { get; init; }
    /// <summary>The bar has the keyboard now.</summary>
    public required Func<bool> BarHasKeyboard { get; init; }
    /// <summary>The way to the selected model for unclear Shelf requests. Null: never asked.</summary>
    public IShelfModels? Models { get; init; }
    /// <summary>IModelCatalog.DisplayName.</summary>
    public Func<string, string>? ModelName { get; init; }
    public Func<string, IReadOnlyList<string>>? EffortOptions { get; init; }
    public ICommandInput? Input { get; init; }
    public ICommandClipboard? Clipboard { get; init; }
    public IT3Environment? T3 { get; init; }
    public IObsApp? Obs { get; init; }
    public NoteArchive? Archive { get; init; }
}

/// <summary>Everything Hyperglide does by itself for short spoken or typed commands: the user's own phrases (expanded at most once), then the
/// grammar, then T3 Code, OBS or the Shelf, then the model for an unclear Shelf request. Create and use it on the UI thread.</summary>
public sealed class LocalCommands : ILocalCommands, IDisposable
{
    private readonly ILocalCommandHost host;
    private readonly LocalCommandServices services;
    private readonly CommandRouter router;
    private readonly IDisposable? ownInput;

    public LocalCommands(ILocalCommandHost host, LocalCommandServices services)
    {
        (this.host, this.services) = (host, services);
        var settings = host.Settings;
        var input = services.Input ?? new SystemCommandInput();
        ownInput = services.Input is null ? input as IDisposable : null;
        var clipboard = services.Clipboard ?? new SystemClipboard();
        var t3 = services.T3 ?? new LiveT3Environment(input, clipboard);
        var capture = new NoteCapture(settings, clipboard, input, services.CaptureScreen);
        Shelf = new NoteShelf(services.Archive ?? new NoteArchive(), clipboard, t3, new FieldPasteEnvironment(input, clipboard), capture.ReadAsync, () => settings.ScreenshotPolicy != ScreenshotPolicy.Never)
        {
            OnAttachToT3 = () => _ = AttachSelectedAsync(),
        };
        Recording = new RecordingControl(() => settings.ObsAddress, services.Secrets, services.Obs);
        Targets = new CommandTargetTracker(services.BarHasKeyboard);
        router = new CommandRouter(host, new CommandActions
        {
            OpenT3 = (draft, approve, cancel) => T3Action.OpenAsync(draft, t3, approve, cancel),
            Recording = (command, approve, cancel) => Recording.PerformAsync(command, approve, cancel),
            Note = (command, entry, approve, cancel) => Shelf.PerformAsync(command, entry, approve, cancel: cancel),
            BindActiveT3 = Shelf.BindActiveT3, BindEntry = Shelf.BindEntry, BindPaste = Shelf.BindPaste, PrepareActiveT3 = Shelf.PrepareActiveT3, Contents = Shelf.InterpretationContentsAsync,
        }, services.Models, null, services.ModelName);
        Recording.OnStatus = router.NoteRecording;
    }

    public NoteShelf Shelf { get; }
    public RecordingControl Recording { get; }
    /// <summary>Where the user worked. The app tells it when the bar takes and loses the keyboard and when the main shortcut is held.</summary>
    public CommandTargetTracker Targets { get; }

    public bool IsBusy => router.IsBusy;
    public bool IsRecording => router.IsRecording;
    /// <summary>A recording began or ended, as far as Hyperglide knows (StudioMode.IsRecording).</summary>
    public Action<bool>? OnRecording { get => router.OnRecording; set => router.OnRecording = value; }
    /// <summary>What to show while a command still runs ("Asking the model…").</summary>
    public Action<string>? OnProgress { get => router.OnProgress; set => router.OnProgress = value; }
    /// <summary>The user's words when a command with a text or a place didn't run: put them back into the field if it is empty.</summary>
    public Action<string>? OnKeepText { get; set; }
    /// <summary>Consent to show the bar in recordings (StudioMode.ShowBarInCapture): then it isn't hidden when one starts.</summary>
    public Func<bool> KeepsBarInRecording { get => router.KeepsBarInRecording; set => router.KeepsBarInRecording = value; }

    public Task<LocalCommandResult> TryRunAsync(string text, InputSource source, CancellationToken cancel) => TryRunAsync(text, Targets.Target(), cancel);

    /// <summary>The same with a place read earlier, for an utterance that began with the main shortcut (Targets.TakeHold).</summary>
    public Task<LocalCommandResult> TryRunAsync(string text, CommandTargetReading? target, CancellationToken cancel)
    {
        var settings = host.Settings;
        text = text.Trim();
        router.OnKeepText = _ => OnKeepText?.Invoke(text); // What the user said, not its expansion.
        var request = settings.RequestFor(text, services.Models?.CanInterpret == true);
        if (request is CommandRequest.Refused { Message: var refusal })
        {
            router.SupersedeInterpretation();
            OnKeepText?.Invoke(text);
            return Task.FromResult(new LocalCommandResult(LocalCommandOutcome.Failed, refusal));
        }
        var expanded = ((CommandRequest.Text)request).Value;
        var result = router.RunAsync(expanded, target, settings.IsAssistantShortcut(text), cancel);
        if (expanded == text || !result.IsCompletedSuccessfully || result.Result.Outcome != LocalCommandOutcome.NotACommand) return result;
        // The user's own phrase stands for an instruction the caller doesn't know.
        host.SubmitToAgent(expanded);
        return Task.FromResult(new LocalCommandResult(LocalCommandOutcome.Handled, null));
    }

    /// <summary>What Enter would do with text, or "" when it goes to the assistant.</summary>
    public string Preview(string text) => host.Settings.CommandPreview(text, services.EffortOptions?.Invoke(host.Settings.Model)) is var preview && preview == L10n.Tr("alias.preview.assistant") ? "" : preview;

    /// <summary>Stop. Also ends through the token of TryRunAsync.</summary>
    public void Cancel() => router.Cancel();
    /// <summary>A task or a new conversation starts: an answer about the Shelf is no longer wanted.</summary>
    public void SupersedeInterpretation() => router.SupersedeInterpretation();

    public void ShowShelf() => _ = ShowShelfAsync();
    private async Task ShowShelfAsync()
    {
        try { await Shelf.PerformAsync(new NoteCommand.Show()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or LocalCommandException) { Shelf.Show(); Shelf.Report(e.Message); }
    }

    /// <summary>The window's "To T3" button: the shown image into a new draft, through the same way as the spoken command.</summary>
    private async Task AttachSelectedAsync()
    {
        if (Shelf.Selected is not { HasImage: true } note) return;
        var position = Shelf.Notes.ToList().FindIndex(n => n.Id == note.Id) + 1;
        var result = await router.RunShelfAsync(new NoteCommand.DraftT3(true, position, NoteContent.Image), note);
        if (result.Outcome == LocalCommandOutcome.Failed) Shelf.Report(result.Message);
        else if (result.Message is { } message) OnProgress?.Invoke(message);
    }

    /// <summary>Call on quit: gives back a clipboard still lent to a paste.</summary>
    public void Dispose()
    {
        router.Cancel();
        FieldPaste.RestorePendingClipboards();
        Shelf.Close();
        ownInput?.Dispose();
    }
}
