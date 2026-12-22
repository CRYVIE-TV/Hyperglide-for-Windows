using Hyperglide.Bar;
using Hyperglide.Voice;
namespace Hyperglide.App;

/// <summary>Forwards the agent's UI calls to the bar, reads replies aloud when enabled, and tells the app about new tasks.</summary>
internal sealed class AgentUIFanout(CommandPanel panel, ReplySpeaker speaker, Func<bool> mustStayQuiet) : IAgentUI
{
    public Action? OnTaskStarted { get; set; }
    public Action<string>? OnNeedsAISetup { get; set; }
    /// <summary>What the agent drew or said belongs to a conversation that ended with its connection.</summary>
    public Action? OnConnectionChanged { get; set; }

    public void AgentPhaseChanged(AgentPhase phase) => panel.AgentPhaseChanged(phase);
    public void AgentActivity(string? text) => panel.AgentActivity(text);
    /// <summary>Only shown: the complete reply is read aloud once, from AgentSaid.</summary>
    public void AgentSaying(string? text) => panel.AgentSaying(text);
    public void AgentSaid(string text)
    {
        panel.AgentSaid(text);
        if (!mustStayQuiet()) speaker.Speak(text); // Not into the microphone or a clip's sound.
    }
    public void AgentError(string text) => panel.AgentError(text);
    public Task<bool> AgentConfirmAsync(string question) => panel.AgentConfirmAsync(question);
    public void AgentMetrics(TurnMetrics metrics) => panel.AgentMetrics(metrics);
    public void AgentTaskStarted(string instruction)
    {
        speaker.Stop();
        OnTaskStarted?.Invoke();
        panel.AgentTaskStarted(instruction);
    }
    public void AgentNeedsAISetup(string instruction) => OnNeedsAISetup?.Invoke(instruction);
    public void AgentInstructionNotSent(string instruction) => panel.AgentInstructionNotSent(instruction);
    public void AgentConnectionChanged(string? unsent)
    {
        speaker.Stop();
        panel.AgentConnectionChanged(unsent);
        OnConnectionChanged?.Invoke();
    }
}
