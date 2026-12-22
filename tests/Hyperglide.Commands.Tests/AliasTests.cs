using static Hyperglide.Commands.Tests.Dsl;
namespace Hyperglide.Commands.Tests;

public sealed class AliasTests
{
    // Settings save themselves a moment later, so the folder goes when the tests are over.
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "hyperglide-tests-" + Guid.NewGuid());
    static AliasTests() => AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(Folder, true); } catch (IOException) { } };
    private readonly string path = Path.Combine(Folder, Guid.NewGuid() + ".json");
    private readonly AppSettings s;
    public AliasTests() => s = new(path);

    private static CommandAlias A(string phrase, string target, string instruction = "", bool? replaces = null) => new() { Phrase = phrase, TargetId = target, Instruction = instruction, ReplacesBuiltin = replaces };
    /// <summary>The settings now and as they are after a restart.</summary>
    private AppSettings[] Both() { s.Flush(); return [s, new(path)]; }
    private static void Off(AppSettings s, params string[] phrases)
    {
        foreach (var p in phrases) Assert.Equal((p, L10n.Tr("alias.disabled.message"), L10n.Tr("alias.preview.disabled")), (p, s.LocalRefusal(p), s.CommandPreview(p)));
    }
    private static void On(AppSettings s, params string[] phrases) { foreach (var p in phrases) Null(s.LocalRefusal(p), p); }
    private static bool IsReplaced(AppSettings s, string phrase) => s.ReplacedBuiltinEntry(phrase) is not null;

    [Fact] public void Every_phrase_of_the_sheet_is_a_real_command_with_one_switch()
    {
        foreach (var e in CommandCatalog.AllEntries)
        {
            Equal(LocalCommand.Recognize(e.Sample), e.Expected, e.Sample);
            Assert.Equal(e.Expected == LocalCommand.Of(RecordingCommand.Start), e.NeedsConfirmation);
            Assert.DoesNotContain("settings.commands.", e.Detail);
            Assert.StartsWith(e.CopyText, e.Sample);
        }
        Assert.Equal(CommandCatalog.AllEntries.Count, CommandCatalog.AllEntries.Select(e => e.Id).Distinct().Count());
        foreach (var g in CommandCatalog.Groups) Assert.Equal(g.Entries, g.Variants.SelectMany(v => v.Entries));
        var families = CommandCatalog.Groups.SelectMany(g => g.Variants).Select(v => v.Family).ToList();
        Assert.Equal(families.Count, families.Distinct().Count());
        Assert.Equal(Enum.GetValues<CommandFamily>().ToHashSet(), families.ToHashSet());
        Assert.Equal([CommandFamily.Pause, CommandFamily.Finish, CommandFamily.EndConversation], Enum.GetValues<CommandFamily>().Where(f => !f.CanBeDisabled()));
        Equal(CommandCatalog.BasicEntry("astra")!.Expected, LocalCommand.Of(selectModel(AppSettings.AstraClipModelId)));
    }

    [Fact] public void Copying_a_phrase_shows_a_short_confirmation() => Ui.Run(async () =>
    {
        var copied = new List<string>();
        var clipboard = new CommandClipboard(copied.Add, TimeSpan.FromMilliseconds(40));
        clipboard.Copy(CommandCatalog.BasicEntry("note")!);
        Assert.Equal(["Zapisz na półce: "], copied);
        Assert.NotNull(clipboard.Toast);
        await Ui.Until(() => clipboard.Toast is null);
    });

    [Fact] public void A_replaced_phrase_stops_the_old_one_and_can_be_restored()
    {
        s.CommandAliases = [A("Stary skrót", "marker"), A("Szybki opis", "agent", "Opisz ekran krótko")];
        Assert.True(s.SetBuiltinPhrase("Mój znacznik", "marker"));
        foreach (var c in Both())
        {
            Assert.True(IsReplaced(c, "  dodaj MARKER. "));
            Assert.Equal(L10n.Tr("alias.replaced.builtin_message"), c.LocalRefusal("Dodaj marker"));
            Assert.Equal(L10n.Format("alias.preview.replaced_builtin", "Mój znacznik"), c.CommandPreview("Dodaj marker"));
            Assert.Equal("Dodaj marker", c.ExpandedCommand("moj znacznik!"));
            Assert.Equal("Dodaj marker", c.ExpandedCommand("Stary skrót"));
            Assert.Equal("Opisz ekran krótko", c.ExpandedCommand("Szybki opis"));
            Assert.Equal(2, c.AdditionalAliases().Count);
        }
        s.RestoreBuiltinCommand("marker");
        foreach (var c in Both()) { Assert.False(IsReplaced(c, "Dodaj marker")); Assert.Equal(2, c.CommandAliases.Count); }
    }

    [Fact] public void Dictated_words_stay_as_said()
    {
        Assert.True(s.SetBuiltinPhrase("Moja notatka", "note"));
        Assert.True(s.SetBuiltinPhrase("Szkic T3", "draftT3"));
        Assert.True(s.SetBuiltinPhrase("Zrzut ekranu", "saveScreen"));
        Assert.Equal("Zapisz na półce: Nie usuwać końcówki! Zostaw .git i „cytat”.", s.ExpandedCommand("Moja notatka: Nie usuwać końcówki! Zostaw .git i „cytat”."));
        Assert.Equal("Wpisz w T3 Code: Popraw testy, nie wysyłaj zmian.", s.ExpandedCommand("Szkic T3: Popraw testy, nie wysyłaj zmian."));
        foreach (var p in new[] { "Zapisz na półce: tekst", "Zapisz na półce: „cytat”", "Wpisz w T3 Code: popraw testy", "Zapisz ekran na półce" }) Yes(IsReplaced(s, p), p);
        foreach (var p in new[] { "Wpisz w T3 Code", "Wpisz w T3 Code: ", "Zapisz ekran na półce z opisem: dobry montaż" }) No(IsReplaced(s, p), p);
        foreach (var p in new[] { "Szkic T3: ", "Szkic T3." }) Assert.Equal(p, s.ExpandedCommand(p));
        Assert.True(s.SetBuiltinPhrase("Klatka z opisem", "annotateScreen"));
        s.RestoreBuiltinCommand("saveScreen");
        Assert.False(IsReplaced(s, "Zapisz ekran na półce"));
        Equal(LocalCommand.Recognize(s.ExpandedCommand("Klatka z opisem: Dobry kadr, nie tnij!")), LocalCommand.Of(save(screen, "Dobry kadr, nie tnij!")));
    }

    [Fact] public void Stop_negation_quotes_and_longer_sentences_are_never_taken_over()
    {
        Assert.True(s.SetBuiltinPhrase("Mój znacznik", "marker"));
        Assert.True(s.SetBuiltinPhrase("Tryb wideo", "astra"));
        s.SaveAlias(A("Pauza ujęcia", "pause"));
        var before = s.CommandAliases.ToList();
        foreach (var p in new[] { "", "   ", "...", "Stop", "Anuluj", "Cancel", "Nie dodaj marker", "Bez dodaj marker", "Nie mój znacznik", "„Dodaj marker”", "\"Dodaj marker\"", "Przełącz na „Astrę”",
            "„Mój znacznik”", "Mój „znacznik”", "Dodaj marker i zapisz ekran", "Powiedz dodaj marker", "Mój znacznik i wyślij to" })
        {
            No(IsReplaced(s, p), p);
            Assert.Equal(p, s.ExpandedCommand(p));
        }
        foreach (var p in new[] { "", "   ", "ab", new string('a', 81), "Stop", "Anuluj", "Cancel", "Przerwij", "Zatrzymaj", "Nie rób tego", "Bez dźwięku", "Tak", "OK", "Potwierdzam", "„Nowa fraza”",
            "Dodaj marker", "Ukryj pasek", "Wpisz w T3 Code", "Wklej screen 4 do T3 Code", "Kopiuj", "Wklej", "Zapisz", "Nowa karta", "Odśwież stronę", "Przewiń w dół", "Pauza ujęcia", "Mój znacznik" })
            No(s.SetBuiltinPhrase(p, "resume"), p);
        foreach (var p in new[] { "Zapisz na", "Wpisz w T3", "Otwórz", "Wpisz", "Odpal" }) No(s.SetBuiltinPhrase(p, "draftT3"), p);
        NotNull(A("Własna fraza", "agent", "Test", true).Problem(s.CommandAliases));
        NotNull(A("Własna fraza", "effort-low", "", true).Problem(s.CommandAliases));
        Assert.Equal(before, s.CommandAliases);
    }

    [Fact] public void Damaged_settings_hijack_nothing()
    {
        s.CommandAliases = [A("Stop", "marker", "", true), A("Dodaj marker", "hideBar", "", true), A("Koniec zdjęć", "finish", "", true)];
        foreach (var c in Both())
        {
            foreach (var p in new[] { "Dodaj marker", "Ukryj pasek", "Zakończ nagrywanie" }) No(IsReplaced(c, p), p);
            foreach (var p in new[] { "Stop", "Dodaj marker" }) Assert.Equal(p, c.ExpandedCommand(p));
        }
    }

    [Fact] public void Phrases_that_begin_a_command_cannot_be_given_away()
    {
        foreach (var p in new[] { "Napisz w T3 Code", "Napisz w T3", "Wstaw do T3 Code", "Wklej mi pierwszy", "Wklej screen", "Wklej screen nr", "Wklej pierwszy", "Załącz pierwszy", "Przenieś do T3 Code", "!Mój kadr" })
            NotNull(A(p, "note").Problem([]), p);
        foreach (var (p, t) in new[] { ("Moja notatka", "note"), ("Szkic T3", "draftT3"), ("Wklej mój tekst", "note"), ("Przenieś pierwszy akapit", "note") }) Null(A(p, t).Problem([]), p);
        NotNull(A("Jeszcze raz", "show").Problem([]));
        s.CommandAliases = [A("Napisz w T3 Code", "note"), A("Wklej mi pierwszy", "note")];
        foreach (var p in new[] { "Napisz w T3 Code popraw testy", "Wklej mi pierwszy tekst" }) Assert.Equal(p, s.ExpandedCommand(p));
    }

    [Fact] public void Unclear_pastes_are_explained_in_the_preview()
    {
        L10n.SetSelection(InterfaceLanguage.Polish);
        try
        {
            const string full = " z półki do nowego wątku w T3 Code";
            foreach (var (p, hint) in new[]
            {
                ("Wklej pierwszy", "Nie wkleiłem. Powiedz „Wklej tekst 1”, „Wklej screen 1” albo „Wklej wpis 1”."), ("Wklej drugi teks", "Nie wkleiłem. Powiedz „Wklej tekst 2”."),
                ("Wklej trzecią notatkę", "Nie wkleiłem. Powiedz „Wklej wpis 3”."), ("Wklej drugi teks do nowego wątku w T3", "Nie wkleiłem. Powiedz „Wklej tekst 2" + full + "”."),
                ("wklej tekst do t3 code", "Nie wiem, skąd wziąć tekst. Z Półki: „Wklej pierwszy tekst z półki do T3”. Ze schowka: kliknij pole w T3 i naciśnij Ctrl+V. Niczego nie wklejono."),
                ("Wklej screen 4", "Wklej screen 4 do T3 Code"), ("Wklej screen 2 do T3 Code", "Wklej drugi screen"), ("co jest na ekranie", L10n.Tr("alias.preview.assistant")),
                ("Rozpocznij nagrywanie", L10n.Format("alias.preview.requires_confirmation", "Rozpocznij nagrywanie")),
            }) Assert.Equal((p, hint), (p, s.CommandPreview(p)));
        }
        finally { L10n.SetSelection(InterfaceLanguage.System); }
    }

    [Fact] public void Own_phrases_win_over_corrected_mishearings_but_not_over_exact_commands()
    {
        foreach (var (p, t) in new[] { ("Okej, wklej screen do T3", "shelfFourthImageT3"), ("Wklei pierwszy tekst", "shelfSecond"), ("wklej tekst do t3 code", "shelfFirstText") }) s.SaveAlias(A(p, t));
        s.SaveAlias(A("Dobra, wklej drugi", "agent", "Opisz ekran krótko"));
        foreach (var c in Both())
        {
            Assert.Equal(4, c.CommandAliases.Count);
            Assert.Equal("Wklej screen 4 do T3 Code", c.ExpandedCommand("Okej, wklej screen do T3"));
            Assert.Equal("Wklej drugi wpis z półki do T3", c.ExpandedCommand("Wklei pierwszy tekst"));
            Assert.Equal("Wklej pierwszy tekst", c.ExpandedCommand("Wklej tekst do T3 Code."));
            Assert.Equal("Opisz ekran krótko", c.ExpandedCommand("Dobra, wklej drugi."));
            Assert.Equal("Wklej pierwszy tekst", c.ExpandedCommand("Wklej pierwszy tekst"));
        }
        s.CommandAliases = [];
        Assert.True(s.SetBuiltinPhrase("Wklei pierwszy tekst", "note"));
        Assert.Equal(L10n.Tr("alias.missing_text.message"), s.LocalRefusal("Wklei pierwszy tekst"));
        Assert.Equal(new CommandRequest.Text("Zapisz na półce: plan"), s.RequestFor("Wklei pierwszy tekst: plan"));
    }

    [Fact] public void A_command_that_is_off_is_off_in_all_its_wordings()
    {
        Assert.True(s.DisableCommand(CommandFamily.Marker));
        foreach (var c in Both())
        {
            Off(c, "Dodaj marker", "  DODAJ MARKER. ", "postaw znacznik!", "Proszę dodaj marker");
            On(c, "Nie dodaj marker", "„Dodaj marker”", "Zapisz na półce: dodaj marker", "Dodaj marker i zapisz ekran", "Wstrzymaj nagrywanie", "co jest na ekranie", "");
        }
        Assert.True(s.EnableCommand(CommandFamily.Marker));
        On(s, "Dodaj marker");
        s.SaveAlias(A("Myśl mocniej", "effort"));
        s.DisableCommand(CommandFamily.Model);
        s.DisableCommand(CommandFamily.Effort);
        Off(s, "Przełącz na Astrę", "Wróć do Sonneta", "Przełącz na haiku", "Ustaw poziom rozumowania na wysoki", "Ustaw effort na niski");
        On(s, "Myśl mocniej");
        s.DisableCommand(CommandFamily.Note);
        s.DisableCommand(CommandFamily.DraftT3);
        Off(s, "Zapisz na półce: kup mikrofon", "Zapisz na półce", "Wpisz w T3 Code: popraw testy", "Wpisz w T3 Code", "Nie zapisuj na półce");
        On(s, "Zapisz ekran na półce", "Wklej z półki do T3");
        Null(s.ProblemFor(A("Wpisz w T3 Code", "note")));
        s.SaveAlias(A("Wpisz w T3 Code", "note"));
        Assert.Equal("Zapisz na półce: popraw testy", s.ExpandedCommand("Wpisz w T3 Code: popraw testy"));
    }

    [Fact] public void Turning_a_command_on_again_asks_about_phrases_given_away()
    {
        CommandAlias same = A("Dodaj marker", "hideBar"), variant = A("Postaw znacznik", "show"), other = A("Myśl mocniej", "effort");
        NotNull(s.ProblemFor(same));
        s.DisableCommand(CommandFamily.Marker);
        foreach (var a in new[] { same, variant, other }) s.SaveAlias(a);
        foreach (var c in Both())
        {
            Assert.Equal([same, variant], c.Conflicts(CommandFamily.Marker));
            Assert.False(c.EnableCommand(CommandFamily.Marker));
            Assert.False(c.EnableCommand(CommandFamily.Marker, [same]));
            Assert.False(c.EnableCommand(CommandFamily.Marker, [same, variant, other]));
            Assert.Equal("Ukryj pasek", c.ExpandedCommand("Dodaj marker."));
            Off(c, "Wstaw marker");
        }
        Assert.True(s.EnableCommand(CommandFamily.Marker, s.Conflicts(CommandFamily.Marker)));
        Assert.Equal([other], s.CommandAliases);
        s.DisableCommand(CommandFamily.HideBar);
        Assert.True(s.SetBuiltinPhrase("Ukryj pasek", "clearDrawings"));
        var replacement = s.BuiltinReplacement("clearDrawings")!;
        Assert.Equal([replacement], s.Conflicts(CommandFamily.HideBar));
        s.DisableCommand(CommandFamily.ClearDrawings);
        Assert.Empty(s.Conflicts(CommandFamily.HideBar));
        Assert.True(s.EnableCommand(CommandFamily.HideBar));
        Assert.Equal([replacement], s.Conflicts(CommandFamily.ClearDrawings));
    }

    [Fact] public void A_replaced_phrase_goes_off_and_comes_back_with_its_command()
    {
        Assert.True(s.SetBuiltinPhrase("Mój znacznik", "marker"));
        s.DisableCommand(CommandFamily.Marker);
        foreach (var c in Both())
        {
            Off(c, "Mój znacznik", "moj znacznik!", "Dodaj marker");
            On(c, "Nie mój znacznik", "„Mój znacznik”");
            Assert.False(c.SetBuiltinPhrase("Inny znacznik", "marker"));
        }
        Assert.True(s.EnableCommand(CommandFamily.Marker));
        Assert.Equal("Dodaj marker", s.ExpandedCommand("Mój znacznik"));
    }

    [Fact] public void What_stops_something_always_works()
    {
        foreach (var f in new[] { CommandFamily.Pause, CommandFamily.Finish, CommandFamily.EndConversation }) Assert.False(s.DisableCommand(f));
        s.DisabledCommands = Enum.GetValues<CommandFamily>().ToHashSet();
        foreach (var c in Both())
            foreach (var (p, command) in new[] { ("Zakończ nagrywanie", LocalCommand.Of(RecordingCommand.Finish)), ("Zatrzymaj nagrywanie", LocalCommand.Of(RecordingCommand.Pause)), ("Zakończ rozmowę", LocalCommand.Of(conversation(false))) })
            {
                On(c, p, "Stop", "Anuluj");
                Equal(LocalCommand.Recognize(c.ExpandedCommand(p)), command, p);
                foreach (var t in new[] { "show", "note" }) NotNull(c.ProblemFor(A(p, t)), p);
            }
    }

    [Fact] public void Restoring_the_defaults_keeps_other_phrases_and_asks_about_conflicts()
    {
        Assert.False(s.HasChangedBuiltins());
        s.SetBuiltinPhrase("Mój znacznik", "marker");
        s.DisableCommand(CommandFamily.HideBar);
        CommandAlias kept = A("Myśl mocniej", "effort"), taken = A("Ukryj pasek", "show");
        s.SaveAlias(kept);
        s.SaveAlias(taken);
        Assert.Equal([taken], s.ConflictsRestoringDefaults());
        Assert.False(s.RestoreDefaultCommands());
        Assert.Equal(3, s.CommandAliases.Count);
        Assert.True(s.RestoreDefaultCommands([taken]));
        foreach (var c in Both()) { Assert.False(c.HasChangedBuiltins()); Assert.Equal([kept], c.CommandAliases); }
    }

    [Fact] public void A_shortcut_to_the_assistant_never_hides_a_local_command()
    {
        s.SetBuiltinPhrase("Mój znacznik", "marker");
        s.SaveAlias(A("Moja notatka", "note"));
        foreach (var i in new[] { "Wpisz w T3 Code", "Zapisz na półce", "Dodaj marker", "Wklei pierwszy tekst", "Wklej pierwszy teks", "moj znacznik!", "Moja notatka: plan", "Kopiuj", "Nowa karta" })
        {
            Assert.Equal((i, L10n.Tr("alias.problem.local_target")), (i, s.ProblemFor(A("Moja prośba", "agent", i))));
            var damaged = s.MakeDraft();
            damaged.CommandAliases = [.. s.CommandAliases, A("Moja prośba", "agent", i)];
            Assert.Equal(new CommandRequest.Refused(L10n.Tr("alias.local_instruction.message")), damaged.RequestFor("Moja prośba."));
            Assert.Equal(new CommandRequest.Text("Stop"), damaged.RequestFor("Stop"));
        }
        foreach (var i in new[] { "Opisz marker na ekranie", "- wypunktuj ekran" }) Null(s.ProblemFor(A("Moja prośba", "agent", i)), i);
        s.SaveAlias(A("Moja prośba", "agent", "Opisz ekran krótko"));
        Assert.True(s.IsAssistantShortcut("moja prośba!"));
        Assert.False(s.IsAssistantShortcut("Mój znacznik"));
    }
}
