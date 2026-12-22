namespace Hyperglide.Backends.Tests;

public sealed class RouterAndGateTests
{
    private sealed class FakeSession : IModelSession
    {
        public Action<ModelEvent>? EventHandler { get; set; }
        public Action<string?>? TerminationHandler { get; set; }
        public bool IsRunning { get; private set; }
        public int Shutdowns;
        public void Start() => IsRunning = true;
        public void Send(string text, byte[]? imageJpeg, MessagePriority? priority) => EventHandler?.Invoke(new ModelEvent.TextDelta(text));
        public void Interrupt() { }
        public void Restart(ModelLaunchConfig? config) => IsRunning = true;
        public void Shutdown() { IsRunning = false; Shutdowns++; }
    }

    [Fact]
    public void OnlyTheBackendInUseIsCreatedAndRuns() => Pump.Run(() =>
    {
        bool api = false;
        int made = 0;
        var claude = new FakeSession();
        ModelSessionRouter router = null!;
        bool launchingWhenRead = false;
        router = new(() => api, () => claude, () => { made++; return new HTTPModelSession(() => { launchingWhenRead |= router.IsLaunchingAPI; return ModelPreset.Codex.MakeConfig("m"); }); });
        List<ModelEvent> events = [];
        router.EventHandler = events.Add;
        Assert.Throws<ClaudeSessionException>(() => router.Send("x", null, null));
        router.Start();
        router.Send("x", null, null);
        Assert.Equal([new ModelEvent.TextDelta("x")], events);
        Assert.Equal((true, 0), (router.IsRunning, made));
        api = true;
        Assert.True(claude.IsRunning); // Until the next start or restart.
        router.Restart(null);
        Assert.Equal((1, 1, true), (claude.Shutdowns, made, launchingWhenRead));
        Assert.Null(claude.EventHandler);
        Assert.False(router.IsLaunchingAPI);
        router.WarmUp();
        router.Shutdown();
        Assert.False(router.IsRunning);
        return Task.CompletedTask;
    });

    private sealed class State : IModelStartState
    {
        public string? CheckingModelId { get; set; }
        public bool IsAIActivated { get; set; } = true;
        public bool IsActivationBusy { get; set; }
        public ModelPreset? Preset { get; set; }
        public string ProviderId => Preset?.Id ?? ProviderCatalog.ClaudeProviderID;
        public string? SetupProblem { get; set; }
        public APIKeyRepair? Repair;
        public APIKeyRepair? KeyRepair(ModelPreset preset) => Repair;
    }
    private static AgentSettings Settings(string model = "sonnet", bool on = true) => new() { Model = model, AiActivated = on, Connection = new("p", "", 0, 0) };

    [Fact]
    public void WhatStopsAModelAndTheStepThatHelps()
    {
        var gate = new ModelStartGate { CodexAccount = () => new() };
        var s = new State();
        Assert.Null(gate.Check(Settings(), s));
        s.CheckingModelId = "x";
        Assert.Equal(ModelStartGate.RepairKind.WaitForCheck, gate.Check(Settings(), s)!.Repair.Kind);
        s.CheckingModelId = null;
        (s.Preset, s.SetupProblem) = (ModelPreset.Openai, "no key");
        Assert.Null(gate.Check(Settings(on: false), s));
        Assert.Equal(new ModelStartGate.Refusal("no key", new(ModelStartGate.RepairKind.Provider, "openai")), gate.Check(Settings(), s));
        s.Repair = APIKeyRepair.RetryRead;
        Assert.Equal(new(ModelStartGate.RepairKind.Key, "openai", APIKeyRepair.RetryRead), gate.Check(Settings(), s)!.Repair);
        s.SetupProblem = null;
        gate.RecordCheck("not reachable", Settings());
        Assert.Equal(new ModelStartGate.Refusal("not reachable", new(ModelStartGate.RepairKind.Recheck, "openai")), gate.Check(Settings(), s));
        Assert.Null(gate.Check(Settings("opus"), s)); // Only for the very connection that was checked.
        gate.RecordCheck(null, Settings());
        Assert.Null(gate.Check(Settings(), s));
    }

    [Fact]
    public void CodexNeedsAConfirmedAccount()
    {
        var account = new CodexAccountSnapshot();
        var gate = new ModelStartGate { CodexAccount = () => account };
        var s = new State { Preset = ModelPreset.Codex };
        Assert.Equal(ModelStartGate.RepairKind.CodexAccount, gate.Check(Settings(), s)!.Repair.Kind);
        account = new(new(CodexAccountStatusKind.SignedOut), 1, CodexAccountContinuity.Same);
        Assert.StartsWith(CodexAccountDisplay.Status(account.Status!).Title, gate.Check(Settings(), s)!.Message);
        account = new(new(CodexAccountStatusKind.ChatGPT), 1, CodexAccountContinuity.Same);
        Assert.Null(gate.Check(Settings(), s));
        account = account with { Continuity = CodexAccountContinuity.Uncertain };
        Assert.Equal(L10n.Tr("provider.account.changed_during_check"), gate.Check(Settings(), s)!.Message);
    }

    [Fact]
    public void TheRestoredCodexModelIsCheckedOnceAndOnlyWhenNothingIsKnown()
    {
        var account = new CodexAccountSnapshot();
        var gate = new ModelStartGate { CodexAccount = () => account };
        var s = new State { Preset = ModelPreset.Openai };
        Assert.False(gate.TakesRestoredCodexCheck(s));
        s.Preset = ModelPreset.Codex;
        s.IsActivationBusy = true;
        Assert.False(gate.TakesRestoredCodexCheck(s));
        s.IsActivationBusy = false;
        account = new(new(CodexAccountStatusKind.SignedOut), 1, CodexAccountContinuity.Same);
        Assert.False(gate.TakesRestoredCodexCheck(s));
        account = new();
        Assert.True(gate.TakesRestoredCodexCheck(s));
        Assert.False(gate.TakesRestoredCodexCheck(s));
    }

    [Fact]
    public void ARefusedChoiceLeadsToItsOwnServiceAndOnlyConnectionsInUseAreLocked()
    {
        var s = new State();
        ModelStartGate.Repair For(string? id) => ModelStartGate.ChoiceRefusal("p", id, s).Repair;
        Assert.Equal(new(ModelStartGate.RepairKind.Provider, "claude"), For(null));
        Assert.Equal(new(ModelStartGate.RepairKind.Provider, "claude"), For("claude"));
        Assert.Equal(new(ModelStartGate.RepairKind.CodexAccount), For("codex"));
        Assert.Equal(new(ModelStartGate.RepairKind.Provider, "ollama"), For("ollama"));
        s.Repair = APIKeyRepair.EnterKey;
        Assert.Equal(new(ModelStartGate.RepairKind.Key, "openai", APIKeyRepair.EnterKey), For("openai"));

        Assert.True(ModelStartGate.IsInUse("openai", true, "openai", "groq", false));
        Assert.True(ModelStartGate.IsInUse("groq", true, "openai", "groq", false));
        Assert.False(ModelStartGate.IsInUse("groq", false, "groq", "groq", true));
        Assert.True(ModelStartGate.IsInUse("codex", false, null, null, true));
    }
}

public sealed class ProviderCatalogTests
{
    [Fact]
    public void FivePathsCoverEveryProviderOnceInBothLanguages()
    {
        var ids = ProviderCatalog.Entries.Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(ModelPreset.All.Select(p => p.Id).Append(ProviderCatalog.ClaudeProviderID).Order(), ids.Order());
        Assert.Equal(["custom-openai", "custom"], ProviderCatalog.EntriesIn(ProviderCatalogPath.CustomServer).Select(e => e.Id));
        try
        {
            foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.Polish })
            {
                L10n.SetSelection(language);
                foreach (var path in Enum.GetValues<ProviderCatalogPath>())
                {
                    Assert.NotEmpty(ProviderCatalog.EntriesIn(path));
                    foreach (var text in new[] { path.Title(), path.Subtitle() }) { Assert.NotEmpty(text); Assert.DoesNotContain("Mac", text); Assert.DoesNotContain("catalog.path", text); }
                }
                Assert.All(ProviderCatalog.Entries, e => { Assert.NotEmpty(e.LocalizedTitle); Assert.NotEmpty(e.LocalizedSummary); });
            }
        }
        finally { L10n.SetSelection(InterfaceLanguage.English); }
    }

    [Theory]
    [InlineData("claude", "sonnet", "automatic", "Confirmed")]
    [InlineData("deepseek", "deepseek-flash", "automatic", "TextOnly")]
    [InlineData("openai", "gpt-5.4-mini", "never", "TextOnly")]
    [InlineData("custom-openai", "my-model", "automatic", "AutomaticWithFallback")]
    [InlineData("openai", "gpt-5.4-mini", "always", "Confirmed")]
    public void ImageSupportIsNeverOverclaimed(string provider, string model, string mode, string kind) =>
        Assert.Equal(kind, AIImageSupportSummary.Evaluate(provider, model, mode).Kind.ToString());
}
