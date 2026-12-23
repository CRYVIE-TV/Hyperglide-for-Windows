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
    /// <summary>Lines of Jarvis that wait until the user has finished speaking.</summary>
    private readonly Queue<string> held = new();
    private DispatcherTimer? release;
    private const int LongestHold = 100; // Ticks of 150 ms.
    public bool IsHolding => held.Count > 0;

    /// <summary>A question was put to the user, and it was answered or withdrawn.</summary>
    public Action? OnAsking { get; set; }
    public Action? OnAnswered { get; set; }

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
        if (!mustStayQuiet() && held.Count == 0) { speaker.Speak(text); return; }
        if (!isJarvis()) return;
        held.Enqueue(text);
        if (release is not null) return;
        int ticks = 0;
        var timer = release = new(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            if (++ticks > LongestHold) { DropHeld(); return; }
            if (mustStayQuiet()) return;
            string[] lines = [.. held];
            DropHeld();
            foreach (var line in lines) speaker.Speak(line);
        };
        timer.Start();
    }
    private void DropHeld()
    {
        held.Clear();
        release?.Stop();
        release = null;
    }
    /// <summary>What isn't a reply of the model: only Jarvis reads it. He speaks English, so for a Polish text he says its gist.</summary>
    public void SayAsJarvis(string text, string gist)
    {
        if (isJarvis()) Say(JarvisVoice.CanReadMessage(text) ? text : L10n.Tr("voice.jarvis." + gist));
        else owesWord = false;
    }
    /// <summary>The user stopped the task: nothing more is said about it.</summary>
    public void Hush()
    {
        owesWord = false;
        DropHeld();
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
        var answer = panel.AgentConfirmAsync(question);
        OnAsking?.Invoke();
        bool approved = await answer;
        if (panel.HasPendingConfirmation) return approved; // A newer question took its place, and is being read.
        OnAnswered?.Invoke();
        if (isJarvis()) { DropHeld(); speaker.Stop(); } // The rest of the question is no longer needed.
        return approved;
    }
    public void AgentMetrics(TurnMetrics metrics) => panel.AgentMetrics(metrics);
    public void AgentTaskStarted(string instruction)
    {
        DropHeld();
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
