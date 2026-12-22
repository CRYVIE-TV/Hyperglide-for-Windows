using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Hyperglide.Backends;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>The editor of one provider, shared by Settings and setup: address, key or account, model, images, a test, and an
/// explicit Save or Use model. Everything typed stays in the draft until then.</summary>
internal sealed class ProviderDetail(SettingsContext context, ProviderCenter center, ProviderCatalogEntry entry, Action? back = null, bool compact = false)
{
    private AppSettings S => center.DraftSettings;
    private ProviderDraft Draft => center.Draft;
    private AiModels Models => center.Models;
    private ModelPreset? Preset => entry.Preset;

    public FrameworkElement Build(Live l) => Ui.Stack(
        Header(l),
        Preset is { } p ? Configuration(l, p) : ClaudeConfiguration(l),
        Actions(l));

    // ---- Header

    private (string Text, Tone Tone) HeaderStatus()
    {
        var row = center.RowStatus(entry);
        if (Preset is not { } p || !ProviderDraft.NeedsCurrentList(p)) return (row.Badge, row.Tone);
        (string, Tone) Say(string key, Tone tone) => (L10n.Tr("provider.detail.status." + key), tone);
        return Draft.Availability(p, S).State switch
        {
            ModelListState.Loading => Say("checking", Tone.Neutral),
            ModelListState.Unavailable => Say(Draft.ListFailure switch { ModelListingReason.AccessDenied => "access_denied", ModelListingReason.NotFound => "list_unavailable", _ => "unavailable" }, Tone.Warning),
            ModelListState.Empty => Say("empty_list", Tone.Warning),
            ModelListState.NoModel => Say("no_model", Tone.Warning),
            ModelListState.ModelMissing => Say("model_missing", Tone.Warning),
            ModelListState.Confirmed => Say("test_passed", Tone.Positive),
            ModelListState.Listed when center.IsInspectingActive && !center.HasUnsavedChanges => (L10n.Tr("provider.status.active"), Tone.Positive),
            ModelListState.Listed => Say("listed", Tone.Neutral),
            _ => (row.Badge, row.Tone),
        };
    }
    private FrameworkElement Header(Live l)
    {
        var go = l.Button(() => L10n.Tr("provider.detail.back"), back ?? center.BackToHub, id: "provider.back"); go.Margin = new(0, 0, 14, 0); go.VerticalAlignment = VerticalAlignment.Center;
        l.Do(() => AutomationProperties.SetHelpText(go, L10n.Tr("provider.detail.back_hint")));
        var icon = Ui.IconBadge(entry.Glyph, Tone.Accent, 34); icon.Margin = new(0, 0, 11, 0);
        var title = l.Text(() => entry.LocalizedTitle, 15, "Ink", FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        var words = Ui.Stack(title, l.Detail(() => center.IsInspectingActive ? $"{entry.Path.Title()} · {L10n.Tr("provider.center.active_connection")}" : entry.Path.Title())); words.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(go, Dock.Left); DockPanel.SetDock(icon, Dock.Left);
        var pill = l.Pill(() => HeaderStatus().Text, () => HeaderStatus().Tone);
        return new FitRow { Margin = new(2, 0, 2, 18), Children = { new DockPanel { Children = { go, icon, words } }, pill } };
    }

    // ---- API providers

    private FrameworkElement Configuration(Live l, ModelPreset p)
    {
        bool listed = ProviderDraft.NeedsCurrentList(p);
        bool HasSelection() => !listed || Selection(p).Length > 0;
        var rows = new RowStack();
        void Add(FrameworkElement? e) { if (e is not null) rows.Children.Add(e); }
        Add(l.Slot(() => p.LocalizedSetupNote, _ => p.LocalizedSetupNote.Length == 0 ? null : Ui.RowBox(Ui.IconText(Glyphs.Info, Ui.Text(p.LocalizedSetupNote, 12.5, "Ink2")))));
        if (p.AllowsCustomBaseURL) Add(Address(l, p));
        if (p.Backend == ModelBackend.Codex) Add(new CodexPanel(context, center, () => _ = Draft.ListAsync(S), compact ? () => Draft.ListError : null).Build(l));
        else if (p.Backend == ModelBackend.OpenCode)
            Add(Ui.RowBox(Ui.Stack(l.Detail(() => L10n.Tr("provider.ui.opencode_no_key")), p.KeyHelpURL is null ? null : Ui.Actions(l.Button(() => L10n.Tr("provider.ui.get_opencode"), () => context.Services.OpenLink(p.KeyHelpURL!.ToString()), Look.Link, id: "provider.get")))));
        else if (p.UsesSavedKey) Add(Key(l, p));
        Add(l.Slot(() => listed && ModelOptions(p).Count == 0, i => listed && ModelOptions(p).Count == 0 ? null : i.Row(() => L10n.Tr("settings.ai.model"), i.Combo(() => PickerOptions(p), () => Selection(p), v => { if (v.Length > 0) Pick(p, v); }, "provider.model", 300))));
        if (!listed) Add(CustomModel(l, p));
        if (!compact || listed || p.Models.Count == 0) Add(ModelList(l, p, listed));
        Add(EffortRow.Create(l, () => S, "provider.effort"));
        if (!compact) Add(l.Slot(() => HasSelection(), i => HasSelection() ? i.Row(() => L10n.Tr("provider.ui.image_input"), i.Segmented(Enum.GetValues<ProviderImageMode>(), m => m.DisplayName(), () => S.ImageMode(p), v => S.SetImageMode(v, p), "provider.images"), () => center.ImageSupport?.Detail ?? "") : null));
        Add(l.Slot(() => HasSelection() || Draft.IsTesting(S.CurrentModel(p)), i => HasSelection() || Draft.IsTesting(S.CurrentModel(p)) ? Test(i, p) : null));
        return Ui.Stack(AiSection.Header(l, "provider.detail.configuration"), new Border { Background = Ui.Brush("Card"), BorderBrush = Ui.Brush("Hairline"), BorderThickness = new(1), CornerRadius = new(12), Child = rows },
            l.Detail(() => S.PrivacyNote(p)).With(t => t.Margin = new(4, 8, 4, 18)));
    }

    private FrameworkElement Address(Live l, ModelPreset p)
    {
        var field = l.Field(() => Draft.UrlText, v => { Draft.UrlText = v; if (center.SyncUrl()) Draft.KeyChange = null; context.RequestRefresh(); }, "provider.address", () => p.BaseURL.ToString(), mono: true);
        l.Do(() => AutomationProperties.SetName(field, L10n.Tr("provider.ui.base_url")));
        field.Margin = new(0, 7, 0, 0);
        bool Bad() => Draft.UrlText.Trim() is { Length: > 0 } t && t != Models.Settings.StoredBaseUrl(p.Id).Trim() && ProviderSettings.ParseBaseUrl(t) is null;
        return Ui.RowBox(Ui.Stack(l.Text(() => L10n.Tr("provider.ui.base_url")), field, l.Message(() => Bad() ? L10n.Tr("provider.ui.base_url_error") : null, () => Tone.Danger).With(m => m.Margin = new(0, 6, 0, 0))));
    }

    // ---- Key

    private KeyBinding? Target(ModelPreset p) => S.KeyAddress(p) is { } a ? KeyBinding.Create(p.Id, a) : null;
    private APIKeyStatus SavedStatus(ModelPreset p) => Models.Keys.Status(p.Id, S.KeyAddress(p));
    private ApiKeyDisplay KeyDisplay(ModelPreset p) => ApiKeyDisplay.Evaluate(SavedStatus(p), p.Id, Target(p), S.RequiresApiKey(p), Draft.Staged, Draft.HasKeyText);

    private FrameworkElement Key(Live l, ModelPreset p)
    {
        ApiKeyDisplay Now() => KeyDisplay(p);
        var icon = l.Slot(() => (Now().Glyph, Now().Tone), _ => Ui.IconBadge(Now().Glyph, Now().Tone, 30)); icon.Margin = new(0, 0, 12, 0); icon.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(icon, Dock.Left);
        // The mask has a fixed length: it says that there is a key, nothing about it.
        var name = Ui.Line(9, l.Text(() => L10n.Tr("provider.ui.api_key"), 13, "Ink", FontWeights.Medium), l.Slot(() => Now().ShowsMask, _ => Now().ShowsMask ? Ui.Text("••••••••", 12, "Ink2").With(t => AutomationProperties.SetName(t, " ")) : null));
        var state = l.Slot(() => (Now().Title, Now().Tone), _ => Ui.Text(Now().Title, 12, Ui.ToneBrush(Now().Tone)).With(t => AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Polite)));
        var actions = l.Slot(() => (string.Join(",", Now().Actions), L10n.Language), i => Now().Actions.Count == 0 ? null : Ui.Line(8, [.. Now().Actions.Select(a =>
            i.Button(() => ApiKeyDisplay.TitleOf(a), () => Perform(a, p), a is ApiKeyAction.AllowAddress or ApiKeyAction.TryAgain ? Look.Accent : Look.Normal, id: "key." + a))]));
        var field = l.Secret(() => Draft.KeyText, v => Draft.KeyText = v, "provider.key", () => L10n.Tr(Now().ShowsMask ? "provider.ui.key_replace_placeholder" : S.RequiresApiKey(p) ? "provider.ui.key_paste_placeholder" : "provider.ui.key_optional_placeholder"),
            () => L10n.Tr("provider.ui.api_key"), () => Now().AcceptsKey);
        field.Margin = new(0, 10, 0, 0);
        return Ui.RowBox(Ui.Stack(new FitRow { MinFirst = 220, Children = { new DockPanel { Children = { icon, Ui.Stack(name, state) } }, actions } },
            l.Detail(() => Now().Detail).With(t => t.Margin = new(0, 9, 0, 0)),
            l.Slot(() => SavedStatus(p).IsEnvironment(), _ => SavedStatus(p).IsEnvironment() ? null : field),
            l.Message(() => Draft.KeyChange?.Problem(), () => Tone.Danger).With(m => m.Margin = new(0, 7, 0, 0)),
            p.KeyHelpURL is null ? null : l.Button(() => L10n.Tr("provider.ui.get_key"), () => context.Services.OpenLink(p.KeyHelpURL!.ToString()), Look.Link, id: "provider.getkey").With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new(0, 8, 0, 0); })));
    }
    private async void Perform(ApiKeyAction action, ModelPreset p)
    {
        var revision = Models.Keys.CredentialRevision(p.Id);
        // What was agreed to covers only the key and the addresses that were shown.
        bool Unchanged() => Draft.PresetId == p.Id && center.InspectedId == p.Id && Models.Keys.CredentialRevision(p.Id) == revision;
        switch (action)
        {
            case ApiKeyAction.TryAgain: Draft.KeyChange = null; Models.Keys.Retry(p.Id); Draft.ConnectionChanged(); break;
            case ApiKeyAction.ClearDraft: Draft.KeyChange = null; Draft.KeyText = ""; break;
            case ApiKeyAction.UndoDecision: Draft.UndoDecision(); break;
            case ApiKeyAction.Remove:
                if (!await context.Ask(L10n.Format("provider.key.remove.title", p.LocalizedTitle), L10n.Tr("provider.key.remove.message"), L10n.Tr("provider.ui.remove_key"), true)) return;
                if (Unchanged() && !SavedStatus(p).IsAbsent()) Draft.StageRemoval(); else Draft.KeyChange = APIKeyChange.ChangedMeanwhile;
                break;
            case ApiKeyAction.AllowAddress:
                if (S.KeyAddress(p) is not { } address || Target(p) is not { } target) return;
                var saved = SavedStatus(p).SavedFor();
                if (!await context.Ask(L10n.Tr("provider.key.allow.title"), L10n.Format("provider.key.allow.message", saved?.Address ?? L10n.Tr("provider.key.allow.unknown"), target.Address), L10n.Tr("provider.key.allow.confirm"), false)) return;
                if (!Unchanged() || Target(p) != target || !Draft.StageAddressConsent(saved, address)) Draft.KeyChange = APIKeyChange.ChangedMeanwhile;
                break;
        }
        context.Announce(Draft.KeyChange?.Problem() ?? KeyDisplay(p).Title);
        context.RequestRefresh();
    }

    // ---- Model

    private IReadOnlyList<string> ModelOptions(ModelPreset p)
    {
        if (!ProviderDraft.NeedsCurrentList(p)) return [.. p.Models.Concat(Draft.Models).Append(S.CurrentModel(p)).Where(m => m.Length > 0).Distinct()];
        if (Draft.PresetId != p.Id || Draft.ListServer is not { } server || server != S.BaseUrl(p) || Draft.IsListing || Draft.ListFailure is not null) return [];
        return [.. Draft.Models.Select(m => m.Trim()).Where(m => m.Length > 0).DistinctBy(m => BackendAccess.ModelKey(p, m))];
    }
    private string Selection(ModelPreset p) => ProviderDraft.NeedsCurrentList(p) ? BackendAccess.ListedModel(p, S.CurrentModel(p), ModelOptions(p)) ?? "" : S.CurrentModel(p);
    private IReadOnlyList<Option<string>> PickerOptions(ModelPreset p)
    {
        var all = ModelOptions(p).Select(m => new Option<string>(m, m));
        return Selection(p).Length == 0 ? [new("", L10n.Tr("provider.ui.choose_model")), .. all] : [.. all];
    }
    private void Pick(ModelPreset p, string model) { if (model.Trim() is { Length: > 0 } m) { center.SetModel(ModelChoice.ApiId(p, m)); Draft.ClearTest(); } }

    private FrameworkElement CustomModel(Live l, ModelPreset p)
    {
        void Use() { Pick(p, Draft.CustomModel); Draft.CustomModel = ""; }
        var field = l.Field(() => Draft.CustomModel, v => Draft.CustomModel = v, "provider.custommodel", () => L10n.Tr("provider.ui.custom_model_placeholder"), width: 210, onEnter: Use);
        l.Do(() => AutomationProperties.SetName(field, L10n.Tr("provider.ui.custom_model")));
        return l.Row(() => L10n.Tr("provider.ui.custom_model"), Ui.Line(8, field, l.Button(() => L10n.Tr("provider.ui.use"), Use, enabled: () => Draft.CustomModel.Trim().Length > 0, id: "provider.usemodel")));
    }

    private string? KeyProblem(ModelPreset p) => p.UsesSavedKey && !S.NeedsBaseUrl(p) ? Draft.KeyStatus(p, S).AccessProblem(S.KeyProviderName(p)) : null;
    private bool HasKey(ModelPreset p) => p.UsesSavedKey && Draft.KeyStatus(p, S).IsUsable();
    private bool CanList(ModelPreset p) => !S.NeedsBaseUrl(p) && KeyProblem(p) is null && (HasKey(p) || !S.RequiresApiKey(p) || p.ModelsURL is not null);

    private (string? Text, Tone Tone) ListStatus(ModelPreset p, bool listed)
    {
        if (Draft.ListError is { } error) return (error, Draft.ListWasCancelled ? Tone.Neutral : Draft.ListFailure == ModelListingReason.AccessDenied ? Tone.Danger : Tone.Warning);
        string Count() => L10n.Format("provider.ui.models_count", Draft.Models.Count, p.LocalizedTitle);
        if (!listed) return Draft.Models.Count > 0 ? (Count(), Tone.Neutral) : CanList(p) ? (null, Tone.Neutral) : (L10n.Tr(S.NeedsBaseUrl(p) ? "provider.ui.models_need_url" : "provider.ui.models_need_key"), Tone.Neutral);
        var a = Draft.Availability(p, S);
        return a.State switch
        {
            ModelListState.Listed => (p.Backend == ModelBackend.OpenCode ? Count() : L10n.Tr("provider.local.listed." + (p.Id == ModelPreset.Ollama.Id ? "ollama" : "lmstudio")), Tone.Neutral),
            ModelListState.Confirmed => (L10n.Tr("provider.local.confirmed"), Tone.Positive),
            _ => (a.Message(p.Id), a.State is ModelListState.NotChecked or ModelListState.Loading ? Tone.Neutral : Tone.Warning),
        };
    }
    private FrameworkElement ModelList(Live l, ModelPreset p, bool listed)
    {
        void Load() { if (center.SyncUrl()) _ = Draft.ListAsync(S, names => { if (S.CurrentModel(p).Length == 0 && names.Count > 0) Pick(p, names[0]); }); }
        var refresh = l.Button(() => L10n.Tr(Draft.IsListing ? "provider.ui.refreshing" : "provider.ui.refresh_models"), Load, enabled: () => !Draft.IsListing && CanList(p), id: "provider.refresh");
        l.Do(() => { refresh.ToolTip = CanList(p) ? L10n.Format("provider.ui.refresh_help", p.LocalizedTitle) : L10n.Tr("provider.ui.refresh_disabled_help"); ToolTipService.SetShowOnDisabled(refresh, true); });
        return Ui.RowBox(Ui.Stack(Ui.Line(9, refresh, Busy(l, () => Draft.IsListing, () => { Draft.CancelList(); context.Announce(L10n.Tr("provider.ui.refresh_cancelled")); }, "provider.refresh.cancel")),
            l.Message(() => ListStatus(p, listed).Text, () => ListStatus(p, listed).Tone).With(m => m.Margin = new(0, 8, 0, 0))));
    }
    private static FrameworkElement Busy(Live l, Func<bool> busy, Action cancel, string id) => l.Slot(() => busy(), i => busy() ? Ui.Line(9, Ui.Spinner(), i.Button(() => L10n.Tr("provider.key.cancel"), cancel, id: id)) : null);

    // ---- Test

    private string? TestBlocker(ModelPreset p)
    {
        if (KeyProblem(p) is { } key) return key;
        if (ProviderDraft.NeedsCurrentList(p) && !S.NeedsBaseUrl(p) && (!S.RequiresApiKey(p) || HasKey(p)) && Draft.Availability(p, S).Message(p.Id) is { } local) return local;
        return S.ProviderSetupProblem(p, S.CurrentModel(p), HasKey(p), includeSettingsLocation: false);
    }
    private FrameworkElement Test(Live l, ModelPreset p)
    {
        bool Testing() => Draft.IsTesting(S.CurrentModel(p));
        async void Run()
        {
            if (!center.SyncUrl() || TestBlocker(p) is not null) return;
            await Draft.TestAsync(S);
            if (Draft.TestResult(S.CurrentModel(p)) is { } r) context.Announce(r.Message);
        }
        return Ui.RowBox(Ui.Stack(
            Ui.Line(9, l.Button(() => L10n.Tr(Testing() ? "provider.ui.testing" : "provider.ui.test_connection"), Run, enabled: () => !Testing() && TestBlocker(p) is null, id: "provider.test"),
                Busy(l, Testing, () => { Draft.ClearTest(); context.Announce(L10n.Tr("provider.ui.test_cancelled")); }, "provider.test.cancel")),
            l.Message(() => Testing() ? null : TestBlocker(p) is { } b && b != ListStatus(p, ProviderDraft.NeedsCurrentList(p)).Text && b != KeyProblem(p) ? b : null, () => Tone.Neutral).With(m => m.Margin = new(0, 8, 0, 0)),
            l.Detail(() => L10n.Tr(p.Backend == ModelBackend.Codex ? "provider.ui.test_note_codex" : p.IsLocal && HTTPModelConfig.IsLoopback(S.BaseUrl(p)) ? "provider.ui.test_note_local" : "provider.ui.test_note"), "Ink3").With(t => t.Margin = new(0, 8, 0, 0)),
            l.Message(() => Draft.TestResult(S.CurrentModel(p))?.Message, () => Draft.TestResult(S.CurrentModel(p))?.Ok == true ? Tone.Positive : Tone.Danger).With(m => m.Margin = new(0, 8, 0, 0))));
    }

    // ---- Claude Code

    private FrameworkElement ClaudeConfiguration(Live l)
    {
        var claude = center.ClaudeStatus;
        IReadOnlyList<Option<string>> Choices() => [.. (ModelChoice.Claude.Any(c => c.Id == S.Model) ? ModelChoice.Claude : [.. ModelChoice.Claude, ModelChoice.Named(S.Model)]).Select(c => new Option<string>(c.Id, c.MenuTitle))];
        var path = l.Field(() => S.ClaudePath, center.SetClaudePath, "claude.path", () => L10n.Tr("settings.ai.cli_path.auto"), mono: true, onEnter: claude.Recheck);
        path.Margin = new(0, 7, 0, 0);
        l.Do(() => AutomationProperties.SetName(path, L10n.Tr("settings.ai.cli_path")));
        (string Text, Tone Tone) State() => claude.IsChecking ? (L10n.Tr("settings.claude.checking"), Tone.Neutral) : claude.Current is not { } c ? (L10n.Tr(claude.NeedsAskedCheck ? "settings.claude.path_needs_check" : "settings.claude.not_checked"), Tone.Neutral)
            : !c.IsInstalled ? (L10n.Tr("settings.claude.not_installed"), Tone.Warning) : !c.LoggedIn ? (L10n.Tr("settings.claude.not_signed_in"), Tone.Warning) : (ClaudeStatusModel.SignInSummary(c), Tone.Positive);
        return Ui.Stack(
            l.Card(() => L10n.Tr("settings.ai.model"), () => L10n.Tr("settings.ai.claude_footer"),
                l.Row(() => L10n.Tr("settings.ai.model"), l.Combo(Choices, () => S.Model, center.SetModel, "claude.model", 290)),
                EffortRow.Create(l, () => S, "claude.effort")),
            l.Card(() => L10n.Tr("settings.ai.claude_cli_section"), null,
                l.Row(() => L10n.Tr("settings.claude.status"), Ui.Line(9, l.Slot(() => claude.IsChecking, _ => claude.IsChecking ? Ui.Spinner() : null), l.Pill(() => State().Text, () => State().Tone), l.Button(() => L10n.Tr("settings.claude.recheck"), claude.RecheckAsked, enabled: () => !claude.IsChecking, id: "claude.recheck"))),
                l.Slot(() => claude.Current, i => claude.Current is { CliPath: { Length: > 0 } cli } c ? i.Row(() => L10n.Tr("settings.claude.path"), Ui.Text(cli, 12, "Ink2").With(t => { t.FontFamily = (System.Windows.Media.FontFamily)Ui.Resources["MonoFont"]; t.MaxWidth = 360; })) : null),
                l.Slot(() => claude.Current, i => claude.Current is { } c && ClaudeStatusModel.DisplayVersion(c) is { } v ? i.Row(() => L10n.Tr("settings.claude.version"), Ui.Text(v, 13, "Ink2")) : null),
                Ui.RowBox(Ui.Stack(l.Text(() => L10n.Tr("settings.ai.cli_path")), path)),
                l.Slot(() => (claude.IsChecking ? null : claude.Current, L10n.Language), i => claude.IsChecking || claude.Current is not { LoggedIn: false } c ? null : Ui.RowBox(ClaudeHelp(i, context, c)))));
    }
    /// <summary>What to do when Claude Code isn't installed or signed in.</summary>
    internal static FrameworkElement ClaudeHelp(Live l, SettingsContext context, ClaudeStatus c) => c.IsInstalled
        ? Ui.Stack(l.Detail(() => L10n.Tr("settings.ai.cli_signin_hint")), Ui.Snippet("claude", l))
        : Ui.Stack(l.Detail(() => L10n.Tr("onboarding.claude.install")), Ui.Snippet("irm https://claude.ai/install.ps1 | iex", l), Ui.Snippet("claude", l),
            l.Button(() => L10n.Tr("settings.claude.install_page"), () => context.Services.OpenLink("https://code.claude.com/docs/en/setup"), Look.Link, id: "claude.install").With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new(0, 9, 0, 0); }));

    // ---- Save

    private string? Problem()
    {
        if (center.SaveError is { Length: > 0 } e) return e;
        if (center.CommitIssue() is not { } issue) return null;
        return Preset is { } p && ProviderDraft.NeedsCurrentList(p) && ListStatus(p, true).Text == issue.Message || issue.Kind is DraftIssueKind.InvalidAddress or DraftIssueKind.KeyNeedsDecision ? null : issue.Message;
    }
    private FrameworkElement Actions(Live l)
    {
        void Run(Func<bool> save) { if (!save()) { if (center.SaveError is { Length: > 0 } e) context.Announce(e); } else context.Announce(L10n.Tr("provider.detail.saved")); context.RequestRefresh(); }
        var state = l.Slot(() => (center.HasUnsavedChanges, L10n.Language), _ => center.HasUnsavedChanges ? Ui.IconText(Glyphs.Edit, Ui.Text(L10n.Tr("provider.detail.unsaved_changes"), 12.5, "Accent", FontWeights.Medium), "Accent") : Ui.IconText(Glyphs.Info, Ui.Text(L10n.Tr("provider.detail.manual_save"), 12.5, "Ink2")));
        state.VerticalAlignment = VerticalAlignment.Center;
        var buttons = l.Slot(() => center.IsInspectingActive, i => center.IsInspectingActive
            ? i.Button(() => L10n.Tr("provider.detail.save_and_use"), () => Run(center.SaveAndUse), Look.Accent, () => center.HasUnsavedChanges && center.CanCommit && center.CommitIssue() is null, "provider.use")
            : Ui.Line(8, i.Button(() => L10n.Tr("provider.detail.save_only"), () => Run(center.Save), enabled: () => center.HasUnsavedChanges && center.CommitIssue(false) is null, id: "provider.save"),
                i.Button(() => L10n.Tr("onboarding.ai.use_model"), () => Run(center.SaveAndUse), Look.Accent, () => center.CanActivate && center.CommitIssue(true) is null, "provider.use")));
        return l.Card(null, null, l.Slot(() => Problem(), i => Problem() is null ? null : Ui.RowBox(i.Message(Problem, () => Tone.Danger))), new FitRow { Margin = Ui.RowMargin, Children = { state, buttons } });
    }
}

/// <summary>The ChatGPT account of Codex: its state, the next step, and a sign-in through the browser.</summary>
internal sealed class CodexPanel(SettingsContext context, ProviderCenter center, Action loadModels, Func<string?>? listProblem)
{
    public FrameworkElement Build(Live l)
    {
        var model = new CodexAccountModel(center.Models.Access, () => center.Models.IsConnectionInUse(ModelPreset.Codex.Id));
        int seen = model.SignInsCompleted;
        CodexAccountDisplay? said = null;
        void OnChanged()
        {
            if (model.SignInsCompleted != seen) { seen = model.SignInsCompleted; if (center.InspectedId == ModelPreset.Codex.Id) loadModels(); }
            if (model.StartedByUser && said != model.Display) { said = model.Display; context.Announce(model.Display.Title); }
            context.RequestRefresh();
        }
        model.Changed += OnChanged;
        Tone ToneOf() => model.Display.IsReady ? Tone.Positive : model.Display.IsBusy || model.Display.Kind == CodexDisplayKind.NotChecked ? Tone.Neutral : model.Display.Kind == CodexDisplayKind.SignInFailed ? Tone.Danger : Tone.Warning;
        var icon = l.Slot(() => (ToneOf(), model.Display.IsBusy), _ => model.Display.IsBusy ? new Grid { Width = 30, Height = 30, Children = { Ui.Spinner() } } : Ui.IconBadge(model.Display.IsReady ? Glyphs.CheckCircle : Glyphs.Person, ToneOf()));
        icon.Margin = new(0, 0, 12, 0); icon.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(icon, Dock.Left);
        var words = Ui.Stack(l.Text(() => L10n.Tr("settings.codex.account"), 13, "Ink", FontWeights.Medium), l.Slot(() => (model.Display.Title, ToneOf()), _ => Ui.Text(model.Display.Title, 12, Ui.ToneBrush(ToneOf()))));
        var actions = l.Slot(() => (string.Join(",", model.Display.Actions), L10n.Language), i =>
        {
            var list = model.Display.Actions;
            return Ui.Line(8, [.. list.Select((a, n) => i.Button(() => a.Title(), () => Perform(a, model), n == 0 && a is not (CodexAccountAction.Cancel or CodexAccountAction.CheckAgain or CodexAccountAction.Check) ? Look.Accent : Look.Normal, id: "codex." + a))]);
        });
        var panel = Ui.RowBox(Ui.Stack(new FitRow { MinFirst = 200, Children = { new DockPanel { Children = { icon, words } }, actions } },
            l.Detail(() => model.Display.Detail).With(t => t.Margin = new(0, 9, 0, 0)),
            l.Slot(() => model.Display.SignInCommand, i => model.Display.SignInCommand is { } c ? Ui.Snippet(c, i) : null),
            listProblem is null ? null : l.Message(listProblem, () => Tone.Warning).With(m => m.Margin = new(0, 8, 0, 0))));
        panel.Loaded += (_, _) => model.SetShown(true);
        panel.Unloaded += (_, _) => { model.Changed -= OnChanged; model.Detach(); };
        return panel;
    }
    private async void Perform(CodexAccountAction action, CodexAccountModel model)
    {
        switch (action)
        {
            case CodexAccountAction.Check: model.Check(false); break;
            case CodexAccountAction.CheckAgain: model.Check(true); break;
            case CodexAccountAction.Cancel: model.Cancel(); break;
            case CodexAccountAction.UseOpenAIAPI: center.Inspect(ModelPreset.Openai.Id); break;
            case CodexAccountAction.SignIn:
                // Codex's session is shared with its own CLI: replacing another account needs a yes.
                var question = model.ReplacementQuestion;
                if (question is not null && !await context.Ask(L10n.Tr("codex.login.replace.title"), question, L10n.Tr("codex.login.replace.confirm"), true)) return;
                await model.SignInAsync(question is not null);
                break;
            default: if (ModelPreset.Codex.KeyHelpURL is { } url) context.Services.OpenLink(url.ToString()); break;
        }
    }
}
