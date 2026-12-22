using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Hyperglide.Commands;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>The user's own phrases and every built-in command: a click copies a phrase, a switch turns its command off.</summary>
internal sealed class CommandsSection : Section
{
    private readonly CommandClipboard clipboard = new(t => Ui.TryCopy(t));
    private string sample = "";

    public CommandsSection(SettingsContext context) : base(context) => clipboard.Changed += OnCopied;
    public override void Dispose() => clipboard.Changed -= OnCopied;
    private void OnCopied() { if (clipboard.Toast is { } t) Context.Announce(t); Refresh(); }
    public override string? Toast => clipboard.Toast;

    private static string Phrases(IEnumerable<CommandAlias> all) => string.Join(", ", all.Select(a => a.DisplayPhrase()));
    private IReadOnlyList<string> Efforts => Settings.EffortOptions(Settings.Model);

    public override FrameworkElement Build(Live l)
    {
        var s = Settings;
        var all = Ui.Stack(Mine(l), l.Card(null, null, l.ToggleRow(() => L10n.Tr("settings.commands.interpret.toggle"), () => s.ModelInterpretsCommands, v => s.ModelInterpretsCommands = v, "commands.interpret", () => L10n.Tr("settings.commands.interpret.detail"))));
        foreach (var g in CommandCatalog.Groups) all.Children.Add(Group(l, g));
        all.Children.Add(l.Slot(() => s.HasChangedBuiltins(), i => !s.HasChangedBuiltins() ? null
            : i.Button(() => L10n.Tr("settings.commands.restore_all"), RestoreAll, id: "commands.restore", help: L10n.Tr("settings.commands.restore_all.help")).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new(4, 0, 0, 14); })));
        all.Children.Add(l.Detail(() => L10n.Tr("settings.commands.footer"), "Ink3").With(t => t.Margin = new(4, 0, 4, 0)));
        return all;
    }

    private FrameworkElement Mine(Live l)
    {
        var s = Settings;
        var add = l.Button(() => L10n.Tr("settings.commands.add"), () => EditAlias(new()), Look.Accent, id: "commands.add");
        var head = new FitRow { Margin = Ui.RowMargin, Children = { Ui.Stack(l.Text(() => L10n.Tr("settings.commands.my_commands"), 14, "Ink", FontWeights.SemiBold).With(t => AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2)),
            l.Detail(() => L10n.Tr("settings.commands.my_commands.detail")).With(t => t.Margin = new(0, 2, 0, 0))), add } };
        var rows = l.Slot(() => string.Join("\n", s.AdditionalAliases()), i =>
        {
            var list = new RowStack();
            foreach (var a in s.AdditionalAliases())
            {
                var words = Ui.Stack(Ui.Text(a.DisplayPhrase(), 13, "Ink", FontWeights.Medium), Ui.Text(a.Title(), 12, "Ink2").With(t => { t.MaxHeight = 34; t.TextTrimming = TextTrimming.CharacterEllipsis; }));
                list.Children.Add(new FitRow { Margin = Ui.RowMargin, Children = { words, Ui.Line(4,
                    i.IconButton(Glyphs.Edit, () => L10n.Format("settings.commands.edit.a11y", a.Phrase), () => EditAlias(a), id: "alias.edit." + a.Id, help: () => L10n.Tr("settings.commands.edit.help")),
                    i.IconButton(Glyphs.Delete, () => L10n.Format("settings.commands.delete.a11y", a.Phrase), () => Delete(a), id: "alias.delete." + a.Id, help: () => L10n.Tr("settings.commands.delete.help"))) } });
            }
            return list.Children.Count == 0 ? null : list;
        });
        var field = l.Field(() => sample, v => { sample = v; Refresh(); }, "commands.test", () => L10n.Tr("settings.commands.test_placeholder"));
        l.Do(() => AutomationProperties.SetName(field, L10n.Tr("settings.commands.test_placeholder")));
        var preview = l.Detail(() => sample.Length == 0 ? L10n.Tr("settings.commands.test_hint") : s.CommandPreview(sample, Efforts)); preview.Margin = new(0, 7, 0, 0);
        AutomationProperties.SetLiveSetting(preview, AutomationLiveSetting.Polite);
        return l.Card(null, null, head, rows, Ui.RowBox(Ui.Stack(field, preview)));
    }

    // ---- Built-in commands

    private FrameworkElement Group(Live l, CommandGroup g)
    {
        var rows = new RowStack();
        foreach (var v in g.Variants) rows.Children.Add(Variants(l, v));
        var title = l.Text(() => g.Title, 12.5, "Ink2", FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        var head = Ui.Line(8, Ui.Icon(g.Glyph, 13), title); head.Margin = new(4, 0, 4, 8);
        return new StackPanel { Margin = new(0, 0, 0, 22), Children = { head, new Border { Background = Ui.Brush("Card"), BorderBrush = Ui.Brush("Hairline"), BorderThickness = new(1), CornerRadius = new(12), Child = rows } } };
    }
    private FrameworkElement Variants(Live l, CommandVariants v)
    {
        bool Off() => Settings.DisabledCommands.Contains(v.Family);
        bool heading = v.Entries.Count > 1;
        var all = new StackPanel { Margin = new(5) };
        FrameworkElement Conflict() => l.Message(() => Off() && Settings.Conflicts(v.Family) is { Count: > 0 } c ? L10n.Format("settings.commands.conflict", Phrases(c)) : null, () => Tone.Warning).With(m => m.Margin = new(11, 0, 11, 6));
        if (heading)
        {
            var name = l.Text(() => v.Title, 12.5, "Ink", FontWeights.SemiBold); l.Do(() => name.Foreground = Ui.Brush(Off() ? "Ink3" : "Ink2"));
            all.Children.Add(new FitRow { Margin = new(11, 6, 11, 2), Children = { Ui.Line(8, name, OffBadge(l, Off)), Switch(l, v, Off) } });
            all.Children.Add(Conflict());
        }
        foreach (var e in v.Entries)
        {
            var tail = Ui.Line(8, Controls(l, e, Off), heading ? new Border { Width = 38 } : Switch(l, v, Off)); tail.Margin = new(4, 0, 11, 0);
            DockPanel.SetDock(tail, Dock.Right);
            all.Children.Add(new DockPanel { Children = { tail, Phrase(l, e, Off, !heading) } });
        }
        if (!heading) all.Children.Add(Conflict());
        return all;
    }
    private static FrameworkElement OffBadge(Live l, Func<bool> off) => l.Slot(() => (off(), L10n.Language), _ => off() ? Ui.Pill(L10n.Tr("settings.commands.off_badge"), Tone.Neutral) : null);

    private FrameworkElement Switch(Live l, CommandVariants v, Func<bool> off)
    {
        if (!v.Family.CanBeDisabled())
        {
            var box = new Border { Width = 38, Background = System.Windows.Media.Brushes.Transparent, Child = Ui.Icon(Glyphs.Lock, 13, "Ink3").With(i => i.HorizontalAlignment = HorizontalAlignment.Right), Padding = new(0, 0, 11, 0) };
            l.Do(() => box.ToolTip = L10n.Tr("settings.commands.always_on.help"));
            return box;
        }
        var t = l.Toggle(() => !off(), on => SetCommand(v.Family, on), "command.on." + v.Family);
        l.Do(() => { AutomationProperties.SetName(t, L10n.Format("settings.commands.switch.a11y", v.Title)); t.ToolTip = L10n.Tr(off() ? "settings.commands.turn_on.help" : "settings.commands.turn_off.help"); });
        t.Margin = new(6, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center;
        return t;
    }

    private FrameworkElement Controls(Live l, CommandEntry e, Func<bool> off) => l.Slot(() => Settings.BuiltinReplacement(e.Id) is not null, i =>
    {
        bool replaced = Settings.BuiltinReplacement(e.Id) is not null;
        // What stops something keeps its phrase; the lock says why.
        Button? edit = e.Family?.CanBeDisabled() == false ? null
            : i.IconButton(Glyphs.Edit, () => L10n.Format("settings.commands.edit_builtin.a11y", e.Phrase), () => EditBuiltin(e), () => !off(), "command.edit." + e.Id, () => L10n.Tr("settings.commands.edit_builtin.help"));
        if (replaced && edit is not null) edit.Foreground = Ui.Brush("Accent");
        return Ui.Line(2,
            replaced ? i.IconButton(Glyphs.Undo, () => L10n.Format("settings.commands.restore_builtin.a11y", e.Phrase), () => Settings.RestoreBuiltinCommand(e.Id), id: "command.undo." + e.Id, help: () => L10n.Tr("settings.commands.restore_builtin.help")) : null,
            edit,
            i.IconButton(Glyphs.Add, () => L10n.Format("settings.commands.add_custom_a11y", e.Phrase), () => EditAlias(new() { TargetId = e.Id }), id: "command.add." + e.Id, help: () => L10n.Tr("settings.commands.add_custom_help")));
    });

    /// <summary>The phrase as a button: a click copies it and never runs it.</summary>
    private FrameworkElement Phrase(Live l, CommandEntry e, Func<bool> off, bool badge)
    {
        CommandAlias? Own() => Settings.BuiltinReplacement(e.Id);
        var phrase = l.Text(() => Own()?.DisplayPhrase() ?? e.Phrase, 13, "Ink", FontWeights.Medium); phrase.Margin = new(0, 0, 8, 0);
        l.Do(() => phrase.Foreground = Ui.Brush(off() ? "Ink3" : "Ink"));
        var line = new WrapPanel { Children = { phrase, l.Slot(() => (badge && off(), Own() is not null, L10n.Language), _ => Ui.Line(6, badge && off() ? Ui.Pill(L10n.Tr("settings.commands.off_badge"), Tone.Neutral) : null,
            Own() is not null ? Ui.Pill(L10n.Tr("settings.commands.custom_badge"), Tone.Accent) : null, e.NeedsConfirmation ? Ui.Pill(L10n.Tr("settings.commands.confirmation_badge"), Tone.Neutral) : null)) } };
        var copied = l.Slot(() => clipboard.LastCopiedId == e.Id, _ => clipboard.LastCopiedId == e.Id ? Ui.Icon(Glyphs.Check, 13, "Positive") : null); copied.Margin = new(8, 0, 0, 0); copied.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(copied, Dock.Right);
        var b = new Button { Style = Ui.Style("ButtonPlain"), Tag = Ui.Brush("RowHover"), Background = System.Windows.Media.Brushes.Transparent, BorderThickness = default, Padding = new(11, 7, 11, 7),
            Content = new DockPanel { Children = { copied, Ui.Stack(line, l.Detail(() => e.Detail).With(t => t.Margin = new(0, 1, 0, 0)),
                l.Slot(() => (Own() is not null, L10n.Language), _ => Own() is null ? null : Ui.Text(L10n.Format("settings.commands.default_phrase_caption", e.Phrase), 11.5, "Ink3"))) } } };
        AutomationProperties.SetAutomationId(b, "command." + e.Id);
        l.Do(() =>
        {
            var own = Own();
            var copy = (own?.CopyText() ?? e.CopyText).Trim();
            AutomationProperties.SetName(b, own is null ? e.Phrase : $"{own.DisplayPhrase()}, {L10n.Tr("settings.commands.custom_badge")}, {L10n.Format("settings.commands.default_phrase_caption", e.Phrase)}");
            AutomationProperties.SetHelpText(b, own is null ? L10n.Format("settings.commands.copy_a11y_hint", e.Detail) : L10n.Format("settings.commands.custom_copy_a11y_hint", e.Phrase, e.Detail));
            b.ToolTip = L10n.Format("settings.commands.copy_help", copy);
        });
        b.Click += (_, _) => clipboard.Copy(e, Own()?.DisplayPhrase(), Own()?.CopyText());
        return b;
    }

    // ---- Changes

    private async void SetCommand(CommandFamily family, bool on)
    {
        if (!on) { Settings.DisableCommand(family); return; }
        if (Settings.EnableCommand(family)) return;
        // The switch stays off when the command's phrase now belongs to the user: they choose which of them to keep.
        var taken = Settings.Conflicts(family);
        Refresh();
        if (await Context.Ask(L10n.Tr("settings.commands.conflict_alert.title"), L10n.Format("settings.commands.conflict_alert.message", Phrases(taken)), L10n.Tr("settings.commands.conflict_alert.enable"), true))
            Settings.EnableCommand(family, taken);
        Refresh();
    }
    private async void RestoreAll()
    {
        var taken = Settings.ConflictsRestoringDefaults();
        if (await Context.Ask(L10n.Tr("settings.commands.restore_all_alert.title"), taken.Count == 0 ? L10n.Tr("settings.commands.restore_all_alert.message") : L10n.Format("settings.commands.restore_all_alert.message_conflicts", Phrases(taken)),
            L10n.Tr("settings.commands.restore_all_alert.restore"), true)) Settings.RestoreDefaultCommands(taken);
        Refresh();
    }
    private async void Delete(CommandAlias a)
    {
        if (await Context.Ask(L10n.Tr("settings.commands.delete_alert.title"), a.Phrase, L10n.Tr("settings.commands.delete_alert.delete"), true)) Settings.RemoveAlias(a.Id);
        Refresh();
    }

    // ---- Editors

    private void Editor(string title, Func<Live, Action, UIElement?[]> body, Func<bool> canSave, Func<bool> save, Func<Live, Action, Button?>? extra = null)
    {
        var l = new Live();
        Action close = null!;
        void Close() { close(); L10n.Changed -= l.Refresh; Refresh(); }
        void Save() { if (canSave() && save()) Close(); }
        var head = l.Text(() => L10n.Tr(title), 16, "Ink", FontWeights.SemiBold); head.Margin = new(0, 0, 0, 14);
        var ok = l.Button(() => L10n.Tr("settings.alias.save"), Save, Look.Accent, canSave, "editor.save"); ok.IsDefault = true;
        var buttons = new DockPanel { Margin = new(0, 18, 0, 0), LastChildFill = false };
        if (extra?.Invoke(l, Close) is { } e) { DockPanel.SetDock(e, Dock.Left); buttons.Children.Add(e); }
        var right = Ui.Line(8, l.Button(() => L10n.Tr("settings.alias.cancel"), Close, id: "editor.cancel"), ok); DockPanel.SetDock(right, Dock.Right); buttons.Children.Add(right);
        L10n.Changed += l.Refresh;
        close = Context.ShowCard(Ui.Stack([head, .. body(l, l.Refresh), buttons]), L10n.Tr(title), Close, 440);
    }

    private void EditAlias(CommandAlias start)
    {
        var a = start;
        bool exists = Settings.CommandAliases.Any(x => x.Id == a.Id);
        IReadOnlyList<Option<string>> Targets() => [new(CommandAlias.Agent, L10n.Tr("settings.alias.custom_assistant")), .. CommandCatalog.Targets.Select(e => new Option<string>(e.Id, e.Phrase))];
        Editor(exists ? "settings.alias.edit_title" : "settings.alias.new_title", (l, update) =>
        {
            var phrase = l.Field(() => a.Phrase, v => { a = a with { Phrase = v }; update(); }, "alias.phrase", () => L10n.Tr("settings.alias.phrase_placeholder"));
            l.Do(() => AutomationProperties.SetName(phrase, L10n.Tr("settings.alias.phrase_placeholder")));
            var label = l.Detail(() => L10n.Tr("settings.alias.action_picker")); label.Margin = new(0, 14, 0, 5);
            var picker = l.Combo(Targets, () => a.TargetId, v => { a = a with { TargetId = v }; update(); }, "alias.target", 390); picker.HorizontalAlignment = HorizontalAlignment.Stretch;
            l.Do(() => AutomationProperties.SetName(picker, L10n.Tr("settings.alias.action_picker")));
            var about = l.Slot(() => a.TargetId, i =>
            {
                if (a.TargetId == CommandAlias.Agent)
                {
                    var text = i.Field(() => a.Instruction, v => { a = a with { Instruction = v }; update(); }, "alias.instruction", () => L10n.Tr("settings.alias.instruction_placeholder"));
                    text.AcceptsReturn = true; text.TextWrapping = TextWrapping.Wrap; text.MinHeight = 72; text.MaxHeight = 150; text.VerticalContentAlignment = VerticalAlignment.Top; text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                    i.Do(() => AutomationProperties.SetName(text, L10n.Tr("settings.alias.instruction_placeholder")));
                    return Ui.Stack(text, i.Detail(() => L10n.Tr("settings.alias.instruction_note")).With(t => t.Margin = new(0, 8, 0, 0)));
                }
                if (a.Target() is not { } target) return null;
                bool isOff = target.Family is { } f && Settings.DisabledCommands.Contains(f);
                return Ui.Stack(i.Text(() => target.Detail), target.NeedsConfirmation || a.AcceptsText() || !isOff
                    ? i.Detail(() => L10n.Tr(target.NeedsConfirmation ? "settings.alias.confirm_note" : a.AcceptsText() ? "settings.alias.tail_note" : "settings.alias.whole_note")).With(t => t.Margin = new(0, 6, 0, 0)) : null,
                    isOff ? i.Detail(() => L10n.Tr("settings.alias.target_off_note")).With(t => t.Margin = new(0, 6, 0, 0)) : null);
            });
            about.Margin = new(0, 12, 0, 0);
            return [phrase, label, picker, about, l.Message(() => a.Phrase.Length > 0 ? Settings.ProblemFor(a) : null, () => Tone.Warning).With(m => m.Margin = new(0, 10, 0, 0))];
        }, () => Settings.ProblemFor(a) is null, () => { Settings.SaveAlias(a); return true; });
    }

    private void EditBuiltin(CommandEntry e)
    {
        var existing = Settings.BuiltinReplacement(e.Id);
        var a = new CommandAlias { Id = existing?.Id ?? Guid.NewGuid(), Phrase = existing?.Phrase ?? "", TargetId = e.Id, ReplacesBuiltin = true };
        Editor("settings.commands.builtin_editor.title", (l, update) =>
        {
            var about = new Border { Background = Ui.Brush("Well"), BorderBrush = Ui.Brush("Hairline"), BorderThickness = new(1), CornerRadius = new(8), Padding = new(12, 9, 12, 10), Margin = new(0, 0, 0, 12),
                Child = Ui.Stack(Ui.Text(e.Detail, 13, "Ink", FontWeights.Medium), l.Detail(() => L10n.Format("settings.commands.builtin_editor.default_phrase", e.Phrase)).With(t => t.Margin = new(0, 3, 0, 0))) };
            var phrase = l.Field(() => a.Phrase, v => { a = a with { Phrase = v }; update(); }, "builtin.phrase", () => L10n.Tr("settings.alias.phrase_placeholder"));
            l.Do(() => AutomationProperties.SetName(phrase, L10n.Tr("settings.commands.builtin_editor.phrase_a11y")));
            string? Preview() => Settings.BuiltinReplacementPreview(a, Efforts);
            var said = l.Message(() => Preview() ?? (a.Phrase.Trim().Length > 0 ? Settings.ProblemFor(a) : null), () => Preview() is null ? Tone.Warning : Tone.Positive); said.Margin = new(0, 9, 0, 0);
            return [about, phrase, said, l.Detail(() => L10n.Format("settings.commands.builtin_editor.scope_note", e.Phrase)).With(t => t.Margin = new(0, 12, 0, 0)),
                e.NeedsConfirmation || e.AcceptsText ? l.Detail(() => L10n.Tr(e.NeedsConfirmation ? "settings.alias.confirm_note" : "settings.alias.tail_note")).With(t => t.Margin = new(0, 6, 0, 0)) : null];
        }, () => Settings.ProblemFor(a) is null, () => Settings.SetBuiltinPhrase(a.Phrase, e.Id),
        (l, close) => existing is null ? null : l.Button(() => L10n.Tr("settings.commands.restore_builtin.action"), () => { Settings.RestoreBuiltinCommand(e.Id); close(); }, id: "builtin.restore", name: () => L10n.Format("settings.commands.restore_builtin.a11y", e.Phrase)));
    }
}
