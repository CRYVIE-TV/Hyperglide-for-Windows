using System.Runtime.ExceptionServices;
using System.Windows.Threading;
[assembly: CollectionBehavior(DisableTestParallelization = true)] // The language and the look overrides are process-wide.
namespace Hyperglide.Bar.Tests;

/// <summary>Time that moves only when told to.</summary>
internal sealed class ManualClock : IBarClock
{
    private sealed class Timer(double due, Action action) : IDisposable { public readonly double Due = due; public readonly Action Action = action; public bool Off; public void Dispose() => Off = true; }
    private readonly List<Timer> timers = [];
    public double Now { get; set; } = 1000;
    public IDisposable After(double seconds, Action action) { var t = new Timer(Now + seconds, action); timers.Add(t); return t; }
    public int Pending => timers.Count(t => !t.Off);
    public void Advance(double seconds)
    {
        double end = Now + seconds;
        while (timers.Where(t => !t.Off && t.Due <= end + 1e-9).MinBy(t => t.Due) is { } next)
        {
            Now = Math.Max(Now, next.Due);
            timers.Remove(next);
            next.Action();
        }
        timers.RemoveAll(t => t.Off);
        Now = end;
    }
}

internal sealed class TestCatalog(AppSettings settings) : IModelCatalog
{
    private static readonly string[] Codex = ["low", "medium", "high", "xhigh", "max", "ultra", "persistent"], Claude = ["low", "medium", "high"];
    public Dictionary<string, string> Levels = [];
    public IReadOnlyList<ModelMenuSection> MenuSections { get; set; } =
        [new("claude", "Claude Code", [new("haiku", "Haiku 5.5 · Fastest", ""), new("sonnet", "Sonnet 5.5", "")]), new("codex", "Codex", [new("codex/astra", "GPT-6.3 Astra", "")])];
    public string DisplayName(string id) => id;
    public IReadOnlyList<string> EffortOptions(string id) => id.StartsWith("codex/") ? Codex : id.StartsWith("openai/") ? [] : Claude;
    public string SelectedEffort(string id) => EffortOptions(id).Count == 0 ? "" : Levels.GetValueOrDefault(id, id.StartsWith("codex/") ? "low" : "medium");
    public string EffortLabel(string level) => level;
    public string EffortDetail(string level) => level + " detail";
    public string? CheckingModelId { get; private set; }
    public event Action? Changed;
    public void Check(string? id) { CheckingModelId = id; Changed?.Invoke(); }
    public void Raise() => Changed?.Invoke();
    public AppSettings Settings => settings;
}

internal sealed class TestApp(CommandPanel panel, TestCatalog catalog) : IPanelDelegate
{
    public readonly List<string> Submitted = [];
    public int Stops, Toggles, VoiceCancels, NewConversations, SettingsRequests;
    /// <summary>Picks go through a readiness check instead of applying at once.</summary>
    public bool ChecksModels;
    public Action<string>? OnSubmit;
    public void PanelSubmitted(string text) { Submitted.Add(text); OnSubmit?.Invoke(text); }
    public void PanelRequestedStop() => Stops++;
    public void PanelToggledVoice() => Toggles++;
    public void PanelCancelledVoice() => VoiceCancels++;
    public void PanelRequestedNewConversation() => NewConversations++;
    public void PanelRequestedSettings() => SettingsRequests++;
    public void PanelRequestedAISetup(SettingsAITarget target) { }
    public void PanelSelectedModel(string id) { if (ChecksModels) catalog.Check(id); else catalog.Settings.Model = id; }
    public void PanelSelectedEffort(string level) { if (catalog.EffortOptions(panel.Model.ModelId).Contains(level)) catalog.Levels[panel.Model.ModelId] = level; }
    public void PanelRequestedShelf() { }
}

/// <summary>The real panel without a desktop.</summary>
public abstract class PanelTest : IDisposable
{
    internal readonly AppSettings Settings = new() { Model = "sonnet", AiActivationState = AIActivationState.Activated };
    internal readonly BarPreferences Preferences = new() { HybridBar = false };
    internal readonly ManualClock Clock = new();
    internal readonly StudioMode Studio;
    internal readonly TestCatalog Catalog;
    internal readonly CommandPanel Panel;
    internal readonly TestApp App;
    internal OffscreenBarWindow Window => (OffscreenBarWindow)Panel.Window;
    internal BarModel Model => Panel.Model;

    protected PanelTest()
    {
        L10n.SetSelection(InterfaceLanguage.English);
        Studio = new(Settings, Preferences);
        Catalog = new(Settings);
        Panel = new(Settings, Catalog, Studio, Preferences, Clock, p => new OffscreenBarWindow(p));
        App = new(Panel, Catalog);
        Panel.Delegate = App;
        Panel.CancelModelCheck = () => Catalog.Check(null);
    }
    public void Dispose() { Panel.Dispose(); L10n.SetSelection(InterfaceLanguage.System); GC.SuppressFinalize(this); }

    internal void Press(InputKind kind, double? at = null, bool repeat = false, bool synthetic = false) => Window.CurrentInput = new(kind, at ?? Clock.Now, repeat, synthetic);
    internal void Return(double? at = null, bool repeat = false, bool synthetic = false) { Press(InputKind.ReturnKey, at, repeat, synthetic); Panel.HandleReturn(); }
    internal void Escape() { Press(InputKind.OtherKey); Panel.HandleEscape(); }
    internal void Type(string text) { Model.Input = text; Panel.TextEdited(); }
    internal void Start(string task) { Panel.AgentTaskStarted(task); Panel.AgentPhaseChanged(AgentPhase.Acting); }
    internal void Finish(string? reply = null) { if (reply is not null) Panel.AgentSaid(reply); Panel.AgentPhaseChanged(AgentPhase.Idle); }
    internal void Fail(string error) { Panel.AgentError(error); Panel.AgentPhaseChanged(AgentPhase.Error(error)); }
}

internal static class Ui
{
    /// <summary>Runs on a fresh STA thread with a dispatcher, as WPF needs.</summary>
    public static void Run(Func<Task> body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { await body(); } catch (Exception e) { failure = ExceptionDispatchInfo.Capture(e); }
                frame.Continue = false;
            });
            Dispatcher.PushFrame(frame);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
    public static void Run(Action body) => Run(() => { body(); return Task.CompletedTask; });
}
