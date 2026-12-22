using static Hyperglide.Commands.Tests.Dsl;
namespace Hyperglide.Commands.Tests;

public class T3Tests
{
    private static readonly T3FieldMetadata Prompt = FakeT3.Prompt;
    private static T3FieldKind Kind(T3FieldMetadata? m) => T3PromptField.Assess(m).Kind;
    private static async Task Fails(T3Error kind, Func<Task> action) => Assert.Equal(kind, (await Assert.ThrowsAsync<T3Exception>(action)).Kind);

    // ---- The field

    [Fact] public void Only_a_positively_confirmed_message_field_counts()
    {
        Assert.Equal(T3FieldKind.EmptyPrompt, Kind(Prompt));
        Assert.Equal(T3FieldKind.EmptyPrompt, Kind(Prompt with { CharacterCount = null, HasNonEmptyValue = false }));
        Assert.Equal(T3FieldKind.EmptyPrompt, Kind(Prompt with { Description = null, Placeholder = "Zapytaj o cokolwiek" }));
        Assert.Equal(T3FieldKind.NonEmpty, Kind(Prompt with { CharacterCount = 5 }));
        Assert.Equal(T3FieldKind.NonEmpty, Kind(Prompt with { CharacterCount = null, HasNonEmptyValue = true }));
        foreach (var m in new[] { null, new(), Prompt with { Description = null }, Prompt with { Role = "AXGroup" }, Prompt with { Role = null }, Prompt with { IsEnabled = false },
            Prompt with { IsValueSettable = false }, Prompt with { CharacterCount = null } }) Assert.Equal(T3FieldKind.Uncertain, Kind(m));
        foreach (var m in new[] { Prompt with { IsSecure = true }, Prompt with { Subrole = "AXSecureTextField" }, Prompt with { Title = "API key" }, Prompt with { Title = "Hasło" },
            Prompt with { DomClasses = ["xterm-helper-textarea"] }, Prompt with { Title = "PowerShell" }, Prompt with { Subrole = "AXSearchField" }, Prompt with { Title = "Nazwa gałęzi", DomIdentifier = "branch" },
            Prompt with { Title = "Szukaj" } }) Assert.Equal(T3FieldKind.Other, Kind(m));
    }

    [Fact] public void Answer_fields_of_a_question_are_no_message_field()
    {
        foreach (var label in new[] { "Reply to the question", "Wpisz odpowiedź", "Your answer", "Twoja odpowiedź", "Inna odpowiedź", "Ankieta" })
        {
            Assert.True(T3PromptField.IsAnswerField(Prompt with { Description = label }), label);
            Assert.Equal(L10n.Tr("t3.field.answer"), T3PromptField.Assess(Prompt with { Description = label }).Reason);
        }
        foreach (var label in new[] { "Reply", "Odpowiedz", "Ask anything", "Follow-up", "Napisz wiadomość" }) Assert.Equal(T3FieldKind.EmptyPrompt, Kind(Prompt with { Description = label }));
    }

    [Fact] public void A_value_is_read_only_when_nothing_but_emptiness_is_open()
    {
        int reads = 0;
        T3FieldMetadata Read(T3FieldMetadata m, string value) => T3PromptField.Read(() => true, () => m, () => true, () => { reads++; return value; });
        Assert.False(Read(Prompt with { CharacterCount = null }, "\n").HasNonEmptyValue);
        Assert.True(Read(Prompt with { CharacterCount = null }, "tekst").HasNonEmptyValue);
        Assert.Equal(0, Read(Prompt with { CharacterCount = 1 }, "\n").CharacterCount);
        Assert.Equal(1, Read(Prompt with { CharacterCount = 1 }, "x").CharacterCount);
        reads = 0;
        foreach (var m in new[] { Prompt with { CharacterCount = null, IsSecure = true }, Prompt with { CharacterCount = null, Title = "Szukaj" }, Prompt with { CharacterCount = null, Title = "terminal" }, Prompt }) Read(m, "tajne");
        Assert.Equal(0, reads);
        Assert.Equal(new T3FieldMetadata(), T3PromptField.Read(() => false, () => Prompt, () => true, () => "x"));
        Assert.True(T3PromptField.IsConfirmedEmptyWritable(Prompt));
        Assert.False(T3PromptField.IsConfirmedEmptyWritable(Prompt with { IsValueSettable = null }));
        Assert.False(T3PromptField.IsSameKind(Prompt, Prompt with { DomIdentifier = "inny" }));
        Assert.True(T3PromptField.IsSameKind(Prompt, Prompt with { CharacterCount = 9 }));
    }

    private sealed record Node(string Role, params Node[] Children) { public bool Broken; }
    private static IReadOnlyList<Node> ChildrenOf(Node n) => n.Broken ? throw new T3UnreadableException() : n.Children;
    [Fact] public void The_page_is_the_shallowest_one_within_the_limits()
    {
        Node? Find(Node window) => T3Scan.WebArea(window, n => n.Role, ChildrenOf);
        Node inner = new("AXWebArea"), outer = new("AXWebArea", inner);
        Assert.Same(outer, Find(new("AXWindow", new Node("AXGroup", new Node("AXGroup", new Node("AXGroup", inner))), new Node("AXGroup", outer))));
        Assert.Null(Find(new("AXWindow", new Node("AXGroup") { Broken = true }, new Node("AXGroup", outer))));
        Assert.Null(Find(new("AXWindow", [.. Enumerable.Range(0, 100).Select(_ => new Node("AXGroup"))])));
        var deep = outer;
        for (int i = 0; i < 12; i++) deep = new("AXGroup", deep);
        Assert.Null(Find(deep));
    }

    [Fact] public void Attachments_that_cannot_be_read_are_unknown_not_missing()
    {
        List<Node>? Scan(Node root) => T3Scan.RemoveButtons(root, ChildrenOf, n => n.Role == "X");
        Assert.Null(Scan(new("form")));
        Assert.Empty(Scan(new("form", new Node("g", new Node("b"))))!);
        Assert.Single(Scan(new("form", new Node("g") { Broken = true }, new Node("g", new Node("X"))))!);
        Assert.Null(Scan(new("form", new Node("g") { Broken = true }, new Node("g", new Node("b")))));
        Assert.True(T3PromptField.IsImageRemovalLabel("Remove image shot.png"));
        Assert.False(T3PromptField.IsImageRemovalLabel("Remove thread"));
    }

    [Theory]
    [InlineData("t3://app/draft/abc", "abc")]
    [InlineData("http://localhost:3773/#/draft/a%20b?x=1", "a b")]
    [InlineData("t3://app/draft", null)]
    [InlineData("t3://app/thread/abc", null)]
    [InlineData("t3://app/draft/abc/more", null)]
    [InlineData("nie adres", null)]
    [InlineData(null, null)]
    public void Draft_of_an_address(string? address, string? id) => Assert.Equal(id, T3Action.DraftId(address));
    [Fact] public void A_new_draft_differs_from_the_one_before_on_the_same_server()
    {
        Assert.Equal("b", T3Action.NewDraftId("t3://app/draft/a", "t3://app/draft/b"));
        Assert.Null(T3Action.NewDraftId("t3://app/draft/a", "t3://app/draft/a"));
        Assert.Null(T3Action.NewDraftId("http://localhost:1/draft/a", "http://localhost:2/draft/b"));
    }

    // ---- The T3 in front

    [Fact] public void Obstacles_refuse_at_once_and_missing_data_may_still_come()
    {
        var t3 = new FakeT3();
        T3ReadState State(T3Recipient? r) { t3.Active = r; return T3Action.ReadActive(t3).State; }
        var e = FakeT3.Empty;
        Assert.Equal(T3ReadState.Ready, State(e));
        foreach (var r in new[] { null, e with { IsFrontmost = false }, e with { AttachmentCount = 1 }, e with { AttachmentCount = 2, Field = null }, e with { Field = Prompt with { CharacterCount = 3 } },
            e with { Field = Prompt with { Description = "Your answer", Role = null } }, e with { Field = Prompt with { IsSecure = true } }, e with { Field = new() { Role = "AXGroup", Description = "Your answer" } },
            e with { Field = new() { Role = "AXButton" } } }) Assert.Equal(T3ReadState.Refused, State(r));
        foreach (var r in new[] { e with { Field = null }, e with { AttachmentCount = null }, e with { FieldId = null }, e with { DocumentId = "" }, e with { Field = new() },
            e with { Field = Prompt with { CharacterCount = null } }, e with { Field = new() { Role = "AXWebArea", Title = "Your answer · T3 Code" } } }) Assert.Equal(T3ReadState.Unreadable, State(r));
    }

    [Fact] public void An_unreadable_T3_is_looked_at_again_briefly() => Ui.Run(async () =>
    {
        var t3 = new FakeT3 { Active = FakeT3.Empty with { Field = null } };
        var look = T3Action.Submitted(t3);
        int looks = 0;
        t3.OnActive = () => ++looks < 3 ? FakeT3.Empty with { Field = null } : FakeT3.Empty;
        Assert.Equal(FakeT3.Empty, await T3Action.SettledAsync(look, t3));
        Assert.Equal(3, looks);
        foreach (var other in new[] { null, FakeT3.Empty with { DocumentId = "inna" }, FakeT3.Empty with { Window = 6 }, FakeT3.Empty with { Window = null }, FakeT3.Empty with { Pid = 72 } })
        {
            looks = 0;
            t3.OnActive = () => { looks++; return other; };
            await Fails(T3Error.ShelfFieldUnavailable, () => T3Action.SettledAsync(look, t3));
            Assert.Equal(1, looks);
        }
        t3.OnActive = null;
        await Fails(T3Error.ShelfFieldUnavailable, () => T3Action.SettledAsync(look, t3)); // Never readable.
        t3.Active = FakeT3.Empty;
        t3.UserInputs++;
        await Fails(T3Error.ShelfFieldUnavailable, () => T3Action.SettledAsync(look, t3));
        t3.UserInputs--;
        var clock = TimeSpan.Zero;
        t3.OnActive = () => { clock += TimeSpan.FromSeconds(1); return FakeT3.Empty; };
        await Fails(T3Error.ShelfFieldUnavailable, () => T3Action.SettledAsync(look, t3, () => clock)); // A late answer doesn't count.
        t3.OnActive = null;
        t3.Active = FakeT3.Empty with { Field = null, DocumentId = null };
        await Fails(T3Error.ShelfFieldUnavailable, () => T3Action.SettledAsync(T3Action.Submitted(t3), t3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => T3Action.SettledAsync(look, t3, cancel: new(true)));
    });

    // ---- From the Shelf

    [Fact] public void A_transfer_puts_exactly_the_entry_into_the_draft() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        Assert.Equal(L10n.Tr("t3.shelf.ready"), await n.Shelf.PerformAsync(draftT3(false, 4)));
        Assert.Equal("open|text Cytat", n.T3.Said); // The quote, not the note beside it.
        n.T3.Log.Clear();
        Assert.Equal(L10n.Tr("t3.shelf.image_caption_ready"), await n.Shelf.PerformAsync(draftT3(true, 1, imageWithCaption, images)));
        Assert.Equal("open|new|image|caption Wykres", n.T3.Said);
        n.T3.Log.Clear();
        n.T3.Current = FakeT3.Empty;
        Assert.Equal(L10n.Tr("t3.shelf.image_ready"), await n.Shelf.PerformAsync(draftT3(false)));
        Assert.Equal("open|image", n.T3.Said);
        Assert.Equal((0, "Zachowaj"), (n.Board.Writes, n.Board.Text));
    });

    [Fact] public void Unsuitable_entries_are_refused_before_T3_opens() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        foreach (var c in new[] { draftT3(false, 9), draftT3(false, 2, image), draftT3(false, 1, NoteContent.Text), draftT3(false, 2, imageWithCaption, images) })
            await Assert.ThrowsAsync<NoteException>(() => n.Shelf.PerformAsync(c));
        Assert.Empty(n.T3.Log);
    });

    [Fact] public void Without_a_confirmed_empty_field_or_new_draft_nothing_is_inserted() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        n.T3.NewDraft = null;
        await Fails(T3Error.NewDraftUnconfirmed, () => n.Shelf.PerformAsync(draftT3(true, 2)));
        n.T3.Front = false;
        await Fails(T3Error.ShelfFieldUnavailable, () => n.Shelf.PerformAsync(draftT3(false, 2)));
        n.T3.Front = true;
        foreach (var r in new[] { null, FakeT3.Empty with { Field = Prompt with { CharacterCount = 4 } }, FakeT3.Empty with { AttachmentCount = 1 }, FakeT3.Empty with { IsFrontmost = false } })
        {
            n.T3.Current = r;
            await Fails(T3Error.ShelfFieldUnavailable, () => n.Shelf.PerformAsync(draftT3(false, 2)));
            await Fails(T3Error.ShelfFieldUnavailable, () => n.Shelf.PerformAsync(draftT3(false, 1)));
        }
        n.T3.Current = FakeT3.Empty with { AttachmentCount = null };
        await Fails(T3Error.ShelfFieldUnavailable, () => n.Shelf.PerformAsync(draftT3(false, 1))); // An image needs a known count,
        await n.Shelf.PerformAsync(draftT3(false, 2)); // a text doesn't.
        Assert.Equal("text Pierwszy tekst", n.T3.Log[^1]);
    });

    [Fact] public void Partial_results_are_told_and_never_repeated() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        var both = draftT3(false, 1, imageWithCaption, images);
        async Task Case(T3Error error, NoteCommand c, Action arrange, string log)
        {
            n.T3.Log.Clear();
            n.T3.Current = FakeT3.Empty;
            (n.T3.ImageWorks, n.T3.TextWorks, n.T3.Caption, n.T3.OnImage) = (true, true, T3CaptionResult.Verified, null);
            arrange();
            await Fails(error, () => n.Shelf.PerformAsync(c));
            Assert.Equal(log, n.T3.Said);
        }
        await Case(T3Error.ShelfInsertionUnverified, draftT3(false, 2), () => n.T3.TextWorks = false, "open|text Pierwszy tekst");
        await Case(T3Error.AttachmentUnverified, both, () => n.T3.ImageWorks = false, "open|image");
        await Case(T3Error.ImageAttachedCaptionUnverified, both, () => n.T3.Caption = T3CaptionResult.Unverified, "open|image|caption Wykres");
        await Case(T3Error.ImageAttachedCaptionSkipped, both, () => n.T3.OnImage = () => n.T3.Current = n.T3.Current! with { DocumentId = "inna" }, "open|image");
        await Case(T3Error.ImageAttachedCaptionSkipped, both, () => n.T3.OnImage = () => n.Archive.SaveAsync(m[0] with { Caption = "Zmiana" }).Wait(), "open|image");
        await Case(T3Error.AttachmentUnverified, draftT3(false, 1), () => n.T3.OnImage = () => n.T3.Current = n.T3.Current! with { AttachmentCount = 2 }, "open|image");
    });

    [Fact] public void Everything_is_checked_again_after_the_question() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        var questions = new List<string>();
        Task Yes(string q) { questions.Add(q); return Task.CompletedTask; }
        await n.Shelf.PerformAsync(draftT3(false, 2), approve: Yes);
        Assert.Equal([L10n.Tr("local_change.t3.open"), L10n.Format("local_change.shelf.current", L10n.Format("local_change.shelf.position_text", 2, 1), "Pierwszy tekst")], questions);
        async Task Changed<T>(Action change) where T : Exception
        {
            n.T3.Log.Clear();
            n.T3.Current = FakeT3.Empty;
            int asked = 0;
            await Assert.ThrowsAsync<T>(() => n.Shelf.PerformAsync(draftT3(false, 2), approve: _ => { if (++asked == 2) change(); return Task.CompletedTask; }));
            Assert.Equal("open", n.T3.Said);
        }
        await Changed<T3Exception>(() => n.T3.Current = FakeT3.Empty with { DocumentId = "inna" });
        await Changed<T3Exception>(() => n.T3.Current = FakeT3.Empty with { FieldId = "inne" });
        await Changed<T3Exception>(() => n.T3.Current = FakeT3.Empty with { AttachmentCount = 1 });
        await Changed<OperationCanceledException>(() => throw new OperationCanceledException());
        await Changed<NoteException>(() => n.Archive.SaveAsync(m[1] with { Caption = "Zmiana" }).Wait());
    });

    [Fact] public void The_short_form_uses_only_the_T3_in_front() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        var command = draftT3(false, 2, activeT3Only: true);
        await n.Shelf.PerformAsync(command);
        Assert.Equal("text Pierwszy tekst", n.T3.Said);
        n.T3.Log.Clear();
        foreach (var r in new[] { null, FakeT3.Empty with { Field = Prompt with { CharacterCount = 1 } }, FakeT3.Empty with { Field = null } })
        {
            n.T3.Active = r;
            await Fails(T3Error.ShelfFieldUnavailable, () => n.Shelf.PerformAsync(command));
        }
        n.T3.Active = FakeT3.Empty;
        n.T3.Current = FakeT3.Empty with { Pid = 72 };
        await Fails(T3Error.ShelfFieldUnavailable, () => n.Shelf.PerformAsync(command));
        await Fails(T3Error.ShelfFieldUnavailable, () => n.Shelf.PerformAsync(draftT3(true, 2, activeT3Only: true)));
        Assert.Empty(n.T3.Log);
    });

    [Fact] public void A_command_that_waited_for_the_model_needs_the_same_window_too() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        await n.Mixed();
        var command = draftT3(false, 2, activeT3Only: true);
        var action = n.Shelf.PrepareActiveT3()!;
        n.T3.Current = FakeT3.Empty with { Window = 6 };
        await Fails(T3Error.ShelfFieldUnavailable, () => action(command, null, null, default));
        await n.Shelf.PerformAsync(command); // The grammar's own command doesn't compare it.
        n.T3.Current = FakeT3.Empty;
        await action(command, null, null, default);
        Assert.Equal(2, n.T3.Log.Count);
        n.T3.Active = FakeT3.Empty with { Window = null };
        Assert.Null(n.Shelf.PrepareActiveT3());
        n.T3.Active = null;
        Assert.Null(n.Shelf.PrepareActiveT3());
    });

    [Fact] public void An_open_shelf_without_a_number_means_its_highlighted_entry() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var m = await n.Mixed();
        await n.Shelf.PerformAsync(show);
        n.Shelf.Select(m[3].Id);
        await n.Shelf.PerformAsync(draftT3(false));
        Assert.Equal("open|text Cytat", n.T3.Said);
        n.T3.OnOpen = () => n.Archive.SaveAsync(m[3] with { Quote = "Zmiana" }).Wait();
        await Assert.ThrowsAsync<NoteException>(() => n.Shelf.PerformAsync(draftT3(false)));
        Assert.Equal("open|text Cytat|open", n.T3.Said);
    });

    // ---- Opening and dictated drafts

    [Fact] public void Opening_touches_nothing_else() => Ui.Run(async () =>
    {
        var t3 = new FakeT3();
        Assert.Equal(L10n.Tr("t3.msg.activated"), await T3Action.OpenAsync(null, t3));
        Assert.Equal(L10n.Tr("t3.msg.activated"), await T3Action.OpenAsync("  \n", t3));
        t3.Front = false;
        Assert.Equal(L10n.Tr("t3.msg.launched"), await T3Action.OpenAsync(null, t3));
        Assert.Equal("open|open|open|wait", t3.Said);
        t3.OpenFailure = new T3Exception(T3Error.AppNotFound, "a", "b");
        await Fails(T3Error.AppNotFound, () => T3Action.OpenAsync("szkic", t3));
    });

    [Fact] public void A_draft_goes_into_the_empty_field_or_onto_the_clipboard() => Ui.Run(async () =>
    {
        var t3 = new FakeT3();
        Assert.Equal(L10n.Tr("t3.msg.draft_ready"), await T3Action.OpenAsync(" popraw testy ", t3));
        Assert.Equal("open|paste popraw testy", t3.Said);
        foreach (var (field, problem) in new[]
        {
            (Prompt with { CharacterCount = 2 }, L10n.Tr("t3.msg.non_empty")), (Prompt with { Title = "terminal" }, L10n.Format("t3.msg.unsafe_field", L10n.Tr("t3.field.terminal"))),
            (null, L10n.Tr("t3.msg.uncertain_field")),
        })
        {
            t3.Log.Clear();
            t3.Focused = field;
            Assert.Equal(L10n.Format("t3.msg.clipboard_ok", problem), await T3Action.OpenAsync("szkic", t3));
            Assert.Equal("open|copy szkic", t3.Said);
        }
        t3.Focused = Prompt;
        t3.PasteWorks = t3.CopyWorks = false;
        Assert.Equal(L10n.Format("t3.msg.clipboard_fail", L10n.Tr("t3.msg.paste_unverified")), await T3Action.OpenAsync("szkic", t3));
    });

    [Fact] public void A_stopped_draft_goes_no_further() => Ui.Run(async () =>
    {
        var t3 = new FakeT3();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => T3Action.OpenAsync("szkic", t3, cancel: new(true)));
        Assert.Empty(t3.Log);
        var stop = new CancellationTokenSource();
        t3.OnOpen = stop.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => T3Action.OpenAsync("szkic", t3, cancel: stop.Token));
        Assert.Equal("open", t3.Said);
    });

    [Fact] public void A_confirmed_draft_never_falls_back_to_the_clipboard() => Ui.Run(async () =>
    {
        var t3 = new FakeT3();
        Assert.Equal(L10n.Tr("t3.msg.draft_ready"), await T3Action.OpenAsync("szkic", t3, () => Task.CompletedTask));
        Assert.Equal("open|text szkic", t3.Said);
        t3.Log.Clear();
        await Fails(T3Error.ShelfFieldUnavailable, () => T3Action.OpenAsync("szkic", t3, () => { t3.Current = FakeT3.Empty with { DocumentId = "inna" }; return Task.CompletedTask; }));
        bool asked = false;
        t3.Current = FakeT3.Empty with { FieldId = null };
        await Fails(T3Error.ShelfFieldUnavailable, () => T3Action.OpenAsync("szkic", t3, () => { asked = true; return Task.CompletedTask; }));
        Assert.False(asked);
        Assert.Equal("open|open", t3.Said);
    });

    [Fact] public void An_image_on_the_clipboard_is_lent_and_given_back() => Ui.Run(async () =>
    {
        T3Clipboard.ImageWait = TimeSpan.FromMilliseconds(20);
        var board = new FakeClipboard();
        board.SetText("Zachowaj");
        int pastes = 0;
        await T3Clipboard.WithImageAsync([1, 2], board, () => true, () => { pastes++; Assert.True(board.Holds(new(ClipboardFormats.Png, [1, 2]))); }, default);
        Assert.Equal((1, "Zachowaj"), (pastes, board.Text));
        await Fails(T3Error.ShelfFieldUnavailable, () => T3Clipboard.WithImageAsync([1], board, () => false, () => pastes++, default));
        await Fails(T3Error.ShelfFieldUnavailable, () => T3Clipboard.WithImageAsync([1], board, () => { board.SetText("Nowsze"); return true; }, () => pastes++, default));
        Assert.Equal((1, "Nowsze"), (pastes, board.Text));
        board.Set(ClipboardFormats.Text("x"), new(ClipboardFormats.Excluded, [0]));
        await Assert.ThrowsAsync<NoteException>(() => T3Clipboard.WithImageAsync([1], board, () => true, () => pastes++, default));
        Assert.Equal(1, pastes);
    });

    [Fact] public void Only_T3_Code_is_T3_Code()
    {
        Assert.True(T3Apps.IsT3("t3code") || T3Apps.IsT3("t3 code"));
        foreach (var id in new[] { null, "", "code", "chrome", "notepad", "t3" }) Assert.False(T3Apps.IsT3(id), id);
    }
}
