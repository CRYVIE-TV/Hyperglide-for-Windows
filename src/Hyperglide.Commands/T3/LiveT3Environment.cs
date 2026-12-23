using System.Diagnostics;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
namespace Hyperglide.Commands;

/// <summary>T3 Code through UI Automation. UI thread; the longer questions run in the background.</summary>
public sealed class LiveT3Environment(ICommandInput input, ICommandClipboard clipboard) : IT3Environment
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(60), Poll = TimeSpan.FromMilliseconds(50), VerifyTimeout = TimeSpan.FromSeconds(1.5),
        RestoreGrace = TimeSpan.FromMilliseconds(100), LaunchTimeout = TimeSpan.FromSeconds(10);

    private sealed record Anchor(string Id, int Pid, UiaElement Field, string DocumentId, string? DraftId, T3FieldMetadata Kind);
    private readonly HashSet<int> awake = [];
    private Anchor? anchor;
    private UiaElement? attachedButton;
    /// <summary>A short command also refuses a text when the number of attachments is unknown.</summary>
    private bool requiresKnownAttachments;
    /// <summary>After an unverified paste the draft may replace the clipboard only in this state, never something copied since.</summary>
    private uint? fallbackSequence;

    public uint UserInputs => input.UserInputs;

    private static FrontApp? FrontT3(int? pid = null) => Desktop.Front() is { HasKeyboard: true } app && (pid is null ? T3Apps.IsT3(app.AppId) : app.Pid == pid) ? app : null;

    private void Forget(bool known)
    {
        fallbackSequence = null;
        anchor = null;
        attachedButton = null;
        requiresKnownAttachments = known;
    }

    public T3Recipient? ActiveRecipient()
    {
        Forget(true);
        if (FrontT3() is not { } app || ReadRecipient(app, null) is not { } recipient) return null;
        // This never makes the recipient ready; it only pins the conversation for the next look.
        recipient = recipient with { DocumentId = recipient.DocumentId ?? WindowDocument(app.Window, () => true), Window = app.Window };
        return FrontT3(app.Pid) is null ? null : recipient;
    }

    /// <summary>The T3 a command was given over, for CommandTarget. Pins nothing and may run on any thread.</summary>
    internal static T3Recipient Identify(FrontApp app, UiaElement? field, Func<bool> mayAsk)
    {
        var document = field is null ? null : WebDocument(field, mayAsk);
        document ??= WindowDocument(app.Window, mayAsk);
        return new(app.Pid) { Window = app.Window, Field = field is null ? null : Metadata(field, mayAsk), DocumentId = document, DraftId = T3Action.DraftId(document) };
    }

    public async Task<(int Pid, bool IsFrontmost)> OpenOrActivateAsync(CancellationToken cancel)
    {
        Forget(false);
        cancel.ThrowIfCancellationRequested();
        string? exe = null;
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                if (!T3Apps.IsT3(process.ProcessName)) continue;
                exe ??= Desktop.ExePath(process.Id);
                nint window = Desktop.Ask(() => process.MainWindowHandle);
                if (window == 0) continue;
                if (IsIconic(window)) ShowWindow(window, 9);
                if (SetForegroundWindow(window)) return (process.Id, FrontT3(process.Id) is not null);
            }
        // Running without a window, or Windows refused to bring it forward: starting it again makes it do that itself.
        exe ??= await Task.Run(T3Apps.FindExe, cancel) ?? throw new T3Exception(T3Error.AppNotFound, "T3 Code", T3Apps.UsualFolder);
        cancel.ThrowIfCancellationRequested();
        int pid;
        try
        {
            using var started = ProgramStart.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            pid = started?.Id ?? 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { throw new T3Exception(T3Error.LaunchFailed, e.Message); }
        // The process that answers may be the one that was running already.
        for (var waiting = Stopwatch.StartNew(); waiting.Elapsed < LaunchTimeout; await Task.Delay(Poll, cancel))
            if (FrontT3() is { } app) return (app.Pid, true);
        return (pid, false);
    }

    public async Task<bool> WaitUntilFrontmostAsync(int pid, TimeSpan timeout, CancellationToken cancel)
    {
        for (var waiting = Stopwatch.StartNew(); waiting.Elapsed < timeout && !cancel.IsCancellationRequested; await Task.Delay(Poll, CancellationToken.None))
            if (FrontT3(pid) is not null) return true;
        return !cancel.IsCancellationRequested && FrontT3(pid) is not null;
    }

    public async Task<T3FieldMetadata?> InspectFocusedFieldAsync(int pid, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested || FrontT3(pid) is not { } app) return null;
        if (!awake.Contains(pid))
        {
            // Chromium builds its tree only after the first question.
            if (await Task.Run(() => Desktop.Focused(app) is not null, CancellationToken.None)) awake.Add(pid);
            await Task.Delay(Settle, CancellationToken.None);
        }
        return await Task.Run(() => Desktop.Focused(app) is { } field ? Metadata(field, () => true) : null, CancellationToken.None);
    }

    // Only the page around the focused field counts. A link to a draft in the sidebar proves nothing.
    private static string? WebDocument(UiaElement element, Func<bool>? mayAsk = null)
    {
        var node = element.Native;
        for (int i = 0; i < 40 && node is not null; i++)
        {
            if (mayAsk?.Invoke() == false) return null;
            if (Desktop.Ask(() => (int?)node.CurrentControlType) is not { } type) return null;
            if (type == UIA_ControlTypeIds.UIA_DocumentControlTypeId && Address(node) is { } address) return address;
            var current = node;
            node = Desktop.Ask(() => Desktop.Automation.ControlViewWalker.GetParentElement(current));
        }
        return null;
    }
    /// <summary>A page tells its address as its value. A rich editor is a document too, but its value is a text.</summary>
    private static string? Address(IUIAutomationElement page) => Desktop.Pattern<IUIAutomationValuePattern>(page, UIA_PatternIds.UIA_ValuePatternId) is { } value
        && (Desktop.Ask(() => page.CurrentAutomationId) == "RootWebArea" || Desktop.Ask(() => (int?)value.CurrentIsReadOnly) != 0)
        && Desktop.Ask(() => value.CurrentValue) is { Length: > 0 } text && Uri.TryCreate(text, UriKind.Absolute, out _) ? text : null;

    private static string? WindowDocument(nint window, Func<bool> mayAsk)
    {
        if (!mayAsk() || Desktop.Ask(() => Desktop.Automation.ElementFromHandle(window)) is not { } root) return null;
        T Must<T>(Func<T> question)
        {
            if (!mayAsk()) throw new T3UnreadableException();
            try { return question(); } catch (Exception e) when (e is COMException or InvalidOperationException or TimeoutException) { throw new T3UnreadableException(); }
        }
        var page = T3Scan.WebArea(root, node => Must(() => node.CurrentControlType == UIA_ControlTypeIds.UIA_DocumentControlTypeId) ? "AXWebArea" : null, node => Must(() => Children(node)));
        return page is null || !mayAsk() ? null : Address(page);
    }
    private static IReadOnlyList<IUIAutomationElement> Children(IUIAutomationElement node)
    {
        var automation = Desktop.Automation;
        var found = node.FindAll(TreeScope.TreeScope_Children, automation.ControlViewCondition);
        return found is null ? [] : [.. Enumerable.Range(0, found.Length).Select(found.GetElement)];
    }

    private static T3FieldMetadata Metadata(UiaElement element, Func<bool> mayAsk)
    {
        var native = element.Native;
        return T3PromptField.Read(mayAsk, () =>
        {
            if (Desktop.Role(element) is not { } role) return null;
            bool secure = Desktop.Security(element) != FieldSecurity.NotSecure;
            return new T3FieldMetadata
            {
                Role = role, Subrole = Desktop.Property(native, UIA_PropertyIds.UIA_AriaRolePropertyId) == "searchbox" ? "AXSearchField" : null,
                Title = Desktop.Ask(() => native.CurrentName), Description = Desktop.Property(native, UIA_PropertyIds.UIA_FullDescriptionPropertyId),
                Placeholder = Desktop.Ask(() => native.CurrentHelpText), DomIdentifier = Desktop.Property(native, UIA_PropertyIds.UIA_AutomationIdPropertyId),
                DomClasses = Desktop.Ask(() => native.CurrentClassName)?.SplitWords() ?? [], IsEnabled = Desktop.Ask(() => (int?)native.CurrentIsEnabled) is { } enabled ? enabled != 0 : null,
                IsSecure = secure, CharacterCount = secure ? null : Desktop.TextState(element)?.Length,
            };
        }, () => Desktop.IsEditable(element), () => Text(element));
    }

    private static string? Text(UiaElement element)
    {
        if (Desktop.Security(element) != FieldSecurity.NotSecure) return null;
        var text = Desktop.Pattern<IUIAutomationValuePattern>(element.Native, UIA_PatternIds.UIA_ValuePatternId) is { } value ? Desktop.Ask(() => value.CurrentValue ?? "") : null;
        text ??= Desktop.Pattern<IUIAutomationTextPattern>(element.Native, UIA_PatternIds.UIA_TextPatternId) is { } pattern ? Desktop.Ask(() => pattern.DocumentRange.GetText(NoteArchive.MaxTextBytes + 1)) : null;
        return text?.ReplaceLineEndings("\n");
    }
    private static bool SetText(UiaElement element, string text)
    {
        if (Desktop.Pattern<IUIAutomationValuePattern>(element.Native, UIA_PatternIds.UIA_ValuePatternId) is not { } value) return false;
        return Desktop.Ask(() => { value.SetValue(text); return true; });
    }
    private static bool Shows(UiaElement element, string text) => text.Length > 0 && Text(element) == text.ReplaceLineEndings("\n");

    private bool MatchesAnchor(UiaElement field, string? draftId) => anchor is { } a && field == a.Field && WebDocument(field) is { } document && document == a.DocumentId
        && (draftId is null ? a.DraftId is null : T3Action.DraftId(document) == draftId);

    /// <summary>Null when T3 is not in front or the pinned field was replaced. What can't be read stays empty, and nothing is pinned.</summary>
    private T3Recipient? ReadRecipient(FrontApp app, string? draftId)
    {
        var recipient = new T3Recipient(app.Pid) { IsFrontmost = true, Window = app.Window };
        if (Desktop.Focused(app) is not { } field) return FrontT3(app.Pid) is null ? null : recipient;
        var meta = Metadata(field, () => true);
        recipient = recipient with { Field = meta };
        if (WebDocument(field) is not { } document) return recipient;
        var current = T3Action.DraftId(document);
        string id;
        if (anchor is { } a)
        {
            if (a.Pid != app.Pid || !MatchesAnchor(field, draftId) || !T3PromptField.IsSameKind(a.Kind, meta)) return null;
            id = a.Id;
        }
        else
        {
            id = Guid.NewGuid().ToString();
            if (T3PromptField.Assess(meta).Kind == T3FieldKind.EmptyPrompt && (draftId is null || current == draftId)) anchor = new(id, app.Pid, field, document, draftId, meta);
        }
        return recipient with { DraftId = current, DocumentId = document, FieldId = id, AttachmentCount = ImageCount(field) };
    }

    public async Task<T3Recipient?> InspectRecipientAsync(int pid, string? draftId, CancellationToken cancel)
    {
        await InspectFocusedFieldAsync(pid, cancel);
        return !cancel.IsCancellationRequested && FrontT3(pid) is { } app && ReadRecipient(app, draftId) is { DocumentId: not null } recipient ? recipient : null;
    }

    public async Task<string?> OpenNewDraftAsync(int pid, CancellationToken cancel)
    {
        anchor = null;
        attachedButton = null;
        await InspectFocusedFieldAsync(pid, cancel);
        if (cancel.IsCancellationRequested || FrontT3(pid) is not { } app || Desktop.Focused(app) is not { } field || WebDocument(field) is not { } before) return null;
        // The keys of the spoken or typed command may still be down for a moment.
        for (int i = 0; i < 10 && input.ModifiersDown; i++) await Task.Delay(Poll, CancellationToken.None);
        if (cancel.IsCancellationRequested || FrontT3(pid)?.Window != app.Window || !input.Send(CommandKeys.NewThread)) return null;
        for (var waiting = Stopwatch.StartNew(); waiting.Elapsed < TimeSpan.FromSeconds(3);)
        {
            await Task.Delay(Poll, CancellationToken.None);
            if (cancel.IsCancellationRequested || FrontT3(pid) is not { } now || now.Window != app.Window) return null;
            if (Desktop.Focused(now) is not { } current || WebDocument(current) is not { } document || document == before) continue;
            if (T3Action.NewDraftId(before, document) is not { } id) return null;
            var kind = Metadata(current, () => true);
            if (T3PromptField.Assess(kind).Kind != T3FieldKind.EmptyPrompt) continue;
            anchor = new(Guid.NewGuid().ToString(), pid, current, document, id, kind);
            return id;
        }
        return null;
    }

    /// <summary>The pinned field, empty and writable in two readings. Null attachments: none, or unknown where that is allowed.</summary>
    private UiaElement? VerifiedField(int pid, string? draftId, int? attachments = null)
    {
        if (FrontT3(pid) is not { } app || anchor is not { } a || a.Pid != pid || Desktop.Focused(app) is not { } field || !MatchesAnchor(field, draftId)) return null;
        bool Fits() => Metadata(field, () => true) is var meta && T3PromptField.IsConfirmedEmptyWritable(meta) && T3PromptField.IsSameKind(a.Kind, meta);
        if (!Fits()) return null;
        var count = ImageCount(field);
        if (attachments is not null ? count != attachments : count != 0 && (count is not null || requiresKnownAttachments)) return null;
        return Desktop.Focused(app) == field && Fits() && FrontT3(pid) is not null ? field : null;
    }

    private UiaElement? StillFocused(int pid, UiaElement field, string? draftId) =>
        FrontT3(pid) is { } app && Desktop.Focused(app) is { } current && current == field && MatchesAnchor(current, draftId) ? current : null;

    public async Task<bool> InsertTextAsync(string text, int pid, string? draftId, NoteInsertion? insertion, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested || VerifiedField(pid, draftId) is not { } field || cancel.IsCancellationRequested) return false;
        if (!(insertion?.Perform(() => SetText(field, text), cancel) ?? SetText(field, text))) return false;
        await Task.Delay(Settle, CancellationToken.None);
        return StillFocused(pid, field, draftId) is { } current && Shows(current, text) && ImageCount(current) is null or 0;
    }

    public async Task<T3CaptionResult> InsertCaptionAsync(string caption, int pid, string? draftId, NoteInsertion insertion, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested || VerifiedField(pid, draftId, 1) is not { } field || Text(field) is not { } before || !T3PromptField.IsEmptyValue(before, "AXTextArea"))
            return T3CaptionResult.TargetChanged;
        bool started = false;
        if (!insertion.Perform(() => { started = true; return SetText(field, caption); }, cancel)) return started ? T3CaptionResult.Unverified : T3CaptionResult.TargetChanged;
        await Task.Delay(Settle, CancellationToken.None);
        return StillFocused(pid, field, draftId) is { } current && ImageCount(current) == 1 && Shows(current, caption) ? T3CaptionResult.Verified : T3CaptionResult.Unverified;
    }

    /// <summary>Only the composer, so that images of the conversation never count.</summary>
    private int? ImageCount(UiaElement field)
    {
        if (ImageButtons(field) is not { } buttons || attachedButton is not null && (buttons.Count != 1 || buttons[0] != attachedButton)) return null;
        return buttons.Count;
    }
    private static List<UiaElement>? ImageButtons(UiaElement field)
    {
        var root = field.Native;
        for (int i = 0; i < 3; i++)
        {
            var child = root;
            if (Desktop.Ask(() => Desktop.Automation.ControlViewWalker.GetParentElement(child)) is not { } parent) return null;
            root = parent;
        }
        static T Must<T>(Func<T> question) { try { return question(); } catch (Exception e) when (e is COMException or InvalidOperationException or TimeoutException) { throw new T3UnreadableException(); } }
        var found = T3Scan.RemoveButtons(root, node => Must(() => Children(node)),
            node => Must(() => node.CurrentControlType == UIA_ControlTypeIds.UIA_ButtonControlTypeId && T3PromptField.IsImageRemovalLabel(node.CurrentName ?? "")));
        var buttons = found?.Select(Desktop.Wrap).OfType<UiaElement>().ToList();
        return buttons?.Count == found?.Count ? buttons : null;
    }

    public async Task<bool> InsertImageAsync(byte[] png, int pid, string? draftId, NoteInsertion insertion, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested || VerifiedField(pid, draftId, 0) is not { } field) throw new T3Exception(T3Error.ShelfFieldUnavailable);
        await T3Clipboard.WithImageAsync(png, clipboard, () => VerifiedField(pid, draftId, 0) == field, () =>
        {
            bool sent = true;
            if (insertion.Perform(() => sent = input.Send(CommandKeys.Paste), cancel)) return;
            throw sent ? new NoteException(NoteError.Unreadable) : new T3Exception(T3Error.ShelfFieldUnavailable);
        }, cancel);
        if (StillFocused(pid, field, draftId) is not { } current || ImageButtons(current) is not [var button]) return false;
        attachedButton = button;
        return true;
    }

    public async Task<bool> PasteIntoEmptyPromptAsync(string draft, int pid, CancellationToken cancel)
    {
        fallbackSequence = null;
        if (cancel.IsCancellationRequested || FrontT3(pid) is not { } app || Desktop.Focused(app) is not { } field) return false;
        var document = WebDocument(field);
        uint version = clipboard.Sequence;
        fallbackSequence = version;
        var saved = await clipboard.ReadAsync();
        if (saved is null || ClipboardFormats.IsProtected(saved) || cancel.IsCancellationRequested) return false;
        var write = clipboard.Write([ClipboardFormats.Text(draft), .. ClipboardFormats.Private], version);
        if (!write.Changed) return false;
        bool inserted = false;
        // Nothing is awaited between this last look and ctrl+v.
        if (write.Written && FrontT3(pid) is { } now && Desktop.Focused(now) == field && WebDocument(field) == document
            && T3PromptField.Assess(Metadata(field, () => true)).Kind == T3FieldKind.EmptyPrompt && FrontT3(pid) is not null
            && !cancel.IsCancellationRequested && clipboard.Sequence == write.Stamp && input.Send(CommandKeys.Paste))
        {
            // T3 takes the paste even when Stop arrives now, so the clipboard waits for it.
            for (var waiting = Stopwatch.StartNew(); !inserted && waiting.Elapsed < VerifyTimeout;)
            {
                await Task.Delay(Poll, CancellationToken.None);
                inserted = FrontT3(pid) is { } front && Desktop.Focused(front) == field && WebDocument(field) == document && Shows(field, draft);
            }
            if (inserted) await Task.Delay(RestoreGrace, CancellationToken.None);
        }
        var back = clipboard.Write(saved, write.Stamp);
        fallbackSequence = back.Changed ? back.Stamp : write.Stamp;
        return inserted;
    }

    public bool CopyToClipboard(string text)
    {
        var expected = fallbackSequence;
        fallbackSequence = null;
        return T3Clipboard.Copy(text, clipboard, expected);
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
}
