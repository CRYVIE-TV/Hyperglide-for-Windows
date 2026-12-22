namespace Hyperglide.Backends;

public enum CodexFailureKind
{
    NotInstalled, LaunchFailed,
    /// <summary>No signed-in account (or the sign-in expired).</summary>
    NotSignedIn,
    /// <summary>Detail: "apiKey", "amazonBedrock", "gcp" or "unknown".</summary>
    NotChatGPTAccount,
    /// <summary>Codex would run another model (Actual) than the one asked for (Detail): nothing was sent.</summary>
    ModelSubstituted,
    /// <summary>Codex's configuration sends requests elsewhere than OpenAI's ChatGPT backend. Detail: the setting.</summary>
    ForeignEndpoint,
    UsageLimit, ModelNotFound, ContextTooLong, ProcessExited, TimedOut,
    /// <summary>The model started a tool, which Hyperglide never allows: the turn was interrupted.</summary>
    ToolAttempt,
    /// <summary>Codex asked for something (approval, tool call, input): rejected and the turn ended.</summary>
    ServerRequest,
    ProtocolError, TurnFailed,
    /// <summary>The server answered a request with an error: the method (Detail) and code, never its message.</summary>
    RequestRefused,
    /// <summary>The CLI is too old.</summary>
    UnsupportedMethod,
    /// <summary>Signed in with another account than the conversation was held with: nothing was sent.</summary>
    AccountChanged,
    /// <summary>The sign-in changed after the conversation had gone out: the reply can't be trusted.</summary>
    AccountChangedDuringTurn,
    EmptyReply, InvalidMedia,
}

/// <summary>Why a Codex request failed. Never holds the conversation, screenshots or audio.</summary>
public sealed record CodexFailure(CodexFailureKind Kind, string? Detail = null, string? Actual = null, int? Code = null)
{
    /// <summary>Stands in for a server request's method in every description: it comes unchecked from the server, so it could
    /// carry a code, a link, a token or an address.</summary>
    internal const string ServerRequestLabel = "server request";

    public string Description => Kind switch
    {
        CodexFailureKind.NotInstalled => L10n.Tr("codex.error.not_installed"),
        CodexFailureKind.LaunchFailed => L10n.Format("codex.error.launch_failed", Detail),
        CodexFailureKind.NotSignedIn => L10n.Tr("codex.error.not_signed_in"),
        CodexFailureKind.NotChatGPTAccount => L10n.Format("codex.error.not_chatgpt", L10n.Tr("codex.error.account." + Detail switch
            { "apiKey" => "api_key", "amazonBedrock" => "bedrock", "gcp" => "gcp", _ => "other" })),
        CodexFailureKind.ModelSubstituted => L10n.Format("codex.error.model_substituted", string.IsNullOrEmpty(Actual) ? L10n.Tr("codex.error.another_model") : Actual, Detail),
        CodexFailureKind.ForeignEndpoint => L10n.Format("codex.error.foreign_endpoint", Detail),
        CodexFailureKind.UsageLimit => L10n.Format("codex.error.usage_limit", Detail is null ? "" : " " + Detail),
        CodexFailureKind.ModelNotFound => L10n.Format("codex.error.model_not_found", Detail),
        CodexFailureKind.ContextTooLong => L10n.Tr("codex.error.context_too_long"),
        CodexFailureKind.ProcessExited => L10n.Tr("codex.error.process_exited"),
        CodexFailureKind.TimedOut => L10n.Format("codex.error.timed_out", Code?.ToString()),
        CodexFailureKind.ToolAttempt => L10n.Format("codex.error.tool_attempt", Detail),
        CodexFailureKind.ServerRequest => L10n.Format("codex.error.server_request", ServerRequestLabel),
        CodexFailureKind.ProtocolError => L10n.Format("codex.error.protocol_error", Detail),
        CodexFailureKind.TurnFailed => L10n.Format("codex.error.turn_failed", Detail),
        CodexFailureKind.RequestRefused => L10n.Format("codex.error.request_refused", Detail, Code?.ToString() ?? "?"),
        CodexFailureKind.UnsupportedMethod => L10n.Tr("codex.error.update_required"),
        CodexFailureKind.AccountChanged => L10n.Tr("codex.error.account_changed"),
        CodexFailureKind.AccountChangedDuringTurn => ConnectionIdentities.ChangedMessage,
        CodexFailureKind.EmptyReply => L10n.Tr("codex.error.empty_reply"),
        _ => L10n.Format("codex.error.invalid_media", Detail),
    };

    /// <summary>The kind only, never a message from the server or content.</summary>
    internal string LogDescription => Kind switch
    {
        CodexFailureKind.NotChatGPTAccount or CodexFailureKind.ForeignEndpoint or CodexFailureKind.ToolAttempt
            or CodexFailureKind.ProtocolError or CodexFailureKind.UnsupportedMethod => $"{Kind} ({Detail})",
        CodexFailureKind.RequestRefused => $"{Kind} ({Detail}, {Code?.ToString() ?? "no code"})",
        CodexFailureKind.TimedOut => $"timed out after {Code} s",
        CodexFailureKind.ServerRequest => ServerRequestLabel,
        _ => Kind.ToString(),
    };
}

public sealed class CodexException(CodexFailure failure) : UserFacingException
{
    public CodexException(CodexFailureKind kind, string? detail = null, string? actual = null, int? code = null) : this(new CodexFailure(kind, detail, actual, code)) { }
    public CodexFailure Failure => failure;
    public CodexFailureKind Kind => failure.Kind;
    public override string Message => failure.Description;
    internal static CodexException Protocol(string reason) => new(CodexFailureKind.ProtocolError, reason);
    internal static CodexException TimedOut(TimeSpan limit) => new(CodexFailureKind.TimedOut, code: (int)Math.Ceiling(limit.TotalSeconds));
}
