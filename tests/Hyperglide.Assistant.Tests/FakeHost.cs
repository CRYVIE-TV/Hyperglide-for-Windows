using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

/// <summary>The app for a test: everything can be set, everything that was told or asked is kept.</summary>
internal sealed class FakeHost : IAssistantHost, IDisposable
{
    public readonly string Folder = Directory.CreateTempSubdirectory("hyperglide-assistant-").FullName;
    private readonly CancellationTokenSource stopping = new();
    public FakeHost()
    {
        Settings = new(Path.Combine(Folder, "settings.json"));
        Tools = new(() => Features?.Tools ?? OwnTools, () => IsHalted, () => IsOnCall);
    }
    public Features? Features;
    public List<AssistantTool> OwnTools = [];
    public AppSettings Settings { get; }
    public DateTimeOffset Now { get; set; } = new(2026, 3, 4, 10, 0, 0, TimeSpan.FromHours(1));
    public bool IsHalted { get; set; }
    public bool IsBusy { get; set; }
    public bool IsAway { get; set; }
    public TimeSpan Idle { get; set; }
    public bool MustBeQuiet { get; set; }
    public bool IsOnCall { get; set; }
    public CancellationToken Stopping => stopping.Token;
    public void Halt() { IsHalted = true; stopping.Cancel(); }

    public readonly List<(string Shown, string? Aloud, bool Failed)> Told = [];
    public readonly List<(string Key, string Title, string Body, string Spoken, bool Call)> Alerts = [];
    public readonly List<string> Asked = [], Started = [];
    public readonly List<(LogKind Kind, string Text)> Logged = [];
    public Func<string, bool> Answer = _ => false;
    public bool CanStart = true;
    /// <summary>The model: system prompt and question in, answer out.</summary>
    public Func<string, string, string> Ai = (_, _) => throw new AiException("no AI in this test");
    public readonly List<(string System, string Text, AiPurpose Purpose)> AiAsked = [];

    public void Tell(string shown, string? aloud, bool failed) { Features?.Told(); Told.Add((shown, aloud, failed)); }
    public void Alert(string key, string title, string body, string spoken, bool call) => Alerts.Add((key, title, body, spoken, call));
    public Task<bool> ConfirmAsync(string question) { Features?.Told(); Asked.Add(question); return Task.FromResult(!IsHalted && !IsBusy && Answer(question)); }
    /// <summary>The app tells the features of the task before StartTask comes back.</summary>
    public Action<string>? OnStart;
    public bool StartTask(string instruction) { if (!CanStart || IsHalted || IsBusy) return false; Started.Add(instruction); OnStart?.Invoke(instruction); return true; }
    public IAiTalk OpenTalk(string systemPrompt, AiPurpose purpose) => IsHalted ? throw new AiException("halted") : Features?.RefusesAi(purpose) is { } no ? throw new AiException(no) : new Talk(this, systemPrompt, purpose);
    public void Log(LogKind kind, string text) => Logged.Add((kind, text));
    public IMailing? Mail { get; set; }
    public bool IsMailReady { get; set; }
    public FakeCalls? Calls { get; set; }
    Assistant.Calls.ICallUser? IAssistantHost.Calls => Calls;
    public Toolbox Tools { get; }
    public T Feature<T>() where T : AssistantFeature => Features!.Get<T>();
    public FeatureStore<T> Store<T>(string name) where T : class, new() => new(Path.Combine(Folder, "Memory", $"assistant-{name}.bin"), x => [.. x.Reverse()], x => [.. x.Reverse()]);
    public string DataFolder => Folder;
    public void Dispose() { stopping.Dispose(); try { Directory.Delete(Folder, true); } catch (IOException) { } }

    private sealed class Talk(FakeHost host, string system, AiPurpose purpose) : IAiTalk
    {
        public Task<string> AskAsync(string text, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            host.Stopping.ThrowIfCancellationRequested();
            host.AiAsked.Add((system, text, purpose));
            try { return Task.FromResult(host.Ai(system, text)); } catch (Exception e) { return Task.FromException<string>(e); }
        }
        public void Dispose() { }
    }
}
