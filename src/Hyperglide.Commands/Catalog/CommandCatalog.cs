namespace Hyperglide.Commands;

/// <summary>One spoken phrase in the Commands sheet. Sample is a full utterance the real parsers turn into Expected, so the sheet
/// can't drift from what Hyperglide understands. CopyText is what a click copies: a prefix for commands taking dictation.</summary>
public sealed record CommandEntry(string Id, string Phrase, string CopyText, string DetailKey, string Sample, LocalCommand Expected,
    bool NeedsConfirmation = false)
{
    /// <summary>What the command does, in the interface language.</summary>
    public string Detail => L10n.Tr(DetailKey);
    public bool AcceptsText => Phrase != CopyText;
    public CommandFamily? Family => Expected.Family();

    /// <summary>command is the same local action, whatever was dictated.</summary>
    public bool MatchesAction(LocalCommand command) => command == Expected || AcceptsText && (Expected, command) switch
    {
        (LocalCommand.Voice { Command: VoiceCommand.DraftT3 }, LocalCommand.Voice { Command: VoiceCommand.DraftT3 }) => true,
        (LocalCommand.Voice { Command: VoiceCommand.Note { Command: NoteCommand.Save a } },
         LocalCommand.Voice { Command: VoiceCommand.Note { Command: NoteCommand.Save b } }) => a.Kind == b.Kind,
        _ => false,
    };
}

/// <summary>Glyph is from Segoe Fluent Icons.</summary>
public sealed record CommandGroup(string Id, string Glyph, IReadOnlyList<CommandEntry> Entries)
{
    public string Title => L10n.Tr("settings.commands.group." + Id);

    /// <summary>The entries by the command they are variants of, in the order of the sheet. One switch turns off each part.</summary>
    public IReadOnlyList<CommandVariants> Variants
    {
        get
        {
            var result = new List<CommandVariants>();
            foreach (var entry in Entries)
            {
                if (entry.Family is not { } family) continue;
                if (result.Count > 0 && result[^1].Family == family) result[^1] = result[^1] with { Entries = [.. result[^1].Entries, entry] };
                else result.Add(new(family, [entry]));
            }
            return result;
        }
    }
}

/// <summary>The phrases of one command in the sheet, turned off and on together.</summary>
public sealed record CommandVariants(CommandFamily Family, IReadOnlyList<CommandEntry> Entries)
{
    /// <summary>The command's own name where the sheet has several phrases for it, else its only phrase.</summary>
    public string Title => Family switch
    {
        CommandFamily.Model => L10n.Tr("settings.commands.family.model"),
        CommandFamily.SaveScreen => L10n.Tr("settings.commands.family.save_screen"),
        CommandFamily.ShelfT3 => L10n.Tr("settings.commands.family.shelf_t3"),
        _ => Entries[0].Phrase,
    };
}

/// <summary>The voice commands Hyperglide handles locally, grouped for scanning.</summary>
public static class CommandCatalog
{
    private static CommandEntry E(string id, string phrase, string detail, LocalCommand expected, bool confirm = false) =>
        new(id, phrase, phrase, "settings.commands.detail." + detail, phrase, expected, confirm);
    private static CommandEntry Dictated(string id, string phrase, string copy, string detail, string words, LocalCommand expected) =>
        new(id, phrase, copy, "settings.commands.detail." + detail, copy + words, expected);
    private static CommandEntry Note(string id, string phrase, string detail, NoteCommand c) => E(id, phrase, detail, LocalCommand.Of(c));
    private static CommandEntry Voice(string id, string phrase, string detail, VoiceCommand c) => E(id, phrase, detail, LocalCommand.Of(c));
    private static CommandEntry Rec(string id, string phrase, RecordingCommand c) => E(id, phrase, id, LocalCommand.Of(c), c == RecordingCommand.Start);

    public static IReadOnlyList<CommandGroup> Groups { get; } =
    [
        new("model", "\uE950",
        [
            Voice("astra", "Przełącz na Astrę", "astra", new VoiceCommand.SelectModel(AppSettings.AstraClipModelId)),
            Voice("sonnet", "Wróć do Sonneta", "sonnet", new VoiceCommand.SelectModel("sonnet")),
            Voice("opus", "Przełącz na Opusa", "opus", new VoiceCommand.SelectModel("opus")),
            Voice("effort", "Ustaw poziom rozumowania na wysoki", "effort", new VoiceCommand.Effort("high")),
        ]),
        new("notes", "\uE8A4",
        [
            Note("saveScreen", "Zapisz ekran na półce", "save_screen", new NoteCommand.Save(NoteKind.Screen, "")),
            Dictated("annotateScreen", "Zapisz ekran na półce z opisem…", "Zapisz ekran na półce z opisem: ", "annotate_screen", "dobry montaż",
                LocalCommand.Of(new NoteCommand.Save(NoteKind.Screen, "dobry montaż"))),
            Dictated("note", "Zapisz na półce…", "Zapisz na półce: ", "note", "nowy odcinek", LocalCommand.Of(new NoteCommand.Save(NoteKind.Text, "nowy odcinek"))),
            Note("quote", "Zapisz zaznaczenie na półce", "quote", new NoteCommand.Save(NoteKind.Selection, "")),
            Note("paste", "Zapisz schowek na półce", "paste", new NoteCommand.Save(NoteKind.Clipboard, "")),
            Note("recall", "Skopiuj ostatni wpis z półki", "recall", new NoteCommand.CopyLatest()),
            Note("shelfSecond", "Wklej drugi wpis z półki do T3", "shelf_position", new NoteCommand.DraftT3(false, 2)),
            Note("shelfSecondImage", "Wklej drugi screen", "shelf_short_image", new NoteCommand.Paste(2, NoteContent.Image, NoteScope.Images)),
            Note("shelfFourthImageT3", "Wklej screen 4 do T3 Code", "shelf_fourth_image_t3", new NoteCommand.DraftT3(false, 4, NoteContent.Image, NoteScope.Images, true)),
            Note("shelfSecondImageCaption", "Wklej drugi screen z opisem", "shelf_short_image_caption", new NoteCommand.Paste(2, NoteContent.ImageWithCaption, NoteScope.Images)),
            Note("shelfSecondEntryCaption", "Wklej drugi wpis z opisem", "shelf_short_entry_caption", new NoteCommand.Paste(2, NoteContent.ImageWithCaption)),
            Note("shelfFirstText", "Wklej pierwszy tekst", "shelf_short_text", new NoteCommand.Paste(1, NoteContent.Text, NoteScope.Texts)),
            Note("shelfT3Image", "Wklej screen z półki do nowego wątku w T3 Code", "shelf_t3_image", new NoteCommand.DraftT3(true, Content: NoteContent.Image)),
            Note("shelfT3ImageWithCaption", "Wklej screen z opisem z półki do nowego wątku w T3 Code", "shelf_t3_caption", new NoteCommand.DraftT3(true, Content: NoteContent.ImageWithCaption)),
            Note("shelfT3ImageHere", "Wklej screen z półki do T3", "shelf_t3_image_here", new NoteCommand.DraftT3(false, Content: NoteContent.Image)),
            Note("shelfT3CaptionHere", "Wklej screen z opisem z półki do T3", "shelf_t3_caption_here", new NoteCommand.DraftT3(false, Content: NoteContent.ImageWithCaption)),
            Note("shelfT3New", "Wklej z półki do nowego wątku w T3", "shelf_t3", new NoteCommand.DraftT3(true)),
            Note("shelfT3", "Wklej z półki do T3", "shelf_t3", new NoteCommand.DraftT3(false)),
            Note("show", "Pokaż półkę", "show", new NoteCommand.Show()),
        ]),
        new("t3", "\uE943",
        [
            Voice("openT3", "Otwórz T3 Code", "open_t3", new VoiceCommand.OpenT3()),
            Dictated("draftT3", "Wpisz w T3 Code: …", "Wpisz w T3 Code: ", "draft_t3", "popraw testy", LocalCommand.Of(new VoiceCommand.DraftT3("popraw testy"))),
        ]),
        new("recording", "\uE7C8",
        [
            Rec("start", "Rozpocznij nagrywanie", RecordingCommand.Start), Rec("marker", "Dodaj marker", RecordingCommand.Marker),
            Rec("pause", "Wstrzymaj nagrywanie", RecordingCommand.Pause), Rec("resume", "Wznów nagrywanie", RecordingCommand.Resume),
            Rec("finish", "Zakończ nagrywanie", RecordingCommand.Finish), Rec("status", "Status nagrywania", RecordingCommand.Status),
        ]),
        new("bar", "\uE75B",
        [
            E("openSettings", "Otwórz ustawienia Hyperglide", "open_settings", new LocalCommand.Settings()),
            Voice("newConversation", "Nowy wątek", "new_conversation", new VoiceCommand.NewConversation()),
            Voice("startConversation", "Włącz rozmowę", "start_conversation", new VoiceCommand.Conversation(true)),
            Voice("endConversation", "Zakończ rozmowę", "end_conversation", new VoiceCommand.Conversation(false)),
            Voice("hideBar", "Ukryj pasek", "hide_bar", new VoiceCommand.HideBar()),
            Voice("clearDrawings", "Wyczyść adnotacje", "clear_drawings", new VoiceCommand.ClearDrawings()),
            E("help", "Pokaż komendy", "help", new LocalCommand.Help()),
        ]),
    ];

    public static IReadOnlyList<CommandEntry> AllEntries { get; } = [.. Groups.SelectMany(g => g.Entries)];
    /// <summary>The other reasoning levels: targets for the user's own phrases, not listed in the sheet.</summary>
    public static IReadOnlyList<CommandEntry> EffortTargets { get; } =
    [
        .. new[] { ("low", "niski"), ("medium", "średni"), ("xhigh", "bardzo wysoki"), ("ultra", "ultra"), ("persistent", "persistent"), ("max", "maksymalny") }
            .Select(l => Voice("effort-" + l.Item1, "Ustaw poziom rozumowania na " + l.Item2, "effort_target", new VoiceCommand.Effort(l.Item1))),
    ];
    /// <summary>What a phrase of the user's own may run, besides CommandAlias.Agent.</summary>
    public static IReadOnlyList<CommandEntry> Targets { get; } = [.. AllEntries, .. EffortTargets];
    public static CommandEntry? BasicEntry(string id) => AllEntries.FirstOrDefault(e => e.Id == id);
}

/// <summary>Copies a command to the clipboard and keeps a short confirmation on screen. It never runs the command.</summary>
public sealed class CommandClipboard(Action<string> write, TimeSpan? toastDuration = null)
{
    private CancellationTokenSource? clearing;
    public string? LastCopiedId { get; private set; }
    public string? Toast { get; private set; }
    public event Action? Changed;

    public void Copy(CommandEntry entry, string? phrase = null, string? copyText = null)
    {
        write(copyText ?? entry.CopyText);
        LastCopiedId = entry.Id;
        Toast = L10n.Format("settings.commands.toast.copied", phrase ?? entry.Phrase);
        Changed?.Invoke();
        clearing?.Cancel();
        _ = ClearLater((clearing = new()).Token);
    }

    private async Task ClearLater(CancellationToken cancel)
    {
        try { await Task.Delay(toastDuration ?? TimeSpan.FromSeconds(2), cancel); } catch (OperationCanceledException) { return; }
        Toast = LastCopiedId = null;
        Changed?.Invoke();
    }
}
