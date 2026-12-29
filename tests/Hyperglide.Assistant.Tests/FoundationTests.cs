using System.Text.Json;
namespace Hyperglide.Assistant.Tests;

public sealed class FoundationTests : IDisposable
{
    private readonly FakeHost host = new();
    public void Dispose() => host.Dispose();
    private readonly List<string> ran = [], asked = [];
    private AssistantTool Tool(string name, ToolKind kind, Func<IReadOnlyList<string>, string?>? question = null) => new(name, $"use {name} \"x\"", kind, (a, _) => { ran.Add(name + ":" + string.Join('|', a)); return Task.FromResult("ok"); }) { Question = question };
    private Task Yes(string q) { asked.Add(q); return Task.CompletedTask; }

    [Fact] public async Task ARiskyToolAlwaysAsksAndAReadingOneNever()
    {
        host.OwnTools = [Tool("a.read", ToolKind.Read), Tool("a.change", ToolKind.Change), Tool("a.risky", ToolKind.Risky), Tool("a.named", ToolKind.Risky, a => "Delete " + a[0] + "?")];
        foreach (var t in host.OwnTools) Assert.Equal("ok", await host.Tools.RunAsync(t.Name, ["x"], Yes, default));
        Assert.Equal(2, asked.Count);
        Assert.Contains("a.risky", asked[0]); Assert.Equal("Delete x?", asked[1]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => host.Tools.RunAsync("a.risky", ["y"], _ => throw new OperationCanceledException(), default));
        Assert.DoesNotContain("a.risky:y", ran);
    }
    [Fact] public async Task WithoutTheUserInACallOrStoppedNothingIsChanged()
    {
        host.OwnTools = [Tool("a.read", ToolKind.Read), Tool("a.change", ToolKind.Change)];
        Assert.Equal("ok", await host.Tools.ReadAsync("a.read", [], default));
        await Assert.ThrowsAsync<ToolException>(() => host.Tools.ReadAsync("a.change", [], default));
        host.IsOnCall = true;
        await Assert.ThrowsAsync<ToolException>(() => host.Tools.RunAsync("a.change", [], Yes, default));
        host.IsOnCall = false; host.IsHalted = true;
        await Assert.ThrowsAsync<ToolException>(() => host.Tools.RunAsync("a.read", [], Yes, default));
        await Assert.ThrowsAsync<ToolException>(() => host.Tools.RunAsync("a.none", [], Yes, default));
        Assert.Equal(["a.read:"], ran);
    }

    private sealed class Notes { public List<string> Lines { get; set; } = []; }
    [Fact] public void AStoreComesBackAndADamagedOneIsKeptAside()
    {
        var store = host.Store<Notes>("notes");
        store.Value.Lines.Add("żółw"); Assert.True(store.Save());
        Assert.Equal(["żółw"], host.Store<Notes>("notes").Value.Lines);
        var file = Path.Combine(host.Folder, "Memory", "assistant-notes.bin");
        File.WriteAllText(file, "broken");
        Assert.Empty(host.Store<Notes>("notes").Value.Lines);
        Assert.True(File.Exists(file + ".damaged"));
    }

    private sealed class Bad(IAssistantHost h) : AssistantFeature(h) { public override void Tick() => throw new InvalidOperationException(); public override bool Take(string i, InputSource f) => throw new InvalidOperationException(); }
    private sealed class Good(IAssistantHost h) : AssistantFeature(h) { public int Ticks; public override void Tick() => Ticks++; public override bool Take(string i, InputSource f) => i == "mine"; public override string? Prompt => "good"; }
    [Fact] public void OneThatFailsLeavesTheOthersAlone()
    {
        var failures = new List<string>();
        using var all = new Features(host, (w, _) => failures.Add(w), h => [new Bad(h), new Good(h)]);
        all.Tick();
        Assert.Equal(1, all.Get<Good>().Ticks); Assert.Equal(["Bad"], failures);
        Assert.True(all.Take("mine", InputSource.Typed)); Assert.False(all.Take("other", InputSource.Typed));
        Assert.Equal("good", all.Prompt);
        host.IsHalted = true; all.Tick(); Assert.Equal(1, all.Get<Good>().Ticks);
    }

    [Fact] public void EveryPartIsThereAndTheTextsMatchInBothLanguages()
    {
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e));
        Assert.Equal(12, all.All.Count);
        all.Launched(); all.Tick(); _ = all.Cards; _ = all.Prompt;
        var names = typeof(Features).Assembly.GetManifestResourceNames();
        Dictionary<string, string> Read(string n) { using var s = typeof(Features).Assembly.GetManifestResourceStream(n)!; return JsonSerializer.Deserialize<Dictionary<string, string>>(s)!; }
        foreach (var en in names.Where(n => n.EndsWith(".en.json"))) Assert.Equal(Read(en).Keys.Order(), Read(en.Replace(".en.json", ".pl.json")).Keys.Order());
    }

    private sealed class Session : IModelSession
    {
        public Action<ModelEvent>? EventHandler { get; set; }
        public Action<string?>? TerminationHandler { get; set; }
        public bool IsRunning { get; private set; }
        public List<string> Sent = [];
        public int Shut;
        public void Start() => IsRunning = true;
        public void Send(string text, byte[]? image, MessagePriority? p) => Sent.Add(text);
        public void Interrupt() { }
        public void Restart(ModelLaunchConfig? c) { }
        public void Shutdown() { IsRunning = false; Shut++; }
        public void Say(string text) { EventHandler!(new ModelEvent.MessageStart()); EventHandler(new ModelEvent.TextDelta(text)); EventHandler(new ModelEvent.Result(new() { IsError = false, Subtype = "success", OutputTokens = 5 })); }
    }
    [Fact] public async Task ATalkAnswersCountsAndEndsWithTheFullStop()
    {
        var session = new Session(); int used = 0; string? refusal = null;
        using var halt = new CancellationTokenSource();
        using var talk = new AiTalk(session, _ => used++, () => refusal, halt.Token);
        var one = talk.AskAsync("hi", default); session.Say("hello");
        Assert.Equal("hello", await one); Assert.Equal(1, used);
        refusal = "limit"; Assert.Equal("limit", (await Assert.ThrowsAsync<AiException>(() => talk.AskAsync("x", default))).Message); refusal = null;
        var two = talk.AskAsync("more", default); halt.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => two);
        Assert.True(session.Shut > 0);
        await Assert.ThrowsAnyAsync<Exception>(() => talk.AskAsync("again", default));
    }
}
