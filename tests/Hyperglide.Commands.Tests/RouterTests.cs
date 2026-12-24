using static Hyperglide.Commands.Tests.Dsl;
namespace Hyperglide.Commands.Tests;

public class RouterTests
{
    private sealed class Rig
    {
        public readonly FakeHost Host = new();
        public readonly List<string> Log = [], Kept = [];
        public readonly List<bool> Marks = [];
        public readonly Dictionary<RecordingCommand, Exception> Failures = [];
        public TaskCompletionSource? Hold;
        public Exception? T3Failure, NoteFailure;
        public string? ApproveText;
        public CommandTargetReading? BoundTo;
        public readonly CommandRouter Router;
        public Rig()
        {
            async Task Did(string what, CancellationToken cancel, string? question = null, Func<Task>? approve = null)
            {
                if (approve is not null) await approve();
                Log.Add(what);
                if (Hold is not null) await Hold.Task;
            }
            Router = new(Host, new CommandActions
            {
                OpenT3 = async (draft, approve, cancel) => { await Did("t3 " + draft, cancel, null, approve); if (T3Failure is not null) throw T3Failure; return "T3"; },
                Recording = async (c, approve, cancel) => { await Did("rec " + c, cancel, null, approve); if (Failures.TryGetValue(c, out var e)) throw e; return "OBS"; },
                Note = async (c, e, approve, cancel) => { await Did("note " + c, cancel, null, approve is null ? null : () => approve(ApproveText ?? "?")); if (NoteFailure is not null) throw NoteFailure; return "Półka"; },
                BindPaste = (t, _) => { BoundTo = t; return (c, _, _, _) => { Log.Add("paste " + c); return Task.FromResult(""); }; },
                BindActiveT3 = () => (c, _, _, _) => { Log.Add("active " + c); return Task.FromResult(""); },
            }) { OnRecording = Marks.Add, OnKeepText = Kept.Add };
        }
        public Task<LocalCommandResult> Run(string text, CancellationToken cancel = default) => Router.RunAsync(text, null, false, cancel);
        public async Task<string?> Handled(string text)
        {
            var r = await Run(text);
            Assert.Equal((LocalCommandOutcome.Handled, text), (r.Outcome, text));
            return r.Message;
        }
        public async Task<string?> Failed(string text)
        {
            var r = await Run(text);
            Assert.Equal((LocalCommandOutcome.Failed, text), (r.Outcome, text));
            return r.Message;
        }
        public string Everything => string.Join("|", Host.Log.Concat(Log));
    }

    [Fact] public void Free_text_is_no_command() => Ui.Run(async () =>
    {
        var r = new Rig();
        foreach (var text in new[] { "Otwórz przeglądarkę i znajdź przepis na żurek", "Open settings in Windows", "", "Napisz do Ani, że się spóźnię", "nagraj mi piosenkę w Audacity" })
            Assert.Equal(LocalCommandOutcome.NotACommand, (await r.Run(text)).Outcome);
        Assert.Equal("", r.Everything);
    });

    [Fact] public void Commands_of_the_bar_run_at_once() => Ui.Run(async () =>
    {
        var r = new Rig();
        await r.Handled("Otwórz ustawienia Hyperglide");
        await r.Handled("Nowy wątek");
        await r.Handled("Włącz rozmowę");
        Assert.Equal(L10n.Tr("local_cmd.conversation_ended"), await r.Handled("Zakończ rozmowę"));
        Assert.Equal(L10n.Tr("local_cmd.hide_bar"), await r.Handled("Ukryj pasek"));
        Assert.Equal(L10n.Tr("local_cmd.clear_drawings"), await r.Handled("Wyczyść adnotacje"));
        Assert.Equal(L10n.Tr("local_cmd.msg.help"), await r.Handled("Pokaż komendy"));
        Assert.Equal("settings|new|conversation True|conversation False|hide|clear", r.Everything);
        Assert.Empty(r.Host.Questions);
    });

    [Fact] public void Models_change_through_the_host_and_say_what_happened() => Ui.Run(async () =>
    {
        var r = new Rig();
        Assert.Equal(L10n.Format("local_cmd.model_already", "sonnet"), await r.Handled("Wróć do Sonneta"));
        Assert.Equal(L10n.Format("local_cmd.model_selected", "opus"), await r.Handled("Przełącz na Opusa"));
        Assert.EndsWith(L10n.Tr("local_cmd.astra_consent_hint"), await r.Handled("Przełącz na Astrę"));
        Assert.False(r.Host.Settings.AstraClipConsent);
        r.Host.Settings.AstraClipConsent = true;
        Assert.Equal(L10n.Format("local_cmd.model_already", AppSettings.AstraClipModelId), await r.Handled("Przełącz na Astrę"));
        r.Host.ModelProblem = "Zaloguj się";
        Assert.Equal("Zaloguj się", await r.Failed("Przełącz na Opusa"));
        Assert.Equal(AppSettings.AstraClipModelId, r.Host.Settings.Model);
        r.Host.ModelGate = new();
        var waiting = r.Run("Przełącz na Opusa");
        Assert.False(waiting.IsCompleted);
        r.Router.Cancel();
        Assert.Equal(L10n.Tr("local_cmd.msg.stopped"), (await waiting).Message);
        r.Host.ModelGate.SetResult("za późno");
    });

    [Fact] public void Effort_needs_a_model_and_a_level_it_has() => Ui.Run(async () =>
    {
        var r = new Rig();
        Assert.Contains("sonnet", await r.Handled("Ustaw effort na wysoki"));
        r.Host.EffortProblem = "Brak poziomu";
        Assert.Equal("Brak poziomu", await r.Failed("Ustaw effort na wysoki"));
        r.Host.Settings.AiActivationState = AIActivationState.Unconfigured;
        Assert.Equal(L10n.Tr("local_cmd.effort.no_ai"), await r.Failed("Ustaw effort na wysoki"));
        Assert.Equal("effort high|effort high", r.Everything);
    });

    [Fact] public void Starting_asks_then_hides_the_bar_and_marks_before_it_starts() => Ui.Run(async () =>
    {
        var r = new Rig();
        r.Host.OnQuestion = () => Assert.Equal("", r.Everything);
        Assert.Equal("OBS", await r.Handled("Rozpocznij nagrywanie"));
        Assert.Equal([L10n.Tr("local_cmd.msg.start_confirmation")], r.Host.Questions);
        Assert.Equal("hide|rec Start", r.Everything);
        Assert.Equal([true], r.Marks);
        await r.Handled("Zakończ nagrywanie");
        Assert.Equal([true, false], r.Marks);
        r.Host.Log.Clear();
        r.Host.OnQuestion = null;
        r.Router.KeepsBarInRecording = () => true;
        await r.Handled("Rozpocznij nagrywanie");
        Assert.Empty(r.Host.Log);
    });

    [Fact] public void Declined_or_failed_starts_leave_no_mark() => Ui.Run(async () =>
    {
        var r = new Rig();
        r.Host.Answers = false;
        Assert.Equal(L10n.Tr("local_cmd.recording_declined"), await r.Handled("Rozpocznij nagrywanie"));
        Assert.Equal("", r.Everything);
        r.Host.Answers = true;
        r.Failures[RecordingCommand.Start] = new ObsException(ObsError.ServerOff);
        Assert.Equal(L10n.Tr("obs.error.server_off"), await r.Failed("Rozpocznij nagrywanie"));
        Assert.Equal([true, false], r.Marks);
        r.Failures[RecordingCommand.Start] = new ObsException(ObsError.StartUnconfirmed);
        await r.Failed("Rozpocznij nagrywanie");
        Assert.True(r.Router.IsRecording); // It may well record.
        Assert.Equal(2, r.Log.Count);
        r.Failures[RecordingCommand.Finish] = new ObsException(ObsError.NoResponse, "a", 60);
        await r.Failed("Zakończ nagrywanie");
        Assert.True(r.Router.IsRecording);
    });

    [Fact] public void A_late_yes_after_Stop_starts_nothing() => Ui.Run(async () =>
    {
        var r = new Rig();
        r.Host.Answers = null;
        var start = r.Run("Rozpocznij nagrywanie");
        Assert.Equal(L10n.Tr("local_cmd.msg.busy_confirming"), await r.Failed("Ukryj pasek"));
        Assert.Equal(L10n.Tr("local_cmd.msg.busy_confirming"), await r.Failed("zrób coś innego"));
        Assert.Equal(L10n.Tr("local_cmd.msg.help"), await r.Handled("Pokaż komendy"));
        var gate = r.Host.Gate!;
        r.Router.Cancel();
        Assert.Equal((LocalCommandOutcome.Handled, L10n.Tr("local_cmd.msg.cancelled")), ((await start).Outcome, (await start).Message));
        gate.SetResult(true);
        await Task.Delay(30);
        Assert.Equal("", r.Everything);
        r.Router.Cancel(); // Nothing to stop.
        Assert.False(r.Router.IsBusy);
    });

    [Fact] public void A_stopped_start_that_fails_late_takes_back_only_its_own_mark() => Ui.Run(async () =>
    {
        foreach (bool newer in new[] { false, true })
        {
            var r = new Rig { Hold = new() };
            r.Failures[RecordingCommand.Start] = new ObsException(ObsError.ServerOff);
            var stop = new CancellationTokenSource();
            var start = r.Run("Rozpocznij nagrywanie", stop.Token);
            Assert.True(r.Router.IsRecording);
            stop.Cancel();
            Assert.Equal(L10n.Tr("local_cmd.msg.stopped"), (await start).Message);
            if (newer) r.Router.NoteRecording(true);
            r.Hold.SetResult();
            await Task.Delay(30);
            Assert.Equal(newer, r.Router.IsRecording);
        }
    });

    [Fact] public void One_command_at_a_time() => Ui.Run(async () =>
    {
        var r = new Rig { Hold = new() };
        var first = r.Run("Otwórz T3 Code");
        Assert.True(r.Router.IsBusy);
        Assert.Equal(L10n.Tr("local_cmd.msg.busy"), await r.Failed("Zapisz na półce: ważne słowa"));
        Assert.Equal(["Zapisz na półce: ważne słowa"], r.Kept);
        Assert.Equal(L10n.Tr("local_cmd.msg.busy_free_text"), await r.Failed("znajdź przepis na żurek"));
        r.Hold.SetResult();
        Assert.Equal("T3", (await first).Message);
        Assert.Equal("t3 ", Assert.Single(r.Log));
    });

    [Fact] public void While_the_agent_works_only_harmless_commands_run() => Ui.Run(async () =>
    {
        var r = new Rig();
        r.Host.IsTaskRunning = true;
        foreach (var (text, key) in new[]
        {
            ("Otwórz ustawienia Hyperglide", "local_cmd.refusal.settings"), ("Rozpocznij nagrywanie", "local_cmd.refusal.ss_start"), ("Przełącz na Opusa", "local_cmd.refusal.model_effort"),
            ("Ustaw effort na wysoki", "local_cmd.refusal.model_effort"), ("Nowy wątek", "local_cmd.msg.busy_new_conversation"), ("Otwórz T3 Code", "local_cmd.refusal.t3"),
            ("Wpisz w T3 Code: szkic", "local_cmd.refusal.t3"), ("Wklej z półki do T3", "local_cmd.refusal.t3"), ("Wklej drugi screen", "local_cmd.refusal.paste"), ("Pokaż półkę", "local_cmd.refusal.notes"),
            ("Skopiuj ostatni wpis z półki", "local_cmd.refusal.notes"),
        }) Assert.Equal((text, L10n.Tr(key)), (text, await r.Failed(text)));
        Assert.Equal("", r.Everything);
        Assert.Equal(3, r.Kept.Count);
        foreach (var text in new[] { "Dodaj marker", "Wstrzymaj nagrywanie", "Wznów nagrywanie", "Status nagrywania", "Zakończ nagrywanie", "Zapisz na półce: myśl", "Ukryj pasek", "Zakończ rozmowę" }) await r.Handled(text);
        Assert.Equal(6, r.Log.Count);
    });

    [Fact] public void Failures_stay_local_and_give_the_words_back() => Ui.Run(async () =>
    {
        var r = new Rig { T3Failure = new T3Exception(T3Error.AppNotFound, "a", "b"), NoteFailure = new NoteException(NoteError.NoSelection) };
        Assert.Equal(L10n.Format("t3.error.not_found", "a", "b"), await r.Failed("Wpisz w T3 Code: popraw testy"));
        Assert.Equal(L10n.Tr("notes.error.no_selection"), await r.Failed("Zapisz zaznaczenie na półce"));
        Assert.Equal(["Wpisz w T3 Code: popraw testy", "Zapisz zaznaczenie na półce"], r.Kept);
        r.NoteFailure = new InvalidOperationException("szczegóły");
        Assert.Equal(LocalCommandOutcome.Failed, (await r.Run("Pokaż półkę")).Outcome);
        Assert.Equal(2, r.Kept.Count);
    });

    [Fact] public void Unclear_requests_for_the_shelf_are_answered_here() => Ui.Run(async () =>
    {
        var r = new Rig();
        Assert.Equal(L10n.Tr("notes.paste_source_help"), await r.Failed("Wklej tekst do T3"));
        Assert.Contains("Wklej", await r.Failed("Wklej drugi"));
        Assert.Equal(2, r.Kept.Count);
        Assert.Equal("", r.Everything);
    });

    [Fact] public void A_paste_is_bound_to_the_place_of_its_command() => Ui.Run(async () =>
    {
        var r = new Rig();
        var place = new CommandTargetReading(Task.FromResult<CommandTarget?>(Fields.Place));
        await r.Router.RunAsync("Wklej drugi screen", place);
        Assert.Same(place, r.BoundTo);
        await r.Handled("Wklej screen 4 do T3 Code");
        await r.Handled("Wklej z półki do T3");
        Assert.Equal([$"paste {paste(2, image, images)}", $"active {draftT3(false, 4, image, images, true)}", $"note {draftT3(false)}"], r.Log);
    });

    [Fact] public void Confirm_every_change_asks_for_changes_only() => Ui.Run(async () =>
    {
        var r = new Rig();
        r.Host.Settings.ConfirmEveryChange = true;
        foreach (var text in new[] { "Status nagrywania", "Dodaj marker", "Wstrzymaj nagrywanie", "Zakończ nagrywanie", "Otwórz T3 Code", "Zapisz na półce: x", "Rozpocznij nagrywanie" }) await r.Handled(text);
        Assert.Equal([L10n.Tr("local_change.studio.marker"), L10n.Tr("local_change.studio.pause"), L10n.Tr("local_change.studio.finish"), L10n.Tr("local_change.t3.open"), "?", L10n.Tr("local_cmd.msg.start_confirmation")], r.Host.Questions);
        r.Host.Questions.Clear();
        await r.Handled("Wpisz w T3 Code: szkic");
        Assert.Equal([L10n.Tr("local_change.t3.open"), L10n.Format("local_change.t3.draft", "szkic")], r.Host.Questions);
        r.Log.Clear();
        r.Host.Answers = false;
        Assert.Equal(L10n.Tr("local_change.cancelled"), await r.Handled("Dodaj marker"));
        Assert.Equal(L10n.Tr("local_change.cancelled"), await r.Handled("Wpisz w T3 Code: szkic"));
        Assert.Empty(r.Log);
        Assert.Equal(["Wpisz w T3 Code: szkic"], r.Kept);
    });

    [Fact] public void Typed_shelf_commands_need_their_entry_and_respect_switches() => Ui.Run(async () =>
    {
        var r = new Rig();
        var note = new ClipNote { Kind = NoteKind.Text, Caption = "x" };
        Task<LocalCommandResult> Typed(NoteCommand c, ClipNote? e, string? choice = null) => r.Router.RunShelfAsync(c, e, choice: choice);
        Assert.Equal(L10n.Tr("notes.transfer_help"), (await Typed(copyEntry(1), null)).Message);
        Assert.Equal(L10n.Tr("notes.transfer_help"), (await Typed(save(text, "x"), note)).Message);
        r.Host.Settings.DisabledCommands = [CommandFamily.Recall];
        Assert.Equal(L10n.Tr("alias.disabled.message"), (await Typed(copyEntry(1), note)).Message);
        Assert.Equal(LocalCommandOutcome.Handled, (await Typed(show, null)).Outcome);
        r.Host.Settings.DisabledCommands = [];
        r.ApproveText = "Skopiować?";
        await Typed(copyEntry(1), note, "Model wybrał wpis 1");
        Assert.Equal(["Model wybrał wpis 1\nSkopiować?"], r.Host.Questions);
        r.Host.IsTaskRunning = true;
        Assert.Equal(L10n.Tr("local_cmd.refusal.notes"), (await Typed(copyEntry(1), note)).Message);
        Assert.Equal(2, r.Log.Count);
    });

    // ---- The facade

    private static LocalCommands Facade(FakeHost host, Notebook n) => new(host, new LocalCommandServices
    {
        Secrets = new MemorySecrets(), CaptureScreen = () => Task.FromResult<byte[]?>(Notebook.Jpeg()), BarHasKeyboard = () => false, Input = n.Input, Clipboard = n.Board, T3 = n.T3, Archive = n.Archive,
        Obs = new NoObs(),
    });
    private sealed class NoObs : IObsApp
    {
        public bool IsInstalled => false;
        public bool IsRunning => false;
        public void Launch() => throw new InvalidOperationException();
        public void BringToFront() => throw new InvalidOperationException();
    }

    [Fact] public void Own_phrases_expand_once_before_anything_else() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var host = new FakeHost();
        using var c = Facade(host, n);
        var kept = new List<string>();
        c.OnKeepText = kept.Add;
        host.Settings.CommandAliases =
        [
            new() { Phrase = "mocne myślenie", TargetId = "effort" }, new() { Phrase = "poranny przegląd", TargetId = "agent", Instruction = "Podsumuj moją skrzynkę" },
            new() { Phrase = "zanotuj", TargetId = "note" },
        ];
        Assert.True(host.Settings.CommandAliases.All(a => a.Target() is not null || a.TargetId == "agent"));
        Task<LocalCommandResult> Run(string text) => c.TryRunAsync(text, (CommandTargetReading?)null, default);
        await Run("Mocne myślenie");
        Assert.Equal((LocalCommandOutcome.Handled, null), ((await Run("poranny przegląd")).Outcome, (await Run("poranny przegląd")).Message));
        Assert.Equal(["effort high", "agent Podsumuj moją skrzynkę", "agent Podsumuj moją skrzynkę"], host.Log);
        await Run("zanotuj: mocne myślenie");
        Assert.Equal("mocne myślenie", Assert.Single(await n.Archive.ListAsync()).Caption); // Dictated words are never expanded.
        Assert.Equal(LocalCommandOutcome.NotACommand, (await Run("znajdź przepis na żurek")).Outcome);
        host.Settings.DisabledCommands = [CommandFamily.Note];
        var off = await Run("Zapisz na półce: pomysł");
        Assert.Equal((LocalCommandOutcome.Failed, "Zapisz na półce: pomysł"), (off.Outcome, Assert.Single(kept)));
        Assert.Single(await n.Archive.ListAsync());
    });

    [Fact] public void A_command_refused_while_another_runs_comes_back_as_it_was_said() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var host = new FakeHost();
        using var c = Facade(host, n);
        var kept = new List<string>();
        c.OnKeepText = kept.Add;
        host.Settings.CommandAliases = [new() { Phrase = "zanotuj", TargetId = "note" }];
        var first = c.TryRunAsync("zanotuj: jeden", (CommandTargetReading?)null, default);
        var second = c.TryRunAsync("zanotuj: dwa", (CommandTargetReading?)null, default);
        Assert.Equal((LocalCommandOutcome.Handled, LocalCommandOutcome.Failed), ((await first).Outcome, (await second).Outcome));
        Assert.Equal(["zanotuj: dwa"], kept); // Not what the phrase stands for, and not the first one.
    });

    [Fact] public void A_busy_clipboard_gets_its_content_back() => Ui.Run(async () =>
    {
        var board = new FakeClipboard();
        board.SetText("moje");
        IReadOnlyList<ClipboardItem> saved = [.. board.Items];
        board.SetText("robocze");
        board.BusyFor = 3;
        Assert.True(await board.GiveBackAsync(saved, board.Sequence));
        Assert.Equal("moje", board.Text);
        uint before = board.Sequence;
        board.SetText("nowsze");
        Assert.True(await board.GiveBackAsync(saved, before));
        Assert.Equal("nowsze", board.Text); // The user copied something meanwhile.
    });

    [Fact] public void The_facade_saves_the_screen_reports_a_missing_OBS_and_previews() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var host = new FakeHost();
        host.Settings.ObsAddress = "ws://127.0.0.1:1";
        using var c = Facade(host, n);
        Assert.Equal(LocalCommandOutcome.Handled, (await c.TryRunAsync("Zapisz ekran na półce", (CommandTargetReading?)null, default)).Outcome);
        Assert.True(Assert.Single(await n.Archive.ListAsync()).HasImage);
        var marks = new List<bool>();
        c.OnRecording = marks.Add;
        Assert.Equal(L10n.Tr("obs.error.not_installed"), (await c.TryRunAsync("Rozpocznij nagrywanie", (CommandTargetReading?)null, default)).Message);
        Assert.Equal([true, false], marks);
        Assert.NotEmpty(c.Preview("Pokaż półkę"));
        Assert.Equal("", c.Preview("znajdź przepis na żurek"));
        Assert.Equal((1, "Zachowaj"), (host.Questions.Count, n.Board.Text));
    });
}
