using System.Text.Json.Serialization;
namespace Hyperglide.Assistant.Goals;

public enum GoalState { Active, Paused, Reached, Dropped }

/// <summary>For the other parts of the assistant: numbers only, never what a goal is about.</summary>
/// <param name="Proposed">Next steps he proposed since then. What became of them: started, a reminder instead, "not now", or no answer at all.</param>
public sealed record GoalCounts(int Active, int Paused, int Reached, int Dropped, int Proposed, int Started, int Reminded, int Declined, int Unanswered);

internal enum GoalAnswer { Proposed, Started, Reminded, Declined, Unanswered }
internal sealed record GoalAnswered(DateTimeOffset At, GoalAnswer Answer);

/// <summary>What stays from one start to the next.</summary>
internal sealed class GoalsData
{
    public bool IsOn { get; set; } = true;
    /// <summary>The look once a week.</summary>
    public bool Looks { get; set; } = true;
    public DayOfWeek Day { get; set; } = DayOfWeek.Sunday;
    public TimeOnly At { get; set; } = new(17, 0);
    /// <summary>A day that is changed counts from then on, not backwards.</summary>
    public DateTimeOffset SetAt { get; set; }
    /// <summary>The day the last look was meant for, and the one it came on.</summary>
    public DateOnly? LookedFor { get; set; }
    public DateOnly? LookedOn { get; set; }
    public List<Goal> Goals { get; set; } = [];
    public GoalProposal? Open { get; set; }
    public List<GoalReminder> Reminders { get; set; } = [];
    public List<GoalAnswered> Answers { get; set; } = [];
}

internal sealed class Goal
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Why, or what counts as reached.</summary>
    public string Why { get; set; } = "";
    public DateOnly? Date { get; set; }
    public GoalState State { get; set; }
    public DateTimeOffset MadeAt { get; set; }
    /// <summary>When the user last did or added something.</summary>
    public DateTimeOffset MovedAt { get; set; }
    public List<GoalNote> Notes { get; set; } = [];
    public List<GoalStep> Steps { get; set; } = [];

    // What he keeps so as not to be a nuisance; no change of the user's takes it back.
    /// <summary>Weekly proposals in a row that were declined or left without an answer.</summary>
    public int Ignored { get; set; }
    public bool WasAskedToPause { get; set; }
    /// <summary>"Not now": until then nothing is proposed unasked.</summary>
    public DateOnly? NotBefore { get; set; }
    public string Declined { get; set; } = "";

    [JsonIgnore] public IEnumerable<GoalStep> OpenSteps => Steps.Where(s => s.DoneAt is null).OrderBy(s => s.Due ?? DateOnly.MaxValue);

    public Goal Copy() => new() { Name = Name, Why = Why, Date = Date, State = State, MovedAt = MovedAt, Notes = [.. Notes], Steps = [.. Steps] };
    public void Restore(Goal b) => (Name, Why, Date, State, MovedAt, Notes, Steps) = (b.Name, b.Why, b.Date, b.State, b.MovedAt, b.Notes, b.Steps);
}
/// <summary>Something the user did.</summary>
internal sealed record GoalNote(DateTimeOffset At, string Text);
/// <summary>Something the user means to do.</summary>
internal sealed record GoalStep(string Text, DateOnly? Due, DateTimeOffset At, DateTimeOffset? DoneAt = null);

/// <summary>His one question. It stays on the card until it is answered or the next look comes.</summary>
internal sealed class GoalProposal
{
    public string Goal { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>He could do it on this PC; else only the user can.</summary>
    public bool CanDo { get; set; }
    /// <summary>Not a step: whether to pause the goal.</summary>
    public bool IsPause { get; set; }
    /// <summary>The day of the look it belongs to. Null: the user asked for it.</summary>
    public DateOnly? Look { get; set; }
    public DateTimeOffset At { get; set; }
}
internal sealed class GoalReminder
{
    public string Goal { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset At { get; set; }
}
