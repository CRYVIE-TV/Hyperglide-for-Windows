using System.Diagnostics;
using System.Net;
using System.Net.Http;
using Hyperglide.Backends;
namespace Hyperglide.Commands.Tests;

public sealed class ClaudeInterpreterTests : IDisposable
{
    private readonly string log = Path.Combine(Path.GetTempPath(), "hyperglide-tests-" + Guid.NewGuid() + ".log");
    private string scenario = "normal";
    private string? account = "a";
    private ClaudeShelfLaunch? launch = new("claude", "sonnet");
    private int starts;
    private Action? onStart;
    public void Dispose() { try { File.Delete(log); } catch (IOException) { } }

    private ClaudeShelfInterpreter Make(bool spare = false, TimeSpan? grace = null, int limit = 1 << 20) => new(() => launch, spare)
    {
        Account = () => account, ExitGrace = grace ?? TimeSpan.FromSeconds(10), ReplyLimit = limit,
        StartInfo = (_, _) =>
        {
            starts++;
            onStart?.Invoke();
            var info = new ProcessStartInfo(Path.ChangeExtension(typeof(FakeClaude).Assembly.Location, ".exe"));
            info.ArgumentList.Add(scenario);
            info.ArgumentList.Add(log);
            return info;
        },
    };
    private static readonly ShelfInterpretationRequest Request = ShelfInterpretationRequest.Create("skopiuj", [new("abc", 1, 1, false, NoteKind.Text, "", null, false)])!;
    private static Task<string> Ask(ClaudeShelfInterpreter i, Func<Task>? before = null, CancellationToken cancel = default) => i.InterpretAsync(Request, before ?? (() => Task.CompletedTask), cancel);
    private static async Task Fails(ShelfInterpretationFailure kind, Func<Task> action) => Assert.Equal(kind, (await Assert.ThrowsAsync<ShelfInterpretationException>(action)).Failure);
    private string Log { get { try { using var r = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return r.ReadToEnd(); } catch (FileNotFoundException) { return ""; } } }
    private int Asked => Log.Split("asked ").Length - 1;

    [Fact] public void One_question_one_process_in_an_empty_folder() => Ui.Run(async () =>
    {
        using var i = Make();
        Assert.Equal("shelf copy abc", await Ask(i));
        Assert.Equal("shelf copy abc", await Ask(i));
        Assert.Equal((2, 2), (starts, Asked));
        Assert.Contains("asked <request>", Log.Replace("\r", ""));
        var folders = Log.Split('\n').Where(l => l.StartsWith("start ")).Select(l => l.Trim()[6..]).ToList();
        Assert.All(folders, f => Assert.EndsWith(" 0", f));
        Assert.Equal(2, folders.Distinct().Count());
        await Ui.Until(() => folders.All(f => !Directory.Exists(f[..^2])), "the folder is deleted");
    });

    [Fact] public void Anything_but_a_clean_end_is_a_failure() => Ui.Run(async () =>
    {
        using (var i = Make(grace: TimeSpan.FromMilliseconds(300)))
        {
            foreach (var s in new[] { "fails", "exits", "lingers", "tainted" }) { scenario = s; await Fails(ShelfInterpretationFailure.Failed, () => Ask(i)); }
            scenario = "hangs";
            var watch = Stopwatch.StartNew();
            var stop = new CancellationTokenSource();
            var asking = Ask(i, cancel: stop.Token);
            await Ui.Until(() => Log.Contains("asked"));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
        }
        scenario = "normal";
        using var small = Make(limit: 200);
        await Fails(ShelfInterpretationFailure.Failed, () => Ask(small));
    });

    [Fact] public void Nothing_is_written_for_another_account_or_model() => Ui.Run(async () =>
    {
        using var i = Make();
        account = null;
        await Fails(ShelfInterpretationFailure.Unavailable, () => Ask(i));
        account = "a";
        launch = null;
        await Fails(ShelfInterpretationFailure.Unavailable, () => Ask(i));
        launch = new("claude", "sonnet");
        Assert.Equal(0, starts);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(i, () => throw new InvalidOperationException()));
        await Fails(ShelfInterpretationFailure.ConnectionChanged, () => Ask(i, () => { account = "b"; return Task.CompletedTask; }));
        onStart = () => launch = new("claude", "opus");
        await Fails(ShelfInterpretationFailure.ConnectionChanged, () => Ask(i));
        Assert.Equal(0, Asked);
        var same = i.CaptureAccountCheck()!;
        Assert.True(same());
        account = "c";
        Assert.False(same());
        account = null;
        Assert.Null(i.CaptureAccountCheck());
    });

    [Fact] public void A_spare_process_is_used_once_and_only_for_the_same_model_and_account() => Ui.Run(async () =>
    {
        scenario = "early";
        using var i = Make(spare: true);
        i.Prewarm();
        i.Prewarm();
        Assert.Equal((1, true), (starts, i.HasSpare));
        await Ui.Until(() => Log.Contains("start"));
        Assert.Equal("shelf copy abc", await Ask(i));
        Assert.Equal((1, false), (starts, i.HasSpare));
        await Ui.Until(() => i.HasSpare, "another spare");
        i.SyncConfiguration();
        Assert.True(i.HasSpare);
        launch = new("claude", "opus");
        i.SyncConfiguration();
        Assert.False(i.HasSpare);
        i.Prewarm();
        account = "b";
        Assert.Equal("shelf copy abc", await Ask(i));
        Assert.Equal((4, 2), (starts, Asked));
        i.Dispose();
        await Fails(ShelfInterpretationFailure.Unavailable, () => Ask(i));
    });

    [Fact] public void A_spare_that_talks_by_itself_is_dropped() => Ui.Run(async () =>
    {
        scenario = "tainted";
        using var i = Make(spare: true);
        i.Prewarm();
        await Ui.Until(() => !i.HasSpare);
        scenario = "normal";
        Assert.Equal("shelf copy abc", await Ask(i));
        Assert.Equal(2, starts);
    });

    // ---- The lines

    private static string Finish(IEnumerable<string> lines, int exit = 0)
    {
        var r = new ClaudeReply();
        foreach (var l in lines) r.Take(l);
        try { return r.Finish(exit); } catch (ShelfInterpretationException e) { return e.Failure.ToString(); }
    }
    [Fact] public void A_reply_counts_only_whole_and_without_contradiction()
    {
        var good = FakeClaude.Reply("ok").Prepend(FakeClaude.Init).ToList();
        Assert.Equal("ok", Finish(good));
        Assert.Equal("Failed", Finish(good, 1));
        // The CLI may also close the block before it writes the message.
        (good[7], good[8]) = (good[8], good[7]);
        Assert.Equal("ok", Finish(good));
        good.Insert(5, """{"type":"assistant","message":{"model":"m","content":[{"type":"thinking","thinking":"hm"}]}}""");
        Assert.Equal("ok", Finish(good));
        good = [.. FakeClaude.Reply("ok").Prepend(FakeClaude.Init)];
        foreach (int missing in new[] { 1, 5, 6, 8, 10, 11 }) Assert.Equal("CutOff", Finish(good.Where((_, n) => n != missing)));
        string With(int at, string line) => Finish(good.Take(at).Append(line).Concat(good.Skip(at)));
        foreach (int at in new[] { 1, 6, good.Count })
        {
            Assert.NotEqual("ok", With(at, """{"type":"control_request","request_id":"1"}"""));
            Assert.NotEqual("ok", With(at, "nie json"));
            Assert.NotEqual("ok", With(at, """{"type":"user","message":{}}"""));
        }
        Assert.Equal("CutOff", With(good.Count, good[^1]));
        Assert.Equal("CutOff", With(good.Count, "{\"type\":\"system\",\"subtype\":\"x\"}"));
        Assert.Equal("CutOff", With(8, good[7]));
        Assert.Equal("Failed", With(1, FakeClaude.Init.Replace("\"s\"", "\"t\"")));
        Assert.Equal("Failed", With(5, FakeClaude.Event("""{"type":"content_block_start","index":1,"content_block":{"type":"tool_use"}}""")));
        Assert.Equal("ok", With(3, ""));
        Assert.Equal("CutOff", Finish(good.Select(l => l.Replace("\"result\":\"ok\"", "\"result\":\"inny\""))));
        Assert.Equal("Failed", Finish(good.Select(l => l.Replace("\"model\":\"m\",\"stop", "\"model\":\"<synthetic>\",\"stop"))));
        Assert.Equal("CutOff", Finish(FakeClaude.Reply("ok", "max_tokens")));
        Assert.Equal("Refused", Finish(FakeClaude.Reply("ok", "refusal")));
        Assert.Equal("Failed", Finish(["""{"type":"result","subtype":"error_during_execution","is_error":true}"""]));
        Assert.Equal("CutOff", Finish(["""{"type":"result","subtype":"error_max_turns","is_error":true}"""]));
        Assert.Equal("CutOff", Finish([]));
    }

    // ---- Who is signed in

    [Fact] public void The_account_is_told_without_a_token_and_only_when_it_is_sure()
    {
        var home = Directory.CreateTempSubdirectory("hyperglide-tests-").FullName;
        try
        {
            string? Read(params (string, string)[] extra)
            {
                var environment = new Dictionary<string, string> { ["USERPROFILE"] = home };
                foreach (var (k, v) in extra) environment[k] = v;
                return reader(environment);
            }
            var one = new Dictionary<string, ClaudeSignIn>();
            string? reader(Dictionary<string, string> e) => (one.TryGetValue(string.Join(';', e), out var s) ? s : one[string.Join(';', e)] = new(e, [home])).Read();
            Assert.Null(Read());
            void Account(string id) => File.WriteAllText(Path.Combine(home, ".claude.json"), """{"oauthAccount":{"accountUuid":"@","organizationUuid":"o"}}""".Replace("@", id));
            Account("u1");
            var first = Read();
            Assert.NotNull(first);
            Assert.DoesNotContain("u1", first);
            Assert.Equal(first, Read());
            Account("u2");
            Assert.NotEqual(first, Read());
            Assert.Equal("environment", Read(("ANTHROPIC_API_KEY", "x")));
            Assert.Null(Read(("CLAUDE_CODE_USE_BEDROCK", "1")));
            Directory.CreateDirectory(Path.Combine(home, ".claude"));
            var settings = Path.Combine(home, ".claude", "settings.json");
            File.WriteAllText(settings, """{"env":{"FOO":"1"},"model":"opus"}""");
            Assert.NotNull(Read());
            foreach (var text in new[] { """{"apiKeyHelper":"x"}""", """{"env":{"ANTHROPIC_API_KEY":"x"}}""", "zepsute" }) { File.WriteAllText(settings, text); Assert.Null(Read()); }
        }
        finally { Directory.Delete(home, true); }
        foreach (var name in new[] { "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SSE_PORT", "CLAUDE_PID", "CLAUDE_EFFORT" }) Assert.False(ClaudeSignIn.Keeps(name), name);
        foreach (var name in new[] { "PATH", "CLAUDE_CONFIG_DIR", "ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_USE_BEDROCK" }) Assert.True(ClaudeSignIn.Keeps(name), name);
    }

    // ---- Over HTTP

    private sealed class Server(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<string> Bodies = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancel));
            return answer(Bodies[^1]);
        }
    }
    private static HttpResponseMessage Stream(params string[] events) => new(HttpStatusCode.OK) { Content = new StringContent(string.Concat(events.Select(e => "event: " + System.Text.Json.Nodes.JsonNode.Parse(e)!["type"] + "\ndata: " + e + "\n\n")), null, "text/event-stream") };
    private static string[] Message(string text, string stop) =>
    [
        """{"type":"message_start","message":{"id":"m","type":"message","role":"assistant","content":[],"usage":{"input_tokens":1,"output_tokens":1}}}""",
        """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"@"}}""".Replace("@", text),
        """{"type":"content_block_stop","index":0}""", """{"type":"message_delta","delta":{"stop_reason":"@"},"usage":{"output_tokens":3}}""".Replace("@", stop), """{"type":"message_stop"}""",
    ];
    [Fact] public async Task An_API_model_gets_only_the_prompt_and_the_list()
    {
        var config = new HTTPModelConfig(ModelBackend.AnthropicAPI, new Uri("https://api.example.com"), "claude-x", "klucz", "PROMPT AGENTA") { ExampleUser = "PRZYKŁAD", ExampleReply = "PRZYKŁAD" };
        async Task<string> Run(Server server, Func<Task>? before = null) => await HTTPShelfInterpreter.Create(config, new HttpClient(server))!.InterpretAsync(Request, before ?? (() => Task.CompletedTask), default);
        var good = new Server(_ => Stream(Message("none", "end_turn")));
        Assert.Equal("none", await Run(good));
        var body = Assert.Single(good.Bodies);
        Assert.DoesNotContain("AGENTA", body);
        Assert.DoesNotContain("PRZYK", body);
        Assert.Contains("You match one request", body);
        await Fails(ShelfInterpretationFailure.CutOff, () => Run(new(_ => Stream(Message("none", "max_tokens")))));
        await Fails(ShelfInterpretationFailure.Refused, () => Run(new(_ => Stream(Message("none", "refusal")))));
        var broken = new Server(_ => new(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") });
        await Fails(ShelfInterpretationFailure.Failed, () => Run(broken));
        Assert.Single(broken.Bodies); // Never tried again.
        var unsent = new Server(_ => Stream(Message("none", "end_turn")));
        await Fails(ShelfInterpretationFailure.ConnectionChanged, () => Run(unsent, () => throw new ShelfInterpretationException(ShelfInterpretationFailure.ConnectionChanged)));
        Assert.Empty(unsent.Bodies);
        Assert.True(HTTPShelfInterpreter.Supports(ModelBackend.Ollama));
    }
}
