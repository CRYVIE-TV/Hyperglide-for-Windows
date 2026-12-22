using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
namespace Hyperglide.Backends.Tests;

/// <summary>A scripted codex app-server: answers by method and plays notifications after turn/start. Records every line it gets.
/// No process, network, browser or account: every address, id and e-mail is made up.</summary>
internal sealed class FakeCodex : ICodexChannel
{
    /// <summary>A line to push; null ends the output (the process died).</summary>
    public readonly record struct Step(string? Line);
    public static Step Notify(string method, string parameters) => new($$"""{"jsonrpc":"2.0","method":"{{method}}","params":{{parameters}}}""");
    public static Step Ask(string method, string id = "\"server-1\"") => new($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{"threadId":"T1"} }""");
    public static readonly Step Exit = new(null);
    public static Step Item(string type, string phase = "started", string id = "i", string text = "") =>
        Notify("item/" + phase, $$"""{"threadId":"T1","item":{"type":"{{type}}","id":"{{id}}","text":{{JsonSerializer.Serialize(text)}}} }""");
    public static Step Delta(string id, string text) => Notify("item/agentMessage/delta", $$"""{"threadId":"T1","itemId":"{{id}}","delta":{{JsonSerializer.Serialize(text)}}}""");
    public static Step Completed(string status = "completed", string error = "null") =>
        Notify("turn/completed", $$"""{"threadId":"T1","turn":{"id":"U1","status":"{{status}}","items":[],"error":{{error}}} }""");
    public static readonly Step Started = Notify("turn/started", """{"threadId":"T1","turn":{"id":"U1"}}""");

    /// <summary>A turn that streams text in two deltas and completes.</summary>
    public static Step[] Replying(string text) =>
    [
        Started, Item("userMessage"), Item("reasoning"), Item("agentMessage", id: "m1"), Delta("m1", text[..(text.Length / 2)]), Delta("m1", text[(text.Length / 2)..]),
        Item("agentMessage", "completed", "m1", text),
        Notify("thread/tokenUsage/updated", """{"threadId":"T1","tokenUsage":{"last":{"inputTokens":120,"outputTokens":7,"cachedInputTokens":64},"total":{"inputTokens":999,"outputTokens":99,"cachedInputTokens":0}}}"""),
        Completed(),
    ];

    public const string GoodURL = "https://auth.openai.com/oauth/authorize?code_challenge=SECRETCODE&redirect_uri=http%3A%2F%2Flocalhost%3A1455%2Fauth%2Fcallback";
    public static string ChatGPT(string email = "test@example.com") => $$"""{"type":"chatgpt","email":"{{email}}","planType":"plus"}""";
    public static string LoginReply(string url = GoodURL, string id = "login-1") => JsonSerializer.Serialize(new { type = "chatgpt", loginId = id, authUrl = url });

    private readonly CodexLineQueue queue = new();
    private readonly ConcurrentQueue<JsonElement> sent = new();
    private volatile bool closed;
    private JsonElement heldID;

    public ConcurrentDictionary<string, string> Results { get; } = new()
    {
        ["initialize"] = """{"userAgent":"fake"}""",
        ["config/read"] = """{"config":{"mcp_servers":{"blender":{"command":"x","env":{"TOKEN":"secret-token"}},"computer-use":{}},"plugins":{"browser@openai-bundled":{}},"model":"gpt-6.3-astra"}}""",
        ["thread/start"] = """{"thread":{"id":"T1"},"model":"gpt-6.3-astra","modelProvider":"openai"}""",
        ["turn/start"] = """{"turn":{"id":"U1","status":"inProgress"}}""",
        ["model/list"] = """{"data":[{"id":"gpt-6.2-sol","isDefault":false},{"id":"gpt-6.3-astra","isDefault":true}]}""",
        ["account/login/start"] = LoginReply(),
    };
    public Dictionary<string, (int Code, string Message)> Errors { get; } = [];
    /// <summary>Only fails an account/read that asks to renew the session.</summary>
    public bool FailsOnlyRefresh;
    public HashSet<string> Silent { get; } = [];
    public HashSet<string> ExitsOn { get; } = [];
    /// <summary>Called when a method arrives, before its reply.</summary>
    public Dictionary<string, Action> OnMethod { get; } = [];
    public Dictionary<string, Step[]> Before { get; } = [];
    public Dictionary<string, Step[]> After { get; } = [];
    public Step[] Turn;

    public FakeCodex(params Step[] turn)
    {
        Turn = turn.Length > 0 ? turn : Replying("Hello");
        Account = ChatGPT();
    }
    /// <summary>For sign-ins: nobody is signed in unless account says so.</summary>
    public static FakeCodex ForLogin(string account = "null") => new() { Account = account, Config = "{}" };

    public string Account { set => Results["account/read"] = $$"""{"account":{{value}},"requiresOpenaiAuth":true}"""; }
    public string Config { set => Results["config/read"] = $$"""{"config":{{value}}}"""; }

    public JsonElement[] Sent => [.. sent];
    public string[] Methods => [.. Sent.Select(s => ((JsonElement?)s).Str("method")).OfType<string>()];
    public JsonElement?[] Params(string method) => [.. Sent.Where(s => ((JsonElement?)s).Str("method") == method).Select(s => ((JsonElement?)s).Get("params"))];
    public bool?[] RefreshFlags => [.. Params("account/read").Select(p => p.Bool("refreshToken"))];
    public string[] Cancelled => [.. Params("account/login/cancel").Select(p => p.Str("loginId") ?? "none")];
    public string TurnText => Params("turn/start")[0].Get("input").List()![0].Str("text")!;
    public bool IsClosed => closed;

    public string WorkDirectory => @"C:\fake";
    public void Send(byte[] line)
    {
        Assert.Equal((byte)'\n', line[^1]);
        Assert.Equal(1, line.Count(b => b == '\n'));
        var o = JsonDocument.Parse(line).RootElement.Clone();
        sent.Enqueue(o);
        if (closed) throw new CodexException(CodexFailureKind.ProcessExited);
        JsonElement? message = o;
        if (message.Str("method") is not { } method || message.Get("id") is not { } id) return;
        if (Silent.Contains(method)) { heldID = id; return; }
        if (ExitsOn.Contains(method)) { queue.Finish(null); return; }
        if (Errors.TryGetValue(method, out var error) && (!FailsOnlyRefresh || message.Get("params").Bool("refreshToken") == true))
        {
            Push($$"""{"jsonrpc":"2.0","id":{{id.GetRawText()}},"error":{"code":{{error.Code}},"message":{{JsonSerializer.Serialize(error.Message)}} } }""");
            return;
        }
        if (OnMethod.TryGetValue(method, out var action)) action();
        Play(Before.GetValueOrDefault(method) ?? []);
        Reply(method, id);
        Play(After.GetValueOrDefault(method) ?? []);
        if (method == "turn/start") Play(Turn);
    }
    /// <summary>Answers the request a Silent method left waiting.</summary>
    public void AnswerHeld(string method) => Reply(method, heldID);
    private void Reply(string method, JsonElement id) => Push($$"""{"jsonrpc":"2.0","id":{{id.GetRawText()}},"result":{{Results.GetValueOrDefault(method, "{}")}}}""");
    private void Push(string line) => queue.Push(line);
    public void Play(params Step[] steps)
    {
        foreach (var step in steps) if (step.Line is { } line) Push(line); else queue.Finish(null);
    }

    public void Complete(string id = "\"login-1\"", bool success = true) =>
        Play(Notify("account/login/completed", $$"""{"loginId":{{id}},"success":{{(success ? "true" : "false")}},"error":{{(success ? "null" : "\"SECRET test@example.com\"")}}}"""));
    /// <summary>The user finished in the browser: Codex announces it first and switches to the new account later.</summary>
    public void FinishSignIn()
    {
        Complete();
        Account = ChatGPT();
        Play(Notify("account/updated", """{"authMode":"chatgpt","planType":"plus"}"""));
    }

    public Task<string?> NextLineAsync(TimeSpan timeout, CancellationToken cancel) => queue.NextAsync(timeout, cancel);
    public void Close(TimeSpan? killAfter = null)
    {
        closed = true;
        queue.Finish(new OperationCanceledException());
    }
}

/// <summary>Hands out the servers make gives and remembers them.</summary>
internal sealed class FakeCodexLauncher(Func<int, FakeCodex> make) : ICodexLauncher
{
    private readonly List<FakeCodex> launched = [];
    public FakeCodex[] Launched { get { lock (launched) return [.. launched]; } }
    public ICodexChannel Launch()
    {
        lock (launched)
        {
            var server = make(launched.Count);
            launched.Add(server);
            return server;
        }
    }
    public static FakeCodexLauncher Of(params FakeCodex[] servers) => new(i => i < servers.Length ? servers[i] : throw new CodexException(CodexFailureKind.LaunchFailed, "no more fake servers"));
    public static readonly FakeCodexLauncher Missing = new(_ => throw new CodexException(CodexFailureKind.NotInstalled));
}

internal static class CodexAssert
{
    public static readonly string[] BeforeThread = ["initialize", "initialized", "config/read", "account/read"];
    public static JsonElement? J(string json) => JsonDocument.Parse(json).RootElement.Clone();
    public static CodexAccountIdentity? Identity(string? email) => CodexAccountIdentity.From(J($$"""{"account":{"type":"chatgpt"{{(email is null ? "" : $",\"email\":\"{email}\"")}},"planType":"plus"} }"""));
    public static async Task<CodexFailure> Fails(Func<Task> work) => (await Assert.ThrowsAsync<CodexException>(work)).Failure;
    public static CodexTurnRequest Request(ulong? expecting = null, double idle = 5) => new("gpt-6.3-astra", "SYS", [new CodexInput.Text("hi")])
        { IdleTimeout = TimeSpan.FromSeconds(idle), TotalTimeout = TimeSpan.FromSeconds(10), ExpectedAccountRevision = expecting };
}
