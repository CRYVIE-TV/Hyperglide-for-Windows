using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Hyperglide.Backends;

/// <summary>What a turn's input is made of.</summary>
public abstract record CodexInput
{
    public sealed record Text(string Value) : CodexInput;
    public sealed record Jpeg(byte[] Data) : CodexInput;
    public sealed record Wav(byte[] Data) : CodexInput;
}

/// <summary>One message from the server.</summary>
internal abstract record CodexMessage
{
    public sealed record Response(int Id, JsonElement? Result) : CodexMessage;
    public sealed record ErrorResponse(int Id, int? Code, string Message) : CodexMessage;
    /// <summary>Something the server asks for (approvals, tool calls, token refresh…): always rejected.</summary>
    public sealed record Request(JsonElement Id, string Method) : CodexMessage;
    public sealed record Notification(string Method, JsonElement? Params) : CodexMessage;
}

/// <summary>The Codex CLI's app-server (JSON-RPC over stdio): where the program is, how it is launched locked down, and the
/// messages exchanged with it. Lock-down, in layers (each alone should be enough):
/// launch flags switch off every tool feature and history; no provider key or endpoint reaches the process, and a request
/// goes on only for a ChatGPT account, a config that can be read whole and a thread on exactly the requested OpenAI model
/// without project instruction files; the thread disables every MCP server and plugin by name, runs read-only with
/// approvals "never", no environment, no fallback, and is ephemeral; every request from the server is rejected, and a turn
/// that starts anything but a message, reasoning or a plan fails.
/// The ChatGPT sign-in is used in place, from Codex's own store: it is never read or copied here.</summary>
public static class CodexAppServer
{
    /// <summary>The path from Settings, asked at every launch, from any thread. The app sets it once.</summary>
    public static Func<string?>? ConfiguredPath { get; set; }

    // ---- Locating

    internal static IEnumerable<string> CandidatePaths(string home, string? path = null) =>
        CliSearch.InFolders("codex", CliSearch.PathFolders(path).Concat(CliSearch.KnownFolders(home))).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The codex program to run: the native executable behind the npm launcher when there is one. Null: not installed.</summary>
    /// <param name="custom">The path from Settings, tried first; empty = none.</param>
    public static CliCommand? Locate(string? custom = null, string? home = null, string? path = null) =>
        (string.IsNullOrWhiteSpace(custom) ? [] : new[] { custom.Trim().Trim('"') }).Concat(CandidatePaths(home ?? CliSearch.Home, path))
        .Where(File.Exists).Select(Launcher).FirstOrDefault(c => c is not null);

    private static CliCommand? Launcher(string found) =>
        CliCommand.Resolve(found) is not { } command ? null
        : command.PrefixArguments.Count > 0 && NativeBinary(command.PrefixArguments[0]) is { } native ? new(native, []) : command;

    /// <summary>For the npm package's bin\codex.js launcher, the platform binary it would run.</summary>
    internal static string? NativeBinary(string launcherScript) =>
        Path.GetDirectoryName(Path.GetDirectoryName(launcherScript)) is { } root ? NativeCandidates(root).FirstOrDefault(File.Exists) : null;

    internal static IEnumerable<string> NativeCandidates(string packageRoot)
    {
        var (package, triple) = RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? ("codex-win32-arm64", "aarch64-pc-windows-msvc") : ("codex-win32-x64", "x86_64-pc-windows-msvc");
        string[] roots = [Path.Combine(packageRoot, "node_modules", "@openai", package), Path.Combine(Path.GetDirectoryName(packageRoot) ?? packageRoot, package), packageRoot];
        return roots.SelectMany(r => new[] { Path.Combine(r, "vendor", triple, "bin", "codex.exe"), Path.Combine(r, "vendor", triple, "codex", "codex.exe") });
    }

    // ---- Launching

    /// <summary>Everything that is, or adds, a tool, plus hooks and memories. Unknown names only produce a config warning.</summary>
    internal static readonly string[] DisabledFeatures =
    [
        "shell_tool", "unified_exec", "unified_exec_tty", "shell_snapshot", "apply_patch_freeform",
        "apps", "plugins", "remote_plugin", "browser_use", "browser_use_external", "computer_use",
        "in_app_browser", "image_generation", "view_image", "multi_agent", "goals", "sleep_tool",
        "tool_suggest", "hooks", "memories", "code_mode_host", "js_repl", "realtime_conversation",
        "skill_mcp_dependency_install", "workspace_dependencies", "worktrees", "web_search_request",
    ];

    internal static List<string> LaunchArguments()
    {
        List<string> arguments = ["app-server"];
        foreach (var setting in DisabledFeatures.Select(f => $"features.{f}=false").Concat(
        [
            "web_search=\"disabled\"", "sandbox_mode=\"read-only\"", "approval_policy=\"never\"", "history.persistence=\"none\"",
            "analytics.enabled=false", "check_for_update_on_startup=false", "include_apps_instructions=false",
            "include_permissions_instructions=false", "include_environment_context=false",
            // No project AGENTS.md from the working directory or above it. The global one isn't covered (see UnexpectedInstructionSources).
            "project_doc_max_bytes=0", "project_doc_fallback_filenames=[]", "model_provider=\"openai\"",
        ])) arguments.AddRange(["-c", setting]);
        return arguments;
    }

    /// <summary>Without the variables a parent Codex session sets for its children (CODEX_*, except CODEX_HOME) and without any
    /// provider key or endpoint, so Codex can only use the ChatGPT sign-in.</summary>
    internal static Dictionary<string, string> LaunchEnvironment(IReadOnlyDictionary<string, string> source)
    {
        var env = ClaudeEnvironment.Sanitized(source);
        foreach (var key in env.Keys.Where(k => (k.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase) && !k.Equals("CODEX_HOME", StringComparison.OrdinalIgnoreCase)) || IsProviderCredential(k)).ToList())
            env.Remove(key);
        env["NO_COLOR"] = "1";
        return env;
    }

    /// <summary>A variable that could make Codex use an API key or another endpoint instead of the ChatGPT sign-in.</summary>
    internal static bool IsProviderCredential(string key)
    {
        var upper = key.ToUpperInvariant();
        return upper.StartsWith("OPENAI_", StringComparison.Ordinal) || upper.Contains("API_KEY") || upper.EndsWith("_BASE_URL", StringComparison.Ordinal);
    }

    // ---- Messages

    internal static JsonObject InitializeParams() => new()
    {
        ["clientInfo"] = new JsonObject { ["name"] = "glide", ["title"] = "Hyperglide", ["version"] = "1" },
        ["capabilities"] = new JsonObject { ["experimentalApi"] = true },
    };

    /// <summary>Every MCP server and plugin the user configured, by name, switched off, and the feature flags again (a thread's
    /// config wins over the launch flags).</summary>
    internal static JsonObject ThreadConfig(IEnumerable<string> mcpServers, IEnumerable<string> plugins)
    {
        static JsonObject Off(IEnumerable<string> names) => new(names.Select(n => KeyValuePair.Create<string, JsonNode?>(n, new JsonObject { ["enabled"] = false })));
        return new()
        {
            ["mcp_servers"] = Off(mcpServers), ["plugins"] = Off(plugins),
            ["features"] = new JsonObject(DisabledFeatures.Select(f => KeyValuePair.Create<string, JsonNode?>(f, false))),
            ["web_search"] = "disabled",
        };
    }

    /// <summary>The names under mcp_servers and plugins in a config/read result. Fails closed: servers that can't be named can't be
    /// switched off, and a config that points the OpenAI provider or the ChatGPT backend elsewhere, or gives the provider
    /// its own credentials, stops everything.</summary>
    internal static (List<string> McpServers, List<string> Plugins) ConfiguredNames(JsonElement? result)
    {
        if (result.Obj("config") is not { } found) throw CodexException.Protocol("config/read without a config");
        JsonElement? config = found;
        List<string> Names(string key)
        {
            if (config.Get(key) is not { } value) return [];
            return ((JsonElement?)value).AsObject() is { } table ? [.. ((JsonElement?)table).Keys().Order(StringComparer.Ordinal)] : throw CodexException.Protocol($"config/read: {key} isn't a table");
        }
        static CodexException Foreign(string setting) => new(CodexFailureKind.ForeignEndpoint, setting);
        if (!config.Get("openai_base_url").IsNullOrMissing()) throw Foreign("openai_base_url");
        if (config.Get("chatgpt_base_url") is var chat && !chat.IsNullOrMissing() && !IsChatGPTBackend(chat.Text())) throw Foreign("chatgpt_base_url");
        if (config.Get("model_provider") is var provider && !provider.IsNullOrMissing() && provider.Text() != "openai") throw Foreign("model_provider");
        if (config.Get("model_providers") is var providers && !providers.IsNullOrMissing())
        {
            if (providers.AsObject() is null) throw CodexException.Protocol("config/read: model_providers isn't a table");
            if (providers.Get("openai") is var openAI && !openAI.IsNullOrMissing()) CheckOpenAIProvider(openAI);
        }
        return (Names("mcp_servers"), Names("plugins"));

        static void CheckOpenAIProvider(JsonElement? openAI)
        {
            const string name = "model_providers.openai";
            if (openAI.AsObject() is null) throw CodexException.Protocol($"config/read: {name} isn't a table");
            if (openAI.Get("base_url") is var url && !url.IsNullOrMissing() && !IsChatGPTBackend(url.Text())) throw Foreign(name + ".base_url");
            foreach (var key in new[] { "env_key", "experimental_bearer_token", "auth" })
                if (!openAI.Get(key).IsNullOrMissing()) throw Foreign($"{name}.{key}");
            // Headers that replace the ChatGPT sign-in or its workspace; others are harmless.
            foreach (var key in new[] { "http_headers", "env_http_headers" })
            {
                if (openAI.Get(key) is var headers && headers.IsNullOrMissing()) continue;
                if (headers.AsObject() is null) throw CodexException.Protocol($"config/read: {name}.{key} isn't a table");
                if (headers.Keys().Any(h => h.ToLowerInvariant() is "authorization" or "chatgpt-account-id")) throw Foreign($"{name}.{key}");
            }
        }
    }

    /// <summary>Whether value is an https address on exactly chatgpt.com: no user or password, the default port.</summary>
    internal static bool IsChatGPTBackend(string? value) => AddressOn(value, "chatgpt.com") is not null;

    /// <summary>The sign-in page Codex asks to open, when it is on one of OpenAI's two sign-in hosts. Null for anything else.</summary>
    internal static Uri? LoginURL(string? value) => AddressOn(value, "auth.openai.com", "chatgpt.com");

    /// <summary>https, exactly one of the hosts, no user data and the default port. Only printable ASCII without the backslash (the
    /// characters every URL parser agrees about), and the raw text up to the path must be the host, so nothing hides next to it.</summary>
    private static Uri? AddressOn(string? value, params ReadOnlySpan<string> hosts)
    {
        if (value is null || !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !value.All(c => c > ' ' && c < 0x7F && c != '\\')) return null;
        var rest = value[8..];
        var authority = rest[..(rest.IndexOfAny(['/', '?', '#']) is var end and >= 0 ? end : rest.Length)].ToLowerInvariant();
        foreach (var host in hosts)
            if ((authority == host || authority == host + ":443") && Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Host == host) return url;
        return null;
    }

    internal const string ConfigReadMethod = "config/read", AccountReadMethod = "account/read", AccountUpdatedMethod = "account/updated",
        LoginStartMethod = "account/login/start", LoginCompletedMethod = "account/login/completed", LoginCancelMethod = "account/login/cancel";

    /// <summary>Only a ChatGPT sign-in passes.</summary>
    internal static void CheckAccount(JsonElement? result)
    {
        if (result.Obj("account") is not { } account) throw new CodexException(CodexFailureKind.NotSignedIn);
        var type = account.Get("type").Text();
        // The type ends up in logs: only known names.
        if (type != "chatgpt") throw new CodexException(CodexFailureKind.NotChatGPTAccount, type is "apiKey" or "amazonBedrock" or "gcp" ? type : "unknown");
    }

    /// <summary>The thread must run exactly the model on the OpenAI provider, and its instructions may come only from the global
    /// AGENTS.md in codexHome, never from a project file. Returns the thread id.</summary>
    internal static string CheckThreadStart(JsonElement? result, string model, string codexHome)
    {
        var id = result.Get("thread").Str("id") ?? throw CodexException.Protocol("thread/start without a thread id");
        var actual = result.Str("model") ?? "";
        if (actual != model) throw new CodexException(CodexFailureKind.ModelSubstituted, model, actual);
        if (result.Str("modelProvider") != "openai") throw new CodexException(CodexFailureKind.ForeignEndpoint, "modelProvider");
        if (result.Get("instructionSources") is { } sources)
        {
            var list = ((JsonElement?)sources).List()?.Select(s => s.Text()).ToList();
            if (list is null || list.Contains(null)) throw CodexException.Protocol("thread/start: instructionSources");
            if (UnexpectedInstructionSources(list!, codexHome).Count > 0) throw CodexException.Protocol("thread/start loaded a project instruction file");
        }
        return id;
    }

    /// <summary>The instruction files that aren't the global AGENTS.md / AGENTS.override.md: Codex has no setting to skip those.</summary>
    internal static List<string> UnexpectedInstructionSources(IEnumerable<string> sources, string codexHome)
    {
        var allowed = new[] { "AGENTS.md", "AGENTS.override.md" }.Select(n => RealPath(Path.Combine(codexHome, n))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. sources.Where(s => !allowed.Contains(RealPath(s)))];
    }

    private static string RealPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        try
        {
            path = Path.GetFullPath(path);
            var folder = Path.GetDirectoryName(path);
            if (folder is not null && new DirectoryInfo(folder).ResolveLinkTarget(true) is { } realFolder) path = Path.Combine(realFolder.FullName, Path.GetFileName(path));
            return File.Exists(path) && File.ResolveLinkTarget(path, true) is { } target ? target.FullName : path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return path; }
    }

    /// <summary>Where Codex keeps its sign-in and global instructions: CODEX_HOME, else %USERPROFILE%\.codex.</summary>
    internal static string CodexHome() => Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } v ? v : Path.Combine(CliSearch.Home, ".codex");

    internal static JsonObject ThreadStartParams(string model, string baseInstructions, string cwd, IEnumerable<string> mcpServers, IEnumerable<string> plugins) => new()
    {
        ["model"] = model, ["modelProvider"] = "openai", ["allowProviderModelFallback"] = false, ["cwd"] = cwd, ["ephemeral"] = true,
        ["approvalPolicy"] = "never", ["sandbox"] = "read-only", ["environments"] = new JsonArray(), ["dynamicTools"] = new JsonArray(),
        ["baseInstructions"] = baseInstructions, ["config"] = ThreadConfig(mcpServers, plugins),
    };

    internal static JsonObject TurnStartParams(string threadID, IEnumerable<CodexInput> input, string? effort)
    {
        var p = new JsonObject
        {
            ["threadId"] = threadID, ["input"] = Json.Array(input.Select(UserInput)), ["environments"] = new JsonArray(), ["approvalPolicy"] = "never",
            ["sandboxPolicy"] = new JsonObject { ["type"] = "readOnly", ["networkAccess"] = false },
        };
        if (!string.IsNullOrEmpty(effort)) p["effort"] = effort;
        return p;
    }

    /// <summary>Text, or a JPEG / WAV as a data: URL (nothing is written to disk).</summary>
    internal static JsonNode UserInput(CodexInput input) => input switch
    {
        CodexInput.Text t => new JsonObject { ["type"] = "text", ["text"] = t.Value, ["text_elements"] = new JsonArray() },
        CodexInput.Jpeg j => new JsonObject { ["type"] = "image", ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(j.Data) },
        _ => new JsonObject { ["type"] = "audio", ["url"] = "data:audio/wav;base64," + Convert.ToBase64String(((CodexInput.Wav)input).Data) },
    };

    /// <summary>Thread items a turn may contain. Anything else is a tool and ends the turn.</summary>
    internal static readonly string[] AllowedItemTypes = ["userMessage", "agentMessage", "reasoning", "plan", "contextCompaction"];

    /// <summary>Requests that ask for nothing to run: rejected, and the turn goes on. Every other one also fails the turn.</summary>
    internal static readonly string[] HarmlessServerRequests = ["account/chatgptAuthTokens/refresh", "attestation/generate"];

    internal static byte[] RequestLine(int id, string method, JsonObject parameters) =>
        Line(new() { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
    internal static byte[] NotificationLine(string method) => Line(new() { ["jsonrpc"] = "2.0", ["method"] = method });
    /// <summary>The error reply that rejects a server request.</summary>
    internal static byte[] RejectionLine(JsonElement id) => Line(new()
    {
        ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()),
        ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Hyperglide does not allow this request." },
    });
    private static byte[] Line(JsonObject o) => Encoding.UTF8.GetBytes(Json.Line(o) + "\n");

    /// <summary>Null for anything that isn't a JSON-RPC message (log noise).</summary>
    internal static CodexMessage? Parse(string line)
    {
        if (Json.ParseObject(line) is not { } o) return null;
        var id = o.Get("id");
        if (o.Get("method").Text() is { } method)
            return id is { ValueKind: JsonValueKind.String or JsonValueKind.Number } requestID ? new CodexMessage.Request(requestID, method)
                : new CodexMessage.Notification(method, o.Get("params").AsObject());
        if (id.Int() is not { } number) return null;
        return o.Get("error").AsObject() is { } error ? new CodexMessage.ErrorResponse(number, error.Get("code").Int(), error.Get("message").Text() ?? "")
            : new CodexMessage.Response(number, o.Get("result").AsObject());
    }
}
