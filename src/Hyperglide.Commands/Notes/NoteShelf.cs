namespace Hyperglide.Commands;

/// <summary>Asks the user once; returns on yes, throws OperationCanceledException on no.</summary>
public delegate Task Approval(string question);
/// <summary>A Shelf command bound to the place it was given for. entry: the only one it may act on, checked right before the effect.</summary>
public delegate Task<string> NoteAction(NoteCommand command, ClipNote? entry, Approval? approve, CancellationToken cancel);

/// <summary>The Shelf's window. NoteShelfWindow is the real one.</summary>
internal interface IShelfWindow
{
    void Present();
    void Close();
    bool ShownInCapture { set; }
    event EventHandler? Closed;
}

/// <summary>The Shelf: its commands, and the list its window shows. A command that is stopped does nothing further, so a late answer never
/// opens the window, copies or saves. UI thread.</summary>
public sealed class NoteShelf
{
    private readonly ICommandClipboard clipboard;
    private readonly IT3Environment t3;
    private readonly FieldPasteEnvironment field;
    private readonly Func<NoteKind, CancellationToken, Task<NoteContents>> read;
    private readonly Func<bool> allowsScreen;
    private IShelfWindow? window;
    private NoteScope filter;
    private string query = "";
    private bool shownInCapture;

    public NoteArchive Archive { get; }
    public IReadOnlyList<ClipNote> Notes { get; private set; } = [];
    public Guid? SelectedId { get; private set; }
    /// <summary>The note copied last, until another one is shown.</summary>
    public Guid? CopiedId { get; private set; }
    public string? Problem { get; private set; }
    public event Action? Changed;
    /// <summary>The "To T3" button of an image. Without it there is none.</summary>
    public Action? OnAttachToT3 { get; set; }
    internal Func<NoteShelf, IShelfWindow> MakeWindow { get; set; } = shelf => new NoteShelfWindow(shelf);
    /// <summary>For tests: runs after the last look at the entry, right before it is copied or shown.</summary>
    internal Func<Task>? BeforeEffect { get; set; }
    internal Func<string?> SourceName { get; set; } = () => Desktop.Front()?.Name;

    public NoteShelf(NoteArchive archive, ICommandClipboard clipboard, IT3Environment t3, FieldPasteEnvironment field,
        Func<NoteKind, CancellationToken, Task<NoteContents>> read, Func<bool>? allowsScreen = null)
    {
        (Archive, this.clipboard, this.t3, this.field, this.read, this.allowsScreen) = (archive, clipboard, t3, field, read, allowsScreen ?? (() => true));
    }

    // ---- What the window shows

    public bool IsOpen => window is not null;
    /// <summary>Only for this session: the window may appear in recordings and screenshots.</summary>
    public bool ShownInCapture { get => shownInCapture; set { shownInCapture = value; if (window is not null) window.ShownInCapture = value; } }
    public NoteScope Filter { get => filter; set { filter = value; Reselect(); } }
    public string Query { get => query; set { query = value; Reselect(); } }
    private void Reselect()
    {
        SelectedId ??= VisibleRows.FirstOrDefault()?.Note.Id;
        CopiedId = null;
        Changed?.Invoke();
    }

    public IReadOnlyList<ShelfRow> VisibleRows => [.. NoteArchive.Numbered(Notes).Where(r => filter.Includes(r.Note) && r.Note.Matches(query))];
    public ShelfRow? SelectedRow(IReadOnlyList<ShelfRow> rows) => rows.FirstOrDefault(r => r.Note.Id == SelectedId) ?? rows.FirstOrDefault();
    public ClipNote? Selected => SelectedRow(VisibleRows)?.Note;
    public void Select(Guid id) { SelectedId = id; CopiedId = null; Changed?.Invoke(); }
    public void Report(string? problem) { Problem = problem; Changed?.Invoke(); }

    public async Task ReloadAsync(Guid? select = null, CancellationToken cancel = default)
    {
        var entries = await Archive.ListAsync(cancel: cancel);
        cancel.ThrowIfCancellationRequested();
        Publish(entries, select);
    }
    private void Publish(IReadOnlyList<ClipNote> entries, Guid? select)
    {
        Notes = entries;
        (filter, query, CopiedId) = (NoteScope.All, "", null);
        SelectedId = entries.FirstOrDefault(n => n.Id == select)?.Id ?? entries.FirstOrDefault()?.Id;
        Changed?.Invoke();
    }

    /// <summary>Saves an edited or new note from the window and keeps the filter and the search it still fits.</summary>
    public async Task SaveAsync(ClipNote note)
    {
        var (oldFilter, oldQuery) = (filter, query);
        await Archive.SaveAsync(note);
        await ReloadAsync(note.Id);
        if (oldFilter.Includes(note)) filter = oldFilter;
        if (note.Matches(oldQuery)) query = oldQuery;
        Changed?.Invoke();
    }
    public async Task RemoveAsync(ClipNote note)
    {
        await Archive.TrashAsync(note.Id);
        Notes = [.. Notes.Where(n => n.Id != note.Id)];
        SelectedId = VisibleRows.FirstOrDefault()?.Note.Id;
        Changed?.Invoke();
    }

    /// <summary>expected: the entry must still be there under the same number, unchanged, once its image is loaded.</summary>
    public async Task CopyAsync(ClipNote note, uint? expectedSequence = null, ShelfRow? expected = null, CancellationToken cancel = default)
    {
        var image = note.HasImage ? await Archive.ImageAsync(note.Id, cancel: cancel) : null;
        var items = await Task.Run(() => NoteCapture.ItemsFor(note, image), cancel);
        var insertion = expected is null ? null : await Archive.PrepareInsertionAsync(expected, cancel);
        if (insertion is not null && BeforeEffect is not null) await BeforeEffect();
        cancel.ThrowIfCancellationRequested();
        bool started = insertion is null;
        bool Write() { started = true; return clipboard.Write(items, expectedSequence).Written; }
        if (!(insertion?.Perform(Write, cancel) ?? Write())) throw new NoteException(started ? NoteError.Copy : NoteError.Unreadable);
        CopiedId = note.Id;
        Changed?.Invoke();
    }

    public void Show()
    {
        if (window is null)
        {
            window = MakeWindow(this);
            window.Closed += (_, _) =>
            {
                window = null;
                (Notes, SelectedId, query, filter, CopiedId, Problem) = ([], null, "", NoteScope.All, null, null);
            };
        }
        window.ShownInCapture = shownInCapture;
        window.Present();
    }
    public void Close() => window?.Close();

    // ---- Commands bound to a place

    /// <summary>Call when the command is given, before the bar hands the keyboard back. While the bar has it, T3 may not tell which field
    /// is focused; only then the action looks again briefly.</summary>
    public NoteAction BindActiveT3()
    {
        var submitted = T3Action.Submitted(t3);
        return async (command, entry, approve, cancel) =>
            await PerformAsync(command, entry, approve, await T3Action.SettledAsync(submitted, t3, cancel: cancel), cancel: cancel);
    }

    /// <summary>For a command that is already typed.</summary>
    public NoteAction BindEntry(NoteCommand command) => command.WithDestination() is NoteCommand.DraftT3 { ActiveOnly: true } ? BindActiveT3()
        : (c, entry, approve, cancel) => PerformAsync(c, entry, approve, cancel: cancel);

    /// <summary>A paste without a destination goes where the user worked: into the T3 Code in front, or into the field elsewhere. pinsWindow:
    /// for a command that waited for the model, T3 must also still show the same window.</summary>
    public NoteAction BindPaste(CommandTargetReading? target, bool pinsWindow = false)
    {
        var submitted = T3Action.Submitted(t3);
        return async (command, entry, approve, cancel) =>
        {
            if (target is null || await target.ValueAsync(field.PlaceLimit, cancel) is not { } place)
                throw submitted.Read.State == T3ReadState.Refused ? new FieldPasteException(FieldPasteError.UnknownPlace) : FieldPasteException.T3Hint(command);
            if (!place.IsT3) return await PasteIntoFieldAsync(command, place, entry, approve, cancel);
            var recipient = await T3Action.SettledAsync(submitted, t3, cancel: cancel);
            if (place.IsSameT3(recipient) != true) throw FieldPasteException.T3Hint(command);
            return await PerformAsync(command, entry, approve, recipient, pinsWindow, cancel);
        };
    }

    /// <summary>For the conversation of T3 Code that is in front now. Null when none could take a paste or its window isn't known.</summary>
    public NoteAction? PrepareActiveT3()
    {
        var submitted = T3Action.Submitted(t3);
        if (submitted.Read.Recipient?.Window is null) return null;
        return async (command, entry, approve, cancel) =>
        {
            if (command is not NoteCommand.DraftT3 { ActiveOnly: true }) throw new T3Exception(T3Error.ShelfFieldUnavailable);
            var recipient = await T3Action.SettledAsync(submitted, t3, cancel: cancel);
            // Without its document nothing tells this conversation from one opened meanwhile.
            if (string.IsNullOrEmpty(recipient.DocumentId)) throw new T3Exception(T3Error.ShelfFieldUnavailable);
            return await PerformAsync(command, entry, approve, recipient, true, cancel);
        };
    }

    private static string PositionLabel(ShelfRow row, NoteScope scope) => scope == NoteScope.All && row.Position == row.TypePosition ? row.Position.ToString()
        : L10n.Format(row.Note.HasImage ? "local_change.shelf.position_image" : "local_change.shelf.position_text", row.Position, row.TypePosition);

    private async Task<string> PasteIntoFieldAsync(NoteCommand command, CommandTarget place, ClipNote? expected, Approval? approve, CancellationToken cancel)
    {
        if (command is not NoteCommand.Paste { Position: var position, Content: var content, Scope: var scope }) throw new FieldPasteException(FieldPasteError.UnknownPlace);
        var resolved = await ConfirmedAsync(position, content, scope, expected, cancel);
        async Task CheckAgain() { if (await ConfirmedAsync(position, content, scope, null, cancel) != resolved) throw new NoteException(NoteError.Unreadable); }
        var note = resolved.Note;
        FieldContent payload;
        string details;
        if (note.HasImage)
        {
            FieldPaste.CheckPlace(place, new FieldContent.Image([]));
            var raw = await Archive.ImageAsync(note.Id, cancel: cancel);
            var png = await Task.Run(() => Images.Png(raw), cancel) ?? throw new NoteException(NoteError.MissingImage);
            await CheckAgain();
            bool skipped = content == NoteContent.ImageWithCaption || note.HasCaption;
            payload = new FieldContent.Image(png, skipped);
            details = L10n.Tr(skipped ? "local_change.image_caption_skipped" : "local_change.image");
        }
        else
        {
            details = FieldPaste.Pasteable(note.Text);
            if (string.IsNullOrWhiteSpace(details)) throw new NoteException(NoteError.Empty);
            payload = new FieldContent.Text(details);
            FieldPaste.CheckPlace(place, payload);
        }
        await FieldPaste.SettleAsync(place, payload, field, cancel);
        if (approve is not null)
        {
            await approve(L10n.Format("local_change.shelf.here", PositionLabel(resolved, scope), details));
            cancel.ThrowIfCancellationRequested();
            await CheckAgain();
            await FieldPaste.SettleAsync(place, payload, field, cancel); // The question may have had the keyboard.
        }
        return await FieldPaste.PasteAsync(payload, place, field, () => Archive.PrepareInsertionAsync(resolved, cancel), cancel);
    }

    // ---- Commands

    /// <summary>Runs one command and returns what to say, "" for nothing.</summary>
    public async Task<string> PerformAsync(NoteCommand command, ClipNote? entry = null, Approval? approve = null, T3Recipient? pinned = null, bool pinsWindow = false,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        switch (command)
        {
            case NoteCommand.Show:
                await ReloadAsync(Selected?.Id, cancel);
                Show();
                return "";
            case NoteCommand.Select s:
            {
                var resolved = await ConfirmedAsync(s.Position, s.Content, s.Scope, entry, cancel);
                if (BeforeEffect is not null && entry is not null) await BeforeEffect();
                // Checked before it is shown: a refusal leaves the selection, the filter and the search alone.
                var entries = await Archive.ListAsync(true, cancel);
                cancel.ThrowIfCancellationRequested();
                if (Find(entries, s.Position, s.Content, s.Scope) != resolved) throw new NoteException(NoteError.Unreadable);
                Publish(entries, resolved.Note.Id);
                Show();
                return "";
            }
            case NoteCommand.CopyLatest: return await CopyAsync(1, NoteContent.Entry, NoteScope.All, entry, approve, cancel);
            case NoteCommand.CopyEntry c: return await CopyAsync(c.Position, c.Content, c.Scope, entry, approve, cancel);
            case NoteCommand.Paste: return await PerformAsync(command.WithDestination(), entry, approve, pinned, pinsWindow, cancel);
            case NoteCommand.DraftT3 d: return await DraftAsync(d, entry, approve, pinned, pinsWindow, cancel);
            case NoteCommand.Save s:
                var source = s.Kind == NoteKind.Clipboard ? "" : SourceName() ?? "";
                if (s.Kind == NoteKind.Text && s.Text.Length == 0) throw new NoteException(NoteError.Empty);
                var captured = await read(s.Kind, cancel);
                cancel.ThrowIfCancellationRequested();
                var note = new ClipNote { Kind = s.Kind, Source = source, Caption = s.Text, Quote = captured.Quote, HasImage = captured.Jpeg is not null };
                if (approve is not null)
                {
                    await approve(L10n.Format("local_change.save", string.Join('\n', new[] { note.KindName, note.Quote, note.Caption }.Where(t => t.Length > 0))));
                    cancel.ThrowIfCancellationRequested();
                }
                if (s.Kind == NoteKind.Screen && !allowsScreen()) throw new NoteException(NoteError.Disabled);
                await Archive.SaveAsync(note, captured.Jpeg, cancel);
                if (IsOpen) await ReloadAsync(note.Id, CancellationToken.None);
                return L10n.Tr("notes.feedback.saved");
            default: throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    private async Task<string> CopyAsync(int position, NoteContent content, NoteScope scope, ClipNote? entry, Approval? approve, CancellationToken cancel)
    {
        var resolved = await ConfirmedAsync(position, content, scope, entry, cancel);
        uint? sequence = null;
        if (approve is not null)
        {
            sequence = clipboard.Sequence;
            await approve(L10n.Format("local_change.copy", PositionLabel(resolved, scope), resolved.Note.HasImage ? resolved.Note.KindName : resolved.Note.Text));
            cancel.ThrowIfCancellationRequested();
            if (await ConfirmedAsync(position, content, scope, null, cancel) != resolved) throw new NoteException(NoteError.Unreadable);
        }
        await CopyAsync(resolved.Note, sequence, entry is null ? null : resolved, cancel);
        return L10n.Tr(resolved.Position == 1 && scope == NoteScope.All ? "notes.feedback.copied_latest" : "notes.feedback.copied_entry");
    }

    private async Task<string> DraftAsync(NoteCommand.DraftT3 d, ClipNote? entry, Approval? approve, T3Recipient? pinned, bool pinsWindow, CancellationToken cancel)
    {
        T3Recipient? recipient = null;
        if (d.ActiveOnly)
        {
            recipient = d.NewThread ? null : pinned ?? (T3Action.ReadActive(t3) is { State: T3ReadState.Ready } ready ? ready.Recipient : null);
            if (recipient is null) throw new T3Exception(T3Error.ShelfFieldUnavailable);
        }
        var scope = d.Position is null ? NoteScope.All : d.Scope;
        int position = DraftPosition(d.Position, scope);
        var expected = IsOpen ? NoteArchive.Resolve(Notes, position, d.Content, scope) : null;
        void SamePosition() { if (DraftPosition(d.Position, scope) != position) throw new NoteException(NoteError.Unreadable); }
        Func<Task>? approveInsertion = null;
        if (entry is not null || approve is not null)
        {
            var row = await Archive.ResolvedEntryAsync(position, d.Content, scope, cancel);
            if (entry is not null && row.Note != entry || expected is not null && expected != row) throw new NoteException(NoteError.Unreadable);
            expected = row;
        }
        if (approve is not null)
        {
            var row = expected!;
            var details = !row.Note.HasImage ? row.Note.Text : d.Content == NoteContent.ImageWithCaption ? L10n.Format("local_change.image_caption", row.Note.Caption) : L10n.Tr("local_change.image");
            if (!d.ActiveOnly)
            {
                await approve(L10n.Tr(d.NewThread ? "local_change.t3.new" : "local_change.t3.open"));
                cancel.ThrowIfCancellationRequested();
                SamePosition();
            }
            approveInsertion = async () =>
            {
                await approve(L10n.Format(d.NewThread ? "local_change.shelf.new" : "local_change.shelf.current", PositionLabel(row, scope), details));
                SamePosition();
            };
        }
        return await T3Action.ShelfDraftAsync(Archive, new(d.NewThread, position) { Expected = expected, Content = d.Content, Scope = scope, Recipient = recipient, PinsWindow = pinsWindow },
            t3, approveInsertion, cancel);
    }

    private static ShelfRow? Find(IReadOnlyList<ClipNote> entries, int position, NoteContent content, NoteScope scope)
    {
        try { return NoteArchive.Resolve(entries, position, content, scope); } catch (NoteException) { return null; }
    }

    /// <summary>A number means the entry the user can see under it. While the window is open (also minimized), its list and the archive must
    /// give the same one; a change on disk since then refuses. A closed Shelf shows no numbers, so the archive decides.</summary>
    private async Task<ShelfRow> ConfirmedAsync(int position, NoteContent content, NoteScope scope, ClipNote? entry, CancellationToken cancel)
    {
        var resolved = await Archive.ResolvedEntryAsync(position, content, scope, cancel);
        cancel.ThrowIfCancellationRequested();
        if (entry is not null && resolved.Note != entry || IsOpen && Find(Notes, position, content, scope) != resolved) throw new NoteException(NoteError.Unreadable);
        return resolved;
    }

    /// <summary>Throws when an entry can't be read, or when the open window shows another list: its numbers would mean something else.</summary>
    public async Task<ShelfContents> InterpretationContentsAsync()
    {
        var entries = await Archive.ListAsync(true);
        if (!IsOpen) return new(entries, null);
        if (!Notes.SequenceEqual(entries)) throw new NoteException(NoteError.Unreadable);
        return new(entries, SelectedId is null ? null : Selected?.Id);
    }

    /// <summary>Numbers always count the whole list, or the whole list of the kind, never what the search left.</summary>
    internal int DraftPosition(int? requested, NoteScope scope = NoteScope.All)
    {
        if (!IsOpen) return requested ?? 1;
        if (Notes.Count == 0) throw new NoteException(NoteError.NoNote);
        if (requested is { } number)
        {
            NoteArchive.Resolve(Notes, number, NoteContent.Entry, scope);
            return number;
        }
        if (SelectedId is null || Selected is not { } selected) throw new NoteException(NoteError.NoSelectedEntry);
        return Notes.ToList().FindIndex(n => n.Id == selected.Id) + 1;
    }
}
