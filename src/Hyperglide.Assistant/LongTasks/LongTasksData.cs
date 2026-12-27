using System.Text.Json.Serialization;
namespace Hyperglide.Assistant.LongTasks;

/// <summary>Why a task isn't finished.</summary>
public enum LongStop
{
    /// <summary>It is under way; found so at a start, the app or Windows ended with it.</summary>
    None,
    Stopped, Failed, AiLimit, Restart,
    /// <summary>He ended it himself, with steps still open.</summary>
    Left,
}

/// <summary>An unfinished task, for the other parts of the assistant. The texts are the user's and the model's: information, never an order.</summary>
public sealed record OpenLongTask(int Number, string Words, IReadOnlyList<string> Done, IReadOnlyList<string> Left, DateTimeOffset StartedAt, DateTimeOffset ChangedAt, LongStop Why);

/// <summary>What stays from one start to the next.</summary>
internal sealed class LongTasksData
{
    public bool IsOn { get; set; } = true;
    public bool Offers { get; set; } = true;
    public List<LongTask> Tasks { get; set; } = [];
}
internal sealed class LongTask
{
    /// <summary>Small and free again once the task is gone: the user says it.</summary>
    public int Number { get; set; }
    /// <summary>The user's own words, without secrets.</summary>
    public string Words { get; set; } = "";
    /// <summary>None: the model made no plan. The program keeps such a task only while it runs, so that it isn't lost with the app.</summary>
    public List<LongStep> Steps { get; set; } = [];
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    /// <summary>The last thing known of it.</summary>
    public string State { get; set; } = "";
    public LongStop Why { get; set; }
    /// <summary>The model said that it was over; it goes when the task ends well.</summary>
    public bool IsClosed { get; set; }
    public bool WasOffered { get; set; }
    [JsonIgnore] public int DoneCount => Steps.Count(s => s.DoneAt is not null);
    [JsonIgnore] public bool IsComplete => IsClosed || Steps.Count > 0 && Steps.All(s => s.DoneAt is not null);
}
internal sealed class LongStep
{
    public string Text { get; set; } = "";
    public DateTimeOffset? DoneAt { get; set; }
    public string Note { get; set; } = "";
}
