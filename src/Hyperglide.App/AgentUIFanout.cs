using System.Windows.Threading;
using Hyperglide.Bar;
using Hyperglide.Voice;
namespace Hyperglide.App;

/// <summary>Forwards the agent's UI calls to the bar, reads replies aloud when enabled, and tells the app about new tasks. As Jarvis it
/// also reads questions and errors, and says a word when a task ends without a reply.</summary>
internal sealed class AgentUIFanout(CommandPanel panel, ReplySpeaker speaker, Func<bool> mustStayQuiet, Func<bool> isJarvis) : IAgentUI
{
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    /// <summary>A task whose end still has to be heard.</summary>
    private bool owesWord;
    private int phrase;

    public Action? OnTaskStarted { get; set; }
    public Action<string>? OnNeedsAISetup { get; set; }
    /// <summary>What the agent drew or said belongs to a conversation that ended with its connection.</summary>
    public Action? OnConnectionChanged { get; set; }

    public void AgentPhaseChanged(AgentPhase phase)
    {
        panel.AgentPhaseChanged(phase);
        // Later: what ended the task may still say so itself.
        if (phase.Kind == AgentPhaseKind.Idle && owesWord) ui.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (owesWord && isJarvis()) Say(L10n.Tr("voice.jarvis.done." + (phrase++ % 3 + 1)));
        });
    }

    /// <summary>Aloud, unless the microphone or a recording would hear it.</summary>
    public void Say(string text)
    {
        owesWord = false;
        if (!mustStayQuiet()) speaker.Speak(text);
    }
    /// <summary>What isn't a reply of the model: only Jarvis reads it. He speaks English, so for a Polish text he says its gist.</summary>
    public void SayAsJarvis(string text, string gist)
    {
        if (isJarvis()) Say(JarvisVoice.CanRead(text) ? text : L10n.Tr("voice.jarvis." + gist));
        else owesWord = false;
    }
    /// <summary>The user stopped the task: nothing more is said about it.</summary>
    public void Hush()
    {
        owesWord = false;
        speaker.Stop();
    }

    public void AgentActivity(string? text) => panel.AgentActivity(text);
    /// <summary>Only shown: the complete reply is read aloud once, from AgentSaid.</summary>
    public void AgentSaying(string? text) => panel.AgentSaying(text);
    public void AgentSaid(string text)
    {
        panel.AgentSaid(text);
        Say(text);
    }
    public void AgentError(string text)
    {
        panel.AgentError(text);
        SayAsJarvis(text, "failed");
    }
    public async Task<bool> AgentConfirmAsync(string question)
    {
        bool owed = owesWord;
        SayAsJarvis(question, "confirm");
        owesWord = owed;
        bool approved = await panel.AgentConfirmAsync(question);
        if (isJarvis()) speaker.Stop(); // Answered: the rest of the question is no longer needed.
        return approved;
    }
    public void AgentMetrics(TurnMetrics metrics) => panel.AgentMetrics(metrics);
    public void AgentTaskStarted(string instruction)
    {
        speaker.Stop();
        owesWord = true;
        OnTaskStarted?.Invoke();
        panel.AgentTaskStarted(instruction);
    }
    public void AgentNeedsAISetup(string instruction)
    {
        owesWord = false;
        OnNeedsAISetup?.Invoke(instruction);
    }
    public void AgentInstructionNotSent(string instruction)
    {
        owesWord = false;
        panel.AgentInstructionNotSent(instruction);
    }
    public void AgentConnectionChanged(string? unsent)
    {
        Hush();
        panel.AgentConnectionChanged(unsent);
        OnConnectionChanged?.Invoke();
    }
}
