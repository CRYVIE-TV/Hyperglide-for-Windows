namespace Hyperglide.Commands;

public enum T3Error
{
    AppNotFound, LaunchFailed, NewDraftUnconfirmed, ShelfFieldUnavailable, ShelfInsertionUnverified, AttachmentUnverified,
    ImageAttachedCaptionSkipped, ImageAttachedCaptionUnverified,
}
public sealed class T3Exception(T3Error kind, params object[] details) : LocalCommandException(L10n.Format(kind switch
{
    T3Error.AppNotFound => "t3.error.not_found",
    T3Error.LaunchFailed => "t3.error.launch_failed",
    T3Error.NewDraftUnconfirmed => "t3.shelf.new_unconfirmed",
    T3Error.ShelfFieldUnavailable => "t3.shelf.unavailable",
    T3Error.ShelfInsertionUnverified => "t3.shelf.unverified",
    T3Error.AttachmentUnverified => "t3.shelf.image_unverified",
    T3Error.ImageAttachedCaptionSkipped => "t3.shelf.image_attached_caption_skipped",
    _ => "t3.shelf.image_attached_caption_unverified",
}, details))
{
    public T3Error Kind => kind;
}

/// <summary>The conversation and field of T3 Code at one moment. All of it must stay the same until something is written.</summary>
public sealed record T3Recipient(int Pid)
{
    public bool IsFrontmost { get; init; }
    public string? DraftId { get; init; }
    /// <summary>The address of the page, which names the conversation.</summary>
    public string? DocumentId { get; init; }
    /// <summary>Identity of the focused message field.</summary>
    public string? FieldId { get; init; }
    public T3FieldMetadata? Field { get; init; }
    /// <summary>Images in the draft. Null when it can't be told.</summary>
    public int? AttachmentCount { get; init; }
    public nint? Window { get; init; }
}

public enum T3ReadState
{
    /// <summary>The empty message field, with its identity.</summary>
    Ready,
    /// <summary>T3 is in front but doesn't say yet which field has the focus.</summary>
    Unreadable,
    /// <summary>T3 is not in front, or a readable field is not the empty message field.</summary>
    Refused,
}
public readonly record struct T3Read(T3ReadState State, T3Recipient? Recipient = null);
/// <summary>The look at T3 when a short command was given, with the user's input counted until then.</summary>
public readonly record struct T3SubmittedLook(T3Read Read, uint UserInputs);
public enum T3CaptionResult { Verified, TargetChanged, Unverified }

/// <summary>Everything T3Action does outside itself. LiveT3Environment is the real one.</summary>
public interface IT3Environment
{
    Task<(int Pid, bool IsFrontmost)> OpenOrActivateAsync(CancellationToken cancel);
    Task<bool> WaitUntilFrontmostAsync(int pid, TimeSpan timeout, CancellationToken cancel);
    Task<T3FieldMetadata?> InspectFocusedFieldAsync(int pid, CancellationToken cancel);
    Task<bool> PasteIntoEmptyPromptAsync(string draft, int pid, CancellationToken cancel);
    bool CopyToClipboard(string text);
    /// <summary>The T3 already in front, without activating it. Null only when it is not in front.</summary>
    T3Recipient? ActiveRecipient();
    uint UserInputs { get; }
    Task<string?> OpenNewDraftAsync(int pid, CancellationToken cancel);
    Task<T3Recipient?> InspectRecipientAsync(int pid, string? draftId, CancellationToken cancel);
    Task<bool> InsertTextAsync(string text, int pid, string? draftId, NoteInsertion? insertion, CancellationToken cancel);
    /// <summary>False when the image can't be confirmed in the draft.</summary>
    Task<bool> InsertImageAsync(byte[] png, int pid, string? draftId, NoteInsertion insertion, CancellationToken cancel);
    Task<T3CaptionResult> InsertCaptionAsync(string caption, int pid, string? draftId, NoteInsertion insertion, CancellationToken cancel);
}

/// <summary>What to put into T3 Code from the Shelf.</summary>
public sealed record T3ShelfRequest(bool NewThread, int Position = 1)
{
    public ShelfRow? Expected { get; init; }
    public NoteContent Content { get; init; }
    public NoteScope Scope { get; init; }
    /// <summary>The recipient of a short command: T3 is then not activated.</summary>
    public T3Recipient? Recipient { get; init; }
    /// <summary>The user had time to open another window, so that must be the same too.</summary>
    public bool PinsWindow { get; init; }
}

/// <summary>Opens T3 Code and prepares drafts there for the user to check and send. It never presses Enter. UI thread.</summary>
public static class T3Action
{
    private static readonly TimeSpan FrontmostTimeout = TimeSpan.FromSeconds(2.5), FocusWait = TimeSpan.FromMilliseconds(500), FocusPoll = TimeSpan.FromMilliseconds(50);
    private const int FocusLooks = 10;
    // Named as focused while the window hasn't the keyboard or its tree is still being built. Their titles say nothing about the field.
    private static readonly HashSet<string> ContainerRoles = ["AXApplication", "AXWindow", "AXWebArea", "AXGroup", "AXScrollArea", "AXUnknown"];
    private static readonly HashSet<string> PageRoles = ["AXApplication", "AXWindow", "AXWebArea"];

    private static T3Exception Unavailable => new(T3Error.ShelfFieldUnavailable);

    /// <summary>One look at the T3 in front, without waiting.</summary>
    public static T3Read ReadActive(IT3Environment environment)
    {
        if (environment.ActiveRecipient() is not { IsFrontmost: true } recipient) return new(T3ReadState.Refused);
        if (IsValidEmpty(recipient, recipient.Pid, null, true) && HasIdentity(recipient)) return new(T3ReadState.Ready, recipient);
        return IsUnreadable(recipient) ? new(T3ReadState.Unreadable, recipient) : new(T3ReadState.Refused);
    }

    /// <summary>The input is counted first, so that anything done during the look counts as done after it.</summary>
    public static T3SubmittedLook Submitted(IT3Environment environment)
    {
        uint inputs = environment.UserInputs;
        return new(ReadActive(environment), inputs);
    }

    /// <summary>The recipient of a short command. Only an unreadable T3 whose window and document were known is looked at again,
    /// briefly; the first readable answer decides, from the same window and document and without any input of the user since.</summary>
    public static async Task<T3Recipient> SettledAsync(T3SubmittedLook submitted, IT3Environment environment, Func<TimeSpan>? now = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (submitted.Read.State == T3ReadState.Ready) return submitted.Read.Recipient!;
        if (submitted.Read is not { State: T3ReadState.Unreadable, Recipient: { Window: not null, DocumentId.Length: > 0 } known }) throw Unavailable;
        now ??= () => TimeSpan.FromMilliseconds(Environment.TickCount64);
        var deadline = now() + FocusWait;
        for (int look = 0; look < FocusLooks; look++)
        {
            if (look > 0) await Task.Delay(FocusPoll, cancel);
            cancel.ThrowIfCancellationRequested();
            if (now() >= deadline) break;
            var read = ReadActive(environment);
            cancel.ThrowIfCancellationRequested();
            // A look may hang on T3, and its late answer doesn't count.
            if (now() >= deadline) break;
            if (environment.UserInputs != submitted.UserInputs || read.Recipient is not { } current || current.Pid != known.Pid || current.Window is null
                || current.Window != known.Window || current.DocumentId is { } document && document != known.DocumentId) throw Unavailable;
            if (read.State == T3ReadState.Ready) return current;
        }
        throw Unavailable;
    }

    /// <summary>Nothing readable rules the field out, and what is missing may still come.</summary>
    private static bool IsUnreadable(T3Recipient recipient)
    {
        if (recipient.AttachmentCount > 0) return false;
        if (recipient.Field is not { } field) return true;
        if (field.IsSecure || field.Subrole == "AXSecureTextField") return false;
        if (field.Role is { } role && ContainerRoles.Contains(role))
            return !T3PromptField.IsAnswerField(field with { Title = null, Description = PageRoles.Contains(role) ? null : field.Description });
        if (field.HasNonEmptyValue == true || field.CharacterCount > 0) return false;
        return T3PromptField.Assess(field).Kind switch
        {
            T3FieldKind.EmptyPrompt => !HasIdentity(recipient) || recipient.AttachmentCount is null,
            T3FieldKind.Uncertain => field.Role is null || T3PromptField.ShouldProbeValue(field),
            _ => false,
        };
    }

    /// <summary>Puts an entry into the draft and says so. approve runs after the recipient was found; everything is checked again
    /// after it. Nothing is retried or undone once something was written.</summary>
    public static async Task<string> ShelfDraftAsync(NoteArchive archive, T3ShelfRequest request, IT3Environment environment, Func<Task>? approve = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (request.NewThread && request.Recipient is not null || request.PinsWindow && request.Recipient?.Window is null) throw Unavailable;
        var resolved = await archive.ResolvedEntryAsync(request.Position, request.Content, request.Scope, cancel);
        if (request.Expected is { } expected && expected != resolved) throw new NoteException(NoteError.Unreadable);
        var note = resolved.Note;
        byte[]? png = null;
        if (note.HasImage)
        {
            var data = await archive.ImageAsync(note.Id, cancel: cancel);
            png = await Task.Run(() => Images.Png(data, int.MaxValue), cancel) ?? throw new NoteException(NoteError.MissingImage);
        }
        else if (string.IsNullOrWhiteSpace(note.Text)) throw new NoteException(NoteError.Empty);
        // Only the saved caption of the entry itself, never its quote.
        var caption = note.HasImage && request.Content == NoteContent.ImageWithCaption ? note.Caption : null;
        cancel.ThrowIfCancellationRequested();

        string? draftId = null;
        T3Recipient initial;
        if (request.Recipient is { } given) initial = given;
        else
        {
            var (pid, front) = await environment.OpenOrActivateAsync(cancel);
            cancel.ThrowIfCancellationRequested();
            if (!front && !await environment.WaitUntilFrontmostAsync(pid, FrontmostTimeout, cancel)) { cancel.ThrowIfCancellationRequested(); throw Unavailable; }
            cancel.ThrowIfCancellationRequested();
            if (request.NewThread)
            {
                draftId = await environment.OpenNewDraftAsync(pid, cancel);
                cancel.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(draftId)) throw new T3Exception(T3Error.NewDraftUnconfirmed);
            }
            var found = await environment.InspectRecipientAsync(pid, draftId, cancel);
            cancel.ThrowIfCancellationRequested();
            if (found is null || !IsValidEmpty(found, pid, draftId, png is not null) || approve is not null && !HasIdentity(found)) throw Unavailable;
            initial = found;
        }
        if (approve is not null)
        {
            if (await archive.ResolvedEntryAsync(request.Position, request.Content, request.Scope, cancel) != resolved) throw new NoteException(NoteError.Unreadable);
            await approve();
            cancel.ThrowIfCancellationRequested();
        }
        async Task<bool> StillThere(int? attachments)
        {
            var current = await environment.InspectRecipientAsync(initial.Pid, draftId, cancel);
            cancel.ThrowIfCancellationRequested();
            return current is not null && Matches(current, initial, attachments, request.PinsWindow);
        }
        if (!await StillThere(png is not null || request.Recipient is not null ? 0 : approve is not null ? initial.AttachmentCount : null)) throw Unavailable;
        var insertion = await archive.PrepareInsertionAsync(resolved, cancel);
        cancel.ThrowIfCancellationRequested();
        if (png is null)
            return await environment.InsertTextAsync(note.Text, initial.Pid, draftId, insertion, cancel) ? L10n.Tr("t3.shelf.ready") : throw new T3Exception(T3Error.ShelfInsertionUnverified);

        if (!await environment.InsertImageAsync(png, initial.Pid, draftId, insertion, cancel)) throw new T3Exception(T3Error.AttachmentUnverified);
        cancel.ThrowIfCancellationRequested();
        if (caption is null) return await StillThere(1) ? L10n.Tr("t3.shelf.image_ready") : throw new T3Exception(T3Error.AttachmentUnverified);
        NoteInsertion captionInsertion;
        if (!await StillThere(1) || !await StillThere(1)) throw new T3Exception(T3Error.ImageAttachedCaptionSkipped);
        try { captionInsertion = await archive.PrepareInsertionAsync(resolved, cancel); }
        catch (Exception e) when (e is not OperationCanceledException) { throw new T3Exception(T3Error.ImageAttachedCaptionSkipped); }
        cancel.ThrowIfCancellationRequested();
        return await environment.InsertCaptionAsync(caption, initial.Pid, draftId, captionInsertion, cancel) switch
        {
            T3CaptionResult.Verified => L10n.Tr("t3.shelf.image_caption_ready"),
            T3CaptionResult.TargetChanged => throw new T3Exception(T3Error.ImageAttachedCaptionSkipped),
            _ => throw new T3Exception(T3Error.ImageAttachedCaptionUnverified),
        };
    }

    private static bool HasIdentity(T3Recipient r) => !string.IsNullOrEmpty(r.DocumentId) && !string.IsNullOrEmpty(r.FieldId);
    private static bool IsEmptyField(T3FieldMetadata? f) => T3PromptField.Assess(f).Kind == T3FieldKind.EmptyPrompt && f!.IsValueSettable != false;
    private static bool IsValidEmpty(T3Recipient r, int pid, string? draftId, bool requireNoAttachments) => r.IsFrontmost && r.Pid == pid && IsEmptyField(r.Field)
        && (draftId is null || r.DraftId == draftId) && (requireNoAttachments ? r.AttachmentCount == 0 : r.AttachmentCount is null or 0);
    private static bool Matches(T3Recipient current, T3Recipient initial, int? attachments, bool pinsWindow = false) =>
        (!pinsWindow || initial.Window is not null && current.Window == initial.Window) && current.IsFrontmost && current.Pid == initial.Pid
        && current.DraftId == initial.DraftId && current.DocumentId == initial.DocumentId && current.FieldId == initial.FieldId && IsEmptyField(current.Field)
        && (attachments is null ? current.AttachmentCount is null or 0 : current.AttachmentCount == attachments);

    /// <summary>The draft in an address of T3, as a path or a hash route. Never one of a conversation.</summary>
    public static string? DraftId(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url)) return null;
        var route = url.Fragment.StartsWith("#/", StringComparison.Ordinal) ? url.Fragment[1..].Split('?')[0] : url.AbsolutePath;
        return route.Split('/', StringSplitOptions.RemoveEmptyEntries) is ["draft", var id] ? Uri.UnescapeDataString(id) : null;
    }
    public static string? NewDraftId(string? previous, string? current) =>
        Uri.TryCreate(previous, UriKind.Absolute, out var a) && Uri.TryCreate(current, UriKind.Absolute, out var b) && a.Scheme == b.Scheme && a.Host == b.Host && a.Port == b.Port
        && DraftId(current) is { } id && id != DraftId(previous) ? id : null;

    /// <summary>Opens or activates T3 Code and prepares draft, when there is one. With approve the text goes straight into the field
    /// or fails; without it, a draft that can't be placed is left on the clipboard. After a cancel nothing more is done.</summary>
    public static async Task<string> OpenAsync(string? draft, IT3Environment environment, Func<Task>? approve = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        draft = draft?.Trim();
        var (pid, front) = await environment.OpenOrActivateAsync(cancel);
        cancel.ThrowIfCancellationRequested();
        if (!front) front = await environment.WaitUntilFrontmostAsync(pid, FrontmostTimeout, cancel);
        cancel.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(draft)) return L10n.Tr(front ? "t3.msg.activated" : "t3.msg.launched");

        if (approve is not null)
        {
            if (!front) throw Unavailable;
            var initial = await environment.InspectRecipientAsync(pid, null, cancel);
            cancel.ThrowIfCancellationRequested();
            if (initial is null || !IsValidEmpty(initial, pid, null, false) || !HasIdentity(initial)) throw Unavailable;
            await approve();
            cancel.ThrowIfCancellationRequested();
            var confirmed = await environment.InspectRecipientAsync(pid, null, cancel);
            cancel.ThrowIfCancellationRequested();
            if (confirmed is null || !Matches(confirmed, initial, initial.AttachmentCount)) throw Unavailable;
            return await environment.InsertTextAsync(draft, pid, null, null, cancel) ? L10n.Tr("t3.msg.draft_ready") : throw new T3Exception(T3Error.ShelfInsertionUnverified);
        }

        string problem;
        if (!front) problem = L10n.Tr("t3.msg.not_frontmost");
        else
        {
            var assessment = T3PromptField.Assess(await environment.InspectFocusedFieldAsync(pid, cancel));
            cancel.ThrowIfCancellationRequested();
            switch (assessment.Kind)
            {
                case T3FieldKind.EmptyPrompt:
                    if (await environment.PasteIntoEmptyPromptAsync(draft, pid, cancel)) return L10n.Tr("t3.msg.draft_ready");
                    problem = L10n.Tr("t3.msg.paste_unverified");
                    break;
                case T3FieldKind.NonEmpty: problem = L10n.Tr("t3.msg.non_empty"); break;
                case T3FieldKind.Other: problem = L10n.Format("t3.msg.unsafe_field", assessment.Reason!); break;
                default: problem = L10n.Tr("t3.msg.uncertain_field"); break;
            }
        }
        cancel.ThrowIfCancellationRequested();
        return L10n.Format(environment.CopyToClipboard(draft) ? "t3.msg.clipboard_ok" : "t3.msg.clipboard_fail", problem);
    }
}
