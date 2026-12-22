namespace Hyperglide.Core;

/// <summary>What the agent loop needs to tell apart when a model session can't start or take a message.</summary>
public enum ModelSessionErrorKind
{
    Other,
    /// <summary>The CLI is not at a usual install location; a slower lookup may find it.</summary>
    CliNotFound,
    /// <summary>The message was refused because the account behind the connection changed.</summary>
    AccountChanged,
}

/// <summary>Thrown by the agent loop itself, and recognized by it when a session throws it. Sessions with exception types of their own are
/// told apart by AgentController.ClassifyError.</summary>
public sealed class ModelSessionException(ModelSessionErrorKind kind, string? message = null) : Exception(message ?? kind switch
{
    ModelSessionErrorKind.CliNotFound => L10n.Tr("claude.error.cli_not_found"),
    ModelSessionErrorKind.AccountChanged => L10n.Tr("agent.error.connection_changed"),
    _ => L10n.Tr("agent.error.generic_model"),
})
{
    public ModelSessionErrorKind Kind { get; } = kind;
}
