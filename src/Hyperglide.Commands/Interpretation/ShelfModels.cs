using System.Net.Http;
using Hyperglide.Backends;
namespace Hyperglide.Commands;

/// <summary>The way to the selected model. UI thread.
/// usesClaude: a Claude Code model is selected. apiConfig: the selected API connection with its key, null when it can't be used now.
/// isReady: no task, no waiting question, and the same check of account and consent as before a task (ModelStartGate).</summary>
public sealed class ShelfModels(AppSettings settings, Func<bool> usesClaude, Func<ModelBackend?> backend, Func<HTTPModelConfig?> apiConfig, Func<bool> isReady,
    HttpClient client, ClaudeShelfInterpreter? claude = null, Func<HTTPModelConfig, string?>? onDataRetentionRefusal = null) : IShelfModels
{
    public bool CanInterpret => settings.ModelInterpretsCommands && settings.IsAIActivated && (usesClaude() ? claude is not null : backend() is { } b && HTTPShelfInterpreter.Supports(b));

    public ShelfChannel? Channel()
    {
        if (!CanInterpret || !isReady()) return null;
        var model = settings.Model;
        bool Holds() => CanInterpret && isReady() && settings.Model == model;
        if (usesClaude())
        {
            var path = settings.ClaudePath;
            return claude!.CaptureAccountCheck() is { } sameAccount ? new(claude, () => Holds() && usesClaude() && settings.ClaudePath == path && sameAccount()) : null;
        }
        if (apiConfig() is not { } config || HTTPShelfInterpreter.Create(config, client) is not { } interpreter) return null;
        bool Same(HTTPModelConfig? now) => now is not null && now.Backend == config.Backend && now.BaseURL == config.BaseURL && now.Model == config.Model && now.ApiKey == config.ApiKey;
        return new(interpreter, () => Holds() && !usesClaude() && Same(apiConfig()),
            failure => failure == ShelfInterpretationFailure.DataRetentionRequired ? onDataRetentionRefusal?.Invoke(config) : null);
    }
}

/// <summary>One request to an HTTP API, outside any conversation.</summary>
public sealed class HTTPShelfInterpreter : IShelfInterpreter
{
    private readonly HTTPModelConfig config;
    private readonly HttpClient client;
    internal int ReplyLimit = HTTPModelTransport.DefaultReplyLimit;
    private HTTPShelfInterpreter(HTTPModelConfig config, HttpClient client) => (this.config, this.client) = (config, client);

    public static bool Supports(ModelBackend backend) => backend is ModelBackend.AnthropicAPI or ModelBackend.OpenAI or ModelBackend.Ollama;

    /// <summary>Null for a backend it doesn't support and for incomplete settings.</summary>
    public static HTTPShelfInterpreter? Create(HTTPModelConfig config, HttpClient client) => !Supports(config.Backend) || config.ValidationError() is not null ? null
        : new(config with
        {
            // The agent's prompt, the user's instructions and the example are in config.
            SystemPrompt = ShelfInterpretationRequest.SystemPrompt, ExampleUser = "", ExampleReply = "", SendsImages = false,
            // One short line. The plan raises the limit by itself for a model that may reason first.
            MaxTokens = config.Backend == ModelBackend.OpenAI ? 512 : 64, DisableThinking = true, PromptCaching = false, CompactOlderScreens = false,
        }, client);

    public async Task<string> InterpretAsync(ShelfInterpretationRequest request, Func<Task> beforeSending, CancellationToken cancel)
    {
        var text = new System.Text.StringBuilder();
        var stops = new List<string>();
        int ends = 0;
        bool textAfterStop = false;
        try
        {
            await HTTPModelTransport.RunAsync(new HTTPModelRequestPlan(config, [HTTPChatMessage.User(request.Message)]), client, e =>
            {
                switch (e)
                {
                    case HTTPStreamEvent.Text t:
                        text.Append(t.Value);
                        textAfterStop |= stops.Count > 0 || ends > 0;
                        break;
                    case HTTPStreamEvent.StopReason s: stops.Add(s.Reason); break;
                    case HTTPStreamEvent.Finished: ends++; break;
                }
            }, HTTPRetryPolicy.None, beforeSending: beforeSending, isExactReply: true, replyLimit: ReplyLimit, cancel: cancel);
        }
        catch (Exception e) when (e is not (OperationCanceledException or ShelfInterpretationException))
        {
            throw new ShelfInterpretationException(HTTPModelErrors.ReasonFor(e, config) == HTTPModelErrorReason.DataRetentionRequired
                ? ShelfInterpretationFailure.DataRetentionRequired : ShelfInterpretationFailure.Failed);
        }
        cancel.ThrowIfCancellationRequested();
        if (stops.FirstOrDefault() == "refusal") throw new ShelfInterpretationException(ShelfInterpretationFailure.Refused);
        // One end with one reason. A second one, also a normal one, contradicts the first.
        if (ends != 1 || textAfterStop || stops is not ["end_turn" or "stop"]) throw new ShelfInterpretationException(ShelfInterpretationFailure.CutOff);
        return text.ToString();
    }
}
