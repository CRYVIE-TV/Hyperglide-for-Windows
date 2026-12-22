using Hyperglide.Backends;
namespace Hyperglide.Settings;

/// <summary>A confirmed decision about the saved key, written only when the draft is saved. AllowAddress covers exactly the
/// pair of addresses the user saw.</summary>
internal abstract record StagedKeyDecision
{
    public sealed record Remove : StagedKeyDecision;
    public sealed record AllowAddress(KeyBinding? Saved, KeyBinding Target) : StagedKeyDecision;
}

internal enum DraftIssueKind { InUse, InvalidAddress, NoAddress, KeyNeedsDecision, TypedKeyForAnotherAddress, AccessDenied, NotReady, KeyChangeFailed }
/// <summary>Why a draft can't be saved or used yet. Holds no key.</summary>
internal sealed record DraftIssue(DraftIssueKind Kind, string? Text = null, KeyBinding? From = null, KeyBinding? To = null, APIKeyChange? Change = null)
{
    public static DraftIssue NotReady(string text) => new(DraftIssueKind.NotReady, text);
    public string Message => Kind switch
    {
        DraftIssueKind.InUse => L10n.Tr("provider.key.in_use"),
        DraftIssueKind.InvalidAddress => L10n.Tr("provider.ui.base_url_error"),
        DraftIssueKind.NoAddress => L10n.Tr("provider.key.no_address"),
        DraftIssueKind.KeyNeedsDecision => From is null ? L10n.Format("provider.key.unknown_address.detail", To!.Address) : L10n.Format("provider.key.other_address.detail", From.Address, To!.Address),
        DraftIssueKind.TypedKeyForAnotherAddress => From is null ? L10n.Tr("provider.key.no_address") : L10n.Format("provider.key.other_address.detail", From.Address, To!.Address),
        DraftIssueKind.KeyChangeFailed => Change?.Problem() ?? L10n.Tr("provider.ui.keychain_save_failed"),
        _ => Text ?? "",
    };
}

internal enum ModelListState { NotChecked, Loading, Unavailable, Empty, NoModel, ModelMissing, Listed, Confirmed }
/// <summary>What the current list of a local server or OpenCode says about the draft's model. Text: the server's message, or
/// the model. Listed means it may answer; Confirmed that a test of exactly this model got text back once.</summary>
internal sealed record LocalModelAvailability(ModelListState State, string? Text = null)
{
    /// <summary>What to tell the user with the next step; null while the model may be used.</summary>
    public string? Message(string presetId)
    {
        var title = ModelPreset.Preset(presetId)?.LocalizedTitle ?? presetId;
        var server = presetId == ModelPreset.Ollama.Id ? "ollama" : "lmstudio";
        bool openCode = presetId == ModelPreset.Opencode.Id;
        return State switch
        {
            ModelListState.NotChecked => L10n.Format("provider.local.not_checked", title),
            ModelListState.Loading => L10n.Format("provider.local.loading", title),
            ModelListState.Unavailable => Text,
            ModelListState.Empty => L10n.Tr(openCode ? "provider.opencode.empty_list" : "provider.local.empty_list." + server),
            ModelListState.NoModel => L10n.Tr("provider.local.no_model"),
            ModelListState.ModelMissing => L10n.Format(openCode ? "provider.opencode.model_missing" : "provider.local.model_missing." + server, Text),
            _ => null,
        };
    }
}

/// <summary>What the editor of one provider holds and nothing else has: the typed key, a staged key decision, the typed
/// address and model id, the model list and the last test. Tests and lists run from here without writing anything; the
/// key reaches Windows only through CommitKey. Starts over with every provider, so nothing carries over.</summary>
internal sealed class ProviderDraft
{
    private readonly BackendAccess access;
    private readonly APIKeyStore keys;
    private AppSettings? observed;
    private string observedUrl = "";
    private ulong observedRevision, stagedRevision, optionsRevision;
    private CancellationTokenSource? testing, listing;
    private bool clearing;
    private string keyText = "", urlText = "", customModel = "";
    // Kept with the account they were made under; gone as soon as another one shows.
    private (CodexMark? Codex, OpenCodeMark? OpenCode) heldAccount;
    private IReadOnlyList<string> listed = [];
    private string? listMessage, interruption;
    private ModelListingReason? listReason;
    private Uri? listServer;
    private ModelConnectionTest? testOutcome;
    private string? testModel;

    public ProviderDraft(APIKeyStore keys, BackendAccess access)
    {
        (this.keys, this.access) = (keys, access);
        keys.Changed += OnKeysChanged;
        access.AccountChanged += RevalidateAccount;
    }
    public void Detach()
    {
        keys.Changed -= OnKeysChanged;
        access.AccountChanged -= RevalidateAccount;
        if (observed is not null) observed.PropertyChanged -= OnDraftChanged;
        CancelPending();
    }

    public event Action? Changed;
    private void Notify() => Changed?.Invoke();
    private ModelPreset? Preset => ModelPreset.Preset(PresetId);
    public string PresetId { get; private set; } = "";

    // ---- What is typed

    /// <summary>A new key, not saved. It belongs to the address in the field when typing began; another address drops it.</summary>
    public string KeyText
    {
        get => keyText;
        set
        {
            if (value == keyText) return;
            bool wasEmpty = keyText.Trim().Length == 0;
            keyText = value;
            if (clearing) return;
            if (value.Trim().Length == 0) KeyTextAddress = null;
            else { Staged = null; if (wasEmpty) KeyTextAddress = Binding(urlText); }
            ConnectionChanged();
        }
    }
    public KeyBinding? KeyTextAddress { get; private set; }
    public bool HasKeyText => keyText.Trim().Length > 0;
    public string UrlText
    {
        get => urlText;
        set
        {
            if (value == urlText) return;
            urlText = value;
            if (clearing) return;
            if (Staged is StagedKeyDecision.AllowAddress a && Binding(value) != a.Target) { Staged = null; ConnectionChanged(); }
            DropTypedKeyIfMoved(Binding(value));
            Notify();
        }
    }
    public string CustomModel { get => customModel; set { if (customModel == value) return; customModel = value; Notify(); } }
    public StagedKeyDecision? Staged { get; private set; }
    /// <summary>The outcome of the last attempt to change the key.</summary>
    public APIKeyChange? KeyChange { get; set; }
    public bool HasPendingKeyChange => HasKeyText || Staged is not null;

    public void Reset(ModelPreset preset, AppSettings settings)
    {
        CancelPending();
        PresetId = preset.Id;
        heldAccount = Account();
        clearing = true;
        urlText = observedUrl = settings.StoredBaseUrl(preset.Id);
        clearing = false;
        (listed, listMessage, listReason, testOutcome, testModel) = ([], null, null, null, null);
        observedRevision = keys.CredentialRevision(preset.Id);
        Notify();
    }
    /// <summary>Ends tests and lists, and forgets the typed key and any staged decision.</summary>
    public void CancelPending()
    {
        End(ref testing); End(ref listing);
        ClearKeyText();
        (Staged, KeyChange, listServer, interruption) = (null, null, null, null);
        customModel = "";
        Notify();
    }
    private static void End(ref CancellationTokenSource? c) { var was = c; c = null; was?.Cancel(); }
    private void ClearKeyText() { clearing = true; keyText = ""; clearing = false; KeyTextAddress = null; }

    // ---- The list and the test

    public IReadOnlyList<string> Models => AccountUnchanged ? listed : [];
    public string? ListError => interruption is not null ? L10n.Tr(interruption) : AccountUnchanged ? listMessage : null;
    /// <summary>A refusal holds until a list goes through or the connection changes.</summary>
    public ModelListingReason? ListFailure => AccountUnchanged ? listReason : null;
    /// <summary>The address of the latest list, while it counts.</summary>
    public Uri? ListServer => AccountUnchanged ? listServer : null;
    public bool IsListing => listing is not null;
    public bool IsTesting(string model) => testing is not null && testModel == model.Trim();
    public ModelConnectionTest? TestResult(string model) => AccountUnchanged && testModel == model.Trim() ? testOutcome : null;
    public bool ListWasCancelled { get; private set; }

    /// <summary>One short request with the draft as it is now, on request only.</summary>
    public async Task TestAsync(AppSettings settings)
    {
        if (Preset is not { } p) return;
        HTTPModelConfig? config;
        try { config = AiModels.Config(settings, ModelChoice.ApiId(p, settings.CurrentModel(p)), RequestKey(p, settings)); }
        catch (UserFacingException) { return; } // The key's own row says why.
        if (config is null) return;
        RevalidateAccount();
        interruption = null;
        End(ref testing);
        var mine = testing = new();
        var (id, model, options, account) = (PresetId, config.Model.Trim(), optionsRevision, Account());
        (testOutcome, testModel) = (null, model);
        Notify();
        await Task.Yield();
        if (testing != mine || !MayStillSend(id, account)) return;
        ModelConnectionTest outcome;
        try { outcome = await access.Test(config, mine.Token); }
        catch (OperationCanceledException) { if (testing == mine) ClearTest(); return; }
        if (testing != mine || PresetId != id || testModel != model || optionsRevision != options) return;
        if (!AcceptReply(account, !outcome.Ok)) return;
        testing = null;
        testOutcome = outcome;
        Notify();
    }
    public void ClearTest() { End(ref testing); (testOutcome, testModel) = (null, null); Notify(); }

    /// <summary>Lists the models for the draft, on request only. onLoaded runs only for the draft that asked.</summary>
    public async Task ListAsync(AppSettings settings, Action<IReadOnlyList<string>>? onLoaded = null)
    {
        if (Preset is not { } p) return;
        string key;
        try { key = RequestKey(p, settings); }
        catch (UserFacingException e) { StopList(e.Message); return; } // Refused here, not by the server.
        if (AiModels.Config(settings, ModelChoice.ApiId(p, settings.CurrentModel(p)), key) is not { } config) return;
        RevalidateAccount();
        interruption = null;
        ListWasCancelled = false;
        End(ref listing);
        var mine = listing = new();
        var (id, account) = (PresetId, Account());
        listServer = config.BaseURL;
        if (listReason != ModelListingReason.AccessDenied) (listMessage, listReason) = (null, null);
        Notify();
        await Task.Yield();
        if (listing != mine || !MayStillSend(id, account)) return;
        try
        {
            var names = await access.ListModels(config, p.ModelsURL, mine.Token);
            if (listing != mine || PresetId != id || !AcceptReply(account)) return;
            (listed, listReason) = (names, null);
            listMessage = names.Count == 0 && !NeedsCurrentList(p) ? L10n.Format("provider.ui.no_models_listed", config.ProviderName) : null;
            listing = null;
            onLoaded?.Invoke(names);
        }
        catch (Exception e)
        {
            if (listing != mine || PresetId != id) return;
            if (e is OperationCanceledException) { CancelList(); return; }
            if (!AcceptReply(account, true)) return;
            listing = null;
            RecordListFailure(UserFacingException.Describe(e), e is ModelListingException l ? l.Reason : ModelListingReason.Other);
        }
        Notify();
    }
    public void CancelList() { StopList(L10n.Tr("provider.ui.refresh_cancelled")); ListWasCancelled = true; Notify(); }
    private void StopList(string message)
    {
        End(ref listing);
        (listServer, interruption) = (null, null);
        RecordListFailure(message, ModelListingReason.Other);
        Notify();
    }
    /// <summary>Only the server's own refusal replaces a refusal: a cancel, a timeout or a 404 proves nothing about the key. A
    /// refusal also outdates a test from before it.</summary>
    private void RecordListFailure(string message, ModelListingReason reason)
    {
        if (listReason == ModelListingReason.AccessDenied && reason != ModelListingReason.AccessDenied) return;
        (listMessage, listReason) = (message, reason);
        if (reason == ModelListingReason.AccessDenied) ClearTest();
    }

    /// <summary>Another address, key or account: neither the list nor the test says anything about it.</summary>
    public void ConnectionChanged()
    {
        End(ref testing); End(ref listing);
        (listed, listMessage, listReason, listServer, testOutcome, testModel) = ([], null, null, null, null, null);
        ListWasCancelled = false;
        heldAccount = Account();
        Notify();
    }
    /// <summary>The model or an option changed: only the test is about another choice.</summary>
    public void ModelOptionsChanged() { optionsRevision++; ClearTest(); }

    // ---- Account

    private (CodexMark? Codex, OpenCodeMark? OpenCode) Account() => Preset?.Backend switch
    {
        ModelBackend.Codex => (access.CodexMark(), null), ModelBackend.OpenCode => (null, access.OpenCodeSignIn()), _ => default,
    };
    private static bool Unverified((CodexMark? Codex, OpenCodeMark? OpenCode) a) => a.OpenCode is { IsKnown: false };
    private static bool SameAccount((CodexMark? Codex, OpenCodeMark? OpenCode) a, (CodexMark? Codex, OpenCodeMark? OpenCode) b, bool failed = false) =>
        !Unverified(a) && !Unverified(b) && (a == b || a.Codex is { } before && b.Codex is { } after && before.Continues(after, failed));
    private bool AccountUnchanged => Account() is var now && now == heldAccount && !Unverified(now);

    /// <summary>Another account signed in, or may have: the list and the test go. Nothing is asked again by itself.</summary>
    public void RevalidateAccount()
    {
        if (PresetId.Length == 0 || SameAccount(heldAccount, Account())) { Notify(); return; }
        bool interrupted = listing is not null || testing is not null;
        ConnectionChanged();
        if (interrupted) NoteInterruption();
    }
    private void NoteInterruption() { interruption = Unverified(Account()) ? "provider.opencode.account_unverified" : "provider.account.changed_during_check"; Notify(); }
    private bool MayStillSend(string id, (CodexMark?, OpenCodeMark?) started)
    {
        if (PresetId != id) return false;
        if (Account() is var now && now == started && !Unverified(now)) return true;
        ConnectionChanged(); NoteInterruption();
        return false;
    }
    private bool AcceptReply((CodexMark?, OpenCodeMark?) started, bool failed = false)
    {
        var now = Account();
        if (!SameAccount(started, now, failed)) { ConnectionChanged(); NoteInterruption(); return false; }
        interruption = null;
        if (now == heldAccount) return true;
        (listed, listMessage, listReason, testOutcome, heldAccount) = ([], null, null, null, now);
        return true;
    }

    // ---- Local servers and OpenCode

    /// <summary>Providers whose model must be on the list they give now.</summary>
    public static bool NeedsCurrentList(ModelPreset p) => p.IsLocal || p.Backend == ModelBackend.OpenCode;

    public LocalModelAvailability Availability(ModelPreset p, AppSettings settings)
    {
        if (!NeedsCurrentList(p) || p.Id != PresetId || ListServer is not { } server || server != settings.BaseUrl(p)) return new(ModelListState.NotChecked);
        if (IsListing) return new(ModelListState.Loading);
        if (ListFailure is not null && ListError is { } error) return new(ModelListState.Unavailable, error);
        if (Models.Count == 0) return new(ModelListState.Empty);
        var model = settings.CurrentModel(p);
        if (model.Length == 0) return new(ModelListState.NoModel);
        if (BackendAccess.ListedModel(p, model, Models) is not { } found) return new(ModelListState.ModelMissing, model);
        return new(TestResult(model) is { Ok: true, FirstTokenMs: not null } ? ModelListState.Confirmed : ModelListState.Listed, found);
    }

    /// <summary>The draft leaves the local connection in use as it is, so entering the editor asks the server nothing. Removing
    /// the key doesn't count as another connection.</summary>
    private bool KeepsActiveConnection(ModelPreset p, AppSettings draft, AppSettings? saved) =>
        saved is { IsAIActivated: true } && saved.ApiPreset()?.Id == p.Id && saved.BaseUrl(p) == draft.BaseUrl(p) && saved.CurrentModel(p) == draft.CurrentModel(p)
        && !HasKeyText && Staged is (null or StagedKeyDecision.Remove);

    public DraftIssue? LocalIssue(ModelPreset p, AppSettings settings, AppSettings? saved)
    {
        if (!NeedsCurrentList(p)) return null;
        var a = Availability(p, settings);
        if (a.State is ModelListState.Listed or ModelListState.Confirmed) return null;
        // OpenCode in use: only entering unchanged needs no list; a running or failed refresh stops it.
        bool undecided = a.State == ModelListState.NotChecked || p.Backend != ModelBackend.OpenCode && a.State is (ModelListState.Loading or ModelListState.Unavailable);
        if (undecided && KeepsActiveConnection(p, settings, saved)) return null;
        return DraftIssue.NotReady(a.Message(p.Id) ?? L10n.Format("provider.local.not_checked", p.LocalizedTitle));
    }

    // ---- The key of the draft

    public void StageRemoval()
    {
        ClearKeyText();
        (stagedRevision, Staged, KeyChange) = (keys.CredentialRevision(PresetId), new StagedKeyDecision.Remove(), null);
        ConnectionChanged();
    }
    /// <summary>The user agreed, with both addresses shown, that the key saved for one goes to the other.</summary>
    public bool StageAddressConsent(KeyBinding? saved, Uri address)
    {
        if (KeyBinding.Create(PresetId, address) is not { } target) return false;
        ClearKeyText();
        (stagedRevision, Staged, KeyChange) = (keys.CredentialRevision(PresetId), new StagedKeyDecision.AllowAddress(saved, target), null);
        ConnectionChanged();
        return true;
    }
    public void UndoDecision() { KeyChange = null; if (Staged is null) return; Staged = null; ConnectionChanged(); }

    private void DropTypedKeyIfMoved(KeyBinding? to)
    {
        if (!HasKeyText || to == KeyTextAddress) return;
        ClearKeyText();
        ConnectionChanged();
    }
    /// <summary>Where requests go for an address as typed; an invalid one is none, not the preset's.</summary>
    private KeyBinding? Binding(string text)
    {
        if (Preset is not { } p) return null;
        var url = p.AllowsCustomBaseURL && text.Trim().Length > 0 ? ProviderSettings.ParseBaseUrl(text) : ProviderSettings.IsGeneric(p) ? null : p.BaseURL;
        return url is null ? null : KeyBinding.Create(PresetId, url);
    }
    /// <summary>The decision is about the key there is now: another one saved meanwhile cancels it.</summary>
    private bool DecisionIsCurrent => keys.CredentialRevision(PresetId) == stagedRevision;
    private bool TypedKeyFits(Uri? address) => KeyTextAddress is { } to && address is not null && KeyBinding.Create(PresetId, address) == to;

    /// <summary>The state the key will have once the draft is saved.</summary>
    public APIKeyStatus KeyStatus(ModelPreset p, AppSettings settings)
    {
        var address = settings.KeyAddress(p);
        var saved = keys.Status(p.Id, address);
        if (!p.UsesSavedKey || p.Id != PresetId || saved.IsEnvironment()) return saved;
        if (HasKeyText) return TypedKeyFits(address) ? KeyStates.Present : KeyStates.OtherAddress(KeyTextAddress);
        if (Staged is null || !DecisionIsCurrent) return saved;
        if (Staged is StagedKeyDecision.Remove) return KeyStates.Absent;
        var consent = (StagedKeyDecision.AllowAddress)Staged;
        return address is not null && KeyBinding.Create(p.Id, address) == consent.Target && saved.IsOtherAddress() && saved.SavedFor() == consent.Saved ? KeyStates.Present : saved;
    }
    /// <summary>The key a test or a list of the draft sends. Throws for one that may not go there: nothing is sent then.</summary>
    private string RequestKey(ModelPreset p, AppSettings settings)
    {
        if (!p.UsesSavedKey || settings.KeyAddress(p) is not { } address) return "";
        var provider = settings.KeyProviderName(p);
        if (HasKeyText) return TypedKeyFits(address) ? keyText.Trim() : throw KeyStates.OtherAddressError(provider);
        if (Staged is not null && !DecisionIsCurrent) throw new HTTPModelSessionException(HTTPModelSessionErrorKind.ConnectionChanged);
        return Staged switch
        {
            StagedKeyDecision.Remove => "",
            StagedKeyDecision.AllowAddress a when KeyBinding.Create(p.Id, address) == a.Target => keys.RequestKey(p.Id, address, a.Saved, provider),
            _ => keys.RequestKey(p.Id, address, provider),
        };
    }
    public string? SetupProblem(ModelPreset p, AppSettings settings, bool trayHint) =>
        AiModels.SetupProblem(settings, p, settings.CurrentModel(p), KeyStatus(p, settings), trayHint);

    // ---- Following the draft settings and the key store

    public void Observe(AppSettings draft)
    {
        if (observed is not null) observed.PropertyChanged -= OnDraftChanged;
        observed = draft;
        observedUrl = PresetId.Length == 0 ? "" : draft.StoredBaseUrl(PresetId);
        draft.PropertyChanged += OnDraftChanged;
    }
    private void OnDraftChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.Model) or nameof(AppSettings.ProviderImageModes) or nameof(AppSettings.Effort) or nameof(AppSettings.CodexEfforts)) ModelOptionsChanged();
        else if (e.PropertyName == nameof(AppSettings.ProviderBaseUrls) && PresetId.Length > 0 && observed!.StoredBaseUrl(PresetId) is var next && next != observedUrl)
        {
            observedUrl = next;
            DropTypedKeyIfMoved(Binding(next));
            ConnectionChanged();
        }
    }
    private void OnKeysChanged()
    {
        if (PresetId.Length == 0) return;
        var now = keys.CredentialRevision(PresetId);
        if (now == observedRevision) { Notify(); return; }
        observedRevision = now;
        if (Staged is not null && !DecisionIsCurrent) Staged = null;
        ConnectionChanged();
    }

    // ---- Saving

    /// <summary>Why the draft can't be saved, or saved and used, now. Asked again right before every write.</summary>
    public DraftIssue? CommitIssue(ModelPreset p, AppSettings settings, AppSettings saved, bool activating, Func<string, bool> isInUse)
    {
        if (p.Id != PresetId) return DraftIssue.NotReady(L10n.Tr("provider.key.changed_meanwhile"));
        if (isInUse(p.Id)) return new(DraftIssueKind.InUse);
        if (p.AllowsCustomBaseURL && urlText.Trim().Length > 0 && ProviderSettings.ParseBaseUrl(urlText) is null && urlText.Trim() != saved.StoredBaseUrl(p.Id).Trim()) return new(DraftIssueKind.InvalidAddress);
        // The server refused this key or account: a model id typed by hand doesn't get around that, nor does using it, until
        // a list or a later test goes through or the connection changes.
        var model = settings.CurrentModel(p);
        if (ListFailure == ModelListingReason.AccessDenied && (activating || saved.CurrentModel(p) != model || customModel.Trim().Length > 0) && TestResult(model)?.Ok != true)
            return new(DraftIssueKind.AccessDenied, ListError ?? L10n.Tr("http.error.check_settings"));
        bool movesActive = saved.IsActiveProvider(p.Id) && saved.BaseUrl(p) != settings.BaseUrl(p);
        if (NeedsCurrentList(p) && (activating || movesActive) && LocalIssue(p, settings, saved) is { } issue) return issue;
        if (!p.UsesSavedKey) return null;
        var target = settings.KeyAddress(p) is { } address ? KeyBinding.Create(p.Id, address) : null;
        if (HasKeyText) return target is null ? new(DraftIssueKind.NoAddress) : KeyTextAddress == target ? null : new(DraftIssueKind.TypedKeyForAnotherAddress, From: KeyTextAddress, To: target);
        if (Staged is not null && !DecisionIsCurrent) return new(DraftIssueKind.KeyChangeFailed, Change: APIKeyChange.ChangedMeanwhile);
        if (Staged is StagedKeyDecision.AllowAddress a) return target == a.Target ? null : new(DraftIssueKind.KeyNeedsDecision, From: a.Saved, To: a.Target);
        if (Staged is not null || target is null || target == (saved.KeyAddress(p) is { } old ? KeyBinding.Create(p.Id, old) : null)) return null;
        // The new address alone would leave a key for the old one: the user decides what happens to it.
        var status = keys.Status(p.Id, settings.KeyAddress(p));
        return status.IsOtherAddress() ? new(DraftIssueKind.KeyNeedsDecision, From: status.SavedFor(), To: target) : null;
    }

    /// <summary>Writes the key change, if any, in one step before any setting. Null: nothing to write; anything but Done changed
    /// nothing and keeps the draft.</summary>
    public APIKeyChange? CommitKey(ModelPreset p, AppSettings settings)
    {
        if (!p.UsesSavedKey || p.Id != PresetId || !HasPendingKeyChange) return null;
        var address = settings.KeyAddress(p);
        var outcome = APIKeyChange.ChangedMeanwhile;
        if (HasKeyText) { if (TypedKeyFits(address)) outcome = keys.Save(keyText.Trim(), p.Id, address); }
        else if (!DecisionIsCurrent) { }
        else if (Staged is StagedKeyDecision.Remove) outcome = keys.Remove(p.Id);
        else if (Staged is StagedKeyDecision.AllowAddress a && address is not null && KeyBinding.Create(p.Id, address) == a.Target) outcome = keys.Allow(address, p.Id, a.Saved);
        KeyChange = outcome;
        if (outcome == APIKeyChange.Done) { ClearKeyText(); Staged = null; }
        Notify();
        return outcome;
    }
}
