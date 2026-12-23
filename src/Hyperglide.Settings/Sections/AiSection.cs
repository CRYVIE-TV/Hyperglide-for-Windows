using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Hyperglide.Backends;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>The hub (active connection, others, catalog, instructions) or the provider being edited.</summary>
internal sealed class AiSection : Section
{
    private readonly ProviderCenter center;
    private string? problem;

    public AiSection(SettingsContext context, ProviderCenter center) : base(context)
    {
        this.center = center;
        Services.Models.ModelActivated += OnActivated;
        if (Settings.UsesClaudeCode() && !center.ClaudeStatus.IsChecking && center.ClaudeStatus.Current is null) center.ClaudeStatus.Recheck();
    }
    public override void Dispose() => Services.Models.ModelActivated -= OnActivated;
    private void OnActivated() { problem = null; Refresh(); }

    public override FrameworkElement Build(Live l) => (FrameworkElement)l.Slot(() => center.InspectedId, i => center.InspectedEntry is { } e ? new ProviderDetail(Context, center, e).Build(i) : Hub(i));

    private FrameworkElement Hub(Live l)
    {
        var models = Services.Models;
        return Ui.Stack(
            l.Slot(() => Settings.IsAIActivated ? "on:" + Settings.ProviderId() : "off", i => Settings.IsAIActivated ? Active(i) : Choose(i)),
            l.Slot(() => string.Join(",", center.OtherConnections.Select(e => e.Id)), i =>
            {
                if (center.OtherConnections.Count == 0) return null;
                var rows = Ui.Stack([Header(i, "provider.center.other_connections"), .. center.OtherConnections.Select(e => ProviderRow.Create(i, center, e, () => center.Inspect(e.Id), (HideTitle(e), () => Hide(e))))]);
                rows.Margin = new(0, 0, 0, 16);
                return rows;
            }),
            Catalog(l),
            l.Slot(() => Settings.IsAIActivated, i => Settings.IsAIActivated ? Fallback(i) : null),
            Instructions(l));
        ProviderRow.Second HideTitle(ProviderCatalogEntry e) => new(() => L10n.Tr("provider.center.action.hide"), () => L10n.Format("provider.center.action.hide.a11y", e.LocalizedTitle), () => L10n.Tr("provider.center.action.hide.hint"));
        void Hide(ProviderCatalogEntry e) => Context.Announce(L10n.Format(center.Hide(e.Id) ? "provider.center.a11y.hidden" : "provider.center.a11y.hide_failed", e.LocalizedTitle));
    }
    internal static TextBlock Header(Live l, string key)
    {
        var h = l.Text(() => L10n.Tr(key), 12.5, "Ink2", FontWeights.SemiBold); h.Margin = new(4, 0, 4, 8);
        AutomationProperties.SetHeadingLevel(h, AutomationHeadingLevel.Level2);
        return h;
    }

    private FrameworkElement Active(Live l)
    {
        var entry = center.ActiveEntry!;
        var s = Settings;
        return Ui.Stack(Header(l, "provider.center.active_connection"),
            ProviderRow.Create(l, center, entry, () => center.Inspect(entry.Id), selected: true),
            l.Card(null, () => s.PrivacyNote(s.ApiPreset()),
                l.Row(() => L10n.Tr("settings.ai.model"), ModelPicker(l)),
                EffortRow.Create(l, () => s, "ai.effort"),
                SelectionStatus.Create(l, () => Services.Models.CheckingModelId is not null, () => problem, Services.Models.CancelSelection, null, null)).With(c => c.Margin = new(0, 2, 0, 22)));
    }
    /// <summary>The active provider's own models. Another one is checked like a choice made in the bar.</summary>
    private FrameworkElement ModelPicker(Live l)
    {
        IReadOnlyList<Option<string>> Options()
        {
            var p = Settings.ApiPreset();
            var all = p is null ? ModelChoice.Claude.ToList() : ModelChoice.Choices(p, 12).ToList();
            if (all.All(c => c.Id != Settings.Model)) all.Add(ModelChoice.Named(Settings.Model));
            return [.. all.Select(c => new Option<string>(c.Id, c.MenuTitle))];
        }
        return l.Combo(Options, () => Services.Models.CheckingModelId ?? Settings.Model, Choose, "ai.model", 290, () => Services.Models.CheckingModelId is null);
    }
    private async void Choose(string id)
    {
        problem = null;
        problem = await center.SelectAsync(id);
        if (problem is not null) Context.Announce(problem);
        Refresh();
    }

    private bool CanUseSaved()
    {
        var p = Settings.ApiPreset();
        if (p is null) return center.ClaudeStatus.IsReadyFor(Settings.ClaudePath);
        return Services.Models.SetupProblem(Settings.Model) is null && (p.Backend == ModelBackend.Codex ? Services.Models.Access.CodexStatus().IsChatGpt() : !ProviderDraft.NeedsCurrentList(p));
    }
    private FrameworkElement Choose(Live l)
    {
        bool Checking() => Services.Models.CheckingModelId is not null;
        var use = l.Slot(() => (CanUseSaved() && !Checking(), L10n.Language), i => CanUseSaved() && !Checking() ? Ui.Actions(i.Button(() => L10n.Tr("onboarding.ai.use_model"), () => Choose(Settings.Model), Look.Accent, id: "ai.use")) : null);
        return l.Card(null, null,
            l.Banner(() => Glyphs.AI, () => Tone.Accent, () => L10n.Tr(Settings.IsAISkipped() ? "onboarding.step1.skipped_title" : "onboarding.step1.unselected_title"), () => L10n.Tr("app.hint.choose_ai"), use),
            SelectionStatus.Create(l, Checking, () => problem, Services.Models.CancelSelection,
                () => L10n.Format("settings.ai.action.open_provider", ProviderCatalog.Entry(Settings.ProviderId())?.LocalizedTitle ?? ""), () => { problem = null; center.Inspect(Settings.ProviderId()); }));
    }

    private FrameworkElement Catalog(Live l)
    {
        var words = Ui.Stack(l.Text(() => L10n.Tr("provider.center.add_provider"), 13.5, "Ink", FontWeights.Medium), l.Detail(() => L10n.Tr("provider.center.add_provider.subtitle")).With(d => d.Margin = new(0, 2, 0, 0)));
        var arrow = l.Slot(() => center.IsCatalogExpanded, _ => Ui.Icon(center.IsCatalogExpanded ? Glyphs.Down : Glyphs.Right, 11, "Ink2"));
        DockPanel.SetDock(arrow, Dock.Right); arrow.VerticalAlignment = VerticalAlignment.Center; arrow.Margin = new(12, 0, 0, 0);
        var plus = Ui.IconBadge(Glyphs.Add, Tone.Accent, 28); plus.Margin = new(0, 0, 12, 0); DockPanel.SetDock(plus, Dock.Left);
        var toggle = new ExpandButton { Style = Ui.Style("ButtonPlain"), Background = Ui.Brush("Card"), BorderBrush = Ui.Brush("Hairline"), BorderThickness = new(1), Tag = Ui.Brush("CardHover"), Padding = new(14, 11, 16, 11), Content = new DockPanel { Children = { plus, arrow, words } }, Margin = new(0, 0, 0, 14) };
        AutomationProperties.SetAutomationId(toggle, "ai.catalog");
        l.Do(() => { AutomationProperties.SetName(toggle, L10n.Tr("provider.center.add_provider")); AutomationProperties.SetHelpText(toggle, L10n.Tr("provider.center.add_provider.subtitle")); toggle.IsExpanded = center.IsCatalogExpanded; });
        toggle.Click += (_, _) => { center.IsCatalogExpanded = !center.IsCatalogExpanded; Refresh(); };
        return Ui.Stack(toggle, l.Slot(() => center.IsCatalogExpanded, i => center.IsCatalogExpanded ? CatalogList.Create(i, center, center.Inspect, Context.Announce) : null));
    }

    private FrameworkElement Fallback(Live l)
    {
        var s = Settings;
        string Note() => !s.SwitchOnLimit ? "" : s.ReturnToModel.Length == 0 ? L10n.Tr("settings.fallback.detail")
            : L10n.Format("settings.fallback.standing_in", DateTimeOffset.TryParse(s.ReturnAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at.LocalDateTime.ToString("g", L10n.Culture) : "");
        return l.Card(() => L10n.Tr("settings.fallback.title"), () => L10n.Tr("settings.fallback.footer"),
            l.ToggleRow(() => L10n.Tr("settings.fallback.toggle"), () => s.SwitchOnLimit, on => { s.SwitchOnLimit = on; Refresh(); }, "ai.fallback", Note),
            l.Row(() => L10n.Tr("settings.fallback.provider"), l.Combo<string>(() => [.. LimitFallback.Choices(s).Select(p => new Option<string>(p.Id, p.LocalizedTitle))], () => s.FallbackProvider, id => s.FallbackProvider = id,
                "ai.fallback.provider", 250, () => s.SwitchOnLimit && s.ReturnToModel.Length == 0))).With(c => c.Margin = new(0, 8, 0, 14));
    }

    private FrameworkElement Instructions(Live l)
    {
        var s = Settings;
        var box = l.Field(() => s.CustomInstructions, v => s.CustomInstructions = v, "ai.instructions", () => L10n.Tr("settings.ai.custom_instructions.placeholder"));
        box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.MinHeight = 96; box.MaxHeight = 220; box.VerticalContentAlignment = VerticalAlignment.Top; box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; box.Margin = new(12);
        l.Do(() => AutomationProperties.SetName(box, L10n.Tr("settings.ai.custom_instructions")));
        return l.Card(() => L10n.Tr("settings.ai.custom_instructions"), () => L10n.Tr("settings.ai.custom_instructions.footer"), box).With(c => c.Margin = new(0, 8, 0, 22));
    }

    private sealed class ExpandButton : Button
    {
        public bool IsExpanded { get; set; }
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);
        private sealed class Peer(ExpandButton owner) : System.Windows.Automation.Peers.ButtonAutomationPeer(owner), System.Windows.Automation.Provider.IExpandCollapseProvider
        {
            public override object? GetPattern(System.Windows.Automation.Peers.PatternInterface p) => p == System.Windows.Automation.Peers.PatternInterface.ExpandCollapse ? this : base.GetPattern(p);
            public ExpandCollapseState ExpandCollapseState => owner.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
            public void Expand() { if (!owner.IsExpanded) owner.OnClick(); }
            public void Collapse() { if (owner.IsExpanded) owner.OnClick(); }
        }
    }
}

internal static class EffortRow
{
    public static FrameworkElement Create(Live l, Func<AppSettings> settings, string id) => l.Slot(() => string.Join(",", settings().EffortOptions(settings().Model)), i =>
    {
        var levels = settings().EffortOptions(settings().Model);
        if (levels.Count == 0) return null;
        string Get() => settings().ReasoningEffort(settings().Model);
        void Set(string v) => settings().SetReasoningEffort(v, settings().Model);
        return i.Row(() => L10n.Tr("settings.ai.effort"), levels.Count <= 4 ? i.Segmented(levels, ReasoningEffortLevel.Label, Get, Set, id)
            : i.Combo(() => [.. levels.Select(v => new Option<string>(v, ReasoningEffortLevel.Label(v)))], Get, Set, id), () => ReasoningEffortLevel.Detail(Get()));
    });
}

/// <summary>One provider in a list: what it is, how it stands, and the way to its settings. A second action sits beside it as a
/// button of its own.</summary>
internal static class ProviderRow
{
    internal sealed record Second(Func<string> Title, Func<string> Name, Func<string> Help);

    public static FrameworkElement Create(Live l, ProviderCenter center, ProviderCatalogEntry entry, Action open, (Second Words, Action Do)? second = null, bool selected = false)
    {
        ProviderRowStatus Status() => center.RowStatus(entry);
        var badge = l.Slot(() => Status().Prominent, _ =>
        {
            var b = Ui.IconBadge(entry.Glyph, Status().Prominent ? Tone.Accent : Tone.Neutral, 32);
            b.Margin = new(0, 0, 12, 0);
            return b;
        });
        DockPanel.SetDock(badge, Dock.Left);
        var title = new WrapPanel { Children = { l.Text(() => entry.LocalizedTitle, 13.5, "Ink", FontWeights.Medium).With(t => t.Margin = new(0, 0, 9, 0)), l.Pill(() => Status().Badge, () => Status().Tone) } };
        var go = l.Slot(() => (Status().Prominent, L10n.Language), _ => new Border
        {
            CornerRadius = new(13), Padding = new(12, 5, 10, 5), Background = Ui.Brush(Status().Prominent ? "Accent" : "AccentSoft"), VerticalAlignment = VerticalAlignment.Center,
            Child = Ui.Line(5, Ui.Text(L10n.Tr("provider.center.action.configure"), 12, Status().Prominent ? "OnAccent" : "Accent", FontWeights.SemiBold, false), Ui.Icon(Glyphs.Right, 9, Status().Prominent ? "OnAccent" : "Accent")),
        });
        go.Margin = new(12, 0, 0, 0); DockPanel.SetDock(go, Dock.Right);
        var words = Ui.Stack(title, l.Detail(() => Status().Detail).With(t => t.Margin = new(0, 3, 0, 0))); words.VerticalAlignment = VerticalAlignment.Center;
        var main = new Button
        {
            Style = Ui.Style("ButtonPlain"), Background = Ui.Brush(selected ? "CardSelected" : "Card"), Tag = Ui.Brush("CardHover"), BorderThickness = new(1),
            BorderBrush = selected ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x73, 0xFF, 0x6B, 0x29)) : Ui.Brush("Hairline"),
            Padding = new(12, 10, 12, 10), Content = new DockPanel { Children = { badge, go, words } },
        };
        AutomationProperties.SetAutomationId(main, "provider." + entry.Id);
        l.Do(() =>
        {
            AutomationProperties.SetName(main, $"{entry.LocalizedTitle}, {Status().Badge}");
            AutomationProperties.SetHelpText(main, $"{Status().Detail}. {L10n.Tr("provider.center.action.configure")}");
        });
        main.Click += (_, _) => open();
        if (second is not { } s) { main.Margin = new(0, 0, 0, 6); return main; }
        var other = l.Button(s.Words.Title, s.Do, id: "provider.second." + entry.Id, name: s.Words.Name);
        l.Do(() => { other.ToolTip = s.Words.Help(); AutomationProperties.SetHelpText(other, s.Words.Help()); });
        other.VerticalAlignment = VerticalAlignment.Center; other.Margin = new(8, 0, 0, 0); DockPanel.SetDock(other, Dock.Right);
        return new DockPanel { Margin = new(0, 0, 0, 6), Children = { other, main } };
    }
}

/// <summary>Every provider by the way it is reached: an account, OpenCode, this PC, a key, an own server.</summary>
internal static class CatalogList
{
    public static FrameworkElement Create(Live l, ProviderCenter center, Action<string> open, Action<string> announce, Func<string, bool>? selected = null)
    {
        var all = new StackPanel { Margin = new(0, 0, 0, 14) };
        foreach (var path in Enum.GetValues<ProviderCatalogPath>())
        {
            var icon = l.Slot(() => center.FocusedPath == path, _ => Ui.Icon(path.Glyph(), 14, center.FocusedPath == path ? "Accent" : "Ink2")); icon.Margin = new(4, 2, 10, 0); icon.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(icon, Dock.Left);
            var title = l.Text(() => path.Title(), 13, "Ink", FontWeights.SemiBold);
            AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level3);
            all.Children.Add(new DockPanel { Margin = new(0, all.Children.Count == 0 ? 2 : 12, 0, 8), Children = { icon, Ui.Stack(title, l.Detail(() => path.Subtitle())) } });
            foreach (var e in ProviderCatalog.EntriesIn(path))
                all.Children.Add(l.Slot(() => (center.Models.IsProviderHidden(e.Id), selected?.Invoke(e.Id)), i => ProviderRow.Create(i, center, e, () => open(e.Id), center.Models.IsProviderHidden(e.Id)
                    ? (new(() => L10n.Tr("provider.center.action.restore"), () => L10n.Format("provider.center.action.restore.a11y", e.LocalizedTitle), () => L10n.Tr("provider.center.action.restore.hint")),
                        () => { center.Restore(e.Id); announce(L10n.Format("provider.center.a11y.restored", e.LocalizedTitle)); }) : null, selected?.Invoke(e.Id) == true)));
            if (path == ProviderCatalogPath.ApiKey)
                all.Children.Add(l.Button(() => L10n.Tr("provider.catalog.api_custom_link"), () => { center.FocusedPath = ProviderCatalogPath.CustomServer; open(ModelPreset.CustomOpenAI.Id); }, Look.Link, id: "catalog.custom").With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new(4, 2, 0, 8); }));
        }
        return all;
    }
}
