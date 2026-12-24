namespace Hyperglide.Commands;

/// <summary>Why a Shelf entry was not pasted into the field the user worked in. Every one says what to do next.</summary>
public enum FieldPasteError
{
    /// <summary>The place was not known, or not in time, when the command was given.</summary>
    UnknownPlace,
    /// <summary>T3 Code is in front, but not provably with the conversation of then. Comes with the phrase that names T3.</summary>
    UnknownT3,
    /// <summary>Another app, window or field has the keyboard now.</summary>
    ChangedPlace,
    /// <summary>The app doesn't say enough about its field to decide.</summary>
    Unreadable,
    NotText, Protected, Selection, Terminal, ImageTerminal, ControlCharacters,
    /// <summary>The clipboard is protected, changed meanwhile or couldn't be given back afterwards.</summary>
    Clipboard,
    /// <summary>ctrl+v was sent, but nothing proves that the field took exactly this text.</summary>
    Unconfirmed,
    ImageUnconfirmed, ImageUnconfirmedCaptionSkipped,
    /// <summary>Comes with what happened to the paste; the user's clipboard couldn't be given back.</summary>
    ClipboardLost,
}
public sealed class FieldPasteException(FieldPasteError kind, string? detail = null) : LocalCommandException(Describe(kind, detail))
{
    public FieldPasteError Kind => kind;
    public string? Detail => detail;
    private static string Describe(FieldPasteError kind, string? detail)
    {
        var key = "notes.field." + System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString());
        return detail is null ? L10n.Tr(key) : L10n.Format(key, detail);
    }

    /// <summary>UnknownT3 with the same paste said for T3 Code.</summary>
    internal static FieldPasteException T3Hint(NoteCommand command)
    {
        if (command is not NoteCommand.Paste p) return new(FieldPasteError.UnknownPlace);
        var noun = p.Scope switch { NoteScope.Texts => "tekst", NoteScope.Images => "screen", _ => "wpis" };
        return new(FieldPasteError.UnknownT3, $"Wklej {noun} {p.Position}{(p.Content == NoteContent.ImageWithCaption ? " z opisem" : "")} do T3 Code");
    }
}

/// <summary>The app, window and field that have the keyboard at one moment. Never the text in them.</summary>
public sealed record FieldLook
{
    public int? Pid { get; init; }
    public nint? Window { get; init; }
    /// <summary>Null while the bar has the keyboard.</summary>
    public object? Element { get; init; }
    public string? Role { get; init; }
    public FieldSecurity Security { get; init; }
    public bool? IsEditable { get; init; }
    /// <summary>Read last. Also what a landed paste is compared with.</summary>
    public FieldTextState? State { get; init; }
    /// <summary>The field names itself a terminal, as one inside a code editor does. Null when that couldn't be read.</summary>
    public bool? IsTerminalField { get; init; }
}
/// <summary>Which field has the keyboard, asked in one go without waiting for anything else.</summary>
public readonly record struct FieldFocus(int? Pid, nint? Window, object? Element);

/// <summary>What a paste asks of Windows and does there. Tests answer it with stand-ins.</summary>
public sealed class FieldPasteEnvironment(ICommandInput input, ICommandClipboard clipboard)
{
    public ICommandInput Input => input;
    public ICommandClipboard Clipboard => clipboard;
    public Func<Task<FieldLook>> Look { get; init; } = () => Task.Run(Desktop.Look);
    /// <summary>Synchronous: nothing may come between its answer and ctrl+v.</summary>
    public Func<FieldFocus> Focus { get; init; } = () =>
    {
        var app = Desktop.Front();
        return app is { HasKeyboard: true } ? new(app.Pid, app.Window, Desktop.Focused(app)) : default;
    };
    public Func<object, Task<FieldTextState?>> TextState { get; init; } = element => Task.Run(() => element is UiaElement e ? Desktop.TextState(e) : null);
    /// <summary>How long a command waits for the reading of its place.</summary>
    public TimeSpan PlaceLimit { get; init; } = TimeSpan.FromMilliseconds(1500);
    /// <summary>How long the app may take to show the text before the clipboard is given back anyway.</summary>
    public TimeSpan LandWait { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>How long an app gets to read an image. Nothing tells that it did.</summary>
    public TimeSpan ImageRestoreDelay { get; init; } = TimeSpan.FromMilliseconds(1500);
    /// <summary>Tells the age of a look.</summary>
    public Func<TimeSpan> Now { get; init; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);
}

/// <summary>Plain text, or a PNG image (outside T3 Code always without its caption).</summary>
public abstract record FieldContent
{
    public sealed record Text(string Value) : FieldContent;
    public sealed record Image(byte[] Png, bool CaptionSkipped = false) : FieldContent;
}

/// <summary>Pastes an entry into the field where the user gave the command. The remembered place only says where; a new look right
/// before ctrl+v decides. It never moves the focus, presses Enter or sends anything. UI thread.</summary>
public static class FieldPaste
{
    private static readonly HashSet<string> TextRoles = ["AXTextField", "AXTextArea", "AXComboBox"];
    /// <summary>How long the field may take to have the keyboard again after the bar gave it back.</summary>
    private static readonly TimeSpan FocusWait = TimeSpan.FromMilliseconds(500), FocusPoll = TimeSpan.FromMilliseconds(50), RestoreGrace = TimeSpan.FromMilliseconds(100);
    private const int FocusLooks = 10;

    /// <summary>Clipboards of image pastes already sent, waiting to be given back.</summary>
    private static readonly List<Func<bool?>> Pending = [];
    /// <summary>Gives every waiting clipboard back now, at most once each (on quit). Newer content is never overwritten.</summary>
    public static void RestorePendingClipboards()
    {
        var waiting = Pending.ToList();
        Pending.Clear();
        foreach (var restore in waiting) for (int i = 0; i < 3 && restore() is null; i++) { }
    }

    /// <summary>The text as it is pasted: without line breaks at its end, which could act as Enter.</summary>
    public static string Pasteable(string text) => text.TrimEnd(CommandText.Newlines);

    /// <summary>What is known without looking: the place itself, control characters and a terminal app.</summary>
    public static void CheckPlace(CommandTarget place, FieldContent content)
    {
        if (place.Element is null || place.Window is null) throw new FieldPasteException(FieldPasteError.UnknownPlace);
        if (content is not FieldContent.Text { Value: var text })
        {
            if (place.IsTerminal) throw new FieldPasteException(FieldPasteError.ImageTerminal);
            return;
        }
        if (place.IsTerminal && CommandText.HasNewline(text)) throw new FieldPasteException(FieldPasteError.Terminal);
        // Only a tab and the plain line breaks belong in a text.
        if (text.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r'))) throw new FieldPasteException(FieldPasteError.ControlCharacters);
    }

    /// <summary>Ready has no Problem. With MayWait it may still settle; Problem is the reason to give when it doesn't.</summary>
    public readonly record struct Verdict(FieldPasteError? Problem, bool MayWait = false)
    {
        public bool IsReady => Problem is null;
    }

    public static Verdict Judge(FieldLook look, CommandTarget place, FieldContent content)
    {
        static Verdict NotYet(FieldPasteError e) => new(e, true);
        static Verdict Refused(FieldPasteError e) => new(e);
        if (look.Pid is not { } pid) return NotYet(FieldPasteError.Unreadable);
        if (pid != place.Pid) return Refused(FieldPasteError.ChangedPlace);
        if (look.Window is not { } window) return NotYet(FieldPasteError.Unreadable);
        if (window != place.Window) return Refused(FieldPasteError.ChangedPlace);
        if (look.Element is not { } element) return NotYet(FieldPasteError.Unreadable);
        // An app may name its page or window for a moment before the field has the keyboard again.
        if (!element.Equals(place.Element)) return NotYet(FieldPasteError.ChangedPlace);
        if (look.Security == FieldSecurity.Password) return Refused(FieldPasteError.Protected);
        if (look.Role is not { } role) return NotYet(FieldPasteError.Unreadable);
        // A terminal calls its screen a text or a document, and says that it can't be edited, yet takes a single line.
        if (!TextRoles.Contains(role) && !place.IsTerminal) return Refused(FieldPasteError.NotText);
        if (look.Security != FieldSecurity.NotSecure) return NotYet(FieldPasteError.Unreadable);
        bool image = content is FieldContent.Image;
        if (image && place.IsTerminal) return Refused(FieldPasteError.ImageTerminal);
        if (!place.IsTerminal)
        {
            if (look.IsEditable is not { } editable) return NotYet(FieldPasteError.Unreadable);
            if (!editable) return Refused(FieldPasteError.NotText);
        }
        if (image || content is FieldContent.Text { Value: var text } && CommandText.HasNewline(text))
        {
            if (look.IsTerminalField is not { } terminal) return NotYet(FieldPasteError.Unreadable);
            if (terminal) return Refused(image ? FieldPasteError.ImageTerminal : FieldPasteError.Terminal);
        }
        if (look.State is not { SelectionLocation: not null, SelectionLength: { } selected }) return NotYet(FieldPasteError.Unreadable);
        return selected == 0 ? new(null) : Refused(FieldPasteError.Selection);
    }

    /// <summary>Waits briefly until the field of place has the keyboard and can take content; throws the reason when it doesn't.</summary>
    public static async Task SettleAsync(CommandTarget place, FieldContent content, FieldPasteEnvironment environment, CancellationToken cancel = default)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var problem = FieldPasteError.Unreadable;
        for (int look = 0; look < FocusLooks && (look == 0 || started.Elapsed < FocusWait); look++)
        {
            if (look > 0) await Task.Delay(FocusPoll, cancel);
            var verdict = (await LookOnce(place, content, environment, cancel)).Verdict;
            if (verdict.IsReady)
            {
                if (!environment.Input.ModifiersDown) return;
                problem = FieldPasteError.ChangedPlace; // The shortcut that gave the command is still held.
                continue;
            }
            problem = verdict.Problem!.Value;
            if (!verdict.MayWait) break;
        }
        throw new FieldPasteException(problem);
    }

    /// <summary>One look. An answer that took too long says nothing about now.</summary>
    private static async Task<(Verdict Verdict, FieldLook Look, TimeSpan Start)> LookOnce(CommandTarget place, FieldContent content, FieldPasteEnvironment environment, CancellationToken cancel)
    {
        var start = environment.Now();
        var look = await environment.Look();
        cancel.ThrowIfCancellationRequested();
        return (environment.Now() - start < FocusWait ? Judge(look, place, content) : new(FieldPasteError.Unreadable, true), look, start);
    }

    /// <summary>Puts content on the clipboard, looks once more, sends ctrl+v and gives the user's clipboard back. Returns what to say.
    /// Stopped before ctrl+v it sends nothing; after it, the app still gets the time to take the content.</summary>
    public static async Task<string> PasteAsync(FieldContent content, CommandTarget place, FieldPasteEnvironment environment,
        Func<Task<NoteInsertion>> prepare, CancellationToken cancel = default)
    {
        if (place.Element is not { } element) throw new FieldPasteException(FieldPasteError.UnknownPlace);
        var insertion = await prepare();
        cancel.ThrowIfCancellationRequested();

        var board = environment.Clipboard;
        uint version = board.Sequence;
        var saved = await board.ReadAsync();
        cancel.ThrowIfCancellationRequested();
        if (saved is null || ClipboardFormats.IsProtected(saved) || board.Sequence != version) throw new FieldPasteException(FieldPasteError.Clipboard);
        var item = content switch
        {
            FieldContent.Text t => ClipboardFormats.Text(t.Value),
            FieldContent.Image i => new ClipboardItem(ClipboardFormats.Png, i.Png),
            _ => throw new ArgumentException(null, nameof(content)),
        };
        var marker = new ClipboardItem(ClipboardFormats.Marker, Guid.NewGuid().ToByteArray());
        var items = new List<ClipboardItem> { item };
        if (content is FieldContent.Image { Png: var png } && Images.DibItem(png) is { } dib) items.Add(dib); // Most apps take only a bitmap.
        items.Add(marker);
        items.AddRange(ClipboardFormats.Private);
        var write = board.Write(items, version);
        if (!write.Changed) throw new FieldPasteException(FieldPasteError.Clipboard);

        // The number alone may already be that of someone who copied right after our write.
        bool IsOurs() => board.Sequence == write.Stamp && (!write.Written || board.Holds(marker));
        // At most once: after a refusal, after the wait or on quit. False only when the user's clipboard was lost.
        bool? returned = null;
        // Null: another app holds the clipboard, so nothing is known or done yet.
        bool? TryGiveBack()
        {
            if (returned is not null) return returned;
            if (board.Sequence != write.Stamp) return returned = true;
            if (write.Written && !board.Holds(marker)) return null;
            var back = board.Write(saved, write.Stamp);
            return returned = back.Written || back.Changed && saved.Count == 0 ? true : back.Changed ? false : null;
        }
        async Task<bool> GiveBack()
        {
            for (int i = 0; i < ClipboardReturn.Tries && TryGiveBack() is null; i++) await Task.Delay(ClipboardReturn.Pause);
            Pending.Remove(TryGiveBack);
            // Without our marker to the end it is someone else's, who copied right after us.
            return returned ??= board.Sequence != write.Stamp || write.Written && !board.Holds(marker);
        }
        Pending.Add(TryGiveBack); // Before the first wait, so a quit gives it back too.

        FieldTextState before;
        uint inputs;
        try
        {
            if (!write.Written || !IsOurs()) throw new FieldPasteException(FieldPasteError.Clipboard);
            inputs = environment.Input.UserInputs;
            var (verdict, look, start) = await LookOnce(place, content, environment, cancel);
            // Nothing is awaited from here until ctrl+v.
            if (verdict.Problem is { } problem) throw new FieldPasteException(problem);
            before = look.State!;
            if (!IsOurs() || !board.Holds(item)) throw new FieldPasteException(FieldPasteError.Clipboard);
            // The look took several questions. Is it still the same field, untouched since the first of them? What stays open: an app
            // that moves its focus on its own between this answer and the arrival of ctrl+v takes the paste into the new field.
            var focus = environment.Focus();
            if (focus.Pid != place.Pid || focus.Window != place.Window || !element.Equals(focus.Element) || environment.Input.UserInputs != inputs)
                throw new FieldPasteException(FieldPasteError.ChangedPlace);
            FieldPasteError? late = null;
            if (!insertion.Perform(() =>
                {
                    // The clipboard and the focus took time too: what the look said of the field may be too old by now.
                    if (environment.Now() - start >= FocusWait) { late = FieldPasteError.Unreadable; return false; }
                    if (environment.Input.Send(CommandKeys.Paste)) return true;
                    late = FieldPasteError.ChangedPlace;
                    return false;
                }, cancel))
            {
                cancel.ThrowIfCancellationRequested();
                throw late is { } l ? new FieldPasteException(l) : new NoteException(NoteError.Unreadable);
            }
        }
        catch (Exception e)
        {
            if (!await GiveBack()) throw new FieldPasteException(FieldPasteError.ClipboardLost, CommandMessages.Describe(e));
            throw;
        }

        // Not cancellable: a Stop must not give the clipboard back before the app has read the pasted content.
        if (content is FieldContent.Image image)
        {
            await Task.Delay(environment.ImageRestoreDelay);
            var kind = image.CaptionSkipped ? FieldPasteError.ImageUnconfirmedCaptionSkipped : FieldPasteError.ImageUnconfirmed;
            var failure = new FieldPasteException(kind);
            throw await GiveBack() ? failure : new FieldPasteException(FieldPasteError.ClipboardLost, failure.Message);
        }
        var text = ((FieldContent.Text)content).Value;
        bool confirmed = false;
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (waiting.Elapsed < environment.LandWait)
        {
            await Task.Delay(FocusPoll);
            if (await environment.TextState(element) is not { } now || !Shows(text, now, before)) continue;
            confirmed = environment.Input.UserInputs == inputs; // Typing may have added as much as the paste should have.
            await Task.Delay(RestoreGrace);
            break;
        }
        bool isBack = await GiveBack();
        if (!confirmed) throw isBack ? new FieldPasteException(FieldPasteError.Unconfirmed) : new FieldPasteException(FieldPasteError.ClipboardLost, L10n.Tr("notes.field.unconfirmed"));
        var answer = L10n.Tr("notes.field.ready");
        return isBack ? answer : L10n.Format("notes.field.clipboard_lost", answer);
    }

    /// <summary>Exactly text was added at the caret of before. Apps count a line break as one or two units. An app that tells no
    /// length stays unconfirmed: a caret that only moved looks the same as a paste there.</summary>
    public static bool Shows(string text, FieldTextState now, FieldTextState before)
    {
        if (now.SelectionLocation is not { } caret || before.SelectionLocation is not { } old || now.SelectionLength > 0
            || before.Length is not { } length || now.Length is not { } newLength) return false;
        int added = caret - old;
        return newLength - length == added && (added == text.ReplaceLineEndings("\n").Length || added == text.ReplaceLineEndings("\r\n").Length);
    }
}
