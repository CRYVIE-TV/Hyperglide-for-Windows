using System.Diagnostics;
namespace Hyperglide.Backends.Tests;

public sealed class ClaudeSessionTests : IDisposable
{
    private ClaudeSession? session;
    private readonly List<ModelEvent> events = [];
    private readonly List<string?> terminations = [];
    private ModelLaunchConfig? config = Config();
    private ClaudeAccountMark account = new("a");

    private static ModelLaunchConfig Config(string model = "fake-model", string prompt = "PROMPT") => new(Fake.Cli, model, "low", prompt, Path.GetTempPath());
    public void Dispose() => session?.Shutdown();

    private ClaudeSession Make(bool prewarm)
    {
        session = new(() => config, () => account, prewarm, TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(30));
        session.EventHandler = events.Add;
        session.TerminationHandler = terminations.Add;
        return session;
    }
    private List<TurnResult> Results => [.. events.OfType<ModelEvent.Result>().Select(r => r.Turn)];
    private string Deltas(int after = 0) => string.Concat(events.Skip(after).OfType<ModelEvent.TextDelta>().Select(t => t.Text));
    private static ClaudeSessionErrorKind Error(Action a) => Assert.Throws<ClaudeSessionException>(a).Kind;
    private static void WaitForExit(ClaudeSession s) { var c = Stopwatch.StartNew(); while (s.IsRunning && c.Elapsed.TotalSeconds < 10) Thread.Sleep(1); Assert.False(s.IsRunning); }

    [Fact]
    public void SpawnsAndStreamsInOrder() => Pump.Run(async () =>
    {
        var s = Make(false);
        Assert.False(s.IsRunning);
        s.Send("hello world", null, null);
        Assert.True(s.IsRunning);
        await Wait.Until("result", () => Results.Count == 1);
        Assert.Equal("say \"hello\"\ndone", Deltas());
        Assert.Equal(new ModelEvent.Initialized("fake-" + s.ActivePid, "fake-model"), events[0]);
        int At<T>() => events.FindIndex(e => e is T);
        Assert.True(0 < At<ModelEvent.MessageStart>() && At<ModelEvent.MessageStart>() < At<ModelEvent.TextDelta>() && At<ModelEvent.TextDelta>() < At<ModelEvent.Assistant>()
            && At<ModelEvent.Assistant>() < At<ModelEvent.MessageStop>() && At<ModelEvent.MessageStop>() < At<ModelEvent.Result>());
        Assert.False(Results[0].IsError);
        Assert.Null(s.StandbyPid);
        Assert.Empty(terminations);
    });

    [Fact]
    public void MessagesStayInOrderAndImagesHugeLinesAndUnicodeWork() => Pump.Run(async () =>
    {
        var s = Make(false);
        s.Send("BIG first", new byte[300_000], null);
        s.Send("zażółć€ second", null, null);
        await Wait.Until("two results", () => Results.Count == 2);
        Assert.Contains(new ModelEvent.Other("big_payload"), events);
        Assert.Equal("say \"BIG +image\"\ndonesay \"zażółć€\"\ndone", Deltas());
    });

    [Theory]
    [InlineData(100)]
    [InlineData(40_000)]
    public void AnyPromptReachesTheCliWhole(int length) => Pump.Run(async () =>
    {
        config = Config(prompt: string.Concat(Enumerable.Repeat("a \"b\" %PATH% & \\\n", length / 17 + 1))[..length]);
        Make(false).Send("PROMPT", null, null);
        await Wait.Until("result", () => Results.Count == 1);
        Assert.Contains("prompt " + length, Results[0].Text);
    });

    [Fact]
    public void InterruptEndsTheTurn() => Pump.Run(async () =>
    {
        var s = Make(false);
        s.Send("SLOW please", null, null);
        await Wait.Until("first delta", () => Deltas().Length > 0);
        s.Interrupt();
        await Wait.Until("interrupted result", () => Results.Count == 1);
        Assert.Equal(("interrupted", "error_during_execution"), (Results[0].TerminalReason, Results[0].Subtype));
        Assert.Contains(events, e => e is ModelEvent.ControlResponse { Success: true });
        Assert.DoesNotContain("step 39", Deltas());
        Assert.True(s.IsRunning);
    });

    [Fact]
    public void ControlRequestsAreDeclinedAndForwarded() => Pump.Run(async () =>
    {
        Make(false).Send("CONTROL", null, null);
        await Wait.Until("result", () => Results.Count == 1);
        Assert.Contains(new ModelEvent.ControlRequest("req-1", "can_use_tool"), events);
        Assert.Equal("say \"got error\"\ndone", Deltas());
    });

    [Fact]
    public void RestartPromotesTheWarmStandby() => Pump.Run(async () =>
    {
        var s = Make(true);
        s.Start();
        await Wait.Until("standby", () => s.StandbyIsInitialized);
        int first = s.ActivePid!.Value, standby = s.StandbyPid!.Value;
        Assert.Single(events.OfType<ModelEvent.Initialized>());
        int mark = events.Count;
        s.Restart(null);
        Assert.Equal(standby, s.ActivePid);
        await Wait.Until("re-emitted init", () => events.Count > mark);
        Assert.Equal(new ModelEvent.Initialized("fake-" + standby, "fake-model"), events[mark]);
        await Wait.Until("old process gone", () => !Fake.IsAlive(first));
        s.Send("promoted", null, null);
        await Wait.Until("result", () => Results.Count == 1);
        Assert.Equal("say \"promoted\"\ndone", Deltas(mark));
        await Wait.Until("next standby", () => s.StandbyPid is { } p && p != standby);
        Assert.Empty(terminations);
    });

    [Fact]
    public void RestartWithAnotherConfigLaunchesAfresh() => Pump.Run(async () =>
    {
        var s = Make(true);
        s.Start();
        await Wait.Until("standby", () => s.StandbyIsInitialized);
        int standby = s.StandbyPid!.Value;
        config = Config("other-model");
        s.Restart(null);
        Assert.NotEqual(standby, s.ActivePid);
        await Wait.Until("stale standby gone", () => !Fake.IsAlive(standby));
        await Wait.Until("new init", () => events.Contains(new ModelEvent.Initialized("fake-" + s.ActivePid, "other-model")));
        Assert.Empty(terminations);
    });

    [Fact]
    public void AStandbyOfAnotherAccountIsNeverPromoted() => Pump.Run(async () =>
    {
        var s = Make(true);
        s.Start();
        await Wait.Until("standby", () => s.StandbyIsInitialized);
        int[] old = [s.ActivePid!.Value, s.StandbyPid!.Value];
        Assert.False(s.AccountHasChanged);
        account = new("b");
        Assert.True(s.AccountHasChanged && s.AccountMayHaveChanged);
        s.Restart(null);
        Assert.DoesNotContain(s.ActivePid!.Value, old);
        Assert.False(s.AccountMayHaveChanged);
        await Wait.Until("the old processes are gone", () => !old.Any(Fake.IsAlive));
        Assert.Empty(terminations);
    });

    [Fact]
    public void AnAccountNobodyCanTellGetsOneMessagePerProcess() => Pump.Run(async () =>
    {
        account = ClaudeAccountMark.Unknown;
        var s = Make(false);
        s.Start();
        Assert.False(s.AccountMayHaveChanged);
        s.Send("one", null, null);
        Assert.True(s.AccountMayHaveChanged);
        Assert.False(s.AccountHasChanged);
        await Wait.Until("result", () => Results.Count == 1);
        Assert.Equal(ClaudeSessionErrorKind.AccountChanged, Error(() => s.Send("two", null, null)));
        var first = s.ActivePid;
        s.Restart(null);
        Assert.NotEqual(first, s.ActivePid);
        Assert.False(s.AccountMayHaveChanged);
        account = new("a");
        Assert.True(s.AccountHasChanged);
    });

    /// <summary>The process died and its exit wasn't reported yet: the conversation the message belongs to died with it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMessageForADeadProcessStartsNoOther(bool otherAccount) => Pump.Run(async () =>
    {
        var s = Make(false);
        s.Send("SECRET-A", null, null);
        await Wait.Until("result", () => Results.Count == 1);
        int pid = s.ActivePid!.Value;
        if (otherAccount) account = new("b");
        Fake.Kill(pid);
        WaitForExit(s); // This thread is kept, so is the report.
        Assert.Equal(otherAccount ? ClaudeSessionErrorKind.AccountChanged : ClaudeSessionErrorKind.NotRunning, Error(() => s.Send("next", null, null)));
        Assert.Equal(pid, s.ActivePid);
        await Wait.Until("the report", () => terminations.Count == 1);
        s.Start();
        Assert.NotEqual(pid, s.ActivePid);
    });

    [Fact]
    public void ShutdownEndsEverythingSilently() => Pump.Run(async () =>
    {
        var s = Make(true);
        s.Start();
        await Wait.Until("standby", () => s.StandbyIsInitialized);
        int[] pids = [s.ActivePid!.Value, s.StandbyPid!.Value];
        s.Shutdown();
        Assert.False(s.IsRunning);
        Assert.Null(s.StandbyPid);
        await Wait.Until("processes exit", () => !pids.Any(Fake.IsAlive));
        await Wait.Settle();
        Assert.Empty(terminations);
    });

    [Fact]
    public void AnUnexpectedExitReportsStderrAndTheNextMessageRelaunches() => Pump.Run(async () =>
    {
        var s = Make(false);
        s.Send("CRASH now", null, null);
        await Wait.Until("termination", () => terminations.Count == 1);
        Assert.Contains("fake crash: something went wrong", terminations[0]);
        Assert.False(s.IsRunning);
        s.Send("again", null, null);
        await Wait.Until("result", () => Results.Count == 1);
        Assert.False(Results[0].IsError);
    });

    [Fact]
    public void AMissingCliIsAnError() => Pump.Run(() =>
    {
        config = null;
        var s = Make(false);
        Assert.Equal(ClaudeSessionErrorKind.CliNotFound, Error(() => s.Send("hi", null, null)));
        Assert.Equal(ClaudeSessionErrorKind.LaunchFailed, Error(() => s.Restart(Config() with { ExecutablePath = @"C:\nonexistent\claude.exe" })));
        Assert.False(s.IsRunning);
        s.Interrupt();
        return Task.CompletedTask;
    });
}

public sealed class ClaudeAccountReaderTests : IDisposable
{
    private readonly TempFolder folder = new();
    public void Dispose() => folder.Dispose();

    private ClaudeAccountReader Reader(params (string, string)[] env)
    {
        var all = new Dictionary<string, string> { ["USERPROFILE"] = folder.Path };
        foreach (var (k, v) in env) all[k] = v;
        return new(all, folder["managed-settings.json"]);
    }
    private void SignIn(string? user, string organization = "org-1", int launches = 1) => folder.Write(".claude.json", user is null ? "{\"numStartups\":1}"
        : $$$"""{"numStartups":{{{launches}}},"oauthAccount":{"accountUuid":"{{{user}}}","organizationUuid":"{{{organization}}}","emailAddress":"a@example.com"}}""");

    [Fact]
    public void OnlyTheAccountAndTheOrganizationCount()
    {
        var r = Reader();
        Assert.Equal(ClaudeAccountMark.Unknown, r.Read());
        SignIn("user-1");
        var first = r.Read();
        Assert.NotEqual(ClaudeAccountMark.Unknown, first);
        SignIn("user-1", launches: 22);
        Assert.Equal(first, r.Read());
        SignIn("user-1", "org-2"); Assert.NotEqual(first, r.Read());
        SignIn("user-2"); Assert.NotEqual(first, r.Read());
        SignIn(null); Assert.Equal(ClaudeAccountMark.Unknown, r.Read());
        SignIn("user-1"); Assert.Equal(first, r.Read());
        folder.Write(".claude.json", "{"); Assert.Equal(ClaudeAccountMark.Unknown, r.Read());
    }

    [Fact]
    public void TheMarkNamesNobodyAndIsWorthNothingInAnotherRun()
    {
        SignIn("user-1");
        Assert.DoesNotContain("user-1", Reader().Read().ToString());
        Assert.NotEqual(Reader().Read(), Reader().Read());
    }

    [Fact]
    public void CredentialsThatComeBeforeTheAccount()
    {
        SignIn("user-1");
        Assert.Equal(ClaudeAccountMark.Environment, Reader(("ANTHROPIC_API_KEY", "sk-test")).Read());
        Assert.NotEqual(ClaudeAccountMark.Environment, Reader(("ANTHROPIC_API_KEY", "")).Read());
        foreach (var name in new[] { "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "ANTHROPIC_PROFILE" })
        {
            Assert.Equal(ClaudeAccountMark.Unknown, Reader((name, "1")).Read());
            Assert.Equal(ClaudeAccountMark.Unknown, Reader((name, "1"), ("ANTHROPIC_API_KEY", "sk-test")).Read());
        }
    }

    [Theory]
    [InlineData(@".claude\settings.json")]
    [InlineData("managed-settings.json")]
    public void SettingsThatNameCredentialsProveNothing(string file)
    {
        SignIn("user-1");
        var r = Reader();
        Assert.NotEqual(ClaudeAccountMark.Unknown, r.Read());
        foreach (var settings in new[] { """{"apiKeyHelper":"key.exe"}""", """{"env":{"CLAUDE_CODE_USE_VERTEX":"1"}}""", """{"env":{"ANTHROPIC_AUTH_TOKEN":"t"}}""", "{" })
        {
            folder.Write(file, settings);
            Assert.Equal(ClaudeAccountMark.Unknown, r.Read());
        }
        folder.Write(file, """{"env":{"EDITOR":"vi"}}""");
        Assert.NotEqual(ClaudeAccountMark.Unknown, r.Read());
    }

    [Fact]
    public void AHugeFileIsNotReadAndTheFilesFollowTheConfigFolder()
    {
        SignIn("user-1");
        Assert.Equal(ClaudeAccountMark.Unknown, Reader(("CLAUDE_CONFIG_DIR", folder["elsewhere"])).Read());
        using (var f = File.OpenWrite(folder[".claude.json"])) f.SetLength(ClaudeAccountReader.SizeLimit + 1);
        Assert.Equal(ClaudeAccountMark.Unknown, Reader().Read());
    }

    [Fact]
    public async Task AFileHeldForAMomentIsReadAgain()
    {
        SignIn("user-1");
        var reader = Reader();
        using (new FileStream(folder[".claude.json"], FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Equal(ClaudeAccountMark.Unknown, reader.Read());
        await Task.Delay(1100);
        Assert.NotEqual(ClaudeAccountMark.Unknown, reader.Read());
    }
}
