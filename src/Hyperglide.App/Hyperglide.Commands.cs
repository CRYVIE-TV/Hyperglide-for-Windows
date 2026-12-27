using System.Windows.Threading;
using Hyperglide.Commands;
using Hyperglide.Core;
namespace Hyperglide.App;

// What is typed or said: the user's own phrases, then local commands, then the agent.
internal sealed partial class Hyperglide : ILocalCommandHost
{
    /// <summary>How the words being handled now arrived; a phrase of the user's comes back through SubmitToAgent.</summary>
    private InputSource source;

    /// <param name="target">Where the user worked when they gave it, for a local command.</param>
    private void Submit(string input, InputSource from, CommandTargetReading? target)
    {
        input = input.Trim();
        if (input.Length == 0) return;
        desk.Say("you", input);
        if (TakeControlRequest(input, from) || features?.Take(input, from) == true || TakeNoticeRequest(input) || TakeCallRequest(input) is not { } left) return;
        input = left;
        source = from;
        PerfTrace.Shared.Submitted(from == InputSource.Voice, input.Length);
        commands.SupersedeInterpretation(); // Also when this request is refused below.
        var command = LocalCommand.Recognize(settings.RequestFor(input) is CommandRequest.Text { Value: var text } ? text : input);
        // While a spoken model choice is checked, free words would be turned away as "busy" and lost: they wait in the field.
        if (commands.IsBusy && command is null && panel.HoldDraftWhileCheckingModel(input))
        {
            CancelVoiceForBlockedAI();
            promise.Drop(); // It isn't started: the words in the field no longer say anything of a call.
            return;
        }
        // A choice of model meets a clip still running and is refused; anything else ends the clip quietly.
        if (command?.ChangesModelOrEffort != true) SupersedeClip();
        _ = FinishAsync(commands.TryRunAsync(input, target, CancellationToken.None), input, from);
    }

    /// <summary>Goes on at once for words meant for the assistant: their task is already completed.</summary>
    private async Task FinishAsync(Task<LocalCommandResult> running, string input, InputSource from)
    {
        if (!running.IsCompleted) panel.ClearVoiceTranscribing();
        LocalCommandResult result;
        try { result = await running; }
        catch (OperationCanceledException) { if (!agent.Phase.IsBusy) promise.Drop(); return; }
        catch (Exception e)
        {
            AppLog.Error("Command", e);
            result = new(LocalCommandOutcome.Failed, e.Message);
        }
        if (disposed) return;
        if (result.Outcome == LocalCommandOutcome.NotACommand) { ToAgent(input, from); return; }
        actions.Write(LogKind.Command, input);
        if (!agent.Phase.IsBusy) { promise.Began(); promise.Said(result.Message ?? ""); }
        if (!agent.Phase.IsBusy) TaskOver(result.Outcome == LocalCommandOutcome.Failed); // "Call me when it's done" holds for a quick command too.
        if (result.Message is { } told) desk.Say("jarvis", told);
        if (result.Message is null) return;
        panel.ClearVoiceTranscribing();
        panel.ShowLocalMessage(result.Message, result.Outcome == LocalCommandOutcome.Failed);
        fanout.SayAsJarvis(result.Message, result.Outcome == LocalCommandOutcome.Failed ? "failed" : "done.1");
    }

    private void ToAgent(string text, InputSource from)
    {
        if (!startsForFeature) featureTask = null;
        if (from == InputSource.Voice) panel.VoiceCommitted(text);
        // A running task may end; a new one needs the day's limit.
        if (!agent.Phase.IsBusy && features?.RefusesAi(Assistant.AiPurpose.Task) is { } limit) { promise.Drop(); Tell(limit, "I have reached today's limit, sir.", true); return; }
        if (agent.Phase.IsBusy) actions.Write(LogKind.Asked, text);
        if (agent.Phase.IsBusy) memory.Heard(text); // Joins the running task, which was noted when it started.
        agent.Submit(text, from);
    }

    AppSettings ILocalCommandHost.Settings => settings;
    bool ILocalCommandHost.IsTaskRunning => agent.Phase.IsBusy;
    Task<string?> ILocalCommandHost.SelectModelAsync(string modelId) => PickModelAsync(modelId, true);
    string? ILocalCommandHost.SelectEffort(string level) => models.SelectEffort(level);
    // A typed command gives the keyboard back to the previous app at the end of the current event.
    void ILocalCommandHost.OpenSettings(SettingsSection? section) => ui.BeginInvoke(DispatcherPriority.Background, () => settingsWindow.Show(section));
    void ILocalCommandHost.NewConversation() => NewConversation();
    void ILocalCommandHost.SetConversation(bool on) => SetConversation(on);
    void ILocalCommandHost.HideBar() => panel.Hide();
    void ILocalCommandHost.ClearDrawings() => overlay.ClearAnnotations();
    void ILocalCommandHost.StopTask() => StopTask();
    void ILocalCommandHost.SubmitToAgent(string instruction) => ToAgent(instruction, source);
    Task<bool> ILocalCommandHost.ConfirmAsync(string question) => fanout.AgentConfirmAsync(question);
}
