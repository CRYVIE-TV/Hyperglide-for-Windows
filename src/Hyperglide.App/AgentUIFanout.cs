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

    /// <summary>What was asked and what was answered, for the memory.</summary>
    public Action<string>? OnAsked { get; set; }
    public Action<string>? OnReplied { get; set; }

    /// <summary>The question put to the user, before OnAsking; and an error.</summary>
    public Action<string>? OnQuestion { get; set; }
    public Action<string>? OnFailed { get; set; }
    /// <summary>With how long the question had waited.</summary>
    public Action<TimeSpan>? OnDeclined { get; set; }
    /// <summary>The user reads along on the phone and isn't here: nothing is said aloud to an empty room.</summary>
    public Func<bool> IsReadOnPhone { get; set; } = () => false;

    /// <summary>The user is in a call and sees nothing: everything is said, and the call reads the questions itself.</summary>
    public Func<bool> IsOnCall { get; set; } = () => false;

    /// <summary>The task isn't done, or nobody can tell: shown once the bar no longer shows it as under way.</summary>
    private string? owedOutcome;

    public Action? OnTaskStarted { get; set; }
    public Action<string>? OnNeedsAISetup { get; set; }
    /// <summary>What the agent drew or said belongs to a conversation that ended with its connection.</summary>
    public Action? OnConnectionChanged { get; set; }

    public void AgentPhaseChanged(AgentPhase phase)
    {
        panel.AgentPhaseChanged(phase);
        if (!phase.IsBusy && owedOutcome is { } shown)
        {
            owedOutcome = null;
            panel.ShowLocalMessage(shown, true);
        }
        // Later: what ended the task may still say so itself.
        if (phase.Kind == AgentPhaseKind.Idle && owesWord) ui.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (owesWord && (isJarvis() || IsOnCall())) Say(L10n.Tr("voice.jarvis.done." + (phrase++ % 3 + 1)));
        });
    }

    /// <summary>Aloud, unless the microphone or a recording would hear it.</summary>
    public void Say(string text)
    {
        owesWord = false;
        if (IsReadOnPhone()) return;
        if (!mustStayQuiet() && held.Count == 0) { speaker.Speak(text); return; }
        if (!isJarvis() && !IsOnCall()) return;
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
        if (isJarvis() || IsOnCall()) Say(JarvisVoice.CanReadMessage(text) ? text : L10n.Tr("voice.jarvis." + gist));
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
        OnReplied?.Invoke(text);
        Say(text);
    }
    public void AgentError(string text)
    {
        panel.AgentError(text);
        OnFailed?.Invoke(text);
        SayAsJarvis(text, "failed");
    }
    public void AgentOutcome(TaskOutcome outcome)
    {
        owedOutcome = Assistant.Checks.CheckWords.Shown(outcome);
        OnReplied?.Invoke(owedOutcome);
        Say(Assistant.Checks.CheckWords.Aloud(outcome, JarvisVoice.CanReadMessage));
    }
    /// <summary>A whole email in a question is to be read on the screen.</summary>
    private const int LongestReadOut = 300;
    public async Task<bool> AgentConfirmAsync(string question)
    {
        bool owed = owesWord;
        if (!IsOnCall()) SayAsJarvis(question.Length > LongestReadOut ? "" : question, "confirm");
        owesWord = owed;
        var answer = panel.AgentConfirmAsync(question);
        OnQuestion?.Invoke(question);
        OnAsking?.Invoke();
        var asked = System.Diagnostics.Stopwatch.StartNew();
        bool approved = await answer;
        if (!approved) OnDeclined?.Invoke(asked.Elapsed);
        if (panel.HasPendingConfirmation) return approved; // A newer question took its place, and is being read.
        if (isJarvis() || IsOnCall()) { DropHeld(); speaker.Stop(); } // The rest of the question is no longer needed.
        OnAnswered?.Invoke();
        return approved;
    }
    public void AgentMetrics(TurnMetrics metrics) => panel.AgentMetrics(metrics);
    public void AgentTaskStarted(string instruction)
    {
        DropHeld();
        speaker.Stop();
        owesWord = true;
        owedOutcome = null;
        OnAsked?.Invoke(instruction);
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
