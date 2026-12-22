namespace Hyperglide.Backends;

/// <summary>The one session AgentController talks to. It forwards to the backend of the selected model: Claude Code, OpenCode or
/// HTTP (every other preset, Codex included). A model change takes effect at the next start or restart; only the backend in
/// use is ever created or running.</summary>
public sealed class ModelSessionRouter(Func<bool> wantsAPI, Func<IModelSession> makeClaude, Func<HTTPModelSession> makeHTTP,
    Func<bool>? wantsOpenCode = null, Func<OpenCodeSession>? makeOpenCode = null) : IModelSession
{
    private Action<ModelEvent>? eventHandler;
    private Action<string?>? terminationHandler;
    private IModelSession? claude, active;
    private HTTPModelSession? http;
    private OpenCodeSession? openCode;

    public Action<ModelEvent>? EventHandler { get => eventHandler; set { eventHandler = value; if (active is not null) active.EventHandler = value; } }
    public Action<string?>? TerminationHandler { get => terminationHandler; set { terminationHandler = value; if (active is not null) active.TerminationHandler = value; } }

    /// <summary>True while an API backend starts or restarts a conversation (it reads its configuration then). The config provider
    /// uses it to tell a new conversation, which takes the selected model, from a turn of the running one.</summary>
    public bool IsLaunchingAPI { get; private set; }
    public bool IsRunning => active?.IsRunning ?? false;
    public bool KeepsEarlierScreens => active?.KeepsEarlierScreens ?? true;
    public bool AccountMayHaveChanged => active?.AccountMayHaveChanged ?? false;
    public bool AccountHasChanged => active?.AccountHasChanged ?? false;

    public void Start() => Launch(s => s.Start());
    public void Restart(ModelLaunchConfig? config) => Launch(s => s.Restart(config));
    public void Send(string text, byte[]? imageJpeg, MessagePriority? priority) =>
        (active ?? throw new ClaudeSessionException(ClaudeSessionErrorKind.NotRunning)).Send(text, imageJpeg, priority);
    public void Interrupt() => active?.Interrupt();
    public void Shutdown() => active?.Shutdown();

    /// <summary>Opens (or keeps open) the API connection so the next instruction skips the TLS handshake. Cheap and rate-limited; does
    /// nothing for Claude Code, which keeps its own warm process.</summary>
    public void WarmUp()
    {
        if (wantsOpenCode?.Invoke() == true) { if (openCode is not null && active == openCode) openCode.WarmUp(); }
        else if (wantsAPI() && http is { IsRunning: true } && active == http) http.WarmUp();
    }

    private void Launch(Action<IModelSession> body)
    {
        var target = Select();
        IsLaunchingAPI = target == http || target == openCode;
        try { body(target); } finally { IsLaunchingAPI = false; }
    }

    private IModelSession Select()
    {
        IModelSession target = wantsOpenCode?.Invoke() == true && makeOpenCode is not null ? openCode ??= makeOpenCode()
            : wantsAPI() ? http ??= makeHTTP() : claude ??= makeClaude();
        if (active == target) return target;
        if (active is { } old)
        {
            (old.EventHandler, old.TerminationHandler) = (null, null);
            old.Shutdown();
        }
        (target.EventHandler, target.TerminationHandler) = (eventHandler, terminationHandler);
        return active = target;
    }

    /// <summary>A session of its own for one API model.</summary>
    public static IModelSession MakeAPISession(HTTPModelConfig config) =>
        config.Backend == ModelBackend.OpenCode ? new OpenCodeSession(() => config) : new HTTPModelSession(() => config);
}

/// <summary>The API connection the running conversation was started with. A task keeps its server, key and model even when settings
/// change meanwhile; everything else gets the current configuration.</summary>
public sealed class APIConnectionPin
{
    public (string PresetId, HTTPModelConfig Config)? Launched { get; private set; }

    /// <summary>The configuration for the API backend, null when a Claude Code model is selected.</summary>
    /// <param name="presetId">The selected API preset, null for Claude Code.</param>
    /// <param name="withoutKey">The selection's configuration, no key read.</param>
    /// <param name="withKey">The same with its key; throws APIKeyAccessException when that can't be used for the address.</param>
    /// <param name="isLaunching">A conversation starts or restarts now (ModelSessionRouter.IsLaunchingAPI).</param>
    /// <param name="isBusy">A task is running.</param>
    /// <exception cref="HTTPModelSessionException">ConnectionChanged: the key isn't the one the task started with. Nothing may be sent.</exception>
    public HTTPModelConfig? Config(string? presetId, Func<HTTPModelConfig?> withoutKey, Func<HTTPModelConfig?> withKey, APIKeyStore keys, bool isLaunching, bool isBusy)
    {
        if (isLaunching) Launched = null; // A launch that fails leaves nothing to go back to.
        else if (isBusy && Launched is { } launched)
        {
            // Compared without reading a key: the new selection's key is none of this task's business.
            var now = withoutKey();
            bool another = presetId != launched.PresetId || now?.Model != launched.Config.Model || now?.BaseURL != launched.Config.BaseURL;
            bool usesKey = launched.Config.Backend is ModelBackend.AnthropicAPI or ModelBackend.OpenAI;
            var config = !another ? withKey()
                : launched.Config with { ApiKey = usesKey ? keys.RequestKey(launched.PresetId, launched.Config.BaseURL, launched.Config.ProviderName) : "" };
            return config is not null && config.ApiKey != launched.Config.ApiKey ? throw new HTTPModelSessionException(HTTPModelSessionErrorKind.ConnectionChanged) : config;
        }
        var current = withKey();
        // Not outside a launch: warming up for a model the user is only looking at must not become the connection a task falls back to.
        if (isLaunching && current is not null && presetId is not null) Launched = (presetId, current);
        return current;
    }

    /// <summary>The task is over and its conversation gone.</summary>
    public void Clear() => Launched = null;
}
