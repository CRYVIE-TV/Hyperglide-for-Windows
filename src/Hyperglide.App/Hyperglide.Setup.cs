using Hyperglide.Platform;
using Hyperglide.Backends;
using Hyperglide.Core;
using Hyperglide.Settings;
namespace Hyperglide.App;

// Which model may start now, what the bar says when it may not, and the way to fix it.
internal sealed partial class Hyperglide : IModelStartState
{
    private readonly ModelStartGate startGate = new();
    private readonly APIConnectionPin pin = new();
    private ConnectionIdentity? lastSeenConnection;
    /// <summary>Counts hints: a check started before a newer one no longer owns it.</summary>
    private int hintRevision;
    private bool showsHint, showsCodexHint;
    private DateTime lastHintRefresh;

    string? IModelStartState.CheckingModelId => models.CheckingModelId;
    bool IModelStartState.IsAIActivated => settings.IsAIActivated;
    bool IModelStartState.IsActivationBusy => models.IsActivationBusy();
    string IModelStartState.ProviderId => settings.ProviderId();
    ModelPreset? IModelStartState.Preset => settings.ApiPreset();
    string? IModelStartState.SetupProblem => models.SelectedSetupProblem();
    APIKeyRepair? IModelStartState.KeyRepair(ModelPreset preset) => models.KeyRepair(preset);

    private ModelStartGate.Refusal? Refusal => startGate.Check(models.AgentSettings(), this);
    /// <summary>Nothing is launched or warmed up for a model that may not start.</summary>
    private bool ModelMayStart => settings.IsAIActivated && Refusal is null;
    private void PrewarmAgent() { if (ModelMayStart) agent.Prewarm(); }

    // ---- Configurations

    private ModelLaunchConfig? LaunchConfig(AgentSettings s) => ClaudeCLI.MakeLaunchConfig(s, SystemPrompt.Build(s.CustomInstructions, s.JarvisMode, Elevation.OperatesAdministratorWindows, features?.Prompt));
    private ModelLaunchConfig? ClaudeLaunchConfig() => LaunchConfig(models.AgentSettings());

    internal static HTTPModelConfig? ForAgent(HTTPModelConfig? config) => config is null ? null : config with { ExampleUser = SystemPrompt.ExampleUser, ExampleReply = SystemPrompt.ExampleReply };

    /// <summary>A new conversation takes the selected model; a running task keeps the server, key and model it began with.</summary>
    private HTTPModelConfig? SessionConfig()
    {
        var prompt = SystemPrompt.Build(settings.CustomInstructions, settings.AnswersAsJarvis, Elevation.OperatesAdministratorWindows, features?.Prompt);
        return pin.Config(settings.ApiPreset()?.Id, () => ForAgent(AiModels.Config(settings, settings.Model, "", prompt)),
            () => ForAgent(models.RequestConfig(settings.Model, prompt)), keys, session.IsLaunchingAPI, agent.Phase.IsBusy);
    }

    private HTTPModelConfig? SelectedConfig()
    {
        try { return models.RequestConfig(settings.Model); }
        catch (APIKeyAccessException) { return null; }
    }

    // ---- Checks

    private async Task RefreshStatusAsync()
    {
        try { await CheckStatusAsync(); }
        catch (Exception e) when (e is not OutOfMemoryException) { AppLog.Error("Status", e); }
    }

    private async Task CheckStatusAsync()
    {
        if (!settings.IsAIActivated)
        {
            RecordCheck(null);
            SetHint(L10n.Tr("app.hint.choose_ai"), L10n.Tr("bar.hint.choose_ai"), () => OpenAISetup(SettingsAITarget.Overview));
            return;
        }
        var model = settings.Model;
        if (settings.ApiPreset() is { } preset)
        {
            RecordCheck(null); // The key and address are asked again before every task.
            if (models.SelectedSetupProblem() is { } problem)
            {
                var repair = models.KeyRepair();
                SetHint(problem, repair is { } r ? Title(r) : null, repair is { } fix ? () => RepairKey(fix, preset.Id) : null);
                return;
            }
            if (preset.Backend == ModelBackend.Codex && SyncCodexHint()) return;
            SetHint(null);
            if (preset.Backend == ModelBackend.OpenCode)
            {
                int since = hintRevision;
                bool installed = await Task.Run(() => OpenCodeCLI.IsInstalled);
                if (disposed || settings.Model != model) return;
                if (!installed) ApplyCheck(L10n.Tr("app.hint.opencode_missing"), since);
                else if (ModelMayStart) session.WarmUp(); // Its first launch takes a moment.
            }
            else if (preset.IsLocal) await CheckLocalServerAsync(preset);
            return;
        }
        var path = settings.ClaudePath;
        int revision = hintRevision;
        var status = await ClaudeCLI.StatusAsync(path);
        // Another provider or path chosen meanwhile has its own hint.
        if (disposed || settings.Model != model || settings.ClaudePath != path || !settings.UsesClaudeCode()) return;
        ApplyCheck(!status.IsInstalled ? L10n.Tr("app.hint.claude_missing") : !status.LoggedIn ? L10n.Tr("app.hint.claude_signed_out") : null, revision);
    }

    /// <summary>A local server at its built-in address that isn't running gets a hint now, not an error on the first task.</summary>
    private async Task CheckLocalServerAsync(ModelPreset preset)
    {
        if (models.AutomaticLocalServerCheck() is not { } check || SelectedConfig() is not { } config) return;
        int since = hintRevision;
        try { await HTTPModelSession.ListModelsAsync(config); }
        catch (Exception e) when (e is ModelListingException or HttpRequestException or OperationCanceledException)
        {
            if (!disposed && models.AutomaticLocalServerCheck() == check) ApplyCheck(L10n.Format("app.hint.local_unreachable", preset.LocalizedTitle, e.Message), since);
        }
    }

    /// <summary>A late "not ready" never comes back over something newer; a late "ready" still clears what stood against the model.</summary>
    private void ApplyCheck(string? problem, int since)
    {
        bool latest = hintRevision == since;
        if (!latest && problem is not null) return;
        RecordCheck(problem);
        if (latest) SetHint(problem);
    }
    private void RecordCheck(string? problem) => startGate.RecordCheck(problem, models.AgentSettings());

    private void SetHint(string? text, string? title = null, Action? action = null)
    {
        hintRevision++;
        showsHint = text is not null;
        showsCodexHint = false;
        if (text is null) ShowNoSetupHint(); else panel.SetSetupHint(text, title, action);
    }
    private void ShowNoSetupHint()
    {
        if (microphoneProblem is { } other) panel.SetSetupHint(other.Text, other.Title, FollowWindowsMicrophone);
        else panel.SetSetupHint(null, null, null);
    }

    /// <summary>While a hint shows, checked again (at most every few seconds) when the bar opens or a task ends.</summary>
    private void RefreshHintIfStale()
    {
        if (!showsHint || DateTime.UtcNow - lastHintRefresh < TimeSpan.FromSeconds(5)) return;
        lastHintRefresh = DateTime.UtcNow;
        _ = RefreshStatusAsync();
    }

    // ---- Codex's account

    /// <summary>After a restart, the Codex model activated earlier is checked once; the bar shows the check and its Cancel.</summary>
    private bool CheckRestoredCodex()
    {
        if (!startGate.TakesRestoredCodexCheck(this)) return false;
        _ = Check();
        return true;
        async Task Check()
        {
            if (await SelectAsync(settings.Model) is { Problem: { } problem } && models.ActivationBusyProblem() is null) ShowCodexHint(problem);
        }
    }

    private void ShowCodexHint(string message)
    {
        SetHint(message, L10n.Tr("codex.status.check"), () => OpenAISetup(SettingsAITarget.Provider(ModelPreset.Codex.Id)));
        showsCodexHint = true;
    }

    /// <summary>"Check account" while it isn't confirmed; once it is, that hint goes, and only that one. True while shown.</summary>
    private bool SyncCodexHint()
    {
        if (Refusal is { Repair.Kind: ModelStartGate.RepairKind.CodexAccount } refusal) { ShowCodexHint(refusal.Message); return true; }
        if (showsCodexHint && CodexMedia.CurrentAccountBinding() is not null) SetHint(null);
        return false;
    }

    private void CodexAccountChanged()
    {
        ConnectionMayHaveChanged();
        if (settings.IsAIActivated && settings.ApiPreset()?.Backend == ModelBackend.Codex && (!showsHint || showsCodexHint)) SyncCodexHint();
    }

    // ---- Choosing and repairing

    /// <summary>Any activation follows a check that passed: an older "not ready" and its hint no longer stand.</summary>
    private void ModelActivated()
    {
        RecordCheck(null);
        SetHint(null);
        ConnectionMayHaveChanged(); // At once: a task may follow right away.
    }

    /// <summary>Another account or key of the same service, noticed between tasks: what was said with the earlier one leaves the bar.</summary>
    private void ConnectionMayHaveChanged()
    {
        if (agent.Phase.IsBusy) return;
        var now = models.AgentSettings().Connection;
        var before = lastSeenConnection;
        lastSeenConnection = now;
        if (before is not null && now is not null && before.Provider == now.Provider && !ConnectionIdentity.Continues(before, now)) agent.MayRepeatWhatIsShown();
    }

    private readonly record struct Choice(bool Cancelled, string? Problem);
    private async Task<Choice> SelectAsync(string modelId)
    {
        try { return new(false, await models.SelectAsync(modelId)); }
        catch (OperationCanceledException) { return new(true, null); }
        finally { if (!disposed) panel.SetModel(settings.BarModelId); }
    }

    /// <summary>A model picked in the bar or by a command: the previous one stays until the check confirms the new one. Null once active or cancelled.</summary>
    private async Task<string?> PickModelAsync(string modelId, bool fromCommand = false)
    {
        if (models.ActivationBusyProblem() is { } busy)
        {
            if (!fromCommand) panel.ShowLocalMessage(busy, true);
            panel.SetModel(settings.BarModelId);
            return busy;
        }
        if (modelId == AppSettings.UnselectedModelId) { OpenAISetup(SettingsAITarget.Overview); return null; }
        var choice = await SelectAsync(modelId);
        if (choice.Cancelled) return fromCommand ? L10n.Tr("local_cmd.msg.cancelled") : null;
        if (choice.Problem is not { } problem) return null;
        if (models.ActivationBusyProblem() is not null) { if (!fromCommand) panel.ShowLocalMessage(problem, true); }
        else
        {
            // Listening stops; words heard so far go into an empty field.
            var heard = panel.Heard;
            CancelVoiceForBlockedAI();
            if (heard is not null) panel.PreserveDraftIfEmpty(heard);
            ShowRepair(ModelStartGate.ChoiceRefusal(problem, ModelChoice.ApiPreset(modelId)?.Id, this));
        }
        return problem;
    }

    private static string Title(APIKeyRepair repair) => L10n.Tr(repair == APIKeyRepair.EnterKey ? "bar.hint.enter_key" : "bar.hint.retry_key");
    private void OpenAISetup(SettingsAITarget target) => settingsWindow.Show(SettingsSection.Ai, target);

    private void RepairKey(APIKeyRepair repair, string provider)
    {
        if (repair == APIKeyRepair.EnterKey) { OpenAISetup(SettingsAITarget.Provider(provider)); return; }
        keys.Retry(provider, ModelPreset.Preset(provider) is { } p ? settings.KeyAddress(p) : null);
        if (settings.ApiPreset()?.Id == provider) _ = RefreshStatusAsync(); else SetHint(null);
    }

    /// <summary>The agent may not start: nothing typed or said is lost, and nothing is sent again by itself once it is fixed.</summary>
    private void AISetupRequired(string instruction)
    {
        promise.Drop(); // Nothing was done that could be told of.
        if (agent.Phase.IsBusy) panel.NoteStopRequested(); // Refused after it had begun: it ends as Stopped, never as Done.
        CancelVoiceForBlockedAI();
        var refusal = Refusal;
        if (refusal?.Repair.Kind == ModelStartGate.RepairKind.WaitForCheck || refusal?.Repair.Kind == ModelStartGate.RepairKind.CodexAccount && CheckRestoredCodex())
        {
            if (!panel.HoldDraftWhileCheckingModel(instruction)) panel.PreserveDraftIfEmpty(instruction);
            return;
        }
        panel.AgentNeedsAISetup(instruction);
        if (!settings.IsAIActivated)
        {
            SetHint(L10n.Tr("app.hint.choose_ai"), L10n.Tr("bar.hint.choose_ai"), () => OpenAISetup(SettingsAITarget.Overview));
            OpenAISetup(SettingsAITarget.Overview);
        }
        else if (refusal is not null) ShowRepair(refusal);
    }

    private void ShowRepair(ModelStartGate.Refusal refusal)
    {
        var provider = refusal.Repair.Provider ?? ProviderSettings.Claude;
        switch (refusal.Repair.Kind)
        {
            case ModelStartGate.RepairKind.WaitForCheck: return;
            case ModelStartGate.RepairKind.Key:
                var repair = refusal.Repair.Key ?? APIKeyRepair.EnterKey;
                SetHint(refusal.Message, Title(repair), () => RepairKey(repair, provider));
                if (repair == APIKeyRepair.EnterKey) RepairKey(repair, provider);
                return;
            case ModelStartGate.RepairKind.CodexAccount:
                ShowCodexHint(refusal.Message);
                OpenAISetup(SettingsAITarget.Provider(ModelPreset.Codex.Id));
                return;
            default:
                SetHint(refusal.Message, L10n.Tr("bar.hint.choose_ai"), () => OpenAISetup(SettingsAITarget.Provider(provider)));
                OpenAISetup(SettingsAITarget.Provider(provider));
                if (refusal.Repair.Kind == ModelStartGate.RepairKind.Recheck) RefreshHintIfStale(); // The answer may be old.
                return;
        }
    }
}
