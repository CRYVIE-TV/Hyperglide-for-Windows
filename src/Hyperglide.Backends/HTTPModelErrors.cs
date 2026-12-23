using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Backends;

/// <summary>What upstream reads from a URLError code.</summary>
public enum TransportError { CannotConnect, CannotFindHost, DnsLookupFailed, TimedOut, ConnectionLost, Offline, Tls, BadURL, Cancelled, Other }

/// <summary>Why a request failed; HTTPModelErrors.MessageFor turns it into words for the user.</summary>
public abstract record HTTPModelFailure
{
    /// <summary>The server reported an error: HTTP status (null inside a stream), the API's error type, its message and a
    /// provider error code (MiniMax base_resp).</summary>
    public sealed record Api(int? Status, string? Type, string? Message, int? Code) : HTTPModelFailure
    {
        /// <summary>Only from Google.</summary>
        public GoogleQuota? Quota { get; init; }
    }
    public sealed record Transport(TransportError Error, string? Detail = null) : HTTPModelFailure;
    /// <summary>The stream ended before the reply was complete.</summary>
    public sealed record Truncated : HTTPModelFailure;
    /// <summary>The reply finished without any visible text.</summary>
    public sealed record EmptyReply(string? StopReason) : HTTPModelFailure;
    public sealed record InvalidResponse : HTTPModelFailure;
    public sealed record InvalidRequest : HTTPModelFailure;
    /// <summary>A redirect to another origin, which is never followed: the request carries the key and the screen.</summary>
    public sealed record Redirected(string? Host) : HTTPModelFailure;

    /// <summary>The optional request feature a 4xx response complains about, if the plan sent it. The turn is then retried without it.</summary>
    internal HTTPModelFeature? RejectedFeature(HTTPModelRequestPlan plan)
    {
        if (this is not Api { Status: { } status } api) return null;
        var text = (api.Message ?? "").ToLowerInvariant();
        bool Has(params ReadOnlySpan<string> words) { foreach (var w in words) if (text.Contains(w, StringComparison.Ordinal)) return true; return false; }
        bool isRequestError = status is 400 or 422;
        // Reasoning models behind another host: "Unsupported parameter: 'max_tokens' … Use 'max_completion_tokens' instead."
        if (isRequestError && plan.SendsMaxTokensField && Has("max_completion_tokens")) return HTTPModelFeature.MaxTokensField;
        // Gemini rejects "none" on thinking-only models without naming the field: "Budget 0 is invalid. This model only
        // works in thinking mode." A lower step may come back naming only the value; a quoted "low" isn't distinctive enough.
        if (plan.SendsReasoningField && isRequestError && (Has("reasoning", "think", "budget") || QuotesEffort(plan.Config.ReasoningEffort, text)))
            return HTTPModelFeature.ReasoningEffort;
        if (plan.SendsThinkingField && status == 400 && Has("think", "output_config", "effort")) return HTTPModelFeature.ThinkingSetting;
        if (plan.SendsImages && plan.Messages.Any(m => m.HasImages))
        {
            if (status is 400 or 415 or 422 && Has("image", "vision", "multimodal", "multi-modal", "content type")) return HTTPModelFeature.Images;
            // OpenRouter: "No endpoints found that support image input" (404).
            if (status == 404 && Has("image input")) return HTTPModelFeature.Images;
            // Some text-only servers never say "image": "'messages.1.content' : value must be a string" (Groq).
            bool newestHasImage = plan.Messages.LastOrDefault(m => m.Role == ChatRole.User)?.HasImages == true;
            if (newestHasImage && isRequestError && (Has("must be a string") || (Has("content") && Has("string")))) return HTTPModelFeature.Images;
        }
        return null;
    }

    /// <summary>The parameter itself is unknown, not just its value: another value would be rejected too.</summary>
    internal bool RejectsParameterItself => this is Api { Message: { } m } && new[]
        { "unrecognized", "unsupported parameter", "unknown parameter", "unknown field", "unknown name", "extra inputs are not permitted" }
        .Any(w => m.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static bool QuotesEffort(string? effort, string text) =>
        effort?.ToLowerInvariant() is ("none" or "minimal") and var e && (text.Contains($"'{e}'") || text.Contains($"\"{e}\""));

    internal string LogDescription => this switch
    {
        Api a => $"api status={a.Status?.ToString() ?? "-"} type={a.Type ?? "-"} code={a.Code?.ToString() ?? "-"}",
        Transport t => $"transport {t.Error}",
        Truncated => "truncated",
        EmptyReply e => $"empty reply ({e.StopReason ?? "-"})",
        InvalidResponse => "invalid response",
        InvalidRequest => "invalid request",
        _ => "redirected to another origin",
    };
}

public sealed class HTTPModelException(HTTPModelFailure failure) : Exception(failure.LogDescription)
{
    public HTTPModelFailure Failure => failure;
}

/// <summary>Optional parts of a request that some servers reject. Each is dropped after a rejection: the turn is retried
/// once without it, and the session remembers that for the model.</summary>
public enum HTTPModelFeature { ThinkingSetting, ReasoningEffort, Images, MaxTokensField }

public enum HTTPModelErrorReason
{
    /// <summary>Anthropic refused the request (HTTP 400) because 30-day data retention is off.</summary>
    DataRetentionRequired,
}

public static partial class HTTPModelErrors
{
    /// <summary>Anthropic's 400 for Opus 5.6: "In order to access this model, your organization or workspace must have
    /// data retention enabled."</summary>
    private static readonly string[] DataRetentionPhrases = ["must have data retention enabled"];

    public static string DataRetentionMessage => L10n.Tr("http.error.data_retention_opus56");
    /// <summary>When the active model was switched from Opus 5.6 to Opus 5.5.</summary>
    public static string DataRetentionSwitchedMessage => L10n.Tr("http.error.data_retention_opus56_switched");
    /// <summary>When a late refusal only updates the remembered Anthropic choice.</summary>
    public static string DataRetentionRememberedMessage => L10n.Tr("http.error.data_retention_opus56_remembered");

    internal static bool IsDataRetentionRefusal(HTTPModelFailure.Api a) =>
        EffectiveStatus(a.Status, a.Type, a.Code) == 400 && !MessageSaysKeyIsInvalid(a.Message)
        && a.Type is null or "invalid_request_error" or "INVALID_ARGUMENT" or "FAILED_PRECONDITION"
        && DataRetentionPhrases.Any(p => (a.Message ?? "").Contains(p, StringComparison.OrdinalIgnoreCase));

    private static bool IsAnthropicOpus56(HTTPModelConfig c) => c.IsAnthropicPreset && HTTPModelConfig.IsOpus56Model(c.Model);

    /// <summary>Set for the built-in Anthropic preset's Opus 5.6 data-retention refusal.</summary>
    public static HTTPModelErrorReason? ReasonFor(Exception error, HTTPModelConfig config) =>
        IsAnthropicOpus56(config) && error is HTTPModelException { Failure: HTTPModelFailure.Api a } && IsDataRetentionRefusal(a)
            ? HTTPModelErrorReason.DataRetentionRequired : null;

    // ---- Parsing error bodies

    internal static HTTPModelFailure Failure(int status, string body)
    {
        if ((Json.ParseObject(body) ?? FirstObjectInArray(body)) is { } o && Failure(o, status) is { } f) return f;
        var trimmed = body.Trim();
        return new HTTPModelFailure.Api(status, null, trimmed.Length == 0 ? null : trimmed, null);
    }

    /// <summary>Gemini wraps its error bodies in an array.</summary>
    internal static JsonElement? FirstObjectInArray(string text) => Json.Parse(text).List() is [var first, ..] ? first.AsObject() : null;

    /// <summary>The error inside a JSON body, if any: Anthropic, OpenAI, Gemini, OpenRouter, Ollama, MiniMax (base_resp) and
    /// generic {"message"} / {"detail"} shapes.</summary>
    internal static HTTPModelFailure? Failure(JsonElement? o, int? status)
    {
        var type = o.Str("type");
        if (o.Obj("error") is { } error)
            return new HTTPModelFailure.Api(status, ErrorType(error), error.Get("message").Text() ?? o.Str("message"), error.Get("code").Int()) { Quota = GoogleQuota.Of(error) };
        if (o.Str("error") is { } text) return new HTTPModelFailure.Api(status, type == "error" ? null : type, text, null);
        if (o.Obj("base_resp") is { } b && b.Get("status_code").Int() is { } code and not 0)
            return new HTTPModelFailure.Api(status, null, b.Get("status_msg").Text(), code);
        if (type == "error") return new HTTPModelFailure.Api(status, null, o.Str("message"), null);
        return status >= 400 ? new HTTPModelFailure.Api(status, null, o.Str("message") ?? o.Str("detail"), null) : null;
    }
    internal static HTTPModelException StreamError(JsonElement? o) => new(Failure(o, null) ?? new HTTPModelFailure.Api(null, null, null, null));

    /// <summary>OpenAI's string code when it is more precise than the generic type, else the type, else Gemini's status.</summary>
    private static string? ErrorType(JsonElement? e)
    {
        string? type = e.NonEmpty("type"), code = e.NonEmpty("code");
        if (code is not null && type is null or "invalid_request_error" or "error"
            && (type is null || code is "invalid_api_key" or "model_not_found" or "insufficient_quota" or "rate_limit_exceeded" or "context_length_exceeded")) return code;
        return type ?? e.Str("status");
    }

    /// <summary>Gemini answers a bad key with HTTP 400.</summary>
    internal static bool MessageSaysKeyIsInvalid(string? message)
    {
        var t = (message ?? "").ToLowerInvariant();
        return (t.Contains("api key") || t.Contains("api_key") || t.Contains("apikey"))
            && new[] { "invalid", "not valid", "incorrect", "expired", "missing", "no auth", "revoked", "pass a valid", "provide a valid", "requires a valid" }.Any(t.Contains);
    }

    // ---- Messages

    /// <summary>A specific, actionable message for the user. Never contains the API key.</summary>
    public static string MessageFor(Exception error, HTTPModelConfig config)
    {
        if (error is UserFacingException) return error.Message;
        var provider = config.ProviderName;
        if (error is not HTTPModelException { Failure: var failure })
            return L10n.Format("http.error.generic", provider, Details(SanitizedDetail(error.Message, config.ApiKey)));
        return failure switch
        {
            HTTPModelFailure.Api a => ApiMessage(a, config),
            HTTPModelFailure.Transport t => TransportMessage(t, config),
            HTTPModelFailure.Truncated => L10n.Format("http.error.truncated", provider),
            HTTPModelFailure.EmptyReply { StopReason: "max_tokens" or "length" } => L10n.Format("http.error.empty_max_tokens", config.Model, config.MaxTokens.ToString()),
            HTTPModelFailure.EmptyReply { StopReason: "refusal" } => L10n.Format("http.error.empty_refusal", provider),
            HTTPModelFailure.EmptyReply => L10n.Format("http.error.empty_default", config.Model),
            HTTPModelFailure.InvalidRequest => L10n.Format("http.error.invalid_request", provider),
            HTTPModelFailure.Redirected r => L10n.Format("http.error.redirected", provider, r.Host is null ? "" : $" ({r.Host})"),
            _ => L10n.Format("http.error.invalid_response", provider),
        };
    }

    private static string Details(string? detail) => detail is null ? "" : L10n.Format("http.error.details", detail);

    internal static string ListingMessage(int status, string body, Uri url, HTTPModelConfig config)
    {
        var provider = config.ProviderName;
        if (status == 404) return L10n.Format("http.error.list_404", provider, url.AbsolutePath is "" or "/" ? config.HostDescription : url.AbsolutePath);
        if (status is 401 or 403 && config.TrimmedAPIKey.Length == 0) return new HTTPModelSessionError(HTTPModelSessionErrorKind.MissingAPIKey, provider).Description;
        return config.Backend == ModelBackend.Ollama ? L10n.Format("http.error.ollama_list", status.ToString()) : MessageFor(new HTTPModelException(Failure(status, body)), config);
    }

    private static string ApiMessage(HTTPModelFailure.Api a, HTTPModelConfig config)
    {
        string provider = config.ProviderName, model = config.Model, details = Details(SanitizedDetail(a.Message, config.ApiKey));
        if (config.Backend == ModelBackend.Ollama)
        {
            var t = (a.Message ?? "").ToLowerInvariant();
            if (t.Contains("page not found")) return L10n.Format("http.error.ollama_wrong_server", config.HostDescription);
            if (a.Status == 404 || (t.Contains("not found") && t.Contains("model"))) return L10n.Format("http.error.ollama_missing_model", model, model);
            if (a.Status is 401 or 403) return L10n.Format("http.error.ollama_signin", model);
            if (t.Contains("does not support") && t.Contains("image")) return L10n.Format("http.error.ollama_vision", model);
            return L10n.Format("http.error.ollama_run", model, details);
        }
        var status = EffectiveStatus(a.Status, a.Type, a.Code);
        if (status is 400 or null && MessageSaysKeyIsInvalid(a.Message)) status = 401;
        return status switch
        {
            401 => L10n.Format("http.error.401", provider),
            // Google names the reason: a project to be verified, a bill, a leaked key.
            403 => L10n.Format("http.error.403", provider, model) + (IsGemini(config) && a.Message is { } why && why != a.Type ? details : ""),
            402 => L10n.Format("http.error.402", provider, model, details),
            404 => L10n.Format("http.error.404", provider, model, details),
            413 => L10n.Format("http.error.413", provider, details),
            429 when IsGemini(config) && a.Quota is { IsNotFree: true } => L10n.Format("http.error.gemini_not_free", model),
            429 when IsGemini(config) && a.Quota is { IsDaily: true } => L10n.Format("http.error.gemini_day", model, GoogleQuota.NextDay(DateTimeOffset.Now).ToLocalTime().ToString("t", L10n.Culture)),
            429 when a.Quota?.RetryAfter is { } wait => L10n.Format("http.error.429_wait", provider, Math.Ceiling(wait.TotalSeconds).ToString(L10n.Culture)),
            429 => L10n.Format("http.error.429", provider, details),
            529 => L10n.Format("http.error.529", provider),
            503 => L10n.Format("http.error.503", provider),
            504 => L10n.Format("http.error.504", provider),
            >= 500 and <= 599 => L10n.Format("http.error.5xx", provider, status.ToString(), details),
            400 => IsAnthropicOpus56(config) && IsDataRetentionRefusal(a) ? DataRetentionMessage : L10n.Format("http.error.400", provider, details),
            { } other => L10n.Format("http.error.http_code", provider, other.ToString(), details),
            null => L10n.Format("http.error.reported", provider, details),
        };
    }

    private static bool IsGemini(HTTPModelConfig c) => HTTPModelConfig.NormalizedHost(c.BaseURL) == ReasoningEffortLadder.GeminiHost;

    /// <summary>The HTTP status that best describes an error, using the error type for in-stream errors.</summary>
    internal static int? EffectiveStatus(int? status, string? type, int? code)
    {
        if (type == "overloaded_error") return 529;
        if (status is 401 or 403) return status;
        switch (type)
        {
            case "authentication_error" or "authentication" or "invalid_api_key" or "UNAUTHENTICATED": return 401;
            case "permission_error" or "permission_denied" or "PERMISSION_DENIED": return 403;
            case "billing_error" or "payment_required" or "insufficient_quota": return 402;
            case "not_found_error": return 404;
            case "request_too_large": return 413;
            case "rate_limit_error" or "rate_limit_exceeded" or "quota_exceeded" or "too_many_requests" or "RESOURCE_EXHAUSTED": return 429;
            case "timeout_error": return 504;
            case "api_error" or "INTERNAL": return status ?? 500;
            case "invalid_request_error" or "INVALID_ARGUMENT" or "FAILED_PRECONDITION" or "context_length_exceeded": return status ?? 400;
            case "model_not_found" or "NOT_FOUND": return status ?? 404;
            case "UNAVAILABLE": return status ?? 503;
            case "DEADLINE_EXCEEDED": return status ?? 504;
        }
        return code switch
        {
            // MiniMax base_resp.status_code values (best effort).
            1004 or 2049 => 401,
            1008 => 402,
            1002 or 1039 => 429,
            1000 or 1001 or 1013 => status ?? 500,
            2013 => status ?? 400,
            // OpenRouter and Gemini put the HTTP status in code: all an in-stream error carries.
            >= 400 and <= 599 when status is null => code,
            _ => status,
        };
    }

    internal static string TransportMessage(HTTPModelFailure.Transport t, HTTPModelConfig config)
    {
        string provider = config.ProviderName, host = config.HostDescription, seconds = Math.Round(config.RequestTimeout.TotalSeconds).ToString();
        bool ollama = config.Backend == ModelBackend.Ollama;
        return t.Error switch
        {
            TransportError.CannotConnect or TransportError.CannotFindHost when ollama && config.IsLoopbackHost => L10n.Tr("http.error.ollama_offline"),
            TransportError.CannotConnect when config.Backend == ModelBackend.OpenAI && config.IsLoopbackHost => L10n.Format("http.error.local_openai_offline", provider, host),
            TransportError.CannotConnect => L10n.Format(ollama ? "http.error.ollama_unreachable" : "http.error.host_unreachable", host),
            TransportError.TimedOut => ollama ? L10n.Format("http.error.ollama_timeout", seconds) : L10n.Format("http.error.timeout", provider, seconds),
            TransportError.Offline => L10n.Tr("http.error.offline"),
            TransportError.CannotFindHost or TransportError.DnsLookupFailed => L10n.Format("http.error.dns", host),
            TransportError.ConnectionLost => L10n.Format("http.error.connection_lost", provider),
            TransportError.Tls => L10n.Format("http.error.tls", host),
            TransportError.BadURL => L10n.Format("http.error.bad_url", provider),
            TransportError.Cancelled => L10n.Format("http.error.cancelled", provider),
            _ => L10n.Format("http.error.transport_generic", provider, SanitizedDetail(t.Detail, config.ApiKey) ?? "?"),
        };
    }

    /// <summary>The transport failure an exception of HttpClient or a response stream stands for; null for any other exception.</summary>
    internal static HTTPModelFailure.Transport? Transport(Exception e, Uri? url)
    {
        if (e is TimeoutException) return new(TransportError.TimedOut);
        if (e is not (HttpRequestException or IOException or SocketException)) return null;
        var socket = Find<SocketException>(e);
        var kind = (e as HttpRequestException)?.HttpRequestError ?? (e as HttpIOException)?.HttpRequestError ?? HttpRequestError.Unknown;
        var error = kind switch
        {
            HttpRequestError.NameResolutionError => socket?.SocketErrorCode == SocketError.TryAgain ? TransportError.DnsLookupFailed : TransportError.CannotFindHost,
            HttpRequestError.SecureConnectionError => TransportError.Tls,
            HttpRequestError.ConnectionError or HttpRequestError.ProxyTunnelError =>
                socket?.SocketErrorCode == SocketError.TimedOut ? TransportError.TimedOut : TransportError.CannotConnect,
            HttpRequestError.ResponseEnded or HttpRequestError.HttpProtocolError => TransportError.ConnectionLost,
            _ => socket?.SocketErrorCode switch
            {
                SocketError.TimedOut => TransportError.TimedOut,
                SocketError.HostNotFound or SocketError.NoData => TransportError.CannotFindHost,
                SocketError.TryAgain => TransportError.DnsLookupFailed,
                SocketError.ConnectionRefused or SocketError.HostUnreachable or SocketError.NetworkUnreachable => TransportError.CannotConnect,
                not null => TransportError.ConnectionLost,
                null => e is IOException || Find<IOException>(e) is not null ? TransportError.ConnectionLost : TransportError.Other,
            },
        };
        if (error is TransportError.CannotConnect or TransportError.CannotFindHost or TransportError.DnsLookupFailed
            && url is not null && !HTTPModelConfig.IsLoopback(url) && !NetworkInterface.GetIsNetworkAvailable()) error = TransportError.Offline;
        return new(error, error == TransportError.Other ? e.Message : null);
    }
    private static T? Find<T>(Exception? e) where T : Exception
    {
        for (; e is not null; e = e.InnerException) if (e is T t) return t;
        return null;
    }

    // ---- Secrets

    /// <summary>A short single-line excerpt that is safe to show: HTML pages are dropped, the key is redacted, and a text
    /// that still echoes part of the key is dropped entirely.</summary>
    internal static string? SanitizedDetail(string? message, string secret, int limit = 240)
    {
        var raw = message?.Trim();
        if (string.IsNullOrEmpty(raw) || raw.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) || raw.Contains("<html", StringComparison.OrdinalIgnoreCase)) return null;
        var safe = Redacted(Whitespace().Replace(raw, " "), secret);
        return safe is null || safe.Length <= limit ? safe : Cut(safe, limit - 1) + "…";
    }

    /// <summary>At most max UTF-16 units, never half a surrogate pair.</summary>
    internal static string Cut(string s, int max) => s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)];

    /// <summary>Null if 10 or more consecutive characters of the secret remain.</summary>
    internal static string? Redacted(string text, string secret)
    {
        var key = secret.Trim();
        if (key.Length == 0) return text;
        var output = text.Replace(key, "[redacted]");
        for (int i = 0; i + 10 <= key.Length; i++)
            if (output.Contains(key.AsSpan(i, 10), StringComparison.Ordinal)) return null;
        return output;
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
}
