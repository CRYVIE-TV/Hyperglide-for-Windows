using System.Windows.Media.Imaging;
using static Hyperglide.Commands.Tests.Dsl;
namespace Hyperglide.Commands.Tests;

public class FieldPasteTests
{
    private static async Task Refuses(FieldPasteError kind, Notebook n, Func<Task> action, bool sent = false)
    {
        var e = await Assert.ThrowsAsync<FieldPasteException>(action);
        Assert.Equal(kind, e.Kind);
        Assert.Equal(sent ? 1 : 0, n.Input.Sent.Count);
        Assert.Equal("Zachowaj", n.Board.Text);
    }
    private static CommandTargetReading At(CommandTarget? place) => new(Task.FromResult(place));
    private static Task<string> Paste(Notebook n, NoteCommand? command = null, CommandTarget? place = null, ClipNote? entry = null, Approval? approve = null, CancellationToken cancel = default) =>
        n.Shelf.BindPaste(At(place ?? Fields.Place))(command ?? paste(1, NoteContent.Text, texts), entry, approve, cancel);

    [Fact] public void Text_goes_into_the_field_and_the_clipboard_comes_back() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        Assert.Equal(L10n.Tr("notes.field.ready"), await Paste(n));
        Assert.Equal([CommandKeys.Paste], n.Input.Sent);
        Assert.Equal("Zachowaj", n.Board.Text);
        Assert.Empty(n.T3.Log);
    });

    [Fact] public void Another_place_than_the_remembered_one_is_refused() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        foreach (var look in new[] { Fields.Look() with { Pid = 43 }, Fields.Look() with { Window = 10 }, Fields.Look() with { Element = "inne" } })
        {
            n.Look = look;
            await Refuses(FieldPasteError.ChangedPlace, n, () => Paste(n));
        }
        n.Look = Fields.Look();
        await Refuses(FieldPasteError.UnknownPlace, n, () => Paste(n, place: Fields.Place with { Element = null }));
        await Refuses(FieldPasteError.UnknownPlace, n, () => Paste(n, place: Fields.Place with { Window = null }));
    });

    [Fact] public void Every_field_that_cannot_take_it_says_why() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        foreach (var (look, kind) in new[]
        {
            (Fields.Look() with { Security = FieldSecurity.Password }, FieldPasteError.Protected), (Fields.Look() with { Security = FieldSecurity.Unknown }, FieldPasteError.Unreadable),
            (Fields.Look() with { Role = "AXButton" }, FieldPasteError.NotText), (Fields.Look() with { Role = null }, FieldPasteError.Unreadable),
            (Fields.Look() with { IsEditable = false }, FieldPasteError.NotText), (Fields.Look() with { IsEditable = null }, FieldPasteError.Unreadable),
            (Fields.Look() with { State = new(10, 4, 2) }, FieldPasteError.Selection), (Fields.Look() with { State = null }, FieldPasteError.Unreadable),
            (new FieldLook(), FieldPasteError.Unreadable),
        })
        {
            n.Look = look;
            await Refuses(kind, n, () => Paste(n));
            await Refuses(kind, n, () => Paste(n, paste(1, image, images)));
        }
        Assert.Equal(0, n.Board.Writes);
    });

    [Fact] public void A_field_that_turns_into_a_password_field_at_the_last_look_gets_nothing() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        n.Board.AfterWrite = () => n.Look = Fields.Look() with { Security = FieldSecurity.Password };
        await Refuses(FieldPasteError.Protected, n, () => Paste(n));
        n.Look = Fields.Look();
        n.Board.AfterWrite = () => n.Look = Fields.Look() with { Window = 10 };
        await Refuses(FieldPasteError.ChangedPlace, n, () => Paste(n));
    });

    [Fact] public void User_input_held_keys_and_old_answers_stop_the_paste() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        var row = await n.Archive.ResolvedEntryAsync(2);
        Task<string> Direct(FieldPasteEnvironment e) => FieldPaste.PasteAsync(new FieldContent.Text("x"), Fields.Place, e, () => n.Archive.PrepareInsertionAsync(row));
        var clock = TimeSpan.Zero;
        FieldPasteEnvironment Environment(Action onLook, Action? onFocus = null) => new(n.Input, n.Board)
        {
            Look = () => { onLook(); return Task.FromResult(Fields.Look()); }, Focus = () => { onFocus?.Invoke(); return new(42, 9, Fields.Element); }, Now = () => clock,
        };
        await Refuses(FieldPasteError.ChangedPlace, n, () => Direct(Environment(() => n.Input.UserInputs++)));
        await Refuses(FieldPasteError.Unreadable, n, () => Direct(Environment(() => clock += TimeSpan.FromSeconds(1))));
        await Refuses(FieldPasteError.Unreadable, n, () => Direct(Environment(() => { }, () => clock += TimeSpan.FromSeconds(1))));
        n.Input.ModifiersDown = true;
        await Refuses(FieldPasteError.ChangedPlace, n, () => Paste(n));
        n.Input.ModifiersDown = false;
        n.Input.Refuses = true;
        await Refuses(FieldPasteError.ChangedPlace, n, () => Paste(n));
    });

    [Fact] public void Terminals_take_one_line_and_no_image() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Add(1, NoteKind.Text, "ls -la\n");
        await n.Add(2, NoteKind.Text, "jeden\ndwa");
        await n.Add(3, NoteKind.Screen);
        var terminal = Fields.Place with { AppId = "windowsterminal" };
        n.Look = Fields.Look() with { Role = "AXUnknown", IsEditable = false };
        Assert.Equal(L10n.Tr("notes.field.ready"), await Paste(n, paste(2, NoteContent.Text, texts), terminal));
        Assert.Equal("Zachowaj", n.Board.Text);
        n.Input.Sent.Clear();
        await Refuses(FieldPasteError.Terminal, n, () => Paste(n, place: terminal));
        await Refuses(FieldPasteError.ImageTerminal, n, () => Paste(n, paste(1, image, images), terminal));
        // A terminal inside a code editor.
        n.Look = Fields.Look() with { IsTerminalField = true };
        await Refuses(FieldPasteError.Terminal, n, () => Paste(n));
        await Refuses(FieldPasteError.ImageTerminal, n, () => Paste(n, paste(1, image, images)));
        n.Look = Fields.Look() with { IsTerminalField = null };
        await Refuses(FieldPasteError.Unreadable, n, () => Paste(n));
    });

    [Fact] public void Control_characters_are_refused_and_final_line_breaks_dropped() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Add(1, NoteKind.Text, "tekst\u001b[A");
        await Refuses(FieldPasteError.ControlCharacters, n, () => Paste(n));
        Assert.Equal("a\nb", FieldPaste.Pasteable("a\nb\r\n\n"));
    });

    [Fact] public void A_protected_changed_or_unreadable_clipboard_is_left_alone() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        n.Board.Set([ClipboardFormats.Text("Zachowaj"), new(ClipboardFormats.Excluded, [0])]);
        await Refuses(FieldPasteError.Clipboard, n, () => Paste(n));
        Assert.Equal(0, n.Board.Writes);
        n.Board.SetText("Zachowaj");
        n.Board.Unreadable = true;
        await Refuses(FieldPasteError.Clipboard, n, () => Paste(n));
        n.Board.Unreadable = false;
        n.Board.FailsToWrite = true;
        await Refuses(FieldPasteError.Clipboard, n, () => Paste(n)); // Emptied, not filled: the old content is back.
        n.Board.AfterWrite = () => { n.Board.AfterWrite = null; n.Board.SetText("Zachowaj"); }; // Copied by the user right after our write.
        int before = n.Board.Writes;
        await Refuses(FieldPasteError.Clipboard, n, () => Paste(n));
        Assert.Equal(before + 1, n.Board.Writes);
    });

    [Fact] public void A_paste_nobody_can_confirm_says_so() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        n.Field = Fields.Environment(n.Input, n.Board, () => n.Look, () => new(10, 4, 0));
        var row = await n.Archive.ResolvedEntryAsync(2);
        Task<string> Direct() => FieldPaste.PasteAsync(new FieldContent.Text("x"), Fields.Place, n.Field, () => n.Archive.PrepareInsertionAsync(row));
        await Refuses(FieldPasteError.Unconfirmed, n, Direct, true);
        n.Input.Sent.Clear();
        n.Input.OnSend = _ => n.Board.FailsToWrite = true; // The old content can't be given back.
        var lost = await Assert.ThrowsAsync<FieldPasteException>(Direct);
        Assert.Equal(FieldPasteError.ClipboardLost, lost.Kind);
        Assert.StartsWith(L10n.Tr("notes.field.unconfirmed"), lost.Message);
    });

    [Fact] public void Landing_is_told_by_the_caret_and_the_length()
    {
        FieldTextState before = new(10, 4, 0);
        Assert.True(FieldPaste.Shows("a\nb", new(13, 7, 0), before));
        Assert.True(FieldPaste.Shows("a\nb", new(14, 8, 0), before));
        Assert.False(FieldPaste.Shows("a\nb", new(12, 6, 0), before));
        Assert.False(FieldPaste.Shows("abc", new(10, 7, 0), before)); // Only the caret moved.
        Assert.False(FieldPaste.Shows("abc", new(13, 7, 1), before));
        Assert.False(FieldPaste.Shows("abc", new(null, 7, 0), before));
        Assert.False(FieldPaste.Shows("abc", new(13, 7, 0), before with { Length = null }));
    }

    [Fact] public void Typing_during_the_wait_is_never_taken_for_the_paste() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        n.Input.OnSend += _ => n.Input.UserInputs++;
        await Refuses(FieldPasteError.Unconfirmed, n, () => Paste(n), true);
    });

    [Fact] public void Stop_before_the_paste_sends_nothing_and_after_it_still_gives_the_clipboard_back() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        var stop = new CancellationTokenSource();
        n.Board.AfterWrite = () => stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Paste(n, cancel: stop.Token));
        Assert.Empty(n.Input.Sent);
        Assert.Equal("Zachowaj", n.Board.Text);
        n.Board.AfterWrite = null;
        stop = new();
        n.Input.OnSend += _ => stop.Cancel();
        await Paste(n, cancel: stop.Token);
        Assert.Equal("Zachowaj", n.Board.Text);
    });

    [Fact] public void The_place_and_the_entry_are_checked_again_after_the_question() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        var questions = new List<string>();
        await Paste(n, approve: q => { questions.Add(q); return Task.CompletedTask; });
        Assert.Contains("Pierwszy tekst", Assert.Single(questions));
        n.Input.Sent.Clear();
        await Refuses(FieldPasteError.ChangedPlace, n, () => Paste(n, approve: _ => { n.Look = Fields.Look() with { Element = "inne" }; return Task.CompletedTask; }));
        n.Look = Fields.Look();
        await Assert.ThrowsAsync<NoteException>(() => Paste(n, approve: _ => n.Archive.SaveAsync(m[1] with { Caption = "Zmiana" })));
        await Assert.ThrowsAsync<NoteException>(() => Paste(n, entry: m[1]));
        Assert.Empty(n.Input.Sent);
    });

    [Fact] public void An_image_is_pasted_alone_and_never_called_confirmed() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        List<ClipboardItem> pasted = [];
        n.Input.OnSend += _ => pasted = n.Board.Items;
        await Refuses(FieldPasteError.ImageUnconfirmed, n, () => Paste(n, paste(2, image, images)), true);
        Assert.Contains(pasted, i => i.Format == ClipboardFormats.Png);
        Assert.Contains(pasted, i => i.Format == ClipboardFormats.Dib);
        Assert.True(ClipboardFormats.IsProtected(pasted)); // Kept out of the clipboard history.
        Assert.Null(ClipboardFormats.TextOf(pasted));
        n.Input.Sent.Clear();
        await Refuses(FieldPasteError.ImageUnconfirmedCaptionSkipped, n, () => Paste(n, paste(1, imageWithCaption, images)), true);
        n.Input.Sent.Clear();
        string? asked = null;
        await Refuses(FieldPasteError.ImageUnconfirmedCaptionSkipped, n, () => Paste(n, paste(1, image, images), approve: q => { asked = q; return Task.CompletedTask; }), true);
        Assert.Contains(L10n.Tr("local_change.image_caption_skipped"), asked);
    });

    [Fact] public void Quitting_gives_a_lent_clipboard_back_at_once_but_never_over_newer_content() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        foreach (bool newer in new[] { false, true })
        {
            var pasting = Paste(n, paste(2, image, images));
            await Ui.Until(() => n.Input.Sent.Count == 1);
            if (newer) n.Board.SetText("Nowsze");
            FieldPaste.RestorePendingClipboards();
            Assert.Equal(newer ? "Nowsze" : "Zachowaj", n.Board.Text);
            await Assert.ThrowsAsync<FieldPasteException>(() => pasting);
            Assert.Equal(newer ? "Nowsze" : "Zachowaj", n.Board.Text);
            n.Input.Sent.Clear();
        }
    });

    [Fact] public void Oversized_and_broken_images_are_refused() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var note = new ClipNote { Kind = NoteKind.Screen, HasImage = true };
        await n.Archive.SaveAsync(note, [1, 2, 3]);
        Assert.Equal(NoteError.MissingImage, (await Assert.ThrowsAsync<NoteException>(() => Paste(n, paste(1, image, images)))).Kind);
        Assert.Null(Images.Png(Notebook.Encode(new PngBitmapEncoder(), 8193, 1)));
        Assert.Empty(n.Input.Sent);
    });

    // ---- T3 Code as the place

    [Fact] public void In_T3_a_paste_goes_only_into_the_conversation_of_then() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        var place = new CommandTarget(71) { AppId = "t3code", Window = 5, Element = "f1", T3 = FakeT3.Empty };
        Assert.Equal(L10n.Tr("t3.shelf.ready"), await Paste(n, place: place));
        Assert.Equal("text Pierwszy tekst", n.T3.Said);
        Assert.Empty(n.Input.Sent);
        n.T3.Log.Clear();
        var other = await Assert.ThrowsAsync<FieldPasteException>(() => Paste(n, paste(2, imageWithCaption, images), place with { T3 = FakeT3.Empty with { DocumentId = "t3://app/thread/2" } }));
        Assert.Equal((FieldPasteError.UnknownT3, "Wklej screen 2 z opisem do T3 Code"), (other.Kind, other.Detail));
        Equal(LocalCommand.Recognize(other.Detail!), LocalCommand.Of(draftT3(false, 2, imageWithCaption, images, true)));
        Assert.Equal(FieldPasteError.UnknownT3, (await Assert.ThrowsAsync<FieldPasteException>(() => Paste(n, place: place with { Window = 6 }))).Kind);
        // Not known at all: T3 is named only when one is in front.
        Assert.Equal(FieldPasteError.UnknownT3, (await Assert.ThrowsAsync<FieldPasteException>(() => n.Shelf.BindPaste(At(null))(paste(1), null, null, default))).Kind);
        n.T3.Active = null;
        Assert.Equal(FieldPasteError.UnknownPlace, (await Assert.ThrowsAsync<FieldPasteException>(() => n.Shelf.BindPaste(null)(paste(1), null, null, default))).Kind);
        Assert.Empty(n.T3.Log);
    });

    [Fact] public void Every_refusal_has_a_text()
    {
        foreach (var kind in Enum.GetValues<FieldPasteError>()) Assert.DoesNotContain("notes.field.", new FieldPasteException(kind, "x").Message);
        foreach (var kind in Enum.GetValues<NoteError>()) Assert.DoesNotContain("notes.error.", new NoteException(kind).Message);
        foreach (var kind in Enum.GetValues<ObsError>()) Assert.DoesNotContain("obs.error.", new ObsException(kind, "a", "b").Message);
        foreach (var kind in Enum.GetValues<T3Error>()) Assert.DoesNotContain("t3.", new T3Exception(kind, "a", "b").Message);
    }
}
