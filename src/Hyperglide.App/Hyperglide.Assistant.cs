using System.Security.Cryptography;
using Hyperglide.Assistant;
using Hyperglide.Backends;
using Hyperglide.Commands;
using Hyperglide.Core;
using Hyperglide.Phone;
using Hyperglide.Platform;
using Hyperglide.Settings;
namespace Hyperglide.App;

// The parts of the assistant (Hyperglide.Assistant) and what they may use of the app.
internal sealed partial class Hyperglide
{
    private Features? features;
    private CancellationTokenSource halting = new();
    /// <summary>The words a feature handed over: never an order to send a message without a question. They stay until the user says something:
    /// an instant command that failed comes back with them as a task a moment later.</summary>
    private string? featureTask;
    private bool startsForFeature;

    private void MakeFeatures()
    {
        var host = new FeatureHost(this);
        host.Tools = new(() => features?.Tools ?? [], () => settings.Halted, () => callTalk?.IsOn == true);
        host.Tools.TrustsOrders = () => !settings.ConfirmEveryChange && !agent.HasReadForeignText && agent.ExecutorTakesOrders();
        features = new(host, (where, e) => AppLog.Error("Assistant " + where, e));
        executor.Tools = host.Tools;
        actions.OnWritten = features.Logged;
    }
    private void WireFeatures()
    {
        panel.Told += () => features?.Told();
        agent.IsNote = Assistant.LongTasks.LongTasksFeature.IsNote;
        agent.OnlyReads = tool => executor.Tools is Toolbox box && box.All.Any(t => t.Kind == ToolKind.Read && t.Name == tool);
        agent.OpenWork = () => features?.Get<Assistant.LongTasks.LongTasksFeature>().StillOpen();
        if (features is null) return;
        features.Get<Assistant.Tools.ToolsFeature>().Calendar = calendar;
        // A procedure must not take over the words of a built-in command.
        features.Get<Assistant.Procedures.ProceduresFeature>().IsCommand = words => LocalCommand.Recognize(words) is not null;
        FeatureLinks.Connect(features);
        features.Launched();
    }

    private void NoteAiUse(AiPurpose purpose, TurnResult turn)
    {
        // A request the service refused used nothing up.
        if (turn is { IsError: true, InputTokens: null or 0, OutputTokens: null or 0 }) return;
        features?.AiUsed(new(purpose, DateTimeOffset.Now, turn.InputTokens is null && turn.CacheReadTokens is null ? null : (turn.InputTokens ?? 0) + (turn.CacheReadTokens ?? 0) + (turn.CacheCreationTokens ?? 0), turn.OutputTokens, turn.CostUSD));
    }

    /// <summary>A session of its own with the selected model; the agent's conversation never learns of it.</summary>
    private IModelSession NewTalkSession(string prompt) => settings.ApiPreset() is not { } preset
        ? new ClaudeSession(() => ClaudeCLI.MakeLaunchConfig(models.AgentSettings(), prompt), false)
        : preset.Backend == ModelBackend.OpenCode ? new OpenCodeSession(() => { try { return models.RequestConfig(settings.Model, prompt); } catch (APIKeyAccessException) { return null; } })
        : new HTTPModelSession(() => models.RequestConfig(settings.Model, prompt));

    private sealed class FeatureHost(Hyperglide app) : IAssistantHost
    {
        public AppSettings Settings => app.settings;
        public DateTimeOffset Now => DateTimeOffset.Now;
        public bool IsHalted => app.settings.Halted;
        public bool IsBusy => app.agent.Phase.IsBusy || app.commands.IsBusy || app.panel.HasPendingConfirmation;
        public bool IsAway => app.alerts.IsAway || app.isDark;
        public TimeSpan Idle => app.activity.Idle;
        public bool MustBeQuiet => app.settings.Halted || app.clips.IsRecording || app.studio.IsActive || app.studio.IsRecording || app.IsOnPhone || app.calls.Phase != CallPhase.Idle || app.IsVoiceActive
            || Presence.IsFullScreen || FullScreenWatch.IsFrontFull;
        public bool IsOnCall => app.callTalk.IsOn;
        public CancellationToken Stopping => app.halting.Token;

        public void Tell(string shown, string? aloud, bool failed)
        {
            app.panel.ClearVoiceTranscribing();
            if (!IsBusy) app.panel.Show();
            app.panel.ShowLocalMessage(shown, failed);
            app.desk.Say("jarvis", shown);
            if (aloud is not null && (app.settings.JarvisMode || app.callTalk.IsOn)) app.fanout.Say(aloud);
        }
        public void Alert(string key, string title, string body, string spoken, bool call) =>
            app.alerts.Raise(new(key, call ? AlertWay.Call : AlertWay.Notify, spoken, title, body, body.Length == 0 ? title : title + "\n" + body));

        public async Task<bool> ConfirmAsync(string question)
        {
            if (IsHalted || IsBusy) return false; // The question of a task must not be answered for this one.
            Log(LogKind.Question, question);
            bool yes = await app.fanout.AgentConfirmAsync(question) && !IsHalted;
            Log(yes ? LogKind.Approved : LogKind.Declined, "");
            return yes;
        }

        public bool StartTask(string instruction)
        {
            if (IsHalted || IsBusy || app.callTalk.IsOn || app.Refusal is not null || app.features?.RefusesAi(AiPurpose.Task) is not null) return false;
            // "…and call me when you're done": as when the user says it.
            if (CallRequest.Of(instruction) is { When: CallWhen.WhenDone, Rest.Length: > 0 } && app.TakeCallRequest(instruction) is { } left) instruction = left;
            (app.startsForFeature, app.featureTask) = (true, instruction);
            try { app.ToAgent(instruction, InputSource.Typed); }
            finally { app.startsForFeature = false; }
            if (!app.agent.Phase.IsBusy) app.promise.Drop();
            return app.agent.Phase.IsBusy;
        }

        public IAiTalk OpenTalk(string systemPrompt, AiPurpose purpose)
        {
            string? Refused() => IsHalted ? L10n.Tr("app.halted") : !app.settings.IsAIActivated ? L10n.Tr("assistant.ai.none") : app.Refusal?.Message ?? app.features?.RefusesAi(purpose);
            if (Refused() is { } no) throw new AiException(no);
            return new AiTalk(app.NewTalkSession(systemPrompt), turn => app.NoteAiUse(purpose, turn), Refused, Stopping);
        }

        public void Log(LogKind kind, string text) => app.actions.Write(kind, text);
        public IMailing? Mail => app.mailbox;
        public bool IsMailReady => app.mailbox.Phase == MailPhase.Ready;
        public Assistant.Calls.ICallUser Calls { get; } = new Caller(app);
        public Toolbox Tools { get; set; } = null!;
        public T Feature<T>() where T : AssistantFeature => app.features!.Get<T>();
        public string DataFolder => ProductName.DataFolder;
        public FeatureStore<T> Store<T>(string name) where T : class, new() => new(Path.Combine(ProductName.DataFolder, "Memory", $"assistant-{name}.bin"),
            d => ProtectedData.Protect(d, null, DataProtectionScope.CurrentUser), d => ProtectedData.Unprotect(d, null, DataProtectionScope.CurrentUser));
    }

    /// <summary>Calls that a feature or the model plans go the same way as those the user's words plan.</summary>
    private sealed class Caller(Hyperglide app) : Assistant.Calls.ICallUser
    {
        public string? Missing => app.calls.Missing;
        public bool IsCall(string text) => CallRequest.Of(text) is { When: CallWhen.Now or CallWhen.Later };
        public void Now() { if (app.calls.Phase == CallPhase.Idle) app.alerts.Raise(AlertCenter.Asked(CallPromise.AskedNow)); }
        public void WhenDone() => app.promise.Give();
        public void At(DateTimeOffset at) => app.alerts.PlanCall(at);
    }
}
