using Hyperglide.Backends;
namespace Hyperglide.Settings;

/// <summary>Why a provider is on the list of connections and in the bar's menu, strongest first. From local state only.</summary>
public enum ProviderEvidence { Active, Configured, Detected }

/// <summary>A provider's configuration without any secret. Equal snapshots of one provider: nothing a draft of it edits
/// differs.</summary>
internal sealed record ProviderConfig(string Model, string BaseUrl, ProviderImageMode ImageMode, string Effort, string ClaudePath)
{
    public static ProviderConfig? Of(AppSettings s, string id)
    {
        if (id == ProviderSettings.Claude) return new(s.ApiPreset() is null ? s.Model : s.ProviderModels.GetValueOrDefault(id) ?? "sonnet", "", default, s.Effort, s.ClaudePath);
        if (ModelPreset.Preset(id) is not { } p) return null;
        var model = s.ApiPreset()?.Id == id ? ModelChoice.ApiModel(s.Model) : s.LastModel(p);
        return new(model, s.StoredBaseUrl(id), s.ImageMode(p), p.Backend == ModelBackend.Codex ? s.ReasoningEffort(ModelChoice.ApiId(p, model)) : "", "");
    }
    /// <summary>Leaves the address out: an old one may still hold a user name and password.</summary>
    public override string ToString() => $"ProviderConfig({Model}, {ImageMode}, {Effort})";
}

/// <summary>What one readiness answer is about. Taken before and after every wait: an answer stands only for the target it
/// was asked for.</summary>
internal sealed record ReadinessTarget(string ModelId, string ProviderId, ProviderConfig? Config, Uri? Destination, bool NeedsAddress,
    APIKeyStatus? KeyStatus, ulong CredentialRevision, CodexMark? Codex, OpenCodeMark? OpenCode)
{
    /// <summary>Everything but the account.</summary>
    public bool ConfigurationMatches(ReadinessTarget later) => this with { Codex = null, OpenCode = null } == later with { Codex = null, OpenCode = null };

    /// <summary>failed: a check that found Codex not ready also stands for the sign-out it saw itself.</summary>
    public bool AccountContinues(ReadinessTarget later, bool failed = false)
    {
        if (Codex is null != later.Codex is null || OpenCode is null != later.OpenCode is null) return false;
        if (Codex is { } before && later.Codex is { } after && !before.Continues(after, failed)) return false;
        return OpenCode is null || OpenCode == later.OpenCode && later.OpenCode!.IsKnown;
    }
    public bool OpenCodeUnknown => OpenCode is { IsKnown: false };
}

/// <summary>Which model works and which one is used: the one activation rule, quick choices from the bar and commands with
/// their readiness check, the list of connections and the bar's model menu. UI thread only.</summary>
public sealed class AiModels : IModelCatalog
{
    private readonly AppSettings settings;
    private readonly APIKeyStore keys;
    private readonly BackendAccess access;
    private CancellationTokenSource? selection;
    private Action? onSelectionCancelled;

    public AiModels(AppSettings settings, APIKeyStore keys, BackendAccess? access = null)
    {
        (this.settings, this.keys, this.access) = (settings, keys, access ?? BackendAccess.Live(settings));
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.Model) or nameof(AppSettings.AiActivationState) or nameof(AppSettings.ProviderBaseUrls) or nameof(AppSettings.ProviderModels)
                or nameof(AppSettings.HiddenProviders) or nameof(AppSettings.SavedProviders) or nameof(AppSettings.Effort) or nameof(AppSettings.CodexEfforts)
                or nameof(AppSettings.ClaudePath) or nameof(AppSettings.CodexPath)) Changed?.Invoke();
        };
        keys.Changed += () => Changed?.Invoke();
        this.access.AccountChanged += () => Changed?.Invoke();
        L10n.Changed += () => Changed?.Invoke();
    }

    public AppSettings Settings => settings;
    public APIKeyStore Keys => keys;
    public BackendAccess Access => access;
    public event Action? Changed;

    /// <summary>A task, a pause, a held clip or its analysis runs: no model is activated and AI isn't skipped meanwhile.</summary>
    public Func<bool> IsActivationBusy { get; set; } = () => false;
    /// <summary>A running task uses this provider's connection: its key and address can't change.</summary>
    public Func<string, bool> IsConnectionInUse { get; set; } = _ => false;
    /// <summary>After every activation, also of the model already active: what an older check said against it is void.</summary>
    public event Action? ModelActivated;

    // ---- IModelCatalog

    public IReadOnlyList<ModelMenuSection> MenuSections => BuildMenu();
    public string DisplayName(string modelId) => ModelChoice.DisplayNameOf(modelId);
    public IReadOnlyList<string> EffortOptions(string modelId) => settings.EffortOptions(modelId);
    public string SelectedEffort(string modelId) => settings.ReasoningEffort(modelId);
    public string EffortLabel(string level) => ReasoningEffortLevel.Label(level);
    public string EffortDetail(string level) => ReasoningEffortLevel.Detail(level);
    public string? CheckingModelId { get; private set; }

    /// <summary>Claude Code's models, then a section per provider with evidence: its suggestions (at most 5), the model last
    /// used and the selected one. Codex without a confirmed ChatGPT account keeps its section with no choices: the bar
    /// offers "Check account" there.</summary>
    private List<ModelMenuSection> BuildMenu()
    {
        List<ModelMenuSection> sections = [];
        static ModelMenuChoice Choice(ModelChoice c) => new(c.Id, c.MenuTitle, c.Detail);
        if (Evidence(ProviderSettings.Claude) is not null)
        {
            var claude = ModelChoice.Claude.ToList();
            if (settings.UsesClaudeCode() && claude.All(c => c.Id != settings.Model)) claude.Add(ModelChoice.Named(settings.Model));
            sections.Add(new(ProviderSettings.Claude, "Claude Code", [.. claude.Select(Choice)]));
        }
        foreach (var p in ModelPreset.All)
        {
            if (p.Backend == ModelBackend.ClaudeCode || Evidence(p.Id) is not { } evidence) continue;
            List<string> extra = [ModelChoice.ApiId(p, settings.LastModel(p))];
            if (evidence == ProviderEvidence.Active) extra.Add(settings.Model);
            var choices = ModelChoice.Choices(p, extra: extra);
            var title = p.LocalizedTitle;
            if (p.Backend == ModelBackend.Codex)
            {
                var status = access.CodexStatus();
                if (!status.IsChatGpt()) choices = [];
                if (status is null || status.IsUnavailable()) title += " · " + L10n.Tr("codex.status.not_checked");
            }
            sections.Add(new(p.Id, title, [.. choices.Select(Choice)]));
        }
        return sections;
    }

    // ---- The list of connections

    /// <summary>Null: no reason to list it, a hidden inactive provider, or an unknown id.</summary>
    public ProviderEvidence? Evidence(string id)
    {
        if (!ProviderSettings.IsKnownProvider(id)) return null;
        if (settings.IsActiveProvider(id)) return ProviderEvidence.Active;
        if (settings.HiddenProviders.Contains(id)) return null;
        if (IsConfigured(id)) return ProviderEvidence.Configured;
        return access.CliInstalled(id) ? ProviderEvidence.Detected : null;
    }
    /// <summary>Saved or activated, a key in any state but absent, or an address or path the user entered.</summary>
    private bool IsConfigured(string id)
    {
        if (settings.SavedProviders.Contains(id)) return true;
        if (ModelPreset.Preset(id) is not { } p || id == ProviderSettings.Claude) return settings.ClaudePath.Trim().Length > 0;
        return p.UsesSavedKey && !KeyStatus(p).IsAbsent() || p.AllowsCustomBaseURL && settings.StoredBaseUrl(id).Trim().Length > 0;
    }

    /// <summary>Hides an inactive provider here and in the bar until it is restored, saved or activated. Its key, address,
    /// models and session stay.</summary>
    public bool HideProvider(string id)
    {
        if (!ProviderSettings.IsKnownProvider(id) || settings.IsActiveProvider(id) || IsConnectionInUse(id)) return false;
        if (!settings.HiddenProviders.Contains(id)) settings.HiddenProviders = [.. settings.HiddenProviders, id];
        return true;
    }
    public bool IsProviderHidden(string id) => settings.HiddenProviders.Contains(id) && !settings.IsActiveProvider(id);
    public void RestoreProvider(string id) { if (settings.HiddenProviders.Contains(id)) settings.HiddenProviders = [.. settings.HiddenProviders.Where(h => h != id)]; }
    public void MarkProviderSaved(string id)
    {
        if (!ProviderSettings.IsKnownProvider(id)) return;
        if (!settings.SavedProviders.Contains(id)) settings.SavedProviders = [.. settings.SavedProviders, id];
        RestoreProvider(id);
    }

    // ---- Local readiness, keys

    public APIKeyStatus KeyStatus(ModelPreset p) => keys.Status(p.Id, settings.KeyAddress(p));

    /// <summary>What the provider still needs, or null. A key Windows won't give, or saved for another address, stops it even
    /// when its server takes requests without one. draftKey: the state the key will have once a draft is saved.</summary>
    public static string? SetupProblem(AppSettings s, ModelPreset p, string model, APIKeyStatus key, bool trayHint)
    {
        if (p.UsesSavedKey && !s.NeedsBaseUrl(p) && key.AccessProblem(s.KeyProviderName(p)) is { } problem) return problem;
        return s.ProviderSetupProblem(p, model, s.RequiresApiKey(p) && key.IsUsable(), trayHint);
    }
    public string? SetupProblem(string modelId)
    {
        var id = modelId.Trim();
        if (id.Length == 0) return L10n.Tr("app.hint.choose_ai");
        return ModelChoice.ApiPreset(id) is { } p ? SetupProblem(settings, p, ModelChoice.ApiModel(id), KeyStatus(p), true) : null;
    }
    /// <summary>What the selected model needs before a task can start (null also for Claude Code).</summary>
    public string? SelectedSetupProblem() => settings.ApiPreset() is { } p ? SetupProblem(settings, p, ModelChoice.ApiModel(settings.Model), KeyStatus(p), true) : null;

    /// <summary>The step that helps when the key is the problem; null when it isn't.</summary>
    public APIKeyRepair? KeyRepair(ModelPreset? preset = null)
    {
        if ((preset ?? settings.ApiPreset()) is not { UsesSavedKey: true } p || settings.NeedsBaseUrl(p)) return null;
        var status = KeyStatus(p);
        return status.IsUnreadable() ? APIKeyRepair.RetryRead : status.IsOtherAddress() || status.IsAbsent() && settings.RequiresApiKey(p) ? APIKeyRepair.EnterKey : null;
    }

    /// <summary>The key for a request to the provider's current address, "" when it takes none. Throws for one that can't be used.</summary>
    public string RequestKey(ModelPreset p) => p.UsesSavedKey && settings.KeyAddress(p) is { } address ? keys.RequestKey(p.Id, address, settings.KeyProviderName(p)) : "";

    /// <summary>The configuration of a model with its key; null for Claude Code and while AI is skipped. The app adds the
    /// system prompt and the example exchange (ModelPreset.AgentConfig).</summary>
    public HTTPModelConfig? RequestConfig(string modelId, string systemPrompt = "")
    {
        if (settings.IsAISkipped() || ModelChoice.ApiPreset(modelId) is not { } p) return null;
        return Config(settings, modelId, RequestKey(p), systemPrompt);
    }
    /// <summary>The same for a key read elsewhere; "" compares connections without reading one.</summary>
    public static HTTPModelConfig? Config(AppSettings s, string modelId, string key, string systemPrompt = "")
    {
        if (ModelChoice.ApiPreset(modelId) is not { } p) return null;
        var model = ModelChoice.ApiModel(modelId).Trim();
        var c = p.MakeConfig(model, key, systemPrompt, s.BaseUrl(p));
        if (p.Backend == ModelBackend.Codex) c = c with { ReasoningEffort = s.ReasoningEffort(modelId) is { Length: > 0 } level ? level : c.ReasoningEffort };
        return s.ImageMode(p) switch { ProviderImageMode.Always => c with { SendsImages = true }, ProviderImageMode.Never => c with { SendsImages = false }, _ => c };
    }

    /// <summary>The settings of one task with the connection they stand for: another service, server, key or account starts a
    /// new conversation.</summary>
    public AgentSettings AgentSettings()
    {
        if (settings.ApiPreset() is not { } p) return settings.AgentSettings(new ConnectionIdentity(ProviderSettings.Claude, "", 0, 0));
        bool local = p.Backend is ModelBackend.Codex or ModelBackend.OpenCode;
        return settings.AgentSettings(ConnectionIdentities.Create(p.Id, local ? null : settings.BaseUrl(p), p.UsesSavedKey ? keys.CredentialRevision(p.Id) : 0,
            p.Backend == ModelBackend.Codex ? access.CodexMark().Revision : 0));
    }

    /// <summary>The selected local server may be listed by itself for the startup hint only at its built-in address; one the
    /// user entered is asked only on request.</summary>
    public (ConnectionIdentity Connection, string Model)? AutomaticLocalServerCheck() =>
        settings.IsAIActivated && settings.ApiPreset() is { IsLocal: true } p && settings.StoredBaseUrl(p.Id).Trim().Length == 0 && AgentSettings().Connection is { } c ? (c, settings.Model) : null;

    // ---- Activation

    public string? ActivationBusyProblem() => IsActivationBusy() ? L10n.Tr("local_cmd.busy_task") : null;

    /// <summary>The one way a model becomes active. False, changing nothing, while a task runs.</summary>
    public bool Activate(string? modelId = null)
    {
        if (ActivationBusyProblem() is not null) return false;
        if (CheckingModelId is not null) CancelSelection(); // A newer decision.
        if (modelId?.Trim() is { Length: > 0 } id) settings.SetModel(id); else settings.RememberSelectedModel();
        settings.AiActivationState = AIActivationState.Activated;
        if (settings.Model.Trim().Length > 0) MarkProviderSaved(settings.ProviderId());
        ModelActivated?.Invoke();
        return true;
    }
    /// <summary>The one change a running task makes itself: its own model can't go on. Null once done, else why not.</summary>
    public async Task<string?> ReplaceDuringTaskAsync(string modelId)
    {
        var before = settings.Model;
        string? problem;
        try { problem = await ReadinessProblemAsync(modelId, CancellationToken.None); }
        catch (OperationCanceledException) { problem = L10n.Tr("codex.status.not_checked"); }
        if (problem is not null) return problem;
        if (settings.Model != before || !settings.IsAIActivated) return L10n.Tr("provider.detail.changed_elsewhere");
        settings.SetModel(modelId);
        MarkProviderSaved(settings.ProviderId());
        ModelActivated?.Invoke();
        return null;
    }
    public bool Skip()
    {
        if (ActivationBusyProblem() is not null) return false;
        if (CheckingModelId is not null) CancelSelection();
        settings.AiActivationState = AIActivationState.Skipped;
        return true;
    }

    /// <summary>Changes the reasoning level of the selected model. The problem, or null.</summary>
    public string? SelectEffort(string level) =>
        settings.SetReasoningEffort(level, settings.Model) ? null : settings.EffortOptions(settings.Model) is { Count: > 0 } o
            ? L10n.Format("local_cmd.effort.unsupported", DisplayName(settings.Model), ReasoningEffortLevel.Label(level), string.Join(", ", o.Select(ReasoningEffortLevel.Label))) : L10n.Format("local_cmd.effort.none", DisplayName(settings.Model));

    // ---- Quick choice

    private sealed record SelectionMark(AIActivationState Activation, ReadinessTarget Active, ReadinessTarget Target, bool TargetHidden)
    {
        public bool StillMatches(SelectionMark later, bool failed)
        {
            static bool Kept(ReadinessTarget a, ReadinessTarget b, bool failed) => a.ConfigurationMatches(b) && (a.AccountContinues(b, failed) || a.OpenCodeUnknown && b.OpenCodeUnknown);
            return Activation == later.Activation && TargetHidden == later.TargetHidden && Kept(Active, later.Active, true) && Kept(Target, later.Target, failed);
        }
    }
    private SelectionMark Mark(string id)
    {
        var target = Target(id);
        return new(settings.AiActivationState, Target(settings.Model), target, settings.HiddenProviders.Contains(target.ProviderId));
    }
    private string? Refusal(string targetProvider) => ActivationBusyProblem()
        ?? (IsConnectionInUse(settings.ProviderId()) || IsConnectionInUse(targetProvider) ? L10n.Tr("provider.key.in_use") : null);
    private string? Stop(string id, SelectionMark since, bool failed = false) =>
        Refusal(since.Target.ProviderId) ?? (since.StillMatches(Mark(id), failed) ? null : L10n.Tr("provider.detail.changed_elsewhere"));

    /// <summary>A choice made in the bar, by a command or a button: checked, then activated if nothing changed since. Null once
    /// active, else why not. A newer choice or CancelSelection ends it: onCancel runs once and the task is cancelled.</summary>
    public async Task<string?> SelectAsync(string modelId, Action? onCancel = null)
    {
        CancelSelection();
        var id = modelId.Trim();
        var mark = Mark(id);
        if (Refusal(mark.Target.ProviderId) is { } refusal) return refusal;
        if (id.Length == 0) return L10n.Tr("model.none_chosen");
        var mine = selection = new CancellationTokenSource();
        onSelectionCancelled = onCancel;
        CheckingModelId = id;
        Changed?.Invoke();
        await Task.Yield();
        mine.Token.ThrowIfCancellationRequested();
        // Changed between the click and now: nothing is asked of the changed service.
        if (Stop(id, mark) is { } early) { Finish(mine); return early; }
        string? problem;
        try { problem = await ReadinessProblemAsync(id, mine.Token); }
        catch (OperationCanceledException) when (!mine.IsCancellationRequested) { Finish(mine); return L10n.Tr("codex.status.not_checked"); }
        mine.Token.ThrowIfCancellationRequested();
        Finish(mine);
        if (Stop(id, mark, problem is not null) is { } late) return late;
        if (problem is not null) return problem;
        if (mark.Target.OpenCodeUnknown) return L10n.Tr("provider.opencode.account_unverified");
        return Activate(id) ? null : ActivationBusyProblem() ?? L10n.Tr("local_cmd.busy_task");
    }
    private void Finish(CancellationTokenSource mine)
    {
        if (selection != mine) return;
        selection = null; onSelectionCancelled = null; CheckingModelId = null;
        Changed?.Invoke();
    }
    public void CancelSelection()
    {
        if (selection is not { } running) return;
        var told = onSelectionCancelled;
        Finish(running);
        running.Cancel();
        told?.Invoke();
    }

    // ---- Readiness

    internal ReadinessTarget Target(string id)
    {
        var p = ModelChoice.ApiPreset(id);
        var provider = p?.Id ?? ProviderSettings.Claude;
        bool saved = p?.UsesSavedKey == true;
        return new(id, provider, ProviderConfig.Of(settings, provider), p is null ? null : settings.BaseUrl(p), p is not null && settings.NeedsBaseUrl(p),
            saved ? KeyStatus(p!) : null, saved ? keys.CredentialRevision(provider) : 0,
            p?.Backend == ModelBackend.Codex ? access.CodexMark() : null, p?.Backend == ModelBackend.OpenCode ? access.OpenCodeSignIn() : null);
    }

    /// <summary>The one readiness rule before a model is used: null when ready, else a problem to show. Changes nothing and
    /// sends no paid request. Claude Code: the configured path with a confirmed session; Codex: a ChatGPT account, without
    /// renewing it; OpenCode and local servers: the model on the list they give now; others: address and key only.</summary>
    public async Task<string?> ReadinessProblemAsync(string modelId, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var id = modelId.Trim();
        if (SetupProblem(id) is { } local) return local;
        var p = ModelChoice.ApiPreset(id);
        if (p is not null && !(p.Backend is ModelBackend.Codex or ModelBackend.OpenCode || p.IsLocal)) return null;
        var before = Target(id);
        if (before.OpenCodeUnknown) return L10n.Tr("provider.opencode.account_unverified");
        var found = p is null ? await ClaudeProblem(cancel) : p.Backend == ModelBackend.Codex ? await CodexProblem(cancel) : await ListedModelProblem(p, id, cancel);
        cancel.ThrowIfCancellationRequested();
        var after = Target(id);
        if (!before.AccountContinues(after, found is not null)) return L10n.Tr("provider.account.changed_during_check");
        if (!before.ConfigurationMatches(after)) return L10n.Tr("provider.detail.changed_elsewhere");
        return found ?? SetupProblem(id);
    }
    private async Task<string?> ClaudeProblem(CancellationToken cancel)
    {
        var s = await access.ClaudeStatus(settings.ClaudePath.Trim(), cancel);
        if (!s.IsInstalled) return s.Detail ?? L10n.Tr("claude.status.not_installed_detail");
        return s.LoggedIn ? null : s.Detail ?? L10n.Tr("app.hint.claude_signed_out");
    }
    private async Task<string?> CodexProblem(CancellationToken cancel)
    {
        try
        {
            var status = await access.CodexCheck(false, cancel);
            return status.IsChatGpt() ? null : status.Title();
        }
        catch (Exception e) when (e is not OperationCanceledException) { return L10n.Tr("codex.status.unavailable"); }
    }
    private async Task<string?> ListedModelProblem(ModelPreset p, string id, CancellationToken cancel)
    {
        var model = ModelChoice.ApiModel(id);
        var unchecked_ = p.Backend == ModelBackend.OpenCode ? L10n.Tr("opencode.error.list_failed") : L10n.Format("provider.local.not_checked", p.LocalizedTitle);
        LocalModelAvailability answer;
        try
        {
            if (Config(settings, id, RequestKey(p)) is not { } config) return unchecked_;
            var names = await access.ListModels(config, p.ModelsURL, cancel);
            answer = names.Count == 0 ? new(ModelListState.Empty) : BackendAccess.ListedModel(p, model, names) is { } listed ? new(ModelListState.Listed, listed) : new(ModelListState.ModelMissing, model);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Only Hyperglide's own words; a raw address or server text is never shown.
            answer = new(ModelListState.Unavailable, e is UserFacingException ? e.Message : unchecked_);
        }
        return answer.Message(p.Id);
    }
}
