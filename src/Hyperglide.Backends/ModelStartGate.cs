namespace Hyperglide.Backends;

/// <summary>What the user can do right away about a key that keeps a provider from working.</summary>
public enum APIKeyRepair { EnterKey, RetryRead }

/// <summary>What the gate asks about the selection; from local state only, nothing here may block.</summary>
public interface IModelStartState
{
    /// <summary>A quick choice is being checked.</summary>
    string? CheckingModelId { get; }
    bool IsAIActivated { get; }
    /// <summary>A task, a pause or a clip runs.</summary>
    bool IsActivationBusy { get; }
    string ProviderId { get; }
    /// <summary>Null for Claude Code.</summary>
    ModelPreset? Preset { get; }
    /// <summary>What the selected provider's own setup still needs, or null.</summary>
    string? SetupProblem { get; }
    /// <summary>The step that helps when the preset's key is the problem; null when it isn't.</summary>
    APIKeyRepair? KeyRepair(ModelPreset preset);
}

/// <summary>Whether a model may start now, and what a refusal leads to; synchronous, no I/O. It may not start while a quick choice is
/// checked, while the active connection's own setup says no, while Codex has no account confirmed now, or while the app's last
/// status check of this very connection found it not ready. Nothing here launches, lists models or checks anything again.</summary>
public sealed class ModelStartGate
{
    public enum RepairKind
    {
        /// <summary>A picked model is still checked: the bar shows that, the words wait in the field.</summary>
        WaitForCheck,
        /// <summary>The key of Provider: entered in its settings, or read again (Key).</summary>
        Key,
        Provider, CodexAccount,
        /// <summary>The last status check said no: the service's settings, and that check again once it is due.</summary>
        Recheck,
    }
    public sealed record Repair(RepairKind Kind, string? Provider = null, APIKeyRepair? Key = null);
    public sealed record Refusal(string Message, Repair Repair);

    /// <summary>The model, Claude Code's path and the connection one status answer is about.</summary>
    private sealed record Target(string Model, string ClaudePath, ConnectionIdentity? Connection)
    {
        public Target(AgentSettings s) : this(s.Model, s.ClaudePath, s.Connection) { }
    }

    /// <summary>What Codex's account is known to be now, without a request.</summary>
    internal Func<CodexAccountSnapshot> CodexAccount = () => CodexAccountTracker.Shared.Snapshot;
    private (Target Target, string Message)? lastProblem;
    private bool restoredCodexChecked;

    /// <summary>After a restart, the Codex model the user activated earlier has no account read yet: true once per launch, for one quick
    /// check of that very model (free, no token renewal, cancellable). Never for another service, skipped AI, an account
    /// already read (signed out included), during work or a check.</summary>
    public bool TakesRestoredCodexCheck(IModelStartState state)
    {
        if (restoredCodexChecked || !state.IsAIActivated || state.Preset?.Backend != ModelBackend.Codex || state.CheckingModelId is not null || state.IsActivationBusy) return false;
        return restoredCodexChecked = CodexAccount() is { Status: null, Continuity: CodexAccountContinuity.NotRead };
    }

    /// <summary>What the app's own status check found for current: a problem, or null once it found it ready.</summary>
    public void RecordCheck(string? problem, AgentSettings current) => lastProblem = problem is null ? null : (new(current), problem);

    /// <summary>Null: the model may start.</summary>
    public Refusal? Check(AgentSettings current, IModelStartState state)
    {
        if (state.CheckingModelId is not null) return new(L10n.Tr("settings.claude.checking"), new(RepairKind.WaitForCheck));
        if (!current.AiActivated) return null; // The agent asks for an AI itself.
        if (state.Preset is { } preset)
        {
            if (state.SetupProblem is { } problem) return new(problem, KeyOrProvider(preset, state));
            if (preset.Backend == ModelBackend.Codex && CodexAccount() is var account && CodexMedia.AccountBinding(account) is null)
                return new(CodexMedia.AccountRefusal(account), new(RepairKind.CodexAccount));
        }
        return lastProblem is { } last && last.Target == new Target(current) ? new(last.Message, new(RepairKind.Recheck, state.ProviderId)) : null;
    }

    private static Repair KeyOrProvider(ModelPreset preset, IModelStartState state) =>
        state.KeyRepair(preset) is { } key ? new(RepairKind.Key, preset.Id, key) : new(RepairKind.Provider, preset.Id);

    /// <summary>A model a quick choice or a command couldn't activate, with the step for its own service, active or not.</summary>
    /// <param name="providerId">Null: no particular service; leads to Claude Code's settings.</param>
    public static Refusal ChoiceRefusal(string problem, string? providerId, IModelStartState state) => new(problem,
        providerId is null || ModelPreset.Preset(providerId) is not { } preset ? new(RepairKind.Provider, providerId ?? ProviderCatalog.ClaudeProviderID)
        : preset.Backend == ModelBackend.Codex ? new(RepairKind.CodexAccount) : KeyOrProvider(preset, state));

    /// <summary>For APIKeyStore.IsInUse and the settings: the service a task or pause runs on (its pinned connection, else the active one:
    /// also before anything was launched), and Codex while a clip holds it. Any other service may be saved.</summary>
    public static bool IsInUse(string providerId, bool agentBusy, string? taskProvider, string? activeProvider, bool clipHoldsConnection) =>
        agentBusy && (providerId == taskProvider || providerId == activeProvider) || clipHoldsConnection && providerId == ModelPreset.Codex.Id;
}
