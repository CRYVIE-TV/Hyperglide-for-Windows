using Hyperglide.Backends;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings;

internal enum DiscardKind { CloseWindow, SwitchSection, NavigateAI, BackToHub }
internal sealed record DiscardAction(DiscardKind Kind, SettingsSection Section = default, SettingsAITarget? Target = null);
internal sealed record ProviderRowStatus(string Badge, string Detail, Tone Tone, bool Prominent);

/// <summary>The AI section: the list of connections, the catalog, the provider being edited in a draft of its own, and the
/// question before unsaved changes go. Nothing reaches the saved settings before Save or Use model.</summary>
internal sealed class ProviderCenter
{
    private const string Claude = ProviderSettings.Claude;
    private readonly AiModels models;
    private readonly AppSettings live;
    private ProviderConfig? baseline;
    private CodexMark? baselineAccount;
    private Func<string?>? saveFailure;
    private bool syncing;

    public ProviderCenter(AiModels models)
    {
        this.models = models;
        live = models.Settings;
        DraftSettings = live.MakeDraft();
        ClaudeStatus = new(models.Access.ClaudeStatus);
        Draft = new(models.Keys, models.Access);
        IsCatalogExpanded = !live.IsAIActivated;
        ClaudeStatus.CurrentPath = () => DraftSettings.ClaudePath;
        // A path typed waits for Re-check: only the saved one is checked without asking.
        ClaudeStatus.MayCheckWithoutAsking = path => path == live.ClaudePath.Trim();
        ObserveDraft();
        Draft.Changed += Notify;
        ClaudeStatus.Changed += Notify;
        models.Changed += Notify;
        models.Access.AccountChanged += OnAccountChanged;
        live.PropertyChanged += OnLiveChanged;
    }
    public void Detach()
    {
        CleanupOnClose();
        Draft.Changed -= Notify; ClaudeStatus.Changed -= Notify; models.Changed -= Notify;
        models.Access.AccountChanged -= OnAccountChanged; live.PropertyChanged -= OnLiveChanged;
        DraftSettings.PropertyChanged -= OnDraftChanged;
        Draft.Detach();
    }

    public AiModels Models => models;
    public AppSettings DraftSettings { get; private set; }
    public ProviderDraft Draft { get; }
    public ClaudeStatusModel ClaudeStatus { get; }
    public string? InspectedId { get; private set; }
    public ProviderCatalogEntry? InspectedEntry => InspectedId is { } id ? ProviderCatalog.Entry(id) : null;
    public bool IsCatalogExpanded { get; set; }
    public ProviderCatalogPath? FocusedPath { get; set; }
    public DiscardAction? PendingDiscard { get; private set; }
    /// <summary>Why the last save or use stopped, in the interface language of now.</summary>
    public string? SaveError => saveFailure?.Invoke();
    public event Action? Changed;
    public event Action? CloseWindow;
    public event Action<SettingsSection>? SwitchSection;
    private void Notify() => Changed?.Invoke();

    private void ObserveDraft() { DraftSettings.PropertyChanged += OnDraftChanged; Draft.Observe(DraftSettings); }
    private void OnDraftChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (!syncing) Notify(); }
    private void OnLiveChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.Model) or nameof(AppSettings.AiActivationState) or nameof(AppSettings.ProviderBaseUrls) or nameof(AppSettings.ProviderImageModes)
            or nameof(AppSettings.ProviderModels) or nameof(AppSettings.Effort) or nameof(AppSettings.CodexEfforts) or nameof(AppSettings.ClaudePath)) FollowSaved();
        Notify();
    }
    private void OnAccountChanged() { if (HasConflictingSavedChange) FollowSaved(); Notify(); }

    /// <summary>The window became active: another account may have signed in meanwhile (a browser, a terminal).</summary>
    public void Revalidate() { Draft.RevalidateAccount(); OnAccountChanged(); }

    // ---- Lists

    public ProviderCatalogEntry? ActiveEntry => live.IsAIActivated ? ProviderCatalog.Entry(live.ProviderId()) : null;
    public IReadOnlyList<ProviderCatalogEntry> OtherConnections => [.. ProviderCatalog.Entries.Where(e => models.Evidence(e.Id) is not (null or ProviderEvidence.Active))];

    public bool Hide(string id)
    {
        bool done = InspectedId != id && models.Evidence(id) is not (null or ProviderEvidence.Active) && models.HideProvider(id);
        Notify();
        return done;
    }
    public void Restore(string id) { if (models.IsProviderHidden(id)) { models.RestoreProvider(id); Notify(); } }

    /// <summary>Configuration, session and test stay apart: "configured" is complete data, not that it works; only a positive check
    /// of Claude Code's or ChatGPT's session says ready.</summary>
    public ProviderRowStatus RowStatus(ProviderCatalogEntry entry)
    {
        bool active = live.IsActiveProvider(entry.Id);
        var preset = entry.Preset;
        var model = preset is null ? null : live.CurrentModel(preset);
        var detail = preset is null ? $"{ModelChoice.DisplayNameOf(live.UsesClaudeCode() ? live.Model : live.ProviderModels.GetValueOrDefault(Claude) ?? "sonnet")} · {entry.LocalizedSummary}"
            : string.IsNullOrEmpty(model) ? entry.LocalizedSummary : $"{ModelChoice.ShortName(model, preset)} · {entry.LocalizedSummary}";
        ProviderRowStatus Say(string key, Tone tone, bool prominent = false) => new(L10n.Tr(key), detail, tone, prominent);
        ProviderRowStatus Unchecked() => Say(models.Evidence(entry.Id) switch
        {
            ProviderEvidence.Configured => "provider.status.configured", ProviderEvidence.Detected => "provider.status.detected", _ => "provider.status.not_checked",
        }, Tone.Neutral);

        if (models.IsProviderHidden(entry.Id)) return Say("provider.status.hidden", Tone.Neutral);
        if (preset is null)
        {
            if (ClaudeStatus.StatusFor(live.ClaudePath) is not { } s) return active ? Say("provider.status.active", Tone.Accent, true) : Unchecked();
            return !s.IsInstalled ? Say("settings.claude.not_installed", Tone.Warning, active) : !s.LoggedIn ? Say("settings.claude.not_signed_in", Tone.Warning, active)
                : Say(active ? "provider.status.active" : "provider.status.ready", Tone.Positive, active);
        }
        if (preset.Backend == ModelBackend.Codex)
        {
            if (models.Access.CodexStatus() is not { } s) return active ? Say("codex.status.check", Tone.Warning, true) : Unchecked();
            return s.IsChatGpt() ? Say(active ? "provider.status.active" : "codex.status.chatgpt", Tone.Positive, active) : new(s.Title(), detail, Tone.Warning, true);
        }
        if (preset.Backend == ModelBackend.OpenCode) return active ? Say("provider.status.active", Tone.Accent, true) : Unchecked();

        // A key that can't be read or belongs to another address stops every request: repair first.
        var key = preset.UsesSavedKey ? models.KeyStatus(preset) : KeyStates.Absent;
        if (key.BlocksRequests()) return Say("provider.status.key_attention", Tone.Warning, true);
        var evidence = models.Evidence(preset.Id);
        var missing = active ? Tone.Warning : Tone.Neutral;
        if (preset.IsLocal && evidence is null) return Say("provider.status.local", Tone.Neutral);
        if (live.NeedsBaseUrl(preset)) return Say("provider.status.needs_url", missing, active);
        if (live.RequiresApiKey(preset) && key.IsAbsent()) return Say("provider.status.needs_key", missing, active);
        if (string.IsNullOrEmpty(model)) return Say("provider.status.needs_model", active || !preset.IsLocal ? Tone.Warning : Tone.Neutral, active);
        return active ? Say("provider.status.active", Tone.Positive, true) : evidence == ProviderEvidence.Configured ? Say("provider.status.configured", Tone.Positive) : Say("provider.status.not_configured", Tone.Neutral);
    }

    // ---- The draft

    public bool HasUnsavedChanges
    {
        get
        {
            if (InspectedId is not { } id) return false;
            // Compared with what the draft started from: a change saved elsewhere is no edit of this draft.
            if ((baseline ?? ProviderConfig.Of(live, id)) is not { } start || ProviderConfig.Of(DraftSettings, id) is not { } now) return false;
            if (id == Claude) return now != start;
            return Draft.HasPendingKeyChange || Draft.CustomModel.Trim().Length > 0 || now != start || Draft.UrlText.Trim() != start.BaseUrl.Trim();
        }
    }
    /// <summary>The provider was saved elsewhere since the draft started, or another Codex account signed in.</summary>
    public bool HasConflictingSavedChange => InspectedId is { } id && baseline is not null
        && (ProviderConfig.Of(live, id) != baseline || baselineAccount is { } account && !account.Continues(models.Access.CodexMark()));
    public bool IsInspectingActive => InspectedId is { } id && live.IsActiveProvider(id);
    public string DraftModelName => InspectedId is not { } id ? "" : id == Claude ? ModelChoice.DisplayNameOf(DraftSettings.Model) : ModelPreset.Preset(id) is { } p ? DraftSettings.CurrentModel(p) : "";
    public AIImageSupportSummary? ImageSupport => InspectedId is not { } id ? null : id == Claude ? AIImageSupportSummary.Evaluate(id, DraftSettings.Model, "automatic")
        : ModelPreset.Preset(id) is { } p ? AIImageSupportSummary.Evaluate(id, DraftModelName, DraftSettings.ImageMode(p).RawValue()) : null;
    private bool HasValidUrl => InspectedEntry?.Preset is not { AllowsCustomBaseURL: true } p || Draft.UrlText.Trim() is var t && (t.Length == 0 || t == live.StoredBaseUrl(p.Id).Trim() || ProviderSettings.ParseBaseUrl(t) is not null);
    public bool IsDraftClaudeReady => DraftSettings.ApiPreset() is null && ClaudeStatus.IsReadyFor(DraftSettings.ClaudePath);

    /// <summary>The draft with the address as typed.</summary>
    private AppSettings Candidate()
    {
        if (InspectedEntry?.Preset is not { AllowsCustomBaseURL: true } p || DraftSettings.StoredBaseUrl(p.Id) == Draft.UrlText.Trim()) return DraftSettings;
        var copy = DraftSettings.MakeDraft();
        copy.SetBaseUrl(Draft.UrlText, p);
        return copy;
    }

    public DraftIssue? CommitIssue() => CommitIssue(IsInspectingActive);
    public DraftIssue? CommitIssue(bool activating) => InspectedEntry?.Preset is { } p ? Draft.CommitIssue(p, Candidate(), live, activating, models.IsConnectionInUse) : null;

    /// <summary>What keeps the draft's model from being used, or null.</summary>
    private string? ActivationBlocker()
    {
        if (InspectedId is not { } id) return "";
        if (!HasValidUrl) return L10n.Tr("provider.ui.base_url_error");
        if (id == Claude) return IsDraftClaudeReady ? null : ClaudeStatus.IsChecking ? L10n.Tr("settings.claude.checking")
            : ClaudeStatus.Current is not { } s ? L10n.Tr("settings.claude.not_checked") : L10n.Tr(s.IsInstalled ? "app.hint.claude_signed_out" : "app.hint.claude_missing");
        var p = ModelPreset.Preset(id)!;
        var candidate = Candidate();
        if (Draft.LocalIssue(p, candidate, live) is { } local) return local.Message;
        if (Draft.SetupProblem(p, candidate, true) is { } problem) return problem;
        return p.Backend == ModelBackend.Codex && models.Access.CodexStatus() is var status && !status.IsChatGpt() ? status?.Title() ?? L10n.Tr("codex.status.not_checked") : null;
    }
    public bool CanActivate => InspectedId is not null && ActivationBlocker() is null;
    /// <summary>Like CanActivate, except that the active provider's key may be removed: it stays selected, and the bar asks for a
    /// key before anything is sent.</summary>
    public bool CanCommit => CanActivate || IsInspectingActive && Draft.Staged is StagedKeyDecision.Remove && HasValidUrl && InspectedEntry?.Preset is { } p
        && Candidate() is var c && Draft.LocalIssue(p, c, live) is null && c.ProviderSetupProblem(p, c.CurrentModel(p), true) is null;

    public void SetClaudePath(string path) { if (InspectedId == Claude && DraftSettings.ClaudePath != path) { DraftSettings.ClaudePath = path; ClaudeStatus.PathChanged(); } }
    public void SetModel(string id) { if (InspectedId is not null && DraftSettings.Model != id) DraftSettings.SetModel(id); }
    /// <summary>Stores the address as typed in the draft, so the list and the test use what the field shows.</summary>
    public bool SyncUrl() => InspectedEntry?.Preset is not { AllowsCustomBaseURL: true } p || DraftSettings.SetBaseUrl(Draft.UrlText, p);

    // ---- Navigation

    public void Inspect(string id)
    {
        if (ProviderCatalog.Entry(id) is null || InspectedId == id) return;
        if (HasUnsavedChanges) { Ask(new(DiscardKind.NavigateAI, Target: SettingsAITarget.Provider(id))); return; }
        Open(id);
    }
    private void Open(string id)
    {
        saveFailure = null;
        CancelOwnSelection();
        ClaudeStatus.CancelCheck();
        InspectedId = id;
        SyncDraft();
        if (id == Claude) { Draft.CancelPending(); ClaudeStatus.Recheck(); } // Afresh: an older result never activates.
        else if (ModelPreset.Preset(id) is { } p) Draft.Reset(p, DraftSettings);
        Notify();
    }
    private void Ask(DiscardAction action) { PendingDiscard = action; Notify(); }
    public void BackToHub() { if (HasUnsavedChanges) Ask(new(DiscardKind.BackToHub)); else DiscardToHub(); }

    /// <summary>Asked for from outside (the bar, a hint). Unsaved changes are asked about, also of the same provider.</summary>
    public void Navigate(SettingsAITarget target)
    {
        if (HasUnsavedChanges) { Ask(new(DiscardKind.NavigateAI, Target: target)); return; }
        if (target.Kind == SettingsAITargetKind.Provider && InspectedId == target.ProviderId) { saveFailure = null; if (HasConflictingSavedChange) FollowSaved(); Notify(); return; }
        Go(target);
    }
    private void Go(SettingsAITarget target)
    {
        if (target is { Kind: SettingsAITargetKind.Provider, ProviderId: { } id } && ProviderCatalog.Entry(id) is not null) { Open(id); return; }
        if (target.Kind != SettingsAITargetKind.Overview) (IsCatalogExpanded, FocusedPath) = (target.Kind == SettingsAITargetKind.Catalog, null);
        DiscardToHub();
    }
    /// <summary>False: asked first; the section stays.</summary>
    public bool MayLeaveSection(SettingsSection to)
    {
        if (HasUnsavedChanges) { Ask(new(DiscardKind.SwitchSection, to)); return false; }
        LeaveSection();
        return true;
    }
    private void LeaveSection() { CancelOwnSelection(); DiscardToHub(); ClaudeStatus.Reset(); }
    public bool MayClose()
    {
        if (HasUnsavedChanges) { Ask(new(DiscardKind.CloseWindow)); return false; }
        return true;
    }
    public void CleanupOnClose() { PendingDiscard = null; LeaveSection(); }
    public void KeepEditing() { PendingDiscard = null; Notify(); }
    public void ConfirmDiscard()
    {
        if (PendingDiscard is not { } a) return;
        PendingDiscard = null;
        switch (a.Kind)
        {
            case DiscardKind.CloseWindow: CleanupOnClose(); CloseWindow?.Invoke(); break;
            case DiscardKind.SwitchSection: LeaveSection(); SwitchSection?.Invoke(a.Section); break;
            case DiscardKind.NavigateAI: Go(a.Target!); break;
            default: DiscardToHub(); break;
        }
    }
    private void DiscardToHub()
    {
        saveFailure = null;
        InspectedId = null;
        FocusedPath = null;
        Draft.CancelPending();
        ClaudeStatus.CancelCheck();
        SyncDraft();
        Notify();
    }

    private bool ownsSelection;
    /// <summary>A quick choice started here; leaving the window or section ends only that one.</summary>
    public async Task<string?> SelectAsync(string id)
    {
        CancelOwnSelection();
        ownsSelection = true;
        try { return await models.SelectAsync(id, () => ownsSelection = false); }
        catch (OperationCanceledException) { return null; }
        finally { if (models.CheckingModelId is null) ownsSelection = false; }
    }
    private void CancelOwnSelection() { if (ownsSelection) { ownsSelection = false; models.CancelSelection(); } }

    private void SyncDraft()
    {
        syncing = true;
        DraftSettings.PropertyChanged -= OnDraftChanged;
        DraftSettings = live.MakeDraft();
        if (InspectedId is { } id)
        {
            DraftSettings.SelectProvider(id);
            if (live.ProviderId() == id) DraftSettings.SetModel(live.Model);
        }
        baseline = InspectedId is { } b ? ProviderConfig.Of(live, b) : null;
        baselineAccount = InspectedEntry?.Preset?.Backend == ModelBackend.Codex ? models.Access.CodexMark() : null;
        ObserveDraft();
        syncing = false;
        ClaudeStatus.PathChanged();
    }
    /// <summary>A change saved elsewhere while nothing is edited here: the draft takes it. A draft with edits stays as it is, and a
    /// save then stops.</summary>
    private void FollowSaved()
    {
        if (committing || HasUnsavedChanges) return;
        var before = baseline;
        SyncDraft();
        if (InspectedEntry?.Preset is not { } p || before is null || baseline == before) return;
        if (before.BaseUrl != baseline!.BaseUrl) Draft.Reset(p, DraftSettings); else Draft.ModelOptionsChanged();
    }

    // ---- Saving

    private bool committing;
    private bool Fail(string key) { saveFailure = () => L10n.Tr(key); Notify(); return false; }
    private bool Fail(DraftIssue issue, bool activating) { saveFailure = () => (CommitIssue(activating) ?? issue).Message; Notify(); return false; }

    /// <summary>Saves the inspected provider without using it.</summary>
    public bool Save() => Commit(false);
    /// <summary>Saves it and makes its model the active one.</summary>
    public bool SaveAndUse() => Commit(true);

    private bool Commit(bool activating)
    {
        if (InspectedId is not { } id) return false;
        if (models.IsConnectionInUse(id) || activating && models.IsConnectionInUse(live.ProviderId())) return Fail("provider.key.in_use");
        if (activating && models.ActivationBusyProblem() is not null) return Fail("local_cmd.busy_task");
        Draft.RevalidateAccount();
        // Saved values are never replaced by the older ones still in the draft.
        if (HasConflictingSavedChange) { FollowSaved(); return Fail("provider.detail.changed_elsewhere"); }
        saveFailure = null;
        if (CommitIssue(activating) is { } issue) return Fail(issue, activating);
        // Activated meanwhile: saving the service in use is "Save and use", never done silently.
        if (!activating && IsInspectingActive) return Fail("provider.detail.changed_elsewhere");
        var preset = InspectedEntry?.Preset;
        if (preset is not null && Draft.CustomModel.Trim() is { Length: > 0 } typed) { DraftSettings.SetModel(ModelChoice.ApiId(preset, typed)); Draft.CustomModel = ""; }
        if (!SyncUrl()) return Fail("provider.ui.base_url_error");
        if (activating && !CanCommit) { saveFailure = ActivationBlocker; Notify(); return false; }
        // With the model and address as they are now, right before the first write.
        if (CommitIssue(activating) is { } late) return Fail(late, activating);
        committing = true;
        try { if (!Write(id, preset, activating)) return false; }
        finally { committing = false; }
        if (!activating) models.MarkProviderSaved(id);
        saveFailure = null;
        SyncDraft();
        if (preset is not null) Draft.Reset(preset, DraftSettings);
        Notify();
        return true;
    }
    private bool Write(string id, ModelPreset? p, bool activating)
    {
        var model = DraftSettings.Model;
        if (p is null)
        {
            live.Effort = DraftSettings.Effort;
            live.ClaudePath = DraftSettings.ClaudePath.Trim();
        }
        else
        {
            // The key with its address first: a refusal leaves the old pair and every setting.
            if (Draft.CommitKey(p, DraftSettings) is { } change && change != APIKeyChange.Done) return Fail(new(DraftIssueKind.KeyChangeFailed, Change: change), activating);
            if (p.AllowsCustomBaseURL && !live.SetBaseUrl(DraftSettings.StoredBaseUrl(id), p)) return Fail("provider.ui.base_url_error");
            live.SetImageMode(DraftSettings.ImageMode(p), p);
            if (p.Backend == ModelBackend.Codex && DraftSettings.ReasoningEffort(model) is { Length: > 0 } level) live.SetReasoningEffort(level, model);
        }
        if (activating) return models.Activate(model) || Fail("local_cmd.busy_task");
        live.SetRememberedModel(p is null ? model : ModelChoice.ApiModel(model), id);
        return true;
    }
}
