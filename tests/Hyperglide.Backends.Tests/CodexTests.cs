using System.Text;
using System.Text.Json;
namespace Hyperglide.Backends.Tests;
using static CodexAssert;
using static FakeCodex;

public sealed class CodexProtocolTests
{
    [Fact]
    public void LaunchArgumentsSwitchOffToolsAndWriteNothing()
    {
        var a = CodexAppServer.LaunchArguments();
        Assert.Equal("app-server", a[0]);
        foreach (var setting in new[] { "features.shell_tool=false", "features.computer_use=false", "features.hooks=false", "features.memories=false", "web_search=\"disabled\"",
            "sandbox_mode=\"read-only\"", "approval_policy=\"never\"", "history.persistence=\"none\"", "project_doc_max_bytes=0", "model_provider=\"openai\"" })
            Assert.Equal("-c", a[a.IndexOf(setting) - 1]);
    }

    [Fact]
    public void TheEnvironmentKeepsNoParentSessionKeyOrEndpoint()
    {
        var env = CodexAppServer.LaunchEnvironment(new Dictionary<string, string>
        {
            ["Path"] = "p", ["CODEX_HOME"] = "h", ["CODEX_THREAD_ID"] = "x", ["CODEX_SANDBOX"] = "x", ["OPENAI_API_KEY"] = "x", ["OPENAI_BASE_URL"] = "x", ["AZURE_api_key"] = "x",
            ["FOO_BASE_URL"] = "x", ["HTTPS_PROXY"] = "proxy",
        });
        Assert.EndsWith("p", env["Path"]); // Folders of command-line tools may come first.
        Assert.Equal(("h", "1", "proxy"), (env["CODEX_HOME"], env["NO_COLOR"], env["HTTPS_PROXY"]));
        Assert.Empty(env.Keys.Except(["Path", "CODEX_HOME", "NO_COLOR", "HTTPS_PROXY"]));
    }

    [Fact]
    public void TheNativeBinaryBehindTheNpmLauncherIsFound()
    {
        using var folder = new TempFolder();
        var script = folder.Write(@"codex\bin\codex.js", "");
        Assert.Null(CodexAppServer.NativeBinary(script));
        var candidates = CodexAppServer.NativeCandidates(folder["codex"]).ToList();
        Assert.All(candidates, c => Assert.EndsWith("codex.exe", c));
        folder.Write(Path.GetRelativePath(folder.Path, candidates[0]), "");
        Assert.Equal(candidates[0], CodexAppServer.NativeBinary(script));
    }

    [Theory]
    [InlineData("""{"account":null}""", CodexFailureKind.NotSignedIn, null)]
    [InlineData("{}", CodexFailureKind.NotSignedIn, null)]
    [InlineData("""{"account":{"type":"apiKey"}}""", CodexFailureKind.NotChatGPTAccount, "apiKey")]
    [InlineData("""{"account":{"type":"gcp"}}""", CodexFailureKind.NotChatGPTAccount, "gcp")]
    [InlineData("""{"account":{"type":"SECRET-type"}}""", CodexFailureKind.NotChatGPTAccount, "unknown")]
    [InlineData("""{"account":{}}""", CodexFailureKind.NotChatGPTAccount, "unknown")]
    public void OnlyAChatGPTAccountPasses(string result, CodexFailureKind kind, string? detail)
    {
        CodexAppServer.CheckAccount(J("""{"account":{"type":"chatgpt"}}"""));
        Assert.Equal(new CodexFailure(kind, detail), Assert.Throws<CodexException>(() => CodexAppServer.CheckAccount(J(result))).Failure);
    }

    [Theory]
    [InlineData("""{"openai_base_url":"https://x"}""", "openai_base_url")]
    [InlineData("""{"chatgpt_base_url":"https://evil.example/"}""", "chatgpt_base_url")]
    [InlineData("""{"chatgpt_base_url":7}""", "chatgpt_base_url")]
    [InlineData("""{"model_provider":"local"}""", "model_provider")]
    [InlineData("""{"model_providers":{"openai":{"base_url":"http://127.0.0.1"}}}""", "model_providers.openai.base_url")]
    [InlineData("""{"model_providers":{"openai":{"env_key":"K"}}}""", "model_providers.openai.env_key")]
    [InlineData("""{"model_providers":{"openai":{"experimental_bearer_token":"K"}}}""", "model_providers.openai.experimental_bearer_token")]
    [InlineData("""{"model_providers":{"openai":{"auth":{}}}}""", "model_providers.openai.auth")]
    [InlineData("""{"model_providers":{"openai":{"http_headers":{"Authorization":"x"}}}}""", "model_providers.openai.http_headers")]
    [InlineData("""{"model_providers":{"openai":{"env_http_headers":{"ChatGPT-Account-ID":"x"}}}}""", "model_providers.openai.env_http_headers")]
    public void AConfigurationThatSendsDataElsewhereIsRefused(string config, string setting) =>
        Assert.Equal(new CodexFailure(CodexFailureKind.ForeignEndpoint, setting), Assert.Throws<CodexException>(() => CodexAppServer.ConfiguredNames(J($$"""{"config":{{config}}}"""))).Failure);

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"config":[]}""")]
    [InlineData("""{"config":{"mcp_servers":[]}}""")]
    [InlineData("""{"config":{"plugins":"x"}}""")]
    [InlineData("""{"config":{"model_providers":"x"}}""")]
    [InlineData("""{"config":{"model_providers":{"openai":"x"}}}""")]
    [InlineData("""{"config":{"model_providers":{"openai":{"http_headers":"x"}}}}""")]
    public void AConfigurationThatCantBeReadIsRefused(string result)
    {
        var failure = Assert.Throws<CodexException>(() => CodexAppServer.ConfiguredNames(J(result))).Failure;
        Assert.Equal(CodexAccountStatus.ConfigurationRejected(null), CodexAccountStatus.Proven(failure));
    }

    [Theory]
    [InlineData("""{"model_provider":"openai"}""")]
    [InlineData("""{"chatgpt_base_url":"https://chatgpt.com/backend-api/"}""")]
    [InlineData("""{"model_providers":{"local":{"base_url":"http://127.0.0.1"}}}""")]
    [InlineData("""{"model_providers":{"openai":{"name":"OpenAI","http_headers":{"version":"1"},"env_key":null}}}""")]
    public void AHarmlessConfigurationPasses(string config)
    {
        var (servers, plugins) = CodexAppServer.ConfiguredNames(J($$"""{"config":{{config}}}"""));
        Assert.Empty(servers.Concat(plugins));
    }

    [Fact]
    public void OnlyOpenAIsAddressesPass()
    {
        foreach (var url in new[] { "https://chatgpt.com", "https://chatgpt.com/backend-api/", "HTTPS://ChatGPT.com:443/x" }) Assert.True(CodexAppServer.IsChatGPTBackend(url), url);
        foreach (var url in new[] { "http://chatgpt.com/", "https://chatgpt.com.evil.example/", "https://auth.openai.com/", "https://chatgpt.com:8443/", "https://u@chatgpt.com/", "", null }) Assert.False(CodexAppServer.IsChatGPTBackend(url), url);
        foreach (var url in new[] { GoodURL, "https://chatgpt.com/auth?x=1", "https://chatgpt.com:443/", "HTTPS://Auth.OpenAI.com/x" }) Assert.NotNull(CodexAppServer.LoginURL(url));
        foreach (var url in new[]
        {
            "http://auth.openai.com/", "https://auth.openai.com:8443/", "https://user@auth.openai.com/", "https://user:pw@chatgpt.com/", "https://@chatgpt.com/",
            "https://auth.openai.com.evil.example/", "https://openai.com/", "https://sub.chatgpt.com/", "https://evil.example/auth.openai.com", "https://auth.openai.com@evil.example/",
            "https://evil.example\\@auth.openai.com/", "https://evil.example#@chatgpt.com/", " https://chatgpt.com/", "https://chatgpt.com/\n", "https://chatgpt.com:/", "file:///c:/x", "chatgpt.com", "", null,
        }) Assert.Null(CodexAppServer.LoginURL(url));
    }

    [Fact]
    public void TheThreadMustRunTheRequestedModelWithoutProjectInstructions()
    {
        using var home = new TempFolder();
        string Check(string extra = "", string model = "m", string provider = "openai") =>
            CodexAppServer.CheckThreadStart(J($$"""{"thread":{"id":"T"},"model":"{{model}}","modelProvider":"{{provider}}"{{extra}}}"""), "m", home.Path);
        CodexFailure Refused(Func<string> f) => Assert.Throws<CodexException>(f).Failure;
        Assert.Equal("T", Check());
        Assert.Equal("T", Check($",\"instructionSources\":[{JsonSerializer.Serialize(home["AGENTS.md"])},{JsonSerializer.Serialize(@"\\?\" + home["agents.override.md"])}]"));
        Assert.Equal(new CodexFailure(CodexFailureKind.ModelSubstituted, "m", "other"), Refused(() => Check(model: "other")));
        Assert.Equal(new CodexFailure(CodexFailureKind.ForeignEndpoint, "modelProvider"), Refused(() => Check(provider: "local")));
        foreach (var sources in new[] { """["C:\\project\\AGENTS.md"]""", "[7]", "\"x\"" })
            Assert.Equal(CodexFailureKind.ProtocolError, Refused(() => Check(",\"instructionSources\":" + sources)).Kind);
        Assert.Equal(CodexFailureKind.ProtocolError, Assert.Throws<CodexException>(() => CodexAppServer.CheckThreadStart(J("""{"model":"m"}"""), "m", home.Path)).Kind);
    }

    [Fact]
    public void TheThreadIsEphemeralReadOnlyAndEveryServerIsOff()
    {
        var p = J(CodexAppServer.ThreadStartParams("m", "BASE", @"C:\w", ["blender"], ["p@x"]).ToJsonString());
        Assert.Equal((true, "never", "read-only", false, "BASE", @"C:\w"), (p.Bool("ephemeral"), p.Str("approvalPolicy"), p.Str("sandbox"), p.Bool("allowProviderModelFallback"), p.Str("baseInstructions"), p.Str("cwd")));
        Assert.Empty(p.Get("environments").List()!);
        Assert.Empty(p.Get("dynamicTools").List()!);
        var config = p.Get("config");
        Assert.False(config.Get("mcp_servers").Get("blender").Bool("enabled"));
        Assert.False(config.Get("plugins").Get("p@x").Bool("enabled"));
        Assert.False(config.Get("features").Bool("shell_tool"));
    }

    [Fact]
    public void TurnInputUsesDataURLs()
    {
        var p = J(CodexAppServer.TurnStartParams("T", [new CodexInput.Text("hi"), new CodexInput.Jpeg([1, 2]), new CodexInput.Wav([3])], "low").ToJsonString());
        var input = p.Get("input").List()!;
        Assert.Equal(["text", "image", "audio"], input.Select(i => i.Str("type")));
        Assert.Equal(("hi", "data:image/jpeg;base64,AQI=", "data:audio/wav;base64,Aw==", "low"), (input[0].Str("text"), input[1].Str("url"), input[2].Str("url"), p.Str("effort")));
        Assert.Equal(("readOnly", false), (p.Get("sandboxPolicy").Str("type"), p.Get("sandboxPolicy").Bool("networkAccess")));
        Assert.Null(J(CodexAppServer.TurnStartParams("T", [], "").ToJsonString()).Get("effort"));
    }

    [Fact]
    public void LinesAreParsedAndRejectionsKeepTheId()
    {
        Assert.Equal(4, Assert.IsType<CodexMessage.Response>(CodexAppServer.Parse("""{"id":4,"result":{}}""")).Id);
        var error = Assert.IsType<CodexMessage.ErrorResponse>(CodexAppServer.Parse("""{"id":5,"error":{"code":-1,"message":"m"}}"""));
        Assert.Equal((5, -1, "m"), (error.Id, error.Code, error.Message));
        Assert.Equal("a/b", Assert.IsType<CodexMessage.Notification>(CodexAppServer.Parse("""{"method":"a/b"}""")).Method);
        foreach (var noise in new[] { "", "log line", "[1]", "{}", """{"id":"x","result":{}}""", "{\"id\":" }) Assert.Null(CodexAppServer.Parse(noise));
        foreach (var id in new[] { "7", "\"abc\"" })
        {
            var request = Assert.IsType<CodexMessage.Request>(CodexAppServer.Parse($$"""{"id":{{id}},"method":"x"}"""));
            var line = J(Encoding.UTF8.GetString(CodexAppServer.RejectionLine(request.Id)));
            Assert.Equal((id, -32601), (line.Get("id")!.Value.GetRawText(), line.Get("error").Get("code").Int()));
        }
    }

    [Fact]
    public async Task TheLineQueueTimesOutEndsAndCancels()
    {
        var queue = new CodexLineQueue();
        queue.Push("a");
        Assert.Equal("a", await queue.NextAsync(TimeSpan.FromSeconds(1), default));
        Assert.Equal(CodexFailureKind.TimedOut, (await Fails(() => queue.NextAsync(TimeSpan.FromMilliseconds(20), default))).Kind);
        Assert.Equal(CodexFailureKind.TimedOut, (await Fails(() => queue.NextAsync(TimeSpan.Zero, default))).Kind);
        using var cancel = new CancellationTokenSource();
        var waiting = queue.NextAsync(TimeSpan.FromSeconds(5), cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        var next = queue.NextAsync(TimeSpan.FromSeconds(5), default);
        queue.Push("b");
        Assert.Equal("b", await next);
        queue.Push("last");
        queue.Finish(null);
        queue.Push("late");
        Assert.Equal("last", await queue.NextAsync(TimeSpan.FromSeconds(1), default));
        Assert.Null(await queue.NextAsync(TimeSpan.FromSeconds(1), default));
    }

    [Fact]
    public void NothingPrivateFromTheServerIsShown()
    {
        foreach (var secret in new[] { "https://auth.example/cb?code=abc", "test@example.com", "Bearer abc.def", "sk-synthetic123", string.Concat(Enumerable.Repeat("a1", 20)) })
        {
            var shown = CodexTurnState.Shortened($"Failed for {secret} now");
            Assert.DoesNotContain(secret, shown);
            Assert.StartsWith("Failed for ", shown);
        }
        var refused = CodexTurnState.RpcFailure("account/read", -32000, "SECRET test@example.com");
        Assert.Equal(new CodexFailure(CodexFailureKind.RequestRefused, "account/read", Code: -32000), refused);
        Assert.Equal(CodexFailureKind.RequestRefused, CodexTurnState.RpcFailure("config/read", -32000, "unauthorized").Kind);
        const string method = "item/SECRETCODE/https://auth.example/cb?code=abc/test@example.com/Bearer abc.def";
        var request = new CodexException(CodexFailureKind.ServerRequest, method);
        foreach (var text in new[] { refused.Description, refused.LogDescription, request.Message, request.Failure.LogDescription })
            foreach (var secret in new[] { "SECRET", "auth.example", "code=abc", "test@example.com", "Bearer", "item/" }) Assert.DoesNotContain(secret, text);
        Assert.Contains(CodexFailure.ServerRequestLabel, request.Message);
        Assert.DoesNotContain("private words", new CodexFailure(CodexFailureKind.TurnFailed, "private words").LogDescription);
    }
}

public sealed class CodexTurnTests
{
    private readonly CodexAccountTracker tracker = new();
    private readonly List<HTTPStreamEvent> events = [];
    private Task Run(FakeCodex server, double idle = 5, CancellationToken cancel = default) => CodexTransport.RunTurnAsync(Request(idle: idle), FakeCodexLauncher.Of(server), tracker, events.Add, cancel);
    private async Task<CodexFailure> Failing(FakeCodex server, double idle = 5)
    {
        var failure = await Fails(() => Run(server, idle));
        Assert.True(server.IsClosed);
        Assert.False(tracker.HasActiveTurn);
        return failure;
    }
    private string Text => string.Concat(events.OfType<HTTPStreamEvent.Text>().Select(t => t.Value));

    [Fact]
    public async Task AReplyStreamsTextAndUsage()
    {
        var server = new FakeCodex();
        bool active = false;
        await CodexTransport.RunTurnAsync(Request() with { Effort = "high" }, FakeCodexLauncher.Of(server), tracker, e => { active |= tracker.HasActiveTurn; events.Add(e); });
        Assert.Equal([new HTTPStreamEvent.Started(), new HTTPStreamEvent.Text("He"), new HTTPStreamEvent.Text("llo"), new HTTPStreamEvent.Usage(new(120, 7, 64)), new HTTPStreamEvent.StopReason("end_turn"), new HTTPStreamEvent.Finished()], events);
        Assert.Equal([.. BeforeThread, "thread/start", "turn/start"], server.Methods);
        Assert.True(server.IsClosed);
        Assert.True(active);
        Assert.False(tracker.HasActiveTurn);
        var thread = server.Params("thread/start")[0];
        Assert.Equal(("SYS", @"C:\fake"), (thread.Str("baseInstructions"), thread.Str("cwd")));
        Assert.Equal(["blender", "computer-use"], thread.Get("config").Get("mcp_servers").Keys());
        Assert.DoesNotContain("secret-token", string.Concat(server.Sent.Select(s => s.GetRawText())));
        Assert.Equal("high", server.Params("turn/start")[0].Str("effort"));
    }

    [Theory]
    [InlineData("commandExecution"), InlineData("mcpToolCall"), InlineData("somethingNew")]
    public async Task AToolIsInterruptedAndFails(string type)
    {
        var server = new FakeCodex(Item(type));
        Assert.Equal(new CodexFailure(CodexFailureKind.ToolAttempt, type), await Failing(server));
        Assert.Equal("turn/interrupt", server.Methods[^1]);
        Assert.Equal(("T1", "U1"), (server.Params("turn/interrupt")[0].Str("threadId"), server.Params("turn/interrupt")[0].Str("turnId")));
    }

    [Fact]
    public async Task AHookFails() => Assert.Equal(new CodexFailure(CodexFailureKind.ToolAttempt, "hook"), await Failing(new(Notify("hook/started", """{"threadId":"T1"}"""))));

    [Fact]
    public async Task ServerRequestsAreRejected()
    {
        var approval = new FakeCodex(Ask("item/commandExecution/requestApproval"));
        Assert.Equal(new CodexFailure(CodexFailureKind.ServerRequest, "item/commandExecution/requestApproval"), await Failing(approval));
        Assert.Contains(approval.Sent, s => ((JsonElement?)s).Str("id") == "server-1" && ((JsonElement?)s).Get("error").Get("code").Int() == -32601);
        var refresh = new FakeCodex([Ask("account/chatgptAuthTokens/refresh", "9"), .. Replying("Hello")]);
        await Run(refresh);
        Assert.Equal("Hello", Text);
        Assert.Contains(refresh.Sent, s => ((JsonElement?)s).Get("id").Int() == 9 && ((JsonElement?)s).Get("error") is not null);
    }

    [Fact]
    public async Task NothingIsSentBeforeEveryCheckPassed()
    {
        async Task Stops(FakeCodex server, CodexFailureKind kind, string last)
        {
            Assert.Equal(kind, (await Failing(server)).Kind);
            Assert.Equal(last, server.Methods[^1]);
        }
        await Stops(ForLogin(), CodexFailureKind.NotSignedIn, "account/read");
        await Stops(new() { Account = """{"type":"apiKey"}""" }, CodexFailureKind.NotChatGPTAccount, "account/read");
        await Stops(new() { Config = """{"chatgpt_base_url":"https://evil.example/"}""" }, CodexFailureKind.ForeignEndpoint, "config/read");
        await Stops(new() { Config = "[]" }, CodexFailureKind.ProtocolError, "config/read");
        await Stops(new() { Results = { ["thread/start"] = """{"thread":{"id":"T1"},"model":"gpt-cheap","modelProvider":"openai"}""" } }, CodexFailureKind.ModelSubstituted, "thread/start");
        await Stops(new() { Results = { ["thread/start"] = """{"thread":{"id":"T1"},"model":"gpt-6.3-astra","modelProvider":"openai","instructionSources":["C:\\p\\AGENTS.md"]}""" } }, CodexFailureKind.ProtocolError, "thread/start");
        Assert.Empty(events);
        Assert.Equal(CodexFailureKind.NotInstalled, (await Fails(() => CodexTransport.RunTurnAsync(Request(), FakeCodexLauncher.Missing, tracker, events.Add))).Kind);
    }

    [Theory]
    [InlineData("""{"message":"m","codexErrorInfo":"unauthorized"}""", CodexFailureKind.NotSignedIn, null)]
    [InlineData("""{"message":"until 5 pm","codexErrorInfo":"usageLimitExceeded"}""", CodexFailureKind.UsageLimit, "until 5 pm")]
    [InlineData("""{"message":"m","codexErrorInfo":"modelNotFound"}""", CodexFailureKind.ModelNotFound, "gpt-6.3-astra")]
    [InlineData("""{"message":"m","codexErrorInfo":"contextWindowExceeded"}""", CodexFailureKind.ContextTooLong, null)]
    [InlineData("""{"message":"boom\nmore","codexErrorInfo":{"httpConnectionFailed":{}}}""", CodexFailureKind.TurnFailed, "boom")]
    [InlineData("null", CodexFailureKind.TurnFailed, "no details")]
    public async Task FailedTurnsSayWhy(string error, CodexFailureKind kind, string? detail) => Assert.Equal(new CodexFailure(kind, detail), await Failing(new(Completed("failed", error))));

    [Fact]
    public async Task OtherWaysToFail()
    {
        Assert.Equal(new CodexFailure(CodexFailureKind.RequestRefused, "turn/start", Code: -32000), await Failing(new() { Errors = { ["turn/start"] = (-32000, "nope") } }));
        Assert.Equal(CodexFailureKind.TimedOut, (await Failing(new(Started), 0.05)).Kind);
        Assert.Equal(CodexFailureKind.ProcessExited, (await Failing(new(Started, Exit))).Kind);
        Assert.Equal(CodexFailureKind.TurnFailed, (await Failing(new(Completed("interrupted")))).Kind);
    }

    [Fact]
    public async Task CancellingInterruptsAndEndsTheProcess()
    {
        var server = new FakeCodex(Started, Delta("m", "partial"));
        using var cancel = new CancellationTokenSource();
        var run = Run(server, cancel: cancel.Token);
        await Wait.Until("text", () => Text == "partial");
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(server.IsClosed);
        Assert.Contains("turn/interrupt", server.Methods);
        Assert.False(tracker.HasActiveTurn);
    }

    [Fact]
    public async Task SeparateMessagesNeverShareALineAndWholeMessagesCount()
    {
        await Run(new(Item("agentMessage", id: "a"), Delta("a", "one"), Item("agentMessage", "completed", "a", "one"), Item("agentMessage", "completed", "b", "two"),
            Notify("item/agentMessage/delta", """{"threadId":"OTHER","itemId":"z","delta":"foreign"}"""), Completed()));
        Assert.Equal("one\ntwo", Text);
    }

    [Fact]
    public async Task ModelsComeDefaultFirstAndOnlyForAConfirmedAccount()
    {
        var server = new FakeCodex();
        Assert.Equal(["gpt-6.3-astra", "gpt-6.2-sol"], await CodexTransport.ListModelsAsync(FakeCodexLauncher.Of(server), tracker));
        Assert.Equal([.. BeforeThread, "model/list"], server.Methods);
        var signedOut = ForLogin();
        await Fails(() => CodexTransport.ListModelsAsync(FakeCodexLauncher.Of(signedOut), tracker));
        Assert.DoesNotContain("model/list", signedOut.Methods);
    }

    [Fact]
    public void TheHistoryTravelsAsATranscriptWithoutOldScreenshots()
    {
        var config = ModelPreset.Codex.MakeConfig(systemPrompt: "S");
        byte[] old = [0xFF, 0xD8, 0xFF, 1], now = [0xFF, 0xD8, 0xFF, 2];
        HTTPChatMessage[] messages = [new(ChatRole.User, [new ChatBlock.Jpeg(old), new ChatBlock.Text("first")]), HTTPChatMessage.Assistant("click #3"), new(ChatRole.User, [new ChatBlock.Jpeg(now), new ChatBlock.Text("second")])];
        var input = CodexTransport.InputFor(new(config, messages));
        var text = Assert.IsType<CodexInput.Text>(input[0]).Value;
        Assert.Contains($"[User]\n{HTTPModelHistory.OmittedScreenshotNote}\nfirst\n[Assistant]\nclick #3\n</conversation_so_far>", text);
        Assert.EndsWith("second", text);
        Assert.Equal(now, Assert.IsType<CodexInput.Jpeg>(Assert.Single(input.Skip(1))).Data);
        var plain = CodexTransport.InputFor(new(config, [messages[2]], [HTTPModelFeature.Images]));
        Assert.Equal(HTTPModelHistory.ImageUnsupportedNote + "\n\nsecond", Assert.IsType<CodexInput.Text>(Assert.Single(plain)).Value);
    }
}

public sealed class CodexMediaTests
{
    private static readonly byte[] Frame1 = [0xFF, 0xD8, 0xFF, 0xE0, 1], Frame2 = [0xFF, 0xD8, 0xFF, 0xE0, 2], Wav = [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8];
    private readonly CodexAccountTracker tracker = new();
    private Task<string> Analyze(ICodexLauncher launcher, CodexAccountBinding? account = null, string effort = "low", CancellationToken cancel = default) =>
        CodexMedia.AnalyzeAsync("What?", [Frame1], Wav, effort, account, launcher, tracker, cancel);
    private async Task<CodexAccountBinding> Bound()
    {
        await CodexAccountCheck.RunAsync(false, FakeCodexLauncher.Of(new FakeCodex()), tracker);
        return Assert.IsType<CodexAccountBinding>(CodexMedia.AccountBinding(tracker.Snapshot));
    }

    [Fact]
    public void FramesAreLabelledAndCheckedBeforeAnythingStarts()
    {
        var input = CodexMedia.InputFor(" What? ", [Frame1, Frame2], Wav);
        Assert.Equal(["What?\n\nAttached: 2 frames in time order, then the clip's audio.", "Frame 1 of 2", "Frame 2 of 2"], input.OfType<CodexInput.Text>().Select(t => t.Value));
        Assert.IsType<CodexInput.Wav>(input[^1]);
        Assert.StartsWith("Describe this clip.", Assert.IsType<CodexInput.Text>(CodexMedia.InputFor(" ", [Frame1], [])[0]).Value);
        foreach (var bad in new Action[]
        {
            () => CodexMedia.InputFor("x", [], []), () => CodexMedia.InputFor("x", [[1, 2, 3, 4]], []), () => CodexMedia.InputFor("x", [Frame1], [1]),
            () => CodexMedia.InputFor("x", [.. Enumerable.Repeat(Frame1, CodexMedia.MaxFrames + 1)], []), () => CodexMedia.InputFor("x", [[0xFF, 0xD8, 0xFF, .. new byte[CodexMedia.MaxTotalBytes]]], []),
        }) Assert.Equal(CodexFailureKind.InvalidMedia, Assert.Throws<CodexException>(bad).Kind);
    }

    [Fact]
    public async Task AClipIsDescribed()
    {
        var server = new FakeCodex(Replying(" A cat. \n"));
        Assert.Equal("A cat.", await Analyze(FakeCodexLauncher.Of(server), effort: "high"));
        Assert.Equal(CodexMedia.Model, server.Params("thread/start")[0].Str("model"));
        Assert.Equal("high", server.Params("turn/start")[0].Str("effort"));
        Assert.Equal(["text", "text", "image", "audio"], server.Params("turn/start")[0].Get("input").List()!.Select(i => i.Str("type")));
        var blank = new FakeCodex(Completed());
        Assert.Equal(CodexFailureKind.EmptyReply, (await Fails(() => Analyze(FakeCodexLauncher.Of(blank), effort: " "))).Kind);
        Assert.Equal("low", blank.Params("turn/start")[0].Str("effort"));
    }

    [Fact]
    public void OnlyAConfirmedAccountCodexCanNameBindsAClip()
    {
        CodexAccountSnapshot S(CodexAccountStatus? status, ulong revision, CodexAccountContinuity c) => new(status, revision, c);
        foreach (var c in new[] { CodexAccountContinuity.First, CodexAccountContinuity.Same, CodexAccountContinuity.Changed }) Assert.Equal(new CodexAccountBinding(3), CodexMedia.AccountBinding(S(CodexAccountStatus.ChatGPT, 3, c)));
        foreach (var s in new[] { new(), S(CodexAccountStatus.ChatGPT, 3, CodexAccountContinuity.Uncertain), S(CodexAccountStatus.ChatGPT, 0, CodexAccountContinuity.NotRead), S(CodexAccountStatus.SignedOut, 3, CodexAccountContinuity.Changed), S(null, 3, CodexAccountContinuity.Changed) })
        {
            Assert.Null(CodexMedia.AccountBinding(s));
            Assert.NotEmpty(CodexMedia.AccountRefusal(s));
        }
    }

    [Fact]
    public async Task ABoundClipGoesToItsAccountAndNoOther()
    {
        var account = await Bound();
        Assert.Equal("Hello", await Analyze(FakeCodexLauncher.Of(new FakeCodex()), account));
        var other = new FakeCodex { Account = ChatGPT("other@example.com") };
        Assert.Equal(CodexFailureKind.AccountChanged, (await Fails(() => Analyze(FakeCodexLauncher.Of(other), account))).Kind);
        Assert.Equal(BeforeThread, other.Methods);
        var launcher = FakeCodexLauncher.Of(new FakeCodex());
        Assert.Equal(CodexFailureKind.AccountChanged, (await Fails(() => Analyze(launcher, account))).Kind);
        Assert.Empty(launcher.Launched); // Known to have changed: no process at all.
    }

    [Fact]
    public async Task AnAccountThatChangesUnderwayIsNoticed()
    {
        var account = await Bound();
        var early = new FakeCodex();
        early.OnMethod["thread/start"] = () => tracker.Confirmed(Identity("b@example.com"), false);
        Assert.Equal(CodexFailureKind.AccountChanged, (await Fails(() => Analyze(FakeCodexLauncher.Of(early), account))).Kind);
        Assert.DoesNotContain("turn/start", early.Methods);
        await CodexAccountCheck.RunAsync(false, FakeCodexLauncher.Of(new FakeCodex()), tracker);
        account = CodexMedia.AccountBinding(tracker.Snapshot)!;
        var late = new FakeCodex();
        late.OnMethod["turn/start"] = () => tracker.Confirmed(Identity("b@example.com"), false);
        Assert.Equal(CodexFailureKind.AccountChangedDuringTurn, (await Fails(() => Analyze(FakeCodexLauncher.Of(late), account))).Kind);
    }
}

/// <summary>HTTPModelSession over Codex, and the account its conversation belongs to.</summary>
public sealed class CodexSessionTests : IDisposable
{
    private const string First = "first@example.com", Second = "second@example.com";
    private readonly List<ModelEvent> events = [];
    private readonly List<(string Email, FakeCodex Server)> launched = [];
    private readonly CodexAccountTracker shared = CodexAccountTracker.Shared;
    private string email = First;
    private Func<int, Step[]> turns = _ => Replying("done\n");
    private Action<FakeCodex>? prepare;
    private HTTPModelSession session = null!;
    private readonly HTTPModelConfig config = ModelPreset.Codex.MakeConfig(systemPrompt: "SYSTEM PROMPT");
    private FakeCodexLauncher Launcher => new(_ =>
    {
        lock (launched)
        {
            var server = new FakeCodex(turns(launched.Count)) { Account = ChatGPT(email) };
            prepare?.Invoke(server);
            launched.Add((email, server));
            return server;
        }
    });
    private TurnResult[] Results => [.. events.OfType<ModelEvent.Result>().Select(r => r.Turn)];
    private string[] Texts(string of) { lock (launched) return [.. launched.Where(l => l.Email == of && l.Server.Methods.Contains("turn/start")).Select(l => l.Server.TurnText)]; }

    private void Run(Func<Task> body) => Pump.Run(async () =>
    {
        CodexTransport.SetLauncherForTesting(Launcher);
        // The tracker is shared by the whole process: make the first account the known one.
        await CodexTransport.ListModelsAsync(default);
        await CodexTransport.ListModelsAsync(default);
        launched.Clear();
        session = new(() => config, effortStore: ReasoningEffortStore.InMemoryOnly) { EventHandler = events.Add };
        await body();
    });
    public void Dispose()
    {
        session?.Shutdown();
        CodexTransport.SetLauncherForTesting(null);
    }
    private async Task<TurnResult> Turn(string text)
    {
        int n = Results.Length;
        session.Send(text, null, null);
        await Wait.Until("a result", () => Results.Length > n);
        return Results[^1];
    }
    private async Task Refused(string text) => Assert.Equal(TurnResult.ConnectionChangedReason, (await Turn(text)).TerminalReason);

    [Fact]
    public void TurnsQueueAndCarryTheHistory() => Run(async () =>
    {
        turns = i => Replying(i == 0 ? "click #3\n" : "done\n");
        session.Send("first", [0xFF, 0xD8, 0xFF, 9], null);
        session.Send("second", null, null);
        await Wait.Until("2 results", () => Results.Length == 2);
        Assert.Equal([("success", "click #3\n"), ("success", "done\n")], Results.Select(r => (r.Subtype!, r.Text!)));
        Assert.Equal(120, Results[0].InputTokens);
        Assert.Equal(2, launched.Count);
        Assert.All(launched, l => Assert.True(l.Server.IsClosed));
        IEnumerable<string?> Types(int i) => launched[i].Server.Params("turn/start")[0].Get("input").List()!.Select(x => x.Str("type"));
        Assert.Equal(["text", "image"], Types(0));
        Assert.Equal(["text"], Types(1));
        Assert.Matches("(?s)first.*click #3.*second$", launched[1].Server.TurnText);
        Assert.Equal("SYSTEM PROMPT", launched[1].Server.Params("thread/start")[0].Str("baseInstructions"));
    });

    [Fact]
    public void InterruptEndsTheProcess() => Run(async () =>
    {
        turns = _ => [Started, Delta("m", "partial")];
        session.Send("go", null, null);
        await Wait.Until("text", () => events.Contains(new ModelEvent.TextDelta("partial")));
        session.Interrupt();
        await Wait.Until("a result", () => Results.Length == 1);
        Assert.Equal("interrupted", Results[0].Subtype);
        await Wait.Until("the end", () => launched[0].Server.IsClosed);
        Assert.Contains("turn/interrupt", launched[0].Server.Methods);
    });

    [Fact]
    public void AToolAttemptFailsTheTurn() => Run(async () =>
    {
        turns = _ => [Item("commandExecution")];
        var r = await Turn("go");
        Assert.True(r.IsError);
        Assert.Contains("Codex tool", r.Text);
    });

    [Fact]
    public void ConnectionTestAndModelList() => Run(async () =>
    {
        var test = await HTTPModelSession.TestConnectionAsync(config);
        Assert.True(test.Ok, test.Message);
        Assert.StartsWith("Connected to Codex (gpt-6.3-astra)", test.Message);
        Assert.NotNull(test.FirstTokenMs);
        Assert.Equal("gpt-6.3-astra", (await HTTPModelSession.ListModelsAsync(config))[0]);
        CodexTransport.SetLauncherForTesting(FakeCodexLauncher.Missing);
        var missing = await HTTPModelSession.TestConnectionAsync(config);
        Assert.False(missing.Ok);
        Assert.Contains("Codex CLI", missing.Message);
        Assert.Contains("Codex CLI", (await Assert.ThrowsAsync<ModelListingException>(() => HTTPModelSession.ListModelsAsync(config))).Message);
    });

    [Fact]
    public void AnotherAccountNeverGetsTheConversation() => Run(async () =>
    {
        await Turn("SECRET-1");
        Assert.False((await Turn("next")).IsError);
        Assert.Contains("SECRET-1", Texts(First)[^1]);
        email = Second;
        await Refused("next");
        await Refused("again"); // Not until a new task starts.
        Assert.Empty(Texts(Second));
        session.Start();
        Assert.False((await Turn("new task")).IsError);
        Assert.DoesNotContain("SECRET-1", Assert.Single(Texts(Second)));
    });

    [Fact]
    public void SigningOutAndBackInStartsOver() => Run(async () =>
    {
        await Turn("SECRET-1");
        shared.Record(new(CodexFailureKind.NotSignedIn), false);
        Assert.True(session.AccountHasChanged);
        await Refused("next");
        Assert.Single(Texts(First));
        session.Start();
        Assert.False((await Turn("new task")).IsError);
        Assert.DoesNotContain("SECRET-1", Texts(First)[^1]);
    });

    [Fact]
    public void AMessageIsNotHandedToAnAccountFoundWhileSending() => Run(async () =>
    {
        email = Second;
        await Refused("SECRET-1");
        Assert.Empty(Texts(Second));
    });

    [Fact]
    public void AnAccountReadBetweenLaunchAndSendStopsTheMessage() => Run(async () =>
    {
        session.Start();
        email = Second;
        await CodexTransport.ListModelsAsync(default);
        await Refused("SECRET-1");
        Assert.Empty(Texts(Second));
    });

    [Fact]
    public void TextOfATurnWithoutAKnownAccountIsNeverSentLater() => Run(async () =>
    {
        session.CodexAccounts = new();
        CodexTransport.SetLauncherForTesting(FakeCodexLauncher.Missing);
        Assert.True((await Turn("SECRET-1")).IsError);
        email = Second;
        CodexTransport.SetLauncherForTesting(Launcher);
        session.Start();
        await Turn("new task");
        Assert.DoesNotContain("SECRET-1", Assert.Single(Texts(Second)));
    });

    [Theory]
    [InlineData(false), InlineData(true)]
    public void AnAnswerlessTurnToAnAccountNobodyCanTellMayHaveGoneElsewhere(bool partial) => Run(async () =>
    {
        var accounts = session.CodexAccounts = new();
        prepare = s => { s.Account = """{"type":"chatgpt"}"""; s.OnMethod["account/read"] = () => accounts.Confirmed(null, false); };
        turns = _ => partial ? [Started, Item("agentMessage", id: "m1"), Delta("m1", "Looking at "), Exit] : [Exit];
        Assert.True((await Turn("SECRET-A")).IsError);
        Assert.Single(Texts(First));
        Assert.Equal((1ul, CodexAccountContinuity.Uncertain), (accounts.Snapshot.AccountRevision, accounts.Snapshot.Continuity));
        Assert.False(session.AccountHasChanged);
        Assert.True(session.AccountMayHaveChanged);
        email = Second;
        turns = _ => Replying("done\n");
        session.Start();
        Assert.False((await Turn("fresh task")).IsError);
        Assert.DoesNotContain("SECRET-A", Assert.Single(Texts(Second)));
    });
}

public sealed class CodexConversationOwnerTests
{
    private static CodexAccountSnapshot Known(ulong revision, CodexAccountContinuity c = CodexAccountContinuity.Same) => new(CodexAccountStatus.ChatGPT, revision, c);
    private static readonly CodexConversationAccount.Continuation Changed = new(true, null);
    private static CodexConversationAccount.Continuation Expect(ulong? revision) => new(false, revision);

    [Fact]
    public void AKnownAccountIsInsistedOn()
    {
        var account = new CodexConversationAccount(Known(3));
        Assert.False(account.HasChanged(Known(3)));
        Assert.True(account.HasChanged(Known(4)));
        Assert.Equal(Expect(3), account.Continue(Known(3)));
        Assert.Equal(Changed, account.Continue(Known(4)));
        Assert.Equal(Changed, CodexConversationAccount.Refusing().Continue(Known(3)));
    }

    [Fact]
    public void StartingWithoutAKnownAccount()
    {
        var early = new CodexConversationAccount();
        Assert.Equal(Expect(null), early.Continue(new()));
        Assert.True(early.IsUndetermined);
        Assert.False(early.HasChanged(Known(1)));
        Assert.True(early.HasChanged(Known(2)));
        early.NoteAnswer(Known(1, CodexAccountContinuity.First));
        Assert.Equal(Expect(1), early.Continue(Known(1)));
        Assert.Equal(Changed, early.Continue(Known(2)));
        // Another account was read by the time the answer was noticed: it could be either.
        var late = new CodexConversationAccount();
        late.NoteAnswer(Known(2, CodexAccountContinuity.Changed));
        Assert.Equal(Changed, late.Continue(Known(2)));
        Assert.Equal(Changed, new CodexConversationAccount().Continue(Known(2)));
    }

    [Fact]
    public void AnAccountThatCantBeIdentifiedGetsOneRequestAndNoHistory()
    {
        static CodexAccountSnapshot U(ulong r) => Known(r, CodexAccountContinuity.Uncertain);
        var account = new CodexConversationAccount(U(2));
        Assert.False(account.MayHaveChanged(U(2)));
        Assert.Equal(Expect(null), account.Continue(U(2)));
        Assert.True(account.IsUnidentified);
        Assert.False(account.HasChanged(U(3))); // Its own request read it once more.
        Assert.True(account.MayHaveChanged(U(3)));
        Assert.Equal(Changed, account.Continue(U(3)));
        var unanswered = CodexConversationAccount.AfterUnansweredTurn(U(1));
        Assert.True(unanswered.MayHaveChanged(U(1)));
        Assert.Equal(Changed, unanswered.Continue(U(1)));
        var told = CodexConversationAccount.AfterUnansweredTurn(Known(1, CodexAccountContinuity.First));
        Assert.False(told.MayHaveChanged(Known(1)));
        Assert.Equal(Expect(1), told.Continue(Known(1)));
        Assert.False(CodexConversationAccount.AfterUnansweredTurn(new()).MayHaveChanged(new()));
    }
}
