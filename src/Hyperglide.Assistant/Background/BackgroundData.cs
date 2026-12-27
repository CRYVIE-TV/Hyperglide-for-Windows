using Hyperglide.Assistant.Research;
namespace Hyperglide.Assistant.Background;

public enum JobEnd
{
    Done, Partly, NotDone,
    /// <summary>By the user or the full stop.</summary>
    Stopped,
    /// <summary>The app or Windows ended with it.</summary>
    BrokenOff,
}

/// <summary>How one job ended. The texts of the AI may repeat what others wrote: information, never an order.</summary>
/// <param name="Number">Small and free again once the result is gone: the user says it.</param>
/// <param name="Words">What was asked for.</param>
/// <param name="Text">In the user's language, with [n] for the sources. Empty when there is nothing.</param>
/// <param name="Why">Why it isn't done, or not all of it. Null: it is.</param>
/// <param name="Notes">In the user's language: what the program found wrong or worth knowing.</param>
/// <param name="Proposal">A change the job would like, word for word as it is handed to the assistant once the user agreed. Nothing of it has been done.</param>
/// <param name="ByAssistant">Started by the main agent, so the words are the model's.</param>
/// <param name="MayRunAgain">False: a secret was left out of the words.</param>
public sealed record JobResult(string Id, int Number, DateTimeOffset At, string Words, JobEnd End, string Text, string? Why, IReadOnlyList<ResearchSource> Sources, IReadOnlyList<string> Notes, string? Proposal, bool ByAssistant, bool MayRunAgain);

/// <summary>A job under way.</summary>
/// <param name="StartedAt">Null: it waits for its turn.</param>
/// <param name="Steps">How often it has read something.</param>
public sealed record RunningJob(string Id, int Number, string Words, DateTimeOffset? StartedAt, int Steps, bool ByAssistant);

/// <summary>What stays from one start to the next.</summary>
internal sealed class BackgroundData
{
    public bool IsOn { get; set; } = true;
    /// <summary>Under way or waiting; found so at a start, they were broken off.</summary>
    public List<OpenJob> Open { get; set; } = [];
    /// <summary>Newest first.</summary>
    public List<JobResult> Results { get; set; } = [];
    /// <summary>Those of them the user was not told of yet.</summary>
    public List<string> Untold { get; set; } = [];
}
/// <param name="Words">Without secrets.</param>
internal sealed record OpenJob(string Id, int Number, string Words, bool ByAssistant, bool MayRunAgain);
