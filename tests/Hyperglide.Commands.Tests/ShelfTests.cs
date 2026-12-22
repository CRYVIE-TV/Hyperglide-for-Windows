using System.Text;
using System.Windows.Media.Imaging;
using static Hyperglide.Commands.Tests.Dsl;
[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace Hyperglide.Commands.Tests;

public class ShelfTests
{
    private static async Task<NoteException> Fails(NoteError kind, Func<Task> action)
    {
        var e = await Assert.ThrowsAsync<NoteException>(action);
        Assert.Equal(kind, e.Kind);
        return e;
    }

    [Fact] public void A_note_survives_a_restart_unchanged_and_edits_keep_its_image() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var note = new ClipNote { Kind = NoteKind.Screen, Source = "Edytor", Caption = "Zażółć <gęślą>\n„jaźń” 🎬", HasImage = true };
        await n.Archive.SaveAsync(note, Notebook.Jpeg());
        var again = new NoteArchive(n.Root);
        Assert.Equal(note, Assert.Single(await again.ListAsync(true)));
        Assert.Equal(Notebook.Jpeg(), await again.ImageAsync(note.Id));
        await again.SaveAsync(note with { Caption = "Nowy opis" });
        Assert.Equal("Nowy opis", (await n.Archive.ListAsync())[0].Caption);
        Assert.Equal(Notebook.Jpeg(), await again.ImageAsync(note.Id));
        Assert.Empty(Directory.GetFiles(n.Root, "*.tmp", SearchOption.AllDirectories));
    });

    [Fact] public void The_file_has_the_format_of_the_Mac() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var id = Guid.Parse("0e2e9b0c-57c4-4b44-9d1c-0f6a0a3a7b11");
        var folder = Directory.CreateDirectory(Path.Combine(n.Root, id.ToString().ToUpperInvariant())).FullName;
        File.WriteAllText(Path.Combine(folder, "note.json"),
            """{"id":"0E2E9B0C-57C4-4B44-9D1C-0F6A0A3A7B11","created":788918400.25,"kind":"selection","source":"Safari","caption":"","quote":"Cytat","hasImage":false}""");
        var note = Assert.Single(await n.Archive.ListAsync(true));
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, 250, TimeSpan.Zero), note.Created);
        Assert.Equal((NoteKind.Selection, "Cytat"), (note.Kind, note.Text));
        await n.Archive.SaveAsync(note with { Caption = "x" });
        var saved = File.ReadAllText(Path.Combine(folder, "note.json"));
        Assert.Contains("\"created\":788918400.25", saved);
        Assert.Contains("0E2E9B0C-57C4-4B44-9D1C-0F6A0A3A7B11", saved);
        Assert.Contains("\"kind\":\"selection\"", saved);
    });

    [Fact] public void Bad_input_leaves_nothing_behind() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await Fails(NoteError.Empty, () => n.Archive.SaveAsync(new ClipNote { Kind = NoteKind.Text }));
        await Fails(NoteError.TooLarge, () => n.Archive.SaveAsync(new ClipNote { Kind = NoteKind.Text, Caption = new string('ż', 128_001) }));
        await Fails(NoteError.TooLarge, () => n.Archive.SaveAsync(new ClipNote { Kind = NoteKind.Screen, HasImage = true }, new byte[NoteArchive.MaxImageBytes + 1]));
        await Fails(NoteError.MissingImage, () => n.Archive.SaveAsync(new ClipNote { Kind = NoteKind.Screen, HasImage = true }));
        await Fails(NoteError.MissingImage, () => n.Archive.SaveAsync(new ClipNote { Kind = NoteKind.Text, Caption = "x" }, Notebook.Jpeg()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => n.Archive.SaveAsync(new ClipNote { Kind = NoteKind.Text, Caption = "x" }, null, new(true)));
        Assert.False(Directory.Exists(n.Root));
        await n.Archive.SaveAsync(new ClipNote { Kind = NoteKind.Text, Caption = new string('ż', 128_000) });
        Assert.Single(Directory.GetFileSystemEntries(n.Root));
    });

    [Fact] public void An_unreadable_entry_stops_numbers_but_not_the_list() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        var broken = Directory.CreateDirectory(n.Archive.Folder(Guid.NewGuid())).FullName;
        Assert.Equal(4, (await n.Archive.ListAsync()).Count);
        await Fails(NoteError.Unreadable, () => n.Archive.ResolvedEntryAsync(1));
        await Fails(NoteError.Unreadable, () => n.Shelf.PerformAsync(copyLatest));
        await Fails(NoteError.Unreadable, () => n.Shelf.InterpretationContentsAsync());
        Directory.Delete(broken);
        Directory.CreateDirectory(Path.Combine(n.Root, "inny folder"));
        Assert.Equal(1, (await n.Archive.ResolvedEntryAsync(1)).Position);
    });

    [Fact] public void Numbers_count_all_entries_or_those_of_a_kind_and_never_another_one() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        async Task<ClipNote> At(int position, NoteContent content, NoteScope scope) => (await n.Archive.ResolvedEntryAsync(position, content, scope)).Note;
        Assert.Equal(m[2], await At(3, entry, all));
        Assert.Equal(m[2], await At(2, image, images));
        Assert.Equal(m[3], await At(2, NoteContent.Text, texts));
        await Fails(NoteError.MissingImage, () => At(2, image, all));
        await Fails(NoteError.TextOnly, () => At(1, NoteContent.Text, all));
        await Fails(NoteError.Position, () => At(3, image, images));
        await Fails(NoteError.Position, () => At(0, entry, all));
        // The second image, not the second image with a caption.
        await Fails(NoteError.MissingCaption, () => At(2, imageWithCaption, images));
        using var other = new Notebook();
        await Fails(NoteError.NoNote, () => other.Archive.ResolvedEntryAsync(1));
        await other.Add(1, NoteKind.Text, "x");
        await Fails(NoteError.NoImages, () => other.Archive.ResolvedEntryAsync(1, image, images));
    });

    [Fact] public void Equal_dates_have_a_fixed_order_and_are_never_picked_from() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        for (int i = 0; i < 4; i++) await n.Add(5, NoteKind.Text, "Wpis " + i);
        await n.Add(1, NoteKind.Text, "Starszy");
        Assert.Equal(await n.Archive.ListAsync(), await new NoteArchive(n.Root).ListAsync());
        await Fails(NoteError.Unreadable, () => n.Archive.ResolvedEntryAsync(2));
        Assert.Equal("Starszy", (await n.Archive.ResolvedEntryAsync(5)).Note.Caption);
    });

    [Fact] public void Any_change_of_the_archive_withdraws_an_insertion() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        var row = await n.Archive.ResolvedEntryAsync(2);
        int runs = 0;
        bool Write() { runs++; return true; }
        var insertion = await n.Archive.PrepareInsertionAsync(row);
        Assert.True(insertion.Perform(Write));
        Assert.False(insertion.Perform(Write));
        insertion = await n.Archive.PrepareInsertionAsync(row);
        await n.Archive.SaveAsync(m[3] with { Caption = "inny wpis" });
        Assert.False(insertion.Perform(Write));
        insertion = await n.Archive.PrepareInsertionAsync(row);
        await n.Archive.TrashAsync(m[3].Id);
        Assert.False(insertion.Perform(Write));
        insertion = await n.Archive.PrepareInsertionAsync(row);
        Assert.False(insertion.Perform(Write, new(true)));
        Assert.Equal(1, runs);
        await n.Archive.SaveAsync(row.Note with { Caption = "zmiana" });
        await Fails(NoteError.Unreadable, () => n.Archive.PrepareInsertionAsync(row));
    });

    [Fact] public void Search_ignores_case_and_diacritics()
    {
        var note = new ClipNote { Kind = NoteKind.Text, Caption = "Łódka ŻÓŁTA", Source = "Edytor" };
        Assert.True(note.Matches(" lodka zol"));
        Assert.True(note.Matches("edyt"));
        Assert.True(note.Matches(""));
        Assert.False(note.Matches("zielona"));
    }

    // ---- Commands

    [Fact] public void Saving_takes_only_what_was_asked_for_and_stays_local() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        Assert.Equal(L10n.Tr("notes.feedback.saved"), await n.Shelf.PerformAsync(save(text, "Pomysł na odcinek")));
        n.Captured = new("Skopiowane");
        await n.Shelf.PerformAsync(save(clipboard, ""));
        n.Captured = new(Jpeg: Notebook.Jpeg());
        await n.Shelf.PerformAsync(save(screen, "Kadr"));
        var notes = (await n.Archive.ListAsync(true)).ToDictionary(x => x.Kind);
        Assert.Equal(("Pomysł na odcinek", "", "Edytor", false), (notes[NoteKind.Text].Caption, notes[NoteKind.Text].Quote, notes[NoteKind.Text].Source, notes[NoteKind.Text].HasImage));
        Assert.Equal(("Skopiowane", ""), (notes[NoteKind.Clipboard].Quote, notes[NoteKind.Clipboard].Source));
        Assert.Equal(("Kadr", true), (notes[NoteKind.Screen].Caption, notes[NoteKind.Screen].HasImage));
        Assert.Equal((0, "Zachowaj"), (n.Board.Writes, n.Board.Text));
        await Fails(NoteError.Empty, () => n.Shelf.PerformAsync(save(text, "")));
        Assert.Empty(n.T3.Log);
    });

    [Fact] public void A_late_capture_or_a_withdrawn_permission_saves_nothing() => Ui.Run(async () =>
    {
        using var n = new Notebook { Captured = new(Jpeg: Notebook.Jpeg()) };
        var stop = new CancellationTokenSource();
        n.DuringCapture = () => { stop.Cancel(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => n.Shelf.PerformAsync(save(screen, ""), cancel: stop.Token));
        n.DuringCapture = null;
        await Fails(NoteError.Disabled, () => n.Shelf.PerformAsync(save(screen, ""), approve: _ => { n.AllowsScreen = false; return Task.CompletedTask; }));
        Assert.Empty(await n.Archive.ListAsync());
        string? asked = null;
        await n.Shelf.PerformAsync(save(text, "Tak"), approve: q => { asked = q; return Task.CompletedTask; });
        Assert.Contains("Tak", asked);
        Assert.Single(await n.Archive.ListAsync());
    });

    [Fact] public void Copy_puts_the_text_or_the_image_on_the_clipboard() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        Assert.Equal(L10n.Tr("notes.feedback.copied_entry"), await n.Shelf.PerformAsync(copyEntry(2, NoteContent.Text, texts)));
        Assert.Equal("Cytat", n.Board.Text);
        Assert.Equal(L10n.Tr("notes.feedback.copied_latest"), await n.Shelf.PerformAsync(copyLatest));
        Assert.Null(n.Board.Text); // An image never brings its caption along.
        Assert.Equal([ClipboardFormats.Png, ClipboardFormats.Dib], n.Board.Items.Select(i => i.Format));
        n.Board.FailsToWrite = true;
        await Fails(NoteError.Copy, () => n.Shelf.PerformAsync(copyLatest));
    });

    [Fact] public void A_confirmed_copy_never_overwrites_something_newer() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        string? asked = null;
        await n.Shelf.PerformAsync(copyEntry(1, NoteContent.Text, texts), approve: q => { asked = q; return Task.CompletedTask; });
        Assert.Contains("Pierwszy tekst", asked);
        Assert.Contains("2", asked); // Its number on the whole Shelf too.
        await Fails(NoteError.Copy, () => n.Shelf.PerformAsync(copyEntry(2), approve: _ => { n.Board.SetText("Nowsze"); return Task.CompletedTask; }));
        Assert.Equal("Nowsze", n.Board.Text);
        await Fails(NoteError.Unreadable, () => n.Shelf.PerformAsync(copyEntry(2), approve: _ => n.Archive.SaveAsync(m[1] with { Caption = "Inny" })));
        Assert.Equal("Nowsze", n.Board.Text);
    });

    [Fact] public void A_command_for_an_entry_runs_only_on_that_entry() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        await n.Shelf.PerformAsync(copyEntry(2), m[1]);
        Assert.Equal("Pierwszy tekst", n.Board.Text);
        n.Shelf.BeforeEffect = () => n.Archive.SaveAsync(m[1] with { Caption = "W ostatniej chwili" });
        await Fails(NoteError.Unreadable, () => n.Shelf.PerformAsync(copyEntry(2), m[1]));
        Assert.Equal("Pierwszy tekst", n.Board.Text);
        n.Shelf.BeforeEffect = null;
        await Fails(NoteError.Unreadable, () => n.Shelf.PerformAsync(copyEntry(2), m[1]));
        await Fails(NoteError.Unreadable, () => n.Shelf.PerformAsync(select(2), m[1]));
        await n.Add(50, NoteKind.Text, "Nowy na górze");
        await Fails(NoteError.Unreadable, () => n.Shelf.PerformAsync(copyEntry(1), m[0]));
        Assert.Null(n.Shown);
    });

    [Fact] public void Stopped_commands_neither_open_the_window_nor_copy() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        foreach (var c in new[] { show, copyLatest, select(1) }) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => n.Shelf.PerformAsync(c, cancel: new(true)));
        Assert.Null(n.Shown);
        Assert.Equal(0, n.Board.Writes);
    });

    // ---- The open window

    [Fact] public void Filter_and_search_never_change_the_numbers() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        await n.Shelf.PerformAsync(show);
        Assert.Equal(m[0], n.Shelf.Selected);
        n.Shelf.Filter = NoteScope.Texts;
        Assert.Equal([(2, 1), (4, 2)], n.Shelf.VisibleRows.Select(r => (r.Position, r.TypePosition)));
        Assert.Equal(m[1], n.Shelf.Selected); // The first visible one stands in for a hidden selection.
        n.Shelf.Query = "cytat";
        Assert.Equal(m[3], Assert.Single(n.Shelf.VisibleRows).Note);
        Assert.Equal(4, n.Shelf.DraftPosition(null));
        await n.Shelf.PerformAsync(copyEntry(1, NoteContent.Text, texts));
        Assert.Equal("Pierwszy tekst", n.Board.Text);
        await n.Shelf.PerformAsync(select(2, image, images));
        Assert.Equal((NoteScope.All, "", m[2]), (n.Shelf.Filter, n.Shelf.Query, n.Shelf.Selected));
        n.Shelf.Query = "nic takiego";
        Assert.Null(n.Shelf.Selected);
        await Fails(NoteError.NoSelectedEntry, () => Task.FromResult(n.Shelf.DraftPosition(null)));
        n.Shelf.Close();
        Assert.False(n.Shelf.IsOpen);
        Assert.Equal((0, "", 1), (n.Shelf.Notes.Count, n.Shelf.Query, n.Shelf.DraftPosition(null)));
    });

    [Fact] public void An_open_shelf_refuses_numbers_that_no_longer_match_the_archive() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        await n.Shelf.PerformAsync(show);
        n.Shelf.Filter = NoteScope.Images;
        await n.Add(60, NoteKind.Text, "Z innego miejsca");
        await Fails(NoteError.Unreadable, () => n.Shelf.PerformAsync(copyEntry(1)));
        await Fails(NoteError.Unreadable, () => n.Shelf.PerformAsync(select(2)));
        await Fails(NoteError.Unreadable, () => n.Shelf.InterpretationContentsAsync());
        Assert.Equal(NoteScope.Images, n.Shelf.Filter); // A refusal changes nothing in the window.
        await n.Shelf.PerformAsync(show);
        await n.Shelf.PerformAsync(copyEntry(1));
        Assert.Equal("Z innego miejsca", n.Board.Text);
    });

    [Fact] public void Edits_in_the_window_keep_the_filter_they_fit_and_deleting_selects_the_next() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        await n.Shelf.PerformAsync(show);
        n.Shelf.Filter = NoteScope.Texts;
        n.Shelf.Query = "drugi";
        await n.Shelf.SaveAsync(m[1] with { Caption = "Drugi tekst" });
        Assert.Equal((NoteScope.Texts, "drugi"), (n.Shelf.Filter, n.Shelf.Query));
        await n.Shelf.SaveAsync(m[1] with { Caption = "Coś innego" });
        Assert.Equal((NoteScope.Texts, ""), (n.Shelf.Filter, n.Shelf.Query));
        await n.Shelf.RemoveAsync(m[1]);
        Assert.Equal(m[3], n.Shelf.Selected);
        Assert.False(Directory.Exists(n.Archive.Folder(m[1].Id)));
        await n.Shelf.CopyAsync(m[3]);
        Assert.Equal(m[3].Id, n.Shelf.CopiedId);
        n.Shelf.Select(m[0].Id);
        Assert.Null(n.Shelf.CopiedId);
    });

    [Fact] public void The_window_is_out_of_recordings_unless_allowed_for_this_session() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        n.Shelf.ShownInCapture = true;
        Assert.Null(n.Shown); // Never opened by the switch.
        await n.Shelf.PerformAsync(show);
        Assert.True(n.Shown!.InCapture);
        n.Shelf.ShownInCapture = false;
        Assert.False(n.Shown.InCapture);
        n.Shelf.Close();
        n.Shelf.ShownInCapture = true;
        await n.Shelf.PerformAsync(show);
        Assert.True(n.Shown.InCapture);
        await n.Shelf.PerformAsync(show);
        Assert.Equal(2, n.Shown.Presented);
    });

    // ---- What is read for a note

    [Fact] public void Protected_clipboards_are_never_read_as_a_note() => Ui.Run(async () =>
    {
        var board = new FakeClipboard();
        board.SetText("  Tekst\r\ndrugi  ");
        Assert.Equal("Tekst\ndrugi", (await NoteCapture.FromClipboardAsync(board)).Quote);
        board.Set([ClipboardFormats.Text("hasło"), new(ClipboardFormats.Excluded, [0])]);
        await Fails(NoteError.Restricted, () => NoteCapture.FromClipboardAsync(board));
        board.Set();
        await Fails(NoteError.NoClipboard, () => NoteCapture.FromClipboardAsync(board));
        board.Set(ClipboardFormats.Text("C:\\plik"), new(ClipboardFormats.Files, [1]));
        await Fails(NoteError.NoClipboard, () => NoteCapture.FromClipboardAsync(board));
        board.Set(new ClipboardItem(ClipboardFormats.Png, Encoding.ASCII.GetBytes("to nie obraz")));
        await Fails(NoteError.NoClipboard, () => NoteCapture.FromClipboardAsync(board));
        board.Set(new ClipboardItem(ClipboardFormats.Png, Notebook.Encode(new PngBitmapEncoder(), 3000, 20)));
        Assert.Equal(2048, Images.Decode((await NoteCapture.FromClipboardAsync(board)).Jpeg!)!.PixelWidth);
        board.Set(Images.DibItem(Notebook.Jpeg())!);
        Assert.NotNull((await NoteCapture.FromClipboardAsync(board)).Jpeg);
        Assert.Equal(0, board.Writes);
    });

    private static readonly FrontApp App = new(42, 9, "code", "Edytor");
    [Fact] public void A_selection_comes_from_the_app_and_only_as_a_fallback_through_the_clipboard() => Ui.Run(async () =>
    {
        var board = new FakeClipboard();
        board.SetText("Zachowaj");
        var input = new FakeInput { OnSend = _ => board.SetText("Zaznaczone") };
        NoteCapture Capture(FrontApp app, (string?, bool) selected, bool mayCopy = true) =>
            new(new AppSettings(), board, input, () => Task.FromResult<byte[]?>(null)) { Front = () => app, Selected = _ => selected, MayCopy = _ => mayCopy, CopyWait = TimeSpan.FromMilliseconds(80) };
        Assert.Equal("Wprost", (await Capture(App, (" Wprost ", true)).ReadAsync(NoteKind.Selection)).Quote);
        await Fails(NoteError.NoSelection, () => Capture(App, (null, true)).ReadAsync(NoteKind.Selection)); // It said that nothing is selected.
        await Fails(NoteError.NoSelection, () => Capture(App, (null, false), false).ReadAsync(NoteKind.Selection)); // Perhaps a password field.
        await Fails(NoteError.NoSelection, () => Capture(App with { AppId = "windowsterminal" }, (null, false)).ReadAsync(NoteKind.Selection));
        Assert.Empty(input.Sent);
        Assert.Equal("Zaznaczone", (await Capture(App, (null, false)).ReadAsync(NoteKind.Selection)).Quote);
        Assert.Equal([CommandKeys.Copy], input.Sent);
        Assert.Equal("Zachowaj", board.Text);
        input.OnSend = null;
        await Fails(NoteError.NoSelection, () => Capture(App, (null, false)).ReadAsync(NoteKind.Selection));
        Assert.Equal("Zachowaj", board.Text);
    });

    [Fact] public void Screenshots_that_are_off_are_off() => Ui.Run(async () =>
    {
        var settings = new AppSettings { ScreenshotPolicy = ScreenshotPolicy.Never };
        int captures = 0;
        var capture = new NoteCapture(settings, new FakeClipboard(), new FakeInput(), () => { captures++; settings.ScreenshotPolicy = ScreenshotPolicy.Never; return Task.FromResult<byte[]?>([1]); });
        await Fails(NoteError.Disabled, () => capture.ReadAsync(NoteKind.Screen));
        Assert.Equal(0, captures);
        settings.ScreenshotPolicy = ScreenshotPolicy.Auto;
        await Fails(NoteError.Disabled, () => capture.ReadAsync(NoteKind.Screen)); // Turned off while the picture was taken.
        settings.ScreenshotPolicy = ScreenshotPolicy.Auto;
        await Fails(NoteError.NoScreenshot, () => new NoteCapture(settings, new FakeClipboard(), new FakeInput(), () => Task.FromResult<byte[]?>(null)).ReadAsync(NoteKind.Screen));
    });
}
