using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>The parts of the assistant, each described by itself (FeatureCard).</summary>
internal sealed class AssistantSection : Section
{
    private readonly IFeatureCards? features;
    private readonly Dictionary<string, string> drafts = [];
    public AssistantSection(SettingsContext context) : base(context) { features = Services.Features; if (features is not null) features.Changed += Refresh; }
    public override void Dispose() { if (features is not null) features.Changed -= Refresh; }

    public override FrameworkElement Build(Live l)
    {
        if (features is null) return Ui.Stack();
        IReadOnlyList<FeatureCard> cards = [];
        return l.Slot(() => { cards = features.Cards; return L10n.Language + string.Join('\u0001', cards.Select(Signature)); }, i => Ui.Stack([.. cards.Select(c => Card(i, c))]));
    }

    /// <summary>Everything that is drawn once.</summary>
    private static string Signature(FeatureCard c) => string.Join('\u0002', [c.Id, c.Title, c.Detail, .. c.Rows.SelectMany(r => new[] { r.GetType().Name, r.Id, r.Title, r.Detail }.Concat(r switch
    {
        FeatureRow.Info n => [n.Warns.ToString()], FeatureRow.Choice o => o.Options, FeatureRow.Entry e => e.Buttons.SelectMany(b => new[] { b.Id, b.Title, b.IsDanger.ToString() }), _ => Array.Empty<string>(),
    }))]);

    private UIElement Card(Live l, FeatureCard c) => l.Card(() => c.Title, () => c.Detail, [.. c.Rows.Select(r => Row(l, c.Id + "." + r.Id, r))]);

    private UIElement Row(Live l, string id, FeatureRow row)
    {
        Func<string>? detail = row.Detail is { } d ? () => d : null;
        string Title() => row.Title;
        switch (row)
        {
            case FeatureRow.Toggle t: return l.ToggleRow(Title, t.Get, on => { t.Set(on); Refresh(); }, id, detail);
            case FeatureRow.Choice o: return l.Row(Title, l.Combo(() => [.. o.Options.Select((text, i) => new Option<int>(i, text))], o.Get, i => { o.Set(i); Refresh(); }, id), detail);
            case FeatureRow.Entry e: return l.Row(Title, Ui.Line(8, [.. e.Buttons.Select(b => (UIElement)l.Button(() => b.Title, () => { b.Press(); Refresh(); }, b.IsDanger ? Look.Danger : Look.Normal, id: id + "." + b.Id, name: () => b.Title + ": " + row.Title))]), detail);
            case FeatureRow.Edit x:
                var box = l.Field(() => drafts.GetValueOrDefault(id) ?? x.Get(), text => { if (text == x.Get()) drafts.Remove(id); else drafts[id] = text; Refresh(); }, id);
                AutomationProperties.SetName(box, row.Title);
                if (x.Lines) { box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.MinHeight = 96; box.MaxHeight = 260; box.VerticalContentAlignment = VerticalAlignment.Top; box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
                var save = l.Button(() => L10n.Tr("settings.assistant.save"), () => { if (drafts.Remove(id, out var text)) x.Save(text); Refresh(); }, Look.Accent, () => drafts.ContainsKey(id), id + ".save");
                save.HorizontalAlignment = HorizontalAlignment.Left; save.Margin = new(0, 8, 0, 0);
                return Ui.RowBox(Ui.Stack(l.Text(Title), detail is null ? null : l.Detail(detail), box.With(b => b.Margin = new(0, 8, 0, 0)), save));
            default: return l.Row(Title, l.Text(() => "", 1), detail).With(e => { if (row is FeatureRow.Info { Warns: true }) e.SetValue(AutomationProperties.ItemStatusProperty, "warning"); });
        }
    }
}
