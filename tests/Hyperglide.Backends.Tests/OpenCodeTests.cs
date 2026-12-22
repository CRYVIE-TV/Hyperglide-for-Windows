using System.Text.Json;
namespace Hyperglide.Backends.Tests;

public sealed class OpenCodeTests
{
    private const string Sid = "ses_abc";
    private readonly OpenCodeTurnReader reader = new(Sid);
    private List<OpenCodeSignal> Read(string type, object properties) => reader.Read("data: " + JsonSerializer.Serialize(new { type, properties }));
    private static string Text(IEnumerable<OpenCodeSignal> s) => string.Concat(s.OfType<OpenCodeSignal.Text>().Select(t => t.Value));
    private List<OpenCodeSignal> Part(string id, string type, string? text, string message = "msg_a") =>
        Read("message.part.updated", new { sessionID = Sid, part = new { id, type, messageID = message, text } });
    private List<OpenCodeSignal> Delta(string part, string delta, string session = Sid) => Read("message.part.delta", new { sessionID = session, messageID = "msg_a", partID = part, field = "text", delta });

    /// <summary>The sequence OpenCode 1.18 sent (recorded, trimmed).</summary>
    [Fact]
    public void ReplyTextSkipsTheUsersMessageAndReasoning()
    {
        List<OpenCodeSignal> all = [
            .. Read("server.connected", new { }),
            .. Read("message.updated", new { sessionID = Sid, info = new { id = "msg_u", role = "user" } }),
            .. Part("prt_u", "text", "<user>Open Calculator</user>", "msg_u"),
            .. Read("session.status", new { sessionID = Sid, status = new { type = "busy" } }),
            .. Read("message.updated", new { sessionID = Sid, info = new { id = "msg_a", role = "assistant" } }),
            .. Part("prt_r", "reasoning", ""), .. Delta("prt_r", "The user wants"),
            .. Part("prt_t", "text", ""), .. Delta("prt_t", "open Calculator"),
            .. Read("message.updated", new { sessionID = Sid, info = new { id = "msg_a", role = "assistant", finish = "stop", time = new { completed = 2 }, tokens = new { input = 185, output = 3, cache = new { read = 0 } } } }),
            .. Read("session.status", new { sessionID = Sid, status = new { type = "idle" } })];
        Assert.Equal("open Calculator", Text(all));
        Assert.Contains(new OpenCodeSignal.Usage(185, 3, 0, "stop"), all);
        Assert.IsType<OpenCodeSignal.Idle>(all[^1]);
    }

    [Fact]
    public void OtherSessionsAndLinesAreIgnored()
    {
        Assert.Empty(Read("session.status", new { sessionID = "ses_other", status = new { type = "idle" } }));
        Assert.Empty(Delta("p", "x", "ses_other"));
        Assert.Empty(reader.Read(": comment"));
        Assert.Empty(reader.Read("data: not json"));
    }

    [Fact]
    public void ADeltaBeforeItsPartIsHeldAndWholeTextIsReportedOnce()
    {
        Assert.Empty(Delta("prt_t", "key "));
        Assert.Equal("key ", Text(Part("prt_t", "text", "key ")));
        Assert.Empty(Delta("prt_r", "thinking"));
        Assert.Empty(Part("prt_r", "reasoning", null));
        Assert.Equal("click #3\n", Text(Part("p", "text", "click #3\n")));
        Assert.Equal("look", Text(Part("p", "text", "click #3\nlook")));
    }

    [Fact]
    public void ErrorsRetriesAndPermissions()
    {
        Assert.Equal([new OpenCodeSignal.Retrying("Free usage exceeded")], Read("session.status", new { sessionID = Sid, status = new { type = "retry", message = "Free usage exceeded" } }));
        Assert.Equal([new OpenCodeSignal.Failed("invalid api key")], Read("session.error", new { sessionID = Sid, error = new { name = "APIError", data = new { message = "invalid api key" } } }));
        Assert.Empty(Read("session.error", new { sessionID = Sid, error = new { name = "MessageAbortedError", data = new { } } }));
        Assert.Equal(new OpenCodeSignal.Failed("sign in"), Read("message.updated", new { sessionID = Sid, info = new { id = "m", role = "assistant", error = new { name = "ProviderAuthError", data = new { message = "sign in" } } } })[0]);
        Assert.Equal([new OpenCodeSignal.PermissionAsked("per_1", "read")], Read("permission.asked", new { id = "per_1", sessionID = Sid, permission = "read" }));
        Assert.Equal([new OpenCodeSignal.PermissionAsked("per_2", "bash")], Read("permission.v2.asked", new { id = "per_2", sessionID = Sid, action = "bash" }));
        Assert.Empty(Read("permission.asked", new { id = "per_3", sessionID = "ses_other", permission = "read" }));
        Assert.Empty(Read("permission.asked", new { sessionID = Sid, permission = "read" }));
    }

    [Fact]
    public void ErrorsAreShownInOurWordsOnly()
    {
        string reported = L10n.Format("http.error.reported", "OpenCode", ""), limit = L10n.Format("http.error.429", "OpenCode", ""), busy = L10n.Format("http.error.529", "OpenCode"), auth = L10n.Tr("opencode.error.auth");
        foreach (var (message, shown) in new[]
        {
            ("Free usage exceeded, subscribe to Go", L10n.Tr("opencode.error.free_limit")), ("Too many requests", limit), ("invalid api key", auth), ("HTTP 403", auth), ("401", auth),
            ("Error 429: slow down", limit), ("status code: 503", busy), ("request req-4401-403x failed at /v1/429/run id 5040", reported),
            ("Model not found: x", L10n.Format("opencode.error.prefix", L10n.Tr("opencode.error.check_model"))), ("OpenCode is busy", busy), ("request timed out", L10n.Tr("opencode.error.timed_out")), ("something else", reported),
        }) Assert.Equal(shown, OpenCodeSession.UserMessage(message));
        const string secret = "SYNTH-SECRET-7Q sk-synthetic-0000 https://auth.example.invalid/login?code=SYNTH";
        foreach (var message in new[] { "invalid api key " + secret, "Rate limit: " + secret, secret })
            foreach (var part in new[] { "SYNTH", "sk-synthetic", "example.invalid" }) Assert.DoesNotContain(part, OpenCodeSession.UserMessage(message));
        Assert.Matches("^#.*\n$", OpenCodeSession.ToolCallPlaceholder("read"));
    }

    [Fact]
    public void ModelIds()
    {
        Assert.Equal(("opencode", "x-free"), OpenCodeCLI.Split("x-free"));
        Assert.Equal(("github-copilot", "gpt-5.4-mini"), OpenCodeCLI.Split("github-copilot/gpt-5.4-mini"));
        Assert.Equal(("opencode", "big-pickle"), OpenCodeCLI.Split(" opencode/big-pickle "));
        Assert.Equal(("openrouter", "team/x:free"), OpenCodeCLI.Split("openrouter/team/x:free"));
        Assert.Equal(["y-free", "gpt-5.4", "opencode/team/x", "openrouter/team/x:free", "amazon-bedrock/eu.anthropic.claude-x"], OpenCodeCLI.ParseModelList(string.Join("\r\n",
            "opencode/gpt-5.4", "not a model", "opencode//x", "opencode/", "/x", "/Users/someone/models/x", "https://auth.example.invalid/login?code=SYNTH", "auth.example.invalid/login?code=SYNTH",
            "opencode/team/x", "openrouter/team/x:free", "amazon-bedrock/eu.anthropic.claude-x", "opencode/y-free")));
    }

    [Fact]
    public void OnlyTheWholeAnnouncementOfALoopbackAddressCounts()
    {
        Assert.Equal(52811, OpenCodeCLI.ListeningURL("opencode server listening on http://127.0.0.1:52811")!.Port);
        Assert.Equal("localhost", OpenCodeCLI.ListeningURL("OpenCode Server Listening On http://localhost:4096\r\n")!.Host);
        foreach (var line in new[] { "http://10.0.0.5:52811", "http://127.0.0.1:0", "http://127.0.0.1:65536", "http://127.0.0.1:", "https://127.0.0.1:52811", "http://user:pw@127.0.0.1:52811",
            "http://127.0.0.1:52811/path", "http://127.0.0.1:52811?code=x", "http://127.0.0.1:52811#x", "http://127.0.0.1:52811 and more", "http://127.0.0.1.example.invalid:52811" })
            Assert.Null(OpenCodeCLI.ListeningURL("opencode server listening on " + line));
        Assert.Null(OpenCodeCLI.ListeningURL("note: opencode server listening on http://127.0.0.1:52811"));
    }

    [Fact]
    public void TheServerKeepsTheUsersSetupOutAndOnlyOffersReadWhichMustAsk()
    {
        var env = OpenCodeCLI.LaunchEnvironment(new Dictionary<string, string> { ["USERPROFILE"] = @"C:\x", ["OPENCODE_CONFIG"] = "oc.json", ["OPENCODE_SERVER_PASSWORD"] = "old" }, @"C:\c", "pw", "{}");
        Assert.Equal((@"C:\c", "pw", "1", "1"), (env["XDG_CONFIG_HOME"], env["OPENCODE_SERVER_PASSWORD"], env["OPENCODE_DISABLE_EXTERNAL_SKILLS"], env["OPENCODE_DISABLE_PROJECT_CONFIG"]));
        Assert.False(env.ContainsKey("OPENCODE_CONFIG"));
        var json = OpenCodeCLI.ConfigContent("PROMPT");
        var agent = JsonDocument.Parse(json).RootElement.GetProperty("agent").GetProperty("glide");
        Assert.Equal("PROMPT", agent.GetProperty("prompt").GetString());
        Assert.Contains("""{"*":"deny","read":"ask"}""", json); // OpenCode applies the last matching rule.
        Assert.DoesNotContain("allow", json);
        var prompt = OpenCodeCLI.AgentPrompt("S", "U", "R");
        Assert.True(prompt.StartsWith('S') && prompt.EndsWith('R') && prompt.Contains("never read files or call a tool"));
        Assert.Equal(48, OpenCodeCLI.RandomPassword().Length);
        Assert.False(ModelPreset.Opencode.MakeConfig("m").RequiresAPIKey);
    }

    [Fact]
    public void SignInsShowInTheFileOnlyForReleasedVersionsOfOpenCode1()
    {
        foreach (var v in new[] { "1.18.3", "1.0.0" }) Assert.True(OpenCodeCLI.KeepsSignInsInFile(v));
        foreach (var v in new[] { "2.0.0", "10.1.0", "0.0.0-beta-18743", "0.15.2", "1.18.3-beta-2", "1.18", "1..3", "1.18.3.4", "v1.18.3", "dev", "", null }) Assert.False(OpenCodeCLI.KeepsSignInsInFile(v));
        Assert.Equal(@"C:\x\.local\share\opencode\auth.json", OpenCodeCLI.SignInFile(new Dictionary<string, string> { ["USERPROFILE"] = @"C:\x" }));
        Assert.Equal(@"D:\data\opencode\auth.json", OpenCodeCLI.SignInFile(new Dictionary<string, string> { ["USERPROFILE"] = @"C:\x", ["XDG_DATA_HOME"] = @"D:\data" }));
    }
}
