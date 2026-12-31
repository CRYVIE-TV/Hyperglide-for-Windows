using System.Diagnostics;
using System.Text.Json;
namespace Hyperglide.Backends.Tests;

public sealed class ClaudeCLITests : IDisposable
{
    private readonly TempFolder home = new();
    public void Dispose() => home.Dispose();

    private static CommandOutput Out(string stdout, int status = 0, string stderr = "", bool timedOut = false, bool cancelled = false) => new(status, stdout, stderr, timedOut, cancelled);
    private const string SignedOutJson = """{"loggedIn": false, "authMethod": "none", "apiProvider": "firstParty"}""", SignedInJson = """{"loggedIn": true, "authMethod": "claude.ai"}""";

    private ClaudeLocator Locator(Func<string, string, CancellationToken, Task<CommandOutput?>> run, string path = "") => new(new()
    {
        Home = home.Path, Path = path, Variables = () => new() { ["USERPROFILE"] = home.Path },
        Run = (command, args, _, _, _, cancel) => run(command.FileName, string.Join(' ', args), cancel),
    });
    private ClaudeLocator Locator() => Locator((_, _, _) => Task.FromResult<CommandOutput?>(null));

    // ---- Locating

    [Fact]
    public void ACustomPathWinsWhenItIsAProgramElseTheInstalledOneIsUsed()
    {
        var installed = home.Write(@".local\bin\claude.exe", "");
        var custom = home.Write(@"my tools\claude.exe", "");
        var l = Locator();
        Assert.Equal(installed, l.Locate());
        Assert.Equal(custom, l.Locate($"  \"{custom}\"\n"));
        Assert.Equal(custom, l.Locate(@"~\my tools\claude.exe"));
        foreach (var bad in new[] { home.Path, home["missing.exe"], "claude.exe", home.Write("notes.txt", "") }) Assert.Equal(installed, l.Locate(bad));
        File.Delete(installed);
        Assert.Null(l.Locate());
    }

    [Fact]
    public void PathComesFirstThenKnownFoldersAndNeverAStoreAlias()
    {
        var known = home.Write(@".local\bin\claude.exe", "");
        home.Write(@"AppData\Local\Microsoft\WindowsApps\claude.exe", "");
        var onPath = home.Write(@"node\claude.exe", "");
        Assert.Equal(known, Locator((_, _, _) => null!, home[@"AppData\Local\Microsoft\WindowsApps"]).Locate());
        Assert.Equal(onPath, Locator((_, _, _) => null!, home[@"AppData\Local\Microsoft\WindowsApps"] + ";" + home["node"]).Locate());
    }

    [Fact]
    public void ANpmShimIsResolvedToWhatItRuns()
    {
        var exe = home.Write(@"npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe", "");
        var shim = home.Write(@"npm\claude.cmd", "@ECHO off\r\nSETLOCAL\r\nCALL :find_dp0\r\n\"%dp0%\\node_modules\\@anthropic-ai\\claude-code\\bin\\claude.exe\"   %*\r\n");
        Assert.Equal(new CliCommand(exe, []), CliCommand.Resolve(shim));
        var script = home.Write(@"npm\node_modules\x\cli.js", "");
        home.Write(@"npm\node.exe", "");
        var node = home.Write(@"npm\x.cmd", "IF EXIST \"%dp0%\\node.exe\" (\r\n  SET \"_prog=%dp0%\\node.exe\"\r\n)\r\nendLocal & \"%_prog%\"  \"%dp0%\\node_modules\\x\\cli.js\" %*\r\n");
        Assert.Equal(new CliCommand(home[@"npm\node.exe"], [script]), CliCommand.Resolve(node));
        Assert.Null(CliCommand.Resolve(home.Write(@"npm\odd.cmd", "echo hi")));
    }

    [Fact]
    public void TheLaunchConfigTakesTheSettingsAndDefaults()
    {
        var path = home.Write("claude.exe", "");
        AgentSettings S(string model, string effort) => new() { Model = model, Effort = effort, ClaudePath = path };
        Assert.Equal(new ModelLaunchConfig(path, "sonnet", "medium", "P", "W"), Locator().MakeLaunchConfig(S("sonnet", "medium"), "P", () => "W"));
        var blank = Locator().MakeLaunchConfig(S(" ", ""), "P", () => "W")!;
        Assert.Equal(("haiku", "low"), (blank.Model, blank.Effort));
        Assert.StartsWith(ProductName.DataFolder, ClaudeCLI.WorkingDirectory());
    }

    [Fact]
    public void Arguments()
    {
        var c = new ModelLaunchConfig("x", "haiku", "low", "PROMPT", "w", new[] { "--debug" }.ToValueList());
        var a = c.Arguments();
        string? After(string flag) => a.IndexOf(flag) is var i and >= 0 ? a[i + 1] : null;
        Assert.Equal("-p", a[0]);
        Assert.Equal(("stream-json", "stream-json", "haiku", "low", "", "PROMPT"), (After("--input-format"), After("--output-format"), After("--model"), After("--effort"), After("--tools"), After("--system-prompt")));
        foreach (var flag in new[] { "--include-partial-messages", "--verbose", "--no-session-persistence", "--strict-mcp-config", "--safe-mode", "--disable-slash-commands" }) Assert.Contains(flag, a);
        Assert.Equal("--debug", a[^1]);
        Assert.DoesNotContain("--system-prompt", c.Arguments(@"C:\p.txt"));
        Assert.False(ClaudeLaunch.NeedsPromptFile(new('a', 15_000)));
        Assert.True(ClaudeLaunch.NeedsPromptFile(new('"', 15_000)));
    }

    [Fact]
    public void TheEnvironmentDropsAParentSessionAndKeepsTheUsersConfiguration()
    {
        string[] dropped = ["CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_AGENT_SDK_VERSION", "CLAUDE_EFFORT", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_SSE_PORT", "Claude_Code_Child"];
        string[] kept = ["ANTHROPIC_API_KEY", "LANG", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_SKIP_BEDROCK_AUTH", "CLAUDE_CODE_OAUTH_TOKEN",
            "CLAUDE_CODE_CLIENT_CERT", "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "AWS_REGION", "CLAUDE_CONFIG_DIR"];
        var env = ClaudeEnvironment.Sanitized(new Dictionary<string, string>(dropped.Concat(kept).Select(k => KeyValuePair.Create(k, "1"))) { ["USERPROFILE"] = @"C:\h", ["Path"] = @"C:\Windows" });
        Assert.All(dropped, k => Assert.False(env.ContainsKey(k), k));
        Assert.All(kept, k => Assert.True(env.ContainsKey(k), k));
        Assert.Equal(@"C:\h\.local\bin;C:\Windows", env["PATH"]);
        Assert.Equal(@"C:\X;C:\h\.LOCAL\bin", ClaudeEnvironment.Sanitized(new Dictionary<string, string> { ["USERPROFILE"] = @"C:\h", ["PATH"] = @"C:\X;C:\h\.LOCAL\bin" })["PATH"]);
    }

    // ---- Status

    [Fact]
    public void Versions()
    {
        Assert.Equal("2.1.337", ClaudeCLI.ParseVersion("2.1.337 (Claude Code)\r\n"));
        Assert.Equal("claude version v2", ClaudeCLI.ParseVersion("\nclaude version v2\n"));
        Assert.Null(ClaudeCLI.ParseVersion("  \n"));
        foreach (var (text, number) in new[] { ("2.1.337 (Claude Code)\n", "2.1.337"), ("2.1.337", "2.1.337"), ("  2.1.0\r\n", "2.1.0"), ("2.1.337-beta.1 (Claude Code)", "2.1.337-beta.1") })
            Assert.Equal(number, ClaudeCLI.ConfirmedVersion(Out(text)));
        foreach (var text in new[] { "", " \n", "claude version v2", "Claude Code 2.1.337", "2.1", "2.1.337.4", "2.1.337 extra", "2.1.337 (Something Else)",
            "2.1.337\nWarning: update available", "Error: 2.1.337", "2.1.x", "2.1.337-", "-2.1.337" }) Assert.Null(ClaudeCLI.ConfirmedVersion(Out(text)));
        foreach (var o in new[] { null, Out("2.1.337", 1), Out("2.1.337", timedOut: true), Out("2.1.337", cancelled: true) }) Assert.Null(ClaudeCLI.ConfirmedVersion(o));
    }

    [Fact]
    public void TheEverydayStatusIsLenient()
    {
        ClaudeStatus S(CommandOutput? auth, bool key = false, bool saved = false, bool runs = true) => ClaudeCLI.InterpretStatus("/c", runs ? Out("2.1.337 (Claude Code)") : null, auth, key, saved);
        var signedOut = Out(SignedOutJson, 1);
        Assert.Equal(new ClaudeStatus("/c", "2.1.337", false, "none", L10n.Tr("claude.status.not_signed_in_detail")), S(signedOut));
        Assert.Equal(S(signedOut), S(signedOut, saved: true)); // A sign-in that has run out leaves its file behind.
        Assert.False(S(Out("", 1) with { Stderr = "Not logged in" }, saved: true).LoggedIn);
        foreach (var unclear in new[] { null, Out("", -1, timedOut: true), Out("error: unknown command", 1) })
            Assert.Equal((true, "claude.ai", "Using your Claude Code sign-in"), (S(unclear, saved: true).LoggedIn, S(unclear, saved: true).AuthMethod, S(unclear, saved: true).Detail));
        Assert.Equal((true, "api_key", "Using an Anthropic API key"), (S(signedOut, true).LoggedIn, S(signedOut, true).AuthMethod, S(signedOut, true).Detail));
        var noisy = S(Out("Warning: update available\n" + SignedInJson + "\n"));
        Assert.Equal((true, "Signed in with claude.ai"), (noisy.LoggedIn, noisy.Detail));
        Assert.Equal("Using Amazon Bedrock", S(Out("""{"loggedIn": true, "authMethod": "aws", "apiProvider": "bedrock"}"""), runs: false).Detail);
        Assert.Equal(L10n.Tr("claude.status.auth_timed_out"), S(Out("", -1, timedOut: true)).Detail);
        Assert.Equal(L10n.Format("claude.status.broken_install", "/c"), S(null, runs: false).Detail);
        Assert.Equal((false, L10n.Tr("claude.status.unknown_auth")), (S(Out("???")).LoggedIn, S(Out("???")).Detail));
        Assert.Equal(new ClaudeCLI.AuthInfo(false), ClaudeCLI.ParseAuthStatus("Not logged in. Run claude auth login.", ""));
        Assert.Equal(new ClaudeCLI.AuthInfo(true), ClaudeCLI.ParseAuthStatus("", "Logged in as someone"));
    }

    [Fact]
    public void AConfirmedSessionNeedsAWorkingProgramAndJsonSayingSo()
    {
        ClaudeStatus S(CommandOutput? auth, CommandOutput? version = null) => ClaudeCLI.InterpretConfirmedStatus("/c", version ?? Out("2.1.337"), auth);
        Assert.Equal((true, "Signed in with claude.ai"), (S(Out(SignedInJson)).LoggedIn, S(Out(SignedInJson)).Detail));
        Assert.True(S(Out(" {\"loggedIn\": true}\n")).LoggedIn);
        Assert.Equal(L10n.Tr("claude.status.not_signed_in_detail"), S(Out(SignedOutJson, 1)).Detail);
        foreach (var foreign in new[] { Out(""), Out("hello"), Out("Python 3.12.1"), Out("2.1.337\nlogged in"), Out("", 1) })
            Assert.Equal((false, null, L10n.Format("claude.status.broken_install", "/c")), (S(Out(SignedInJson), foreign).LoggedIn, S(Out(SignedInJson), foreign).Version, S(Out(SignedInJson), foreign).Detail));
        foreach (var auth in new[] { Out(SignedInJson, 1), Out("", 2, "Error: still signed in as someone"), Out(SignedInJson, -1, cancelled: true), Out("Logged in as someone"),
            Out("Warning\n" + SignedInJson), Out("""{"loggedIn": "true"}"""), Out("""{"loggedIn": 1}"""), Out("""{"authMethod": "claude.ai"}""") })
        {
            Assert.False(S(auth).LoggedIn);
            Assert.Null(S(auth).AuthMethod);
        }
        Assert.Equal("Signed in", S(Out("""{"loggedIn": true, "authMethod": "x-made-up", "apiProvider": "x-cloud"}""")).Detail); // Names the CLI made up aren't shown.
        Assert.Equal("Signed in (x-made-up)", ClaudeCLI.DescribeSignIn("x-made-up", null));
    }

    [Fact]
    public async Task AnExactPathIsCheckedAsGivenVersionFirst()
    {
        var installed = home.Write(@".local\bin\claude.exe", "");
        var chosen = home.Write(@"chosen\claude.exe", "");
        home.Write(@".claude\.credentials.json", "never read");
        List<string> ran = [];
        CommandOutput version = Out("2.1.0");
        var l = Locator((exe, args, _) => { lock (ran) ran.Add($"{exe} {args}"); return Task.FromResult<CommandOutput?>(args == "--version" ? version : Out(SignedOutJson, 1)); });
        var wrong = await l.StatusAsync(home["missing.exe"], true);
        Assert.Equal((false, L10n.Tr("claude.status.not_installed_detail")), (wrong.IsInstalled, wrong.Detail));
        Assert.Empty(ran);
        var everyday = await l.StatusAsync(home["missing.exe"]);
        Assert.Equal((installed, false), (everyday.CliPath, everyday.LoggedIn)); // The fallback, and what it says itself.
        ran.Clear();
        Assert.False((await l.StatusAsync(chosen, true)).LoggedIn);
        Assert.Equal([chosen + " --version", chosen + " auth status"], ran);
        ran.Clear();
        version = Out("Hello from another tool");
        Assert.False((await l.StatusAsync(chosen, true)).LoggedIn);
        Assert.Equal([chosen + " --version"], ran);
    }

    [Fact]
    public async Task ACancelledCheckNeverReadsAsSignedInAndLeavesOthersAlone()
    {
        home.Write(@".local\bin\claude.exe", "");
        var release = new TaskCompletionSource();
        var l = Locator(async (_, _, cancel) =>
        {
            await Task.WhenAny(release.Task, Task.Delay(-1, cancel));
            return cancel.IsCancellationRequested ? Out(SignedInJson, 0, cancelled: true) : Out(SignedInJson);
        });
        var cancel = new CancellationTokenSource();
        var (stopped, other) = (l.StatusAsync(cancel: cancel.Token), l.StatusAsync());
        cancel.Cancel();
        Assert.False((await stopped).LoggedIn);
        Assert.False(other.IsCompleted);
        release.SetResult();
        Assert.True((await other).LoggedIn);
    }

    [Fact]
    public void AtLaunchTheProcessIsWarmedUpBeforeTheStatusCheckAndOnlyWhenInstalled() => Pump.Run(async () =>
    {
        List<string> log = [];
        ClaudeStatus? status = null;
        var l = Locator((_, args, _) => { lock (log) log.Add(args); return Task.FromResult<CommandOutput?>(Out(args == "--version" ? "2.1.0" : SignedInJson)); });
        ClaudeStartupCoordinator C() => new(() => { lock (log) log.Add("prewarm"); }, s => status = s, l);
        await C().LaunchAsync(true, "");
        Assert.Empty(log);
        Assert.False(status!.IsInstalled);
        home.Write(@".local\bin\claude.exe", "");
        await C().LaunchAsync(true, "");
        Assert.Equal("prewarm", log[0]);
        Assert.Equal(3, log.Count);
        Assert.True(status.LoggedIn);
    });

    // ---- Processes

    private static readonly CliCommand Cli = new(Fake.Cli, []);
    private static Task<CommandOutput?> Run(string[] args, double seconds = 20, CancellationToken cancel = default, Dictionary<string, string>? env = null) =>
        CommandRunner.RunAsync(Cli, args, env ?? ProcessEnvironment.Current(), Path.GetTempPath(), TimeSpan.FromSeconds(seconds), cancel);

    [Fact]
    public async Task ArgumentsReachAProgramUnchangedAndTheEnvironmentIsExactlyTheGivenOne()
    {
        string[] args = ["a \"b\" c", "%PATH%", "x & y | z > w ^ q", "line\nbreak", "", @"back\slash\", @"tail\\""", "ąę€", "!x!"];
        var env = ProcessEnvironment.Current();
        env["FAKE_VALUE"] = "zażółć";
        env.Remove("CLAUDECODE");
        var o = JsonDocument.Parse((await Run(["echo-args", .. args], env: env))!.Stdout).RootElement;
        Assert.Equal(args, o.GetProperty("args").EnumerateArray().Select(a => a.GetString()!));
        Assert.Equal("zażółć", o.GetProperty("value").GetString());
        Assert.Equal(JsonValueKind.Null, o.GetProperty("claudecode").ValueKind);
        Assert.Equal("", o.GetProperty("stdin").GetString()); // No BOM.
    }

    [Fact]
    public async Task TheRunnerCapturesStopsAndReports()
    {
        Assert.Equal(new CommandOutput(4, "out\n", "err\r\n"), await Run(["exit", "4"]));
        var clock = Stopwatch.StartNew();
        Assert.True((await Run(["sleep"], 0.5))!.TimedOut);
        var cancel = new CancellationTokenSource(300);
        Assert.True((await Run(["sleep"], cancel: cancel.Token))!.Cancelled);
        Assert.True(clock.Elapsed.TotalSeconds < 10);
        Assert.Null(await CommandRunner.RunAsync(new(home["missing.exe"], []), [], ProcessEnvironment.Current(), Path.GetTempPath(), TimeSpan.FromSeconds(1), default));
    }

    [Fact]
    public async Task EndingAProcessGivesItTimeAndThenKillsIt()
    {
        var child = new ChildProcess(Cli, ["sleep"], ProcessEnvironment.Current(), Path.GetTempPath(), _ => { });
        child.End(TimeSpan.FromMilliseconds(200));
        await child.Exited.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(child.IsRunning);
        Assert.False(child.Write([1]));
    }
}

public sealed class ClaudeStreamTests
{
    private static TurnResult Result(string line) => Assert.IsType<ModelEvent.Result>(ClaudeStreamDecoder.Decode(line)).Turn;

    [Fact]
    public void Samples()
    {
        void Is(ModelEvent? expected, string line) => Assert.Equal(expected, ClaudeStreamDecoder.Decode(line));
        Is(new ModelEvent.UsageLimit(DateTimeOffset.FromUnixTimeSeconds(1798066800)), """{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":1798066800,"rateLimitType":"five_hour"}}""");
        Is(new ModelEvent.UsageLimit(null), """{"type":"rate_limit_event","rate_limit_info":{"status":"rejected"}}""");
        Is(new ModelEvent.Other("rate_limit_event"), """{"type":"rate_limit_event","rate_limit_info":{"status":"allowed_warning","resetsAt":1798066800}}""");
        Is(new ModelEvent.Initialized("6ed7", "claude-haiku-5-5"), """{"type":"system","subtype":"init","cwd":"/tmp","session_id":"6ed7","tools":[],"model":"claude-haiku-5-5"}""");
        Is(new ModelEvent.TextDelta("click #3\n"), """{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"click #3\n"}}}""");
        Is(new ModelEvent.Assistant("Not logged in", true), """{"type":"assistant","message":{"model":"<synthetic>","content":[{"type":"text","text":"Not logged in"}]}}""");
        Is(new ModelEvent.Assistant("click #1\ndone", false), """{"type":"assistant","message":{"model":"m","content":[{"type":"thinking","thinking":"x"},{"type":"text","text":"click #1\n"},{"type":"text","text":"done"}]}}""");
        Is(new ModelEvent.MessageStart(), """{"type":"stream_event","event":{"type":"message_start","message":{}}}""");
        Is(new ModelEvent.MessageStop(), """{"type":"stream_event","event":{"type":"message_stop"}}""");
        Is(new ModelEvent.BlockStart("thinking"), """{"type":"stream_event","event":{"type":"content_block_start","content_block":{"type":"thinking"}}}""");
        Is(new ModelEvent.ThinkingDelta(), """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"thinking_delta","thinking":"hm"}}}""");
        Is(new ModelEvent.Other("stream_event/content_block_delta"), """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"signature_delta"}}}""");
        Is(new ModelEvent.Other("stream_event/message_delta"), """{"type":"stream_event","event":{"type":"message_delta"}}""");
        Is(new ModelEvent.ControlResponse("r1", true, null), """{"type":"control_response","response":{"subtype":"success","request_id":"r1"}}""");
        Is(new ModelEvent.ControlResponse("r2", false, "nope"), """{"type":"control_response","response":{"subtype":"error","request_id":"r2","error":"nope"}}""");
        Is(new ModelEvent.ControlRequest("q1", "can_use_tool"), """{"type":"control_request","request_id":"q1","request":{"subtype":"can_use_tool"}}""");
        Is(new ModelEvent.Other("rate_limit_event"), """{"type":"rate_limit_event"}""");
        Is(new ModelEvent.Other("system/status"), """{"type":"system","subtype":"status"}""");
        foreach (var junk in new[] { "", "   \n", "Warning: something", "[1,2,3]", """{"no_type":1}""" }) Is(null, junk);
    }

    [Fact]
    public void Results()
    {
        var auth = Result("""{"type":"result","subtype":"success","is_error":true,"duration_ms":161,"duration_api_ms":0,"result":"Not logged in","total_cost_usd":0,"usage":{"input_tokens":0,"output_tokens":0,"cache_read_input_tokens":0},"terminal_reason":"api_error"}""");
        Assert.Equal((true, "success", "Not logged in", 161, 0, 0.0, 0, "api_error"), (auth.IsError, auth.Subtype, auth.Text, auth.DurationMs, auth.ApiDurationMs, auth.CostUSD, auth.InputTokens, auth.TerminalReason));
        var ok = Result("""{"type":"result","subtype":"success","is_error":false,"result":"done","total_cost_usd":0.0021,"usage":{"input_tokens":5,"output_tokens":10,"cache_read_input_tokens":100,"cache_creation_input_tokens":2000}}""");
        Assert.Equal((false, 0.0021, 100, 2000), (ok.IsError, ok.CostUSD, ok.CacheReadTokens, ok.CacheCreationTokens));
        var stopped = Result("""{"type":"result","subtype":"error_during_execution","errors":["aborted","by user"],"terminal_reason":"interrupted"}""");
        Assert.Equal((true, "aborted; by user", "interrupted"), (stopped.IsError, stopped.Text, stopped.TerminalReason));
    }

    [Fact]
    public void Encoding()
    {
        static JsonElement One(string line) { Assert.EndsWith("\n", line); Assert.Equal(1, line.Count(c => c == '\n')); return JsonDocument.Parse(line).RootElement; }
        var text = One(ClaudeStreamEncoder.UserMessage("line one\nline \"two\""));
        Assert.Equal(JsonValueKind.Null, text.GetProperty("parent_tool_use_id").ValueKind);
        Assert.False(text.TryGetProperty("priority", out _));
        Assert.Equal("line one\nline \"two\"", text.GetProperty("message").GetProperty("content")[0].GetProperty("text").GetString());
        var image = One(ClaudeStreamEncoder.UserMessage("look", [0xFF, 0xD8], MessagePriority.Now));
        Assert.Equal("now", image.GetProperty("priority").GetString());
        var source = image.GetProperty("message").GetProperty("content")[0].GetProperty("source");
        Assert.Equal(("image/jpeg", "/9g="), (source.GetProperty("media_type").GetString(), source.GetProperty("data").GetString()));
        Assert.Equal("interrupt", One(ClaudeStreamEncoder.Interrupt("abc")).GetProperty("request").GetProperty("subtype").GetString());
        Assert.Equal(new ModelEvent.ControlResponse("q9", false, "x"), ClaudeStreamDecoder.Decode(ClaudeStreamEncoder.ControlError("q9", "x")));
    }
}
