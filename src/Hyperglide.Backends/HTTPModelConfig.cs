using System.Globalization;
using System.Net;
using System.Net.Sockets;
namespace Hyperglide.Backends;

/// <summary>Which model backend Hyperglide talks to. Saved and logged as <see cref="ModelBackends.RawValue"/>.</summary>
public enum ModelBackend { ClaudeCode, AnthropicAPI, Ollama, OpenAI, OpenCode, Codex }

public static class ModelBackends
{
    public static string RawValue(this ModelBackend b) => b switch
    {
        ModelBackend.ClaudeCode => "claudeCode", ModelBackend.AnthropicAPI => "anthropicAPI", ModelBackend.Ollama => "ollama",
        ModelBackend.OpenAI => "openAI", ModelBackend.OpenCode => "openCode", _ => "codex",
    };
}

/// <summary>How the key is sent to an Anthropic Messages-compatible API. OpenAI-compatible APIs always get a bearer
/// token, and Anthropic's own API only ever gets x-api-key, whatever this says.</summary>
public enum APIKeyHeader { XAPIKey, Bearer, Both }

public readonly record struct ExtraHeader(string Name, string Value);

/// <summary>Everything <see cref="HTTPModelSession"/> needs to talk to one model. Read from the session's provider at
/// the start and at the beginning of every turn, so edits apply to the next turn. ToString never holds the key.</summary>
public sealed record HTTPModelConfig
{
    public ModelBackend Backend { get; init; }
    /// <summary>/v1/messages (Anthropic), /chat/completions (OpenAI) or /api/chat (Ollama) is appended.</summary>
    public Uri BaseURL { get; init; }
    public string Model { get; init; }
    public string ApiKey { get; init; }
    public APIKeyHeader ApiKeyHeader { get; init; }
    public string SystemPrompt { get; init; }
    /// <summary>Anthropic `thinking` / Ollama `think`; OpenAI-compatible APIs use ReasoningEffort instead.</summary>
    public bool DisableThinking { get; init; }
    public string? ReasoningEffort { get; init; }
    /// <summary>False (text-only models): each screenshot is replaced by a note.</summary>
    public bool SendsImages { get; init; }
    /// <summary>They can't replace the authentication or content headers.</summary>
    public ValueList<ExtraHeader> ExtraHeaders { get; init; }
    public string? PresetID { get; init; }
    public int MaxTokens { get; init; }
    public double? Temperature { get; init; }
    public bool PromptCaching { get; init; }
    public string OllamaKeepAlive { get; init; }
    /// <summary>Also the context size assumed for local OpenAI-compatible servers when budgeting the history.</summary>
    public int OllamaContextLength { get; init; }
    /// <summary>Idle timeout: no bytes for this long fails the turn.</summary>
    public TimeSpan RequestTimeout { get; init; }
    public bool CompactOlderScreens { get; init; }
    public int? HistoryTokenBudget { get; init; }
    /// <summary>An example exchange sent before the conversation on every request; never trimmed. Empty = none.</summary>
    public string ExampleUser { get; init; } = "";
    public string ExampleReply { get; init; } = "";

    public HTTPModelConfig(ModelBackend backend, Uri baseURL, string model, string apiKey = "", string systemPrompt = "",
        bool disableThinking = true, int maxTokens = 1024, double? temperature = null, bool? promptCaching = null,
        string ollamaKeepAlive = "30m", int ollamaContextLength = 16384, TimeSpan? requestTimeout = null,
        bool? compactOlderScreens = null, int? historyTokenBudget = null, APIKeyHeader? apiKeyHeader = null,
        string? reasoningEffort = null, bool sendsImages = true, ValueList<ExtraHeader>? extraHeaders = null, string? presetID = null)
    {
        Backend = backend; BaseURL = baseURL; Model = model; ApiKey = apiKey; SystemPrompt = systemPrompt;
        ApiKeyHeader = apiKeyHeader ?? DefaultHeader(baseURL);
        DisableThinking = disableThinking; ReasoningEffort = reasoningEffort; SendsImages = sendsImages;
        ExtraHeaders = extraHeaders ?? []; PresetID = presetID; MaxTokens = maxTokens; Temperature = temperature;
        PromptCaching = promptCaching ?? DefaultPromptCaching(backend, baseURL);
        OllamaKeepAlive = ollamaKeepAlive; OllamaContextLength = ollamaContextLength;
        RequestTimeout = requestTimeout ?? TimeSpan.FromSeconds(60); HistoryTokenBudget = historyTokenBudget;
        CompactOlderScreens = compactOlderScreens ?? (backend == ModelBackend.Ollama || (backend == ModelBackend.OpenAI && IsLocalNetwork(baseURL)));
    }

    public static APIKeyHeader DefaultHeader(Uri baseURL) => IsAnthropicHost(baseURL) ? APIKeyHeader.XAPIKey : APIKeyHeader.Both;

    internal bool HasSmallContextWindow => Backend == ModelBackend.Ollama || (Backend == ModelBackend.OpenAI && IsLocalNetworkHost);

    /// <summary>Estimated tokens: the explicit budget, what fits next to the prompt and reply on local servers, else 120 000.</summary>
    public int EffectiveHistoryTokenBudget =>
        HistoryTokenBudget is { } b ? Math.Max(1, b)
        : !HasSmallContextWindow ? 120_000
        : Math.Max(1, OllamaContextLength - Math.Max(1, MaxTokens) - HTTPModelHistory.EstimatedTokens(SystemPrompt) - 256);

    public static bool DefaultPromptCaching(ModelBackend backend, Uri baseURL) => backend == ModelBackend.AnthropicAPI && IsAnthropicHost(baseURL);

    public static bool IsAnthropicHost(Uri url) => NormalizedHost(url) is var h && (h == "anthropic.com" || h.EndsWith(".anthropic.com", StringComparison.Ordinal));

    /// <summary>Only the built-in Anthropic preset pointing at an Anthropic host.</summary>
    public bool IsAnthropicPreset => Backend == ModelBackend.AnthropicAPI && PresetID == "anthropic" && IsAnthropicHost(BaseURL);

    /// <summary>Exactly Opus 5.6, eligible for the permanent data-retention fallback to Opus 5.5.</summary>
    public static bool IsOpus56Model(string model) => model.Trim().ToLowerInvariant().Replace('.', '-') == "claude-opus-5-6";

    /// <summary>Lower case, without the trailing dot(s) of a fully qualified name. "" when there is no host.</summary>
    public static string NormalizedHost(Uri url) => url.IsAbsoluteUri ? url.Host.ToLowerInvariant().TrimEnd('.') : "";

    /// <summary>Without user name, password, query and fragment. For logs and descriptions.</summary>
    public static string RedactedURLString(Uri url)
    {
        if (!url.IsAbsoluteUri || url.Host.Length == 0) return "<invalid URL>";
        var path = url.AbsolutePath == "/" ? "" : url.AbsolutePath;
        var s = url.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + path;
        return url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 ? s + " (credentials removed)" : s;
    }
    public string RedactedBaseURL => RedactedURLString(BaseURL);

    /// <summary>Who the user is talking to, for messages.</summary>
    public string ProviderName
    {
        get
        {
            if (Backend == ModelBackend.Ollama) return "Ollama";
            if (Backend == ModelBackend.OpenCode) return "OpenCode";
            if (Backend == ModelBackend.Codex) return "Codex";
            var host = NormalizedHost(BaseURL);
            bool Is(params ReadOnlySpan<string> domains)
            {
                foreach (var d in domains) if (host == d || host.EndsWith("." + d, StringComparison.Ordinal)) return true;
                return false;
            }
            if (Is("minimax.io", "minimaxi.com", "minimax.chat")) return "MiniMax";
            if (Is("anthropic.com")) return "Anthropic";
            if (Is("deepseek.com")) return "DeepSeek";
            if (Is("moonshot.ai", "moonshot.cn")) return "Kimi";
            if (Is("openrouter.ai")) return "OpenRouter";
            if (Is("openai.com")) return "OpenAI";
            if (host == ReasoningEffortLadder.GeminiHost) return "Google Gemini";
            if (Is("groq.com")) return "Groq";
            if (IsLoopbackHost)
            {
                if (BaseURL.Port == 1234) return "LM Studio";
                if (BaseURL.Port == 11434) return "Ollama";
            }
            return host.Length == 0 ? L10n.Tr("model.server.fallback_name") : host;
        }
    }

    /// <summary>host or host:port.</summary>
    internal string HostDescription => !BaseURL.IsAbsoluteUri ? BaseURL.OriginalString : BaseURL.IsDefaultPort ? BaseURL.Host : $"{BaseURL.Host}:{BaseURL.Port}";

    internal bool IsLoopbackHost => IsLoopback(BaseURL);

    /// <summary>localhost, *.localhost, 127.x.x.x and ::1.</summary>
    public static bool IsLoopback(Uri url)
    {
        var host = NormalizedHost(url);
        return host is "localhost" or "[::1]" || host.EndsWith(".localhost", StringComparison.Ordinal) || Ipv4(host) is [127, ..];
    }

    internal bool IsLocalNetworkHost => IsLocalNetwork(BaseURL);

    /// <summary>This PC or the local network (*.local, *.lan, *.home.arpa, private and link-local addresses), where
    /// servers usually need no key and plain http is normal. Exact matches only.</summary>
    public static bool IsLocalNetwork(Uri url)
    {
        if (IsLoopback(url)) return true;
        var host = NormalizedHost(url);
        if (host.EndsWith(".local", StringComparison.Ordinal) || host.EndsWith(".lan", StringComparison.Ordinal) || host.EndsWith(".home.arpa", StringComparison.Ordinal)) return true;
        if (host.StartsWith('['))
            return IPAddress.TryParse(host.Trim('[', ']'), out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6
                && v6.GetAddressBytes() is var b && ((b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80));
        return Ipv4(host) is { } o && (o[0], o[1]) switch
        {
            (10, _) or (192, 168) or (169, 254) => true,
            (172, var second) => second is >= 16 and <= 31,
            _ => false,
        };
    }

    private static byte[]? Ipv4(string host) =>
        host.Count(c => c == '.') == 3 && host.All(c => char.IsAsciiDigit(c) || c == '.') && IPAddress.TryParse(host, out var ip) ? ip.GetAddressBytes() : null;

    internal string TrimmedAPIKey => ApiKey.Trim();

    public HTTPModelSessionError? ValidationError() =>
        EndpointValidationError() ?? (string.IsNullOrWhiteSpace(Model) ? new(HTTPModelSessionErrorKind.MissingModel, ProviderName) : null);

    /// <summary>The checks that need no model (listing models): backend, base URL and key.</summary>
    internal HTTPModelSessionError? EndpointValidationError()
    {
        if (Backend == ModelBackend.ClaudeCode) return new(HTTPModelSessionErrorKind.UnsupportedBackend);
        if (Backend == ModelBackend.Codex) return null;
        if (!BaseURL.IsAbsoluteUri || BaseURL.Scheme is not ("http" or "https") || BaseURL.Host.Length == 0)
            return new(HTTPModelSessionErrorKind.InvalidBaseURL, ProviderName);
        if (RequiresAPIKey && TrimmedAPIKey.Length == 0) return new(HTTPModelSessionErrorKind.MissingAPIKey, ProviderName);
        // The key (and the screen) would cross the internet in cleartext.
        if (BaseURL.Scheme == "http" && TrimmedAPIKey.Length > 0 && !IsLocalNetworkHost) return new(HTTPModelSessionErrorKind.InsecureBaseURL, ProviderName);
        return null;
    }

    public bool RequiresAPIKey => Backend == ModelBackend.AnthropicAPI || (Backend == ModelBackend.OpenAI && !IsLocalNetworkHost);

    public override string ToString() =>
        $"HTTPModelConfig({Backend.RawValue()}, {RedactedBaseURL}, model: {Model}, apiKey: {(ApiKey.Length == 0 ? "none" : "<redacted>")})";
}

/// <summary>A provider choice for Settings: where to connect, how to authenticate and which models to offer.</summary>
public sealed record ModelPreset
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required ModelBackend Backend { get; init; }
    public required Uri BaseURL { get; init; }
    public string DefaultModel { get; init; } = "";
    /// <summary>Names drift: any typed name is accepted too. Empty: list them with HTTPModelSession.ListModelsAsync.</summary>
    public ValueList<string> Models { get; init; } = [];
    public bool NeedsAPIKey { get; init; }
    public Uri? KeyHelpURL { get; init; }
    public APIKeyHeader ApiKeyHeader { get; init; } = APIKeyHeader.Both;
    /// <summary>The lowest the provider accepts; null = not sent.</summary>
    public string? ReasoningEffort { get; init; }
    public ValueList<string> TextOnlyModels { get; init; } = [];
    /// <summary>An OpenAI-format list; null = derived from the base URL.</summary>
    public Uri? ModelsURL { get; init; }
    public bool AllowsCustomBaseURL { get; init; }
    /// <summary>The server runs on this PC (no account, no cost).</summary>
    public bool IsLocal { get; init; }
    public ValueList<ExtraHeader> ExtraHeaders { get; init; } = [];

    private string StringKey => Id == "custom-openai" ? "custom_openai" : Id;
    public string LocalizedTitle => Id is "ollama" or "lmstudio" or "custom" or "custom-openai" or "opencode" or "codex" ? L10n.Tr($"preset.{StringKey}.title") : Title;
    /// <summary>One sentence for Settings: what to do to get this provider working.</summary>
    public string LocalizedSetupNote => L10n.Tr($"preset.{StringKey}.note");
    /// <summary>Whether requests carry a key saved in Hyperglide: Codex and OpenCode have their own sign-in, Ollama takes none.</summary>
    public bool UsesSavedKey => Backend is ModelBackend.AnthropicAPI or ModelBackend.OpenAI;

    public static readonly ModelPreset Minimax = new()
    {
        Id = "minimax", Title = "MiniMax", Backend = ModelBackend.AnthropicAPI, BaseURL = new("https://api.minimax.io/anthropic"),
        DefaultModel = "DeepSeek-Flash", Models = ["DeepSeek-Flash", "MiniMax-M3.1-Flash", "MiniMax-M3"],
        NeedsAPIKey = true, KeyHelpURL = new("https://platform.minimax.io"), ApiKeyHeader = APIKeyHeader.XAPIKey,
    };
    public static readonly ModelPreset Deepseek = new()
    {
        Id = "deepseek", Title = "DeepSeek", Backend = ModelBackend.AnthropicAPI, BaseURL = new("https://api.deepseek.com/anthropic"),
        DefaultModel = "deepseek-flash", Models = ["deepseek-flash", "deepseek-v4-pro"],
        NeedsAPIKey = true, KeyHelpURL = new("https://platform.deepseek.com/api_keys"), ApiKeyHeader = APIKeyHeader.XAPIKey,
        TextOnlyModels = ["deepseek-flash", "deepseek-v4-pro"], ModelsURL = new("https://api.deepseek.com/models"),
    };
    public static readonly ModelPreset Kimi = new()
    {
        Id = "kimi", Title = "Kimi (Moonshot)", Backend = ModelBackend.AnthropicAPI, BaseURL = new("https://api.moonshot.ai/anthropic"),
        DefaultModel = "kimi-k2.7-code-highspeed", Models = ["kimi-k2.7-code-highspeed", "kimi-k3", "kimi-k2.6"],
        NeedsAPIKey = true, KeyHelpURL = new("https://platform.moonshot.ai/console/api-keys"), ApiKeyHeader = APIKeyHeader.Bearer,
        ModelsURL = new("https://api.moonshot.ai/v1/models"),
    };
    public static readonly ModelPreset Openrouter = new()
    {
        Id = "openrouter", Title = "OpenRouter", Backend = ModelBackend.AnthropicAPI, BaseURL = new("https://openrouter.ai/api"),
        DefaultModel = "deepseek/deepseek-v4.1-flash",
        Models = ["deepseek/deepseek-v4.1-flash", "moonshotai/kimi-k3", "openai/gpt-5.4-mini", "anthropic/claude-haiku-5.5"],
        NeedsAPIKey = true, KeyHelpURL = new("https://openrouter.ai/settings/keys"), ApiKeyHeader = APIKeyHeader.Bearer,
        TextOnlyModels = ["deepseek/deepseek-v4.1-flash"], ModelsURL = new("https://openrouter.ai/api/v1/models"),
        ExtraHeaders = [new("HTTP-Referer", "https://github.com/CRYVIE-TV/Hyperglide-for-Windows"), new("X-Title", "Hyperglide for Windows")],
    };
    public static readonly ModelPreset Openai = new()
    {
        Id = "openai", Title = "OpenAI", Backend = ModelBackend.OpenAI, BaseURL = new("https://api.openai.com/v1"),
        DefaultModel = "gpt-5.4-mini", Models = ["gpt-5.4-mini", "gpt-5.4-nano", "gpt-6.3-astra"],
        NeedsAPIKey = true, KeyHelpURL = new("https://platform.openai.com/api-keys"), ReasoningEffort = "low",
    };
    public static readonly ModelPreset Gemini = new()
    {
        Id = "gemini", Title = "Google Gemini", Backend = ModelBackend.OpenAI, BaseURL = new("https://generativelanguage.googleapis.com/v1beta/openai"),
        DefaultModel = "gemini-helium", Models = ["gemini-helium", "gemini-3.8-flash", "gemini-3.5-flash-lite", "gemini-4-hydrogen", "gemini-4-neon", "gemini-4-carbon"],
        NeedsAPIKey = true, KeyHelpURL = new("https://aistudio.google.com/apikey"), ReasoningEffort = "none",
    };
    public static readonly ModelPreset Groq = new()
    {
        Id = "groq", Title = "Groq", Backend = ModelBackend.OpenAI, BaseURL = new("https://api.groq.com/openai/v1"),
        DefaultModel = "openai/gpt-oss-120b", Models = ["openai/gpt-oss-120b", "openai/gpt-oss-20b", "meta-models/muse-spark-open"],
        NeedsAPIKey = true, KeyHelpURL = new("https://console.groq.com/keys"), ReasoningEffort = "low",
        TextOnlyModels = ["openai/gpt-oss-120b", "openai/gpt-oss-20b"],
    };
    public static readonly ModelPreset Anthropic = new()
    {
        Id = "anthropic", Title = "Anthropic API", Backend = ModelBackend.AnthropicAPI, BaseURL = new("https://api.anthropic.com"),
        DefaultModel = "claude-haiku-5-5", Models = ["claude-haiku-5-5", "claude-sonnet-5-6", "claude-opus-5-6"],
        NeedsAPIKey = true, KeyHelpURL = new("https://platform.claude.com/settings/keys"), ApiKeyHeader = APIKeyHeader.XAPIKey,
    };
    public static readonly ModelPreset Ollama = new()
    {
        Id = "ollama", Title = "Ollama (local)", Backend = ModelBackend.Ollama, BaseURL = new("http://localhost:11434"),
        DefaultModel = "qwen3.6:27b-q4_K_M", AllowsCustomBaseURL = true, IsLocal = true,
    };
    public static readonly ModelPreset Lmstudio = new()
    {
        Id = "lmstudio", Title = "LM Studio (local)", Backend = ModelBackend.OpenAI, BaseURL = new("http://localhost:1234/v1"),
        AllowsCustomBaseURL = true, IsLocal = true,
    };
    /// <summary>Any other Anthropic Messages-compatible endpoint: the user enters the base URL and model.</summary>
    public static readonly ModelPreset Custom = new()
    {
        Id = "custom", Title = "Other Anthropic-compatible API", Backend = ModelBackend.AnthropicAPI, BaseURL = new("https://api.example.com/anthropic"),
        NeedsAPIKey = true, AllowsCustomBaseURL = true,
    };
    public static readonly ModelPreset CustomOpenAI = new()
    {
        Id = "custom-openai", Title = "Other OpenAI-compatible API", Backend = ModelBackend.OpenAI, BaseURL = new("https://api.example.com/v1"),
        AllowsCustomBaseURL = true,
    };
    /// <summary>Models through the OpenCode CLI; ids like "deepseek-v4.1-flash-free" or "provider/model".</summary>
    public static readonly ModelPreset Opencode = new()
    {
        Id = "opencode", Title = "OpenCode (CLI)", Backend = ModelBackend.OpenCode, BaseURL = new("http://127.0.0.1"),
        DefaultModel = "deepseek-v4.1-flash-free",
        Models = ["deepseek-v4.1-flash-free", "mimo-v2.6-flash-free", "nemotron-3.5-super-vl-free", "hy4-flash-free"],
        KeyHelpURL = new("https://opencode.ai/download"), TextOnlyModels = ["deepseek-v4.1-flash-free", "hy4-flash-free"],
    };
    /// <summary>OpenAI models through the Codex CLI and its ChatGPT sign-in; the base URL is unused.</summary>
    public static readonly ModelPreset Codex = new()
    {
        Id = "codex", Title = "Codex (ChatGPT sign-in)", Backend = ModelBackend.Codex, BaseURL = new("http://127.0.0.1"),
        DefaultModel = "gpt-6.3-astra", Models = ["gpt-6.3-astra", "gpt-6.2-sol", "gpt-6.2-astra", "gpt-6.1-sol", "gpt-6.1-terra"],
        KeyHelpURL = new("https://developers.openai.com/codex/cli"), ReasoningEffort = "low",
    };

    public static readonly IReadOnlyList<ModelPreset> All =
        [Opencode, Codex, Minimax, Deepseek, Kimi, Openrouter, Openai, Gemini, Groq, Anthropic, Ollama, Lmstudio, Custom, CustomOpenAI];

    public static ModelPreset? Preset(string id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>The preset a saved base URL belongs to (Custom / CustomOpenAI when none matches). Local servers match by port too.</summary>
    public static ModelPreset Preset(Uri baseURL, ModelBackend backend)
    {
        if (backend == ModelBackend.Ollama) return Ollama;
        if (backend == ModelBackend.Codex) return Codex;
        var target = EndpointKey(baseURL);
        return All.FirstOrDefault(p => p.Id is not ("custom" or "custom-openai") && p.Backend == backend && EndpointKey(p.BaseURL) == target)
            ?? (backend == ModelBackend.OpenAI ? CustomOpenAI : Custom);
    }

    private static string EndpointKey(Uri url) =>
        !url.IsAbsoluteUri ? "" : (HTTPModelConfig.IsLoopback(url) ? "localhost" : HTTPModelConfig.NormalizedHost(url)) + ":" + (url.IsDefaultPort ? "" : url.Port.ToString(CultureInfo.InvariantCulture));

    /// <summary>The name in listed under which this preset's server serves model. Ollama reads a name without a tag as
    /// name:latest and ignores case; every other server takes the id exactly as listed.</summary>
    public string? ListedModel(string model, IEnumerable<string> listed)
    {
        var wanted = model.Trim();
        if (wanted.Length == 0) return null;
        if (Backend != ModelBackend.Ollama) return listed.FirstOrDefault(m => m.Trim() == wanted);
        var key = OllamaModelKey(wanted);
        return listed.FirstOrDefault(m => OllamaModelKey(m) == key);
    }

    public static string OllamaModelKey(string name)
    {
        var t = name.Trim().ToLowerInvariant();
        return t[(t.LastIndexOf('/') + 1)..].Contains(':') ? t : t + ":latest";
    }

    public bool IsTextOnly(string model) => TextOnlyModels.Contains(model.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>A configuration for this preset. The key is dropped for Ollama and Codex, which take none.</summary>
    public HTTPModelConfig MakeConfig(string? model = null, string apiKey = "", string systemPrompt = "", Uri? baseURL = null)
    {
        model ??= DefaultModel;
        var url = baseURL ?? BaseURL;
        return new(Backend, url, model, Backend is ModelBackend.Ollama or ModelBackend.Codex ? "" : apiKey, systemPrompt,
            apiKeyHeader: ApiKeyHeader, reasoningEffort: ReasoningEffortLadder.Start(model, ReasoningEffort, url),
            sendsImages: !IsTextOnly(model), extraHeaders: ExtraHeaders, presetID: Id);
    }

    /// <summary>The agent's configuration: its system prompt and the example exchange that keeps models in the command
    /// format (upstream agentConfig; the prompts live in Hyperglide.Core).</summary>
    public HTTPModelConfig AgentConfig(string model, string apiKey, string systemPrompt, string exampleUser, string exampleReply, Uri? baseURL = null) =>
        MakeConfig(model, apiKey, systemPrompt, baseURL) with { ExampleUser = exampleUser, ExampleReply = exampleReply };
}

/// <summary>The reasoning_effort values to try, lowest first, when a server rejects the one sent. A rejected "low"
/// (or any value not on the ladder) drops the field instead.</summary>
public static class ReasoningEffortLadder
{
    internal const string GeminiHost = "generativelanguage.googleapis.com";
    private static readonly string[] Steps = ["none", "minimal", "low"];

    public static string? Next(string? effort) => Position(effort) is var i && i >= 0 && i + 1 < Steps.Length ? Steps[i + 1] : null;

    /// <summary>For Gemini with "none" configured, the lowest level the model accepts, so the first request isn't rejected.</summary>
    public static string? Start(string model, string? configured, Uri baseURL)
    {
        if (!string.Equals(configured, "none", StringComparison.OrdinalIgnoreCase) || HTTPModelConfig.NormalizedHost(baseURL) != GeminiHost) return configured;
        // Names without a number (gemini-helium) are newer than those with one, and none of them can go without thinking.
        if (GeminiVersion(model) is not var (major, minor)) return model.Contains("gemini-", StringComparison.OrdinalIgnoreCase) ? "minimal" : configured;
        return major >= 4 ? "low"
            : major == 3 && model.Contains("flash", StringComparison.OrdinalIgnoreCase) ? (minor >= 8 ? "low" : "minimal")
            : configured;
    }

    /// <summary>The remembered value when it is further down the ladder than the configured one.</summary>
    internal static string? Resolved(string? configured, string? remembered)
    {
        int from = Position(configured), to = Position(remembered);
        return from >= 0 && to > from ? Steps[to] : configured;
    }

    private static int Position(string? effort) => effort is null ? -1 : Array.IndexOf(Steps, effort.ToLowerInvariant());

    private static (int, int)? GeminiVersion(string model)
    {
        var id = model.ToLowerInvariant();
        int at = id.IndexOf("gemini-", StringComparison.Ordinal);
        if (at < 0) return null;
        var parts = new string([.. id[(at + 7)..].TakeWhile(c => char.IsAsciiDigit(c) || c == '.')]).Split('.');
        return int.TryParse(parts[0], out var major) ? (major, parts.Length > 1 && int.TryParse(parts[1], out var minor) ? minor : 0) : null;
    }
}

/// <summary>Remembers across launches, per server and model, the reasoning_effort the ladder settled on. Keys hold the
/// base URL without credentials and the model; never the API key. Used on the UI thread.
/// App wiring: new(() => settings.LearnedReasoningEfforts, v => settings.LearnedReasoningEfforts = v).</summary>
public sealed class ReasoningEffortStore(Func<IReadOnlyDictionary<string, string>>? load, Action<Dictionary<string, string>>? save)
{
    public static readonly ReasoningEffortStore InMemoryOnly = new(null, null);

    internal static string Key(HTTPModelConfig c) =>
        $"{(c.BaseURL.IsAbsoluteUri ? $"{c.BaseURL.Scheme}://{HTTPModelConfig.NormalizedHost(c.BaseURL)}{(c.BaseURL.IsDefaultPort ? "" : ":" + c.BaseURL.Port)}{c.BaseURL.AbsolutePath.TrimEnd('/')}" : "")}|{c.Model}";

    internal string? Effort(HTTPModelConfig c) => load?.Invoke().GetValueOrDefault(Key(c));
    internal void Remember(string effort, HTTPModelConfig c) => Change(d => d[Key(c)] = effort);
    internal void Forget(HTTPModelConfig c)
    {
        if (Effort(c) is not null) Change(d => d.Remove(Key(c)));
    }
    private void Change(Action<Dictionary<string, string>> edit)
    {
        if (load is null || save is null) return;
        var copy = new Dictionary<string, string>(load());
        edit(copy);
        save(copy);
    }
}

/// <summary>Outcome of a connection test (Settings' Test button). Message is for the user in either case.</summary>
public sealed record ModelConnectionTest(bool Ok, int? FirstTokenMs, int? TotalMs, string Message, HTTPModelErrorReason? Reason = null);

public enum HTTPModelSessionErrorKind
{
    NotConfigured, MissingAPIKey, MissingModel, InvalidBaseURL,
    /// <summary>Plain http on the internet while a key would be sent.</summary>
    InsecureBaseURL,
    UnsupportedBackend,
    /// <summary>The key or address isn't the one the running conversation was started with: nothing more may be sent.</summary>
    ConnectionChanged,
}

public sealed record HTTPModelSessionError(HTTPModelSessionErrorKind Kind, string? Provider = null)
{
    public string Description => Kind switch
    {
        HTTPModelSessionErrorKind.ConnectionChanged => ConnectionIdentities.ChangedMessage,
        HTTPModelSessionErrorKind.NotConfigured => L10n.Tr("http.error.not_configured"),
        HTTPModelSessionErrorKind.MissingAPIKey => L10n.Format("http.error.missing_key", Provider),
        HTTPModelSessionErrorKind.MissingModel => L10n.Format("http.error.missing_model", Provider),
        HTTPModelSessionErrorKind.InvalidBaseURL => L10n.Format("http.error.invalid_url", Provider),
        HTTPModelSessionErrorKind.InsecureBaseURL => L10n.Format("http.error.insecure_url", Provider),
        _ => L10n.Tr("http.error.unsupported_backend"),
    };
}

/// <summary>An error whose Message is written for the user, in the interface language.</summary>
public abstract class UserFacingException : Exception
{
    public abstract override string Message { get; }
    /// <summary>The message to show for any error; one that isn't written for the user gives the fallback.</summary>
    public static string Describe(Exception e, string fallbackKey = "http.error.check_settings") => e is UserFacingException ? e.Message : L10n.Tr(fallbackKey);
}

public sealed class HTTPModelSessionException(HTTPModelSessionError error) : UserFacingException
{
    public HTTPModelSessionException(HTTPModelSessionErrorKind kind, string? provider = null) : this(new HTTPModelSessionError(kind, provider)) { }
    public HTTPModelSessionError Error => error;
    public override string Message => error.Description;
}
