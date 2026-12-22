using System.Diagnostics;
using System.Text.Json;
namespace Hyperglide.Backends.Tests;

public sealed class OpenCodeSessionTests : IDisposable
{
    private static readonly byte[] Image = [0xFF, 0xD8, 0xFF, 0x01];
    private static readonly HTTPModelConfig Config = ModelPreset.Opencode.MakeConfig("some/model", systemPrompt: "S");
    private readonly TempFolder root = new();
    private readonly List<TurnResult> results = [];
    private OpenCodeSession session = null!;

    private OpenCodeSession.Options Options(Func<CliCommand?>? locate = null)
    {
        var env = ProcessEnvironment.Current();
        env["FAKE_ROOT"] = root.Path;
        return new() { Locate = locate ?? (() => CliCommand.Resolve(Fake.Cli)), Folder = root["OpenCode"], SignInFile = root["auth.json"], Environment = env };
    }
    private void Run(Func<Task> body) => Pump.Run(async () => { Make(); await body(); });
    private void Make(Func<CliCommand?>? locate = null)
    {
        session = new(() => Config, Options(locate));
        session.EventHandler = e => { if (e is ModelEvent.Result r) results.Add(r.Turn); };
    }
    public void Dispose() { session?.Shutdown(); Thread.Sleep(50); root.Dispose(); }

    private sealed record Sent(int pid, string dir, string account, string session, string agent, string model, string conversation);
    private sealed record Launched(int pid, string mode);
    private List<T> Log<T>(string name)
    {
        if (!File.Exists(root[name])) return [];
        using var r = new StreamReader(new FileStream(root[name], FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return [.. r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonSerializer.Deserialize<T>(l)!)];
    }
    private List<Sent> AllSent => Log<Sent>("requests.jsonl");
    private List<Launched> Launches(string mode) => [.. Log<Launched>("launched.jsonl").Where(l => l.mode == mode)];
    private void SignIn(string account) => root.Write("auth.json", account);
    private void Fail(string step) => root.Write("fails", step);

    private async Task<Sent> Turn(string text, byte[]? image = null)
    {
        int count = results.Count, sent = AllSent.Count;
        session.Send(text, image, null);
        await Wait.Until("a result", () => results.Count > count);
        Assert.False(results[^1].IsError, results[^1].Text);
        Assert.Equal(sent + 1, AllSent.Count); // This message and no earlier one.
        return AllSent[^1];
    }
    private async Task Refused(string text)
    {
        int count = results.Count, sent = AllSent.Count;
        session.Send(text, Image, null);
        await Wait.Until("a result", () => results.Count > count);
        Assert.Equal(TurnResult.ConnectionChangedReason, results[^1].TerminalReason);
        Assert.Equal(sent, AllSent.Count);
    }
    private void NoStderr() => Assert.DoesNotContain(results, r => r.Text?.Contains("PRIVATE-STDERR") == true);

    [Fact]
    public void ATurnGoesToTheAgentAndModelWithTheImage() => Run(async () =>
    {
        var sent = await Turn("hello", Image);
        Assert.Equal(("glide", "some|model"), (sent.agent, sent.model));
        Assert.Contains(Convert.ToBase64String(Image), sent.conversation);
        Assert.Equal("done", results[0].Text);
    });

    [Fact]
    public void AToolRequestIsRejectedAndTheModelIsAskedForCommands() => Run(async () =>
    {
        await Turn("TOOL");
        Assert.StartsWith("#tool-call read", results[0].Text);
        var body = JsonDocument.Parse(Log<JsonElement>("rejected.jsonl")[0].GetProperty("body").GetString()!).RootElement;
        Assert.Equal("reject", body.GetProperty("reply").GetString());
        Assert.Equal(OpenCodeSession.ToolRejection, body.GetProperty("message").GetString());
    });

    [Fact]
    public void InterruptReportsAndTheNextMessageRuns() => Run(async () =>
    {
        session.Send("HOLD", null, null);
        await Wait.Until("the first message", () => AllSent.Count == 1);
        session.Interrupt();
        await Wait.Until("a result", () => results.Count == 1);
        Assert.Equal(("interrupted", false), (results[0].Subtype, results[0].IsError));
        await Turn("next");
    });

    [Fact]
    public void ARetryFailsTheTurnAtOnce() => Run(async () =>
    {
        Fail("retry");
        session.Send("x", null, null);
        await Wait.Until("a result", () => results.Count == 1);
        Assert.Equal((true, L10n.Tr("opencode.error.free_limit")), (results[0].IsError, results[0].Text));
    });

    [Fact]
    public void AServerThatDiesFailsEveryPendingMessageOnce() => Run(async () =>
    {
        SignIn("account-A");
        session.Send("HOLD SECRET-A", null, null);
        await Wait.Until("the first message", () => AllSent.Count == 1);
        session.Send("SECRET-A2", Image, null);
        Fake.Kill(AllSent[0].pid);
        await Wait.Until("a result for each message", () => results.Count == 2);
        Assert.Equal([TurnResult.ConnectionLostReason, TurnResult.ConnectionUnavailableReason], results.Select(r => r.TerminalReason!));
        Assert.False(session.IsRunning);
        NoStderr();
        SignIn("account-B");
        session.Start();
        var next = await Turn("hello B");
        Assert.Equal("account-B", next.account);
        Assert.DoesNotContain("SECRET-A", next.conversation);
        Assert.Equal(3, results.Count);
    });

    [Fact]
    public void WarmingUpAfterTheServerDiedContinuesNoConversation() => Run(async () =>
    {
        var first = await Turn("SECRET-A");
        Fake.Kill(first.pid);
        await Wait.Until("the exit", () => !session.IsRunning);
        Assert.True(session.AccountMayHaveChanged);
        foreach (var warms in new[] { false, true })
        {
            if (warms) session.WarmUp();
            int count = results.Count;
            session.Send("SECRET-A2", null, null);
            await Wait.Until("a result", () => results.Count == count + 1);
            Assert.Equal(TurnResult.ConnectionUnavailableReason, results[^1].TerminalReason);
        }
        Assert.Single(AllSent);
        session.Restart(null);
        var next = await Turn("next");
        Assert.NotEqual(first.pid, next.pid);
        Assert.DoesNotContain("SECRET-A", next.conversation);
    });

    [Theory]
    [InlineData("launch")]
    [InlineData("session")]
    public void AFailedStartLeavesNothingBehind(string step) => Run(async () =>
    {
        Fail(step);
        session.Send("SECRET-1", null, null);
        session.Send("SECRET-2", null, null);
        await Wait.Until("a result for each message", () => results.Count == 2);
        Assert.All(results, r => Assert.Equal(TurnResult.ConnectionUnavailableReason, r.TerminalReason));
        NoStderr();
        session.Start(); // Still failing: a clear error again, not a wait without end.
        session.Send("SECRET-3", null, null);
        await Wait.Until("another result", () => results.Count == 3);
        File.Delete(root["fails"]);
        session.Start();
        Assert.DoesNotContain("SECRET", (await Turn("next")).conversation);
        Assert.Equal(4, results.Count);
    });

    private Task<ModelConnectionTest> Probe(int seconds = 20, CancellationToken cancel = default) => OpenCodeSession.TestConnectionAsync(Config, Options(), TimeSpan.FromSeconds(seconds), cancel);
    private static string[] ProbeFolders => Directory.GetDirectories(Path.Combine(ProductName.DataFolder, "Work"), "opencode-test-*");

    [Fact]
    public void AConnectionTestLeavesTheConversationAlone() => Run(async () =>
    {
        SignIn("account-A");
        var first = await Turn("first");
        var tests = await Task.WhenAll(Probe(), Probe());
        Assert.All(tests, t => Assert.True(t.Ok, t.Message));
        var sent = AllSent.Skip(1).ToList();
        Assert.Equal(2, sent.Select(s => s.pid).Distinct().Count());
        Assert.Equal(2, sent.Select(s => s.dir).Distinct().Count());
        Assert.All(sent, s => { Assert.Equal("account-A", s.account); Assert.DoesNotContain("first", s.conversation); Assert.False(Fake.IsAlive(s.pid)); });
        Assert.Empty(ProbeFolders);
        Assert.False(session.AccountMayHaveChanged);
        var next = await Turn("second");
        Assert.Equal((first.pid, first.session), (next.pid, next.session));
        Assert.Contains("first", next.conversation);
    });

    [Fact]
    public void ACancelledOrTimedOutConnectionTestStopsOnlyItsOwnServer() => Run(async () =>
    {
        var first = await Turn("first");
        Fail("silent"); // Servers started from here on take messages and never answer.
        var timedOut = await Probe(3);
        Assert.Equal((false, L10n.Format("opencode.test.no_answer_within", "3")), (timedOut.Ok, timedOut.Message));
        int count = AllSent.Count;
        var cancel = new CancellationTokenSource();
        var running = Probe(cancel: cancel.Token);
        await Wait.Until("the test's message", () => AllSent.Count == count + 1);
        cancel.Cancel();
        var cancelled = await running;
        Assert.False(cancelled.Ok);
        Assert.Null(cancelled.TotalMs);
        int starts = Launches("serve").Count;
        Assert.False((await Probe(cancel: cancel.Token)).Ok);
        Assert.Equal(starts, Launches("serve").Count);
        Assert.All(Launches("serve"), l => Assert.Equal(l.pid == first.pid, Fake.IsAlive(l.pid)));
        Assert.Empty(ProbeFolders);
        File.Delete(root["fails"]);
        Assert.True((await Probe()).Ok);
        Assert.Equal(first.session, (await Turn("second")).session);
    });

    [Fact]
    public void AStartWithoutAPortTimesOutAndIsStoppedWithItsChildren() => Run(async () =>
    {
        foreach (var step in new[] { "noport", "wrapper-noport" })
        {
            Fail(step);
            int count = results.Count;
            session = new(() => Config, Options() with { PortTimeout = TimeSpan.FromSeconds(2) }) { EventHandler = e => { if (e is ModelEvent.Result r) results.Add(r.Turn); } };
            session.Send("x", null, null);
            await Wait.Until("a result", () => results.Count == count + 1);
            Assert.Equal(new OpenCodeException(OpenCodeErrorKind.LaunchFailed).Message, results[^1].Text);
            await Wait.Until("the processes to end", () => !Launches("serve").Concat(Launches("serve-child")).Any(l => Fake.IsAlive(l.pid)));
        }
        Assert.NotEmpty(Launches("serve-child"));
    });

    [Fact]
    public void AWrappersServerIsStoppedWithIt() => Run(async () =>
    {
        Fail("wrapper");
        await Turn("x");
        int shim = Launches("serve")[^1].pid, child = Launches("serve-child")[^1].pid;
        session.Shutdown();
        await Wait.Until("both to end", () => !Fake.IsAlive(shim) && !Fake.IsAlive(child));
    });

    [Fact]
    public void AShutdownDoesNotWaitForALookupThatHangsAndALateLookupStartsNothing() => Run(async () =>
    {
        var gate = new ManualResetEventSlim();
        Make(() => { gate.Wait(); return CliCommand.Resolve(Fake.Cli); });
        session.WarmUp();
        var clock = Stopwatch.StartNew();
        await session.ShutdownAndWaitAsync(TimeSpan.FromMilliseconds(200));
        Assert.True(clock.Elapsed.TotalSeconds < 5);
        gate.Set();
        await Wait.Settle(300);
        Assert.Empty(Launches("serve"));
    });

    [Fact]
    public void ListingModelsTellsTheStatesApartAndStopsItsOwnCommand() => Run(async () =>
    {
        Task<IReadOnlyList<string>> List(int seconds = 20, bool installed = true, CancellationToken cancel = default) =>
            OpenCodeCLI.ListModelsAsync(() => installed ? CliCommand.Resolve(Fake.Cli) : null, TimeSpan.FromSeconds(seconds), Options().Environment, cancel);
        Assert.Equal(["free-model-free", "paid-model", "other/some-model"], await List());
        Assert.Equal(OpenCodeErrorKind.NotInstalled, (await Assert.ThrowsAsync<OpenCodeException>(() => List(installed: false))).Kind);
        Fail("models-empty");
        Assert.Empty(await List());
        Fail("models-error");
        Assert.Equal(L10n.Tr("opencode.error.list_failed"), (await Assert.ThrowsAsync<OpenCodeException>(() => List())).Message);
        foreach (var step in new[] { "models-hang", "wrapper-models-hang" })
        {
            Fail(step);
            int before = Launches("models").Count, children = Launches("models-child").Count;
            var cancel = new CancellationTokenSource();
            var listing = List(cancel: cancel.Token);
            await Wait.Until("the command", () => Launches("models").Count == before + 1 && (step == "models-hang" || Launches("models-child").Count == children + 1));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listing);
            await Assert.ThrowsAsync<OpenCodeException>(() => List(1));
            await Wait.Until("the commands to end", () => !Launches("models").Concat(Launches("models-child")).Any(l => Fake.IsAlive(l.pid)));
            before = Launches("models").Count;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => List(cancel: cancel.Token));
            Assert.Equal(before, Launches("models").Count);
        }
    });

    [Fact]
    public void WhatTheServerQuotesInAnErrorNeverReachesAResult() => Run(async () =>
    {
        Fail("session-secret");
        session.Send("one", null, null);
        await Wait.Until("a result", () => results.Count == 1);
        Assert.Equal(L10n.Format("opencode.error.prefix", "HTTP 500"), results[0].Text);
        Fail("error-secret");
        session.Start();
        session.Send("two", null, null);
        await Wait.Until("another result", () => results.Count == 2);
        Assert.Equal((true, L10n.Format("http.error.reported", "OpenCode", "")), (results[1].IsError, results[1].Text));
    });

    // ---- Accounts

    [Fact]
    public void ANewConversationAfterAnotherSignInUsesThatAccountWithoutTheHistory() => Run(async () =>
    {
        SignIn("account-A");
        var first = await Turn("SECRET-A", Image);
        Assert.Equal("account-A", first.account);
        SignIn("account-B");
        Assert.True(session.AccountMayHaveChanged);
        session.Restart(null);
        foreach (var text in new[] { "hello B", "more B" })
        {
            var sent = await Turn(text);
            Assert.Equal("account-B", sent.account);
            Assert.NotEqual(first.pid, sent.pid);
            Assert.DoesNotContain("SECRET-A", sent.conversation);
            Assert.DoesNotContain(Convert.ToBase64String(Image), sent.conversation);
            Assert.Contains("hello B", sent.conversation);
        }
        Assert.False(session.AccountMayHaveChanged);
    });

    [Fact]
    public void SigningInForTheFirstTimeAndSigningOutCountAsChanges() => Run(async () =>
    {
        Assert.Equal("", (await Turn("one")).account);
        Assert.False(session.AccountMayHaveChanged);
        SignIn("account-A");
        session.Restart(null);
        Assert.Equal("account-A", (await Turn("two")).account);
        File.Delete(root["auth.json"]);
        session.Restart(null);
        Assert.Equal("", (await Turn("three")).account);
    });

    [Fact]
    public void SteadySignInsKeepTheHistoryAndTheServer() => Run(async () =>
    {
        SignIn("account-A");
        var first = await Turn("first");
        var second = await Turn("second");
        Assert.Equal(first.session, second.session);
        Assert.Contains("first", second.conversation);
        session.Restart(null);
        var third = await Turn("third");
        Assert.Equal(first.pid, third.pid);
        Assert.NotEqual(first.session, third.session);
        Assert.DoesNotContain("first", third.conversation);
    });

    [Fact]
    public void ARewrittenSignInFileEndsTheConversation() => Run(async () =>
    {
        SignIn("account-A");
        var first = await Turn("first");
        SignIn("account-A");
        Assert.True(session.AccountHasChanged);
        await Refused("second");
        await Refused("third");
        session.Restart(null);
        var fresh = await Turn("second");
        Assert.NotEqual(first.pid, fresh.pid);
        Assert.DoesNotContain("first", fresh.conversation);
    });

    [Theory]
    [InlineData("2.0.1")]
    [InlineData("")]
    public void AServerWhoseSignInsDontShowGetsOneMessagePerConversation(string version) => Run(async () =>
    {
        root.Write("version", version);
        SignIn("account-A");
        session.Start();
        Assert.False(session.AccountMayHaveChanged);
        var first = await Turn("first");
        Assert.True(session.AccountMayHaveChanged);
        Assert.False(session.AccountHasChanged);
        await Refused("second");
        session.Restart(null);
        Assert.False(session.AccountMayHaveChanged);
        Assert.NotEqual(first.pid, (await Turn("second")).pid);
    });

    [Fact]
    public void ASignInWhileTheServerStartsSendsNothing() => Run(async () =>
    {
        var gate = new ManualResetEventSlim();
        Make(() => { gate.Wait(); return CliCommand.Resolve(Fake.Cli); });
        SignIn("account-A");
        session.Send("SECRET-A", Image, null);
        SignIn("account-B");
        gate.Set();
        await Wait.Until("a result", () => results.Count == 1);
        Assert.Equal(TurnResult.ConnectionChangedReason, results[0].TerminalReason);
        Assert.Empty(AllSent);
        session.Restart(null);
        Assert.Equal("account-B", (await Turn("hello B")).account);
    });

    [Fact]
    public void AQueuedMessageIsNotSentAfterAnotherSignIn() => Run(async () =>
    {
        SignIn("account-A");
        session.Send("HOLD first", null, null);
        await Wait.Until("the first message", () => AllSent.Count == 1);
        session.Send("SECRET-A", Image, null);
        SignIn("account-B");
        root.Write("release", "");
        await Wait.Until("a result for each message", () => results.Count == 2);
        Assert.False(results[0].IsError);
        Assert.Equal(TurnResult.ConnectionChangedReason, results[1].TerminalReason);
        Assert.Single(AllSent);
    });

    [Fact]
    public void TheMarkTellsAnotherFileOfTheSameSizeAndUnknownIsNeverTheSame()
    {
        Assert.True(new FileMark(root["auth.json"]).IsAbsent);
        SignIn("account-A");
        var mark = new FileMark(root["auth.json"]);
        Assert.True(mark.IsSameAs(new(root["auth.json"])));
        SignIn("account-B");
        Assert.False(mark.IsSameAs(new(root["auth.json"])));
        Assert.False(default(FileMark).IsSameAs(default));
    }
}
