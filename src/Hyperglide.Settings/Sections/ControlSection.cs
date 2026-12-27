using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Hyperglide.Core;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>The full stop, what Jarvis remembers, all he did, which data goes to the AI, and copies to go back to.</summary>
internal sealed class ControlSection : Section
{
    private const int Shown = 150;
    private readonly ControlOptions? control;
    private int revision;
    private string added = "", problem = "", copyProblem = "";
    private DateOnly? day;
    private string? asksToRestore;
    private bool asksToClear, asksToDelete, stepsToo = true;

    public ControlSection(SettingsContext context) : base(context)
    {
        control = Services.Control;
        if (control is null) return;
        control.Facts.Changed += Again;
        control.Log.Changed += Again;
    }
    public override void Dispose() { if (control is null) return; control.Facts.Changed -= Again; control.Log.Changed -= Again; }
    private void Again() { revision++; Refresh(); }

    public override FrameworkElement Build(Live l) => control is not { } c ? Ui.Stack() : Ui.Stack(Stop(l, c), Memory(l, c), Policy(l), Log(l, c), Copies(l, c));

    private FrameworkElement Stop(Live l, ControlOptions c) => l.Card(() => L10n.Tr("settings.control.stop"), () => L10n.Tr("settings.control.stop_footer"),
        l.Slot(() => (c.IsHalted(), Settings.HotKey(ShortcutRole.Halt), L10n.Language), i => i.Row(() => L10n.Tr(c.IsHalted() ? "settings.control.halted" : "settings.control.working"),
            i.Button(() => L10n.Tr(c.IsHalted() ? "menu.resume" : "menu.halt"), () => { c.SetHalted(!c.IsHalted()); Refresh(); }, c.IsHalted() ? Look.Accent : Look.Danger, id: "control.halt"),
            () => L10n.Format("settings.control.stop_detail", Settings.HotKey(ShortcutRole.Halt)?.DisplayName ?? L10n.Tr("settings.shortcuts.recorder.off")))));

    private FrameworkElement Memory(Live l, ControlOptions c)
    {
        void Take(LastingMemory.Outcome outcome, string text) => problem = outcome is LastingMemory.Outcome.Kept or LastingMemory.Outcome.Empty ? "" : L10n.Format("app.memory." + outcome.ToString().ToLowerInvariant(), text, LastingMemory.Longest);
        void Add() { var text = added; var outcome = c.Facts.Add(text); Take(outcome, text); if (outcome == LastingMemory.Outcome.Kept) { added = ""; c.Log.Write(LogKind.Memory, "+ " + text); } Again(); }
        return l.Card(() => L10n.Tr("settings.facts.header"), () => L10n.Tr("settings.facts.footer"),
            l.ToggleRow(() => L10n.Tr("settings.facts.toggle"), () => Settings.UseFacts, on => Settings.UseFacts = on, "facts.on", () => L10n.Tr("settings.facts.detail")),
            l.ToggleRow(() => L10n.Tr("settings.facts.learn"), () => Settings.LearnFacts, on => Settings.LearnFacts = on, "facts.learn", () => L10n.Tr("settings.facts.learn_detail"), () => Settings.UseFacts),
            l.Row(() => L10n.Tr("settings.facts.new"), Ui.Line(8, l.Field(() => added, v => added = v, "facts.new", () => L10n.Tr("settings.facts.hint"), width: 270, onEnter: Add), l.Button(() => L10n.Tr("settings.facts.add"), Add, id: "facts.add"))),
            l.Slot(() => problem, i => problem.Length == 0 ? null : Ui.RowBox(i.Message(() => problem, () => Tone.Warning))),
            l.Slot(() => (string.Join("|", c.Facts.All.Select(f => f.Id + f.At.Ticks)), L10n.Language), i =>
            {
                if (c.Facts.All.Count == 0) return i.Row(() => L10n.Tr("app.memory.empty"), new TextBlock());
                var rows = Ui.Stack();
                foreach (var fact in Enumerable.Reverse(c.Facts.All))
                {
                    var text = fact.Text;
                    void Save() { if (text == c.Facts.All.FirstOrDefault(f => f.Id == fact.Id)?.Text) return; var outcome = c.Facts.Change(fact.Id, text); Take(outcome, text); if (outcome == LastingMemory.Outcome.Kept) c.Log.Write(LogKind.Memory, "✎ " + text); Again(); }
                    var field = i.Field(() => text, v => text = v, "facts.text." + fact.Id, width: 300, onEnter: Save);
                    field.LostKeyboardFocus += (_, _) => Save();
                    System.Windows.Automation.AutomationProperties.SetName(field, fact.Text);
                    rows.Children.Add(Ui.RowBox(Ui.Line(8, field, i.IconButton(Glyphs.Delete, () => L10n.Tr("settings.learning.forget") + ": " + fact.Text, () => { if (c.Facts.Remove(fact.Id) == LastingMemory.Outcome.Kept) c.Log.Write(LogKind.Memory, "– " + fact.Text); Again(); }, id: "facts.forget." + fact.Id))));
                }
                return rows;
            }));
    }

    private FrameworkElement Policy(Live l) => l.Card(() => L10n.Tr("settings.policy.header"), () => L10n.Tr("settings.policy.footer"),
        [.. new[] { "sent", "maybe", "never", "who" }.Select(k => Ui.RowBox(Ui.Stack(l.Text(() => L10n.Tr("settings.policy." + k)), l.Detail(() => L10n.Tr($"settings.policy.{k}_detail")))))]);

    private FrameworkElement Log(Live l, ControlOptions c) => l.Card(() => L10n.Tr("settings.log.header"), () => L10n.Format("settings.log.footer", ActionLog.DaysKept),
        l.Slot(() => (revision, day, asksToClear, stepsToo, L10n.Language), i =>
        {
            var days = c.Log.Days;
            if (days.Count == 0) return i.Row(() => L10n.Tr("settings.log.empty"), new TextBlock());
            var picked = day is { } d && days.Contains(d) ? d : days[0];
            var entries = c.Log.Read(picked).Where(e => stepsToo || e.Kind != LogKind.Step).ToList();
            var rows = Ui.Stack();
            foreach (var e in entries.Take(Shown)) rows.Children.Add(Ui.Text($"{e.At.LocalDateTime:HH:mm:ss}  {L10n.Tr("settings.log.kind." + e.Kind.ToString().ToLowerInvariant())}{(e.Text.Length > 0 ? ": " + e.Text : "")}", 12.5, e.Kind is LogKind.Step ? "Ink2" : "Ink"));
            if (entries.Count > Shown) rows.Children.Add(Ui.Text(L10n.Format("app.memory.more", entries.Count - Shown), 12.5, "Ink2"));
            return Ui.Stack(
                i.Row(() => L10n.Tr("settings.log.day"), i.Combo(() => [.. days.Select(x => new Option<DateOnly>(x, x.ToString("d", L10n.Culture)))], () => picked, x => { day = x; Refresh(); }, "log.day", 170)),
                i.ToggleRow(() => L10n.Tr("settings.log.steps"), () => stepsToo, on => { stepsToo = on; Refresh(); }, "log.steps"),
                Ui.RowBox(new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows }),
                Ui.RowBox(Ui.Actions(asksToClear
                    ? [i.Button(() => L10n.Tr("settings.log.clear_sure"), () => { asksToClear = false; c.Log.Forget(); }, Look.Danger, id: "log.clear.yes"), i.Button(() => L10n.Tr("settings.mail.cancel"), () => { asksToClear = false; Refresh(); }, id: "log.clear.no")]
                    : [i.Button(() => L10n.Tr("settings.log.clear"), () => { asksToClear = true; Refresh(); }, id: "log.clear")])));
        }));

    private FrameworkElement Copies(Live l, ControlOptions c) => l.Card(() => L10n.Tr("settings.copies.header"), () => L10n.Format("settings.copies.footer", DataCopies.Most),
        l.Slot(() => (revision, asksToRestore, asksToDelete, copyProblem, L10n.Language), i =>
        {
            var all = c.Copies.All;
            var rows = Ui.Stack(all.Count == 0 ? i.Row(() => L10n.Tr("settings.copies.empty"), new TextBlock()) : null);
            foreach (var copy in all)
                rows.Children.Add(i.Row(() => copy.At.LocalDateTime.ToString("g", L10n.Culture), asksToRestore == copy.Name
                    ? Ui.Line(8, i.Button(() => L10n.Tr("settings.copies.restore_sure"), () => Restore(c, copy), Look.Danger, id: "copies.yes"), i.Button(() => L10n.Tr("settings.mail.cancel"), () => { asksToRestore = null; Refresh(); }, id: "copies.no"))
                    : i.Button(() => L10n.Tr("settings.copies.restore"), () => { asksToRestore = copy.Name; Refresh(); }, id: "copies.restore." + copy.Name),
                    () => L10n.Tr("settings.copies." + copy.Reason.ToString().ToLowerInvariant()) + (copy.Version.Length > 0 ? " · " + ShortVersion(copy.Version) : "")));
            if (copyProblem.Length > 0) rows.Children.Add(Ui.RowBox(i.Message(() => copyProblem, () => Tone.Danger)));
            rows.Children.Add(Ui.RowBox(Ui.Actions(asksToDelete
                ? [i.Button(() => L10n.Tr("settings.copies.delete_sure"), () => { asksToDelete = false; c.Copies.DeleteAll(); Again(); }, Look.Danger, id: "copies.delete.yes"), i.Button(() => L10n.Tr("settings.mail.cancel"), () => { asksToDelete = false; Refresh(); }, id: "copies.delete.no")]
                : [i.Button(() => L10n.Tr("settings.copies.make"), () => Make(c), id: "copies.make"), all.Count == 0 ? null : i.Button(() => L10n.Tr("settings.copies.delete"), () => { asksToDelete = true; Refresh(); }, id: "copies.delete")])));
            return rows;
        }));
    private static string ShortVersion(string version) => version.IndexOf('+') is > 0 and var plus ? version[..Math.Min(version.Length, plus + 8)] : version;
    private void Make(ControlOptions c)
    {
        Settings.Flush();
        bool made = c.Copies.Make(CopyReason.Asked);
        copyProblem = made ? "" : L10n.Tr("settings.copies.failed");
        if (made) c.Log.Write(LogKind.Copy, "");
        Again();
    }
    private void Restore(ControlOptions c, DataCopies.Copy copy)
    {
        asksToRestore = null;
        c.Log.Write(LogKind.Copy, "← " + copy.Name);
        // Asked for but not restarted: it happens at the next start.
        copyProblem = !c.Copies.AskToRestore(copy) ? L10n.Tr("settings.copies.failed") : c.Restart() ? "" : L10n.Tr("settings.copies.restart");
        Again();
    }
}
