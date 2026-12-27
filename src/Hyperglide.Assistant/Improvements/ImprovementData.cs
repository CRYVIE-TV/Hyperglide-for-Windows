using System.Text.Json.Serialization;
namespace Hyperglide.Assistant.Improvements;

public enum ImprovementKind { Setting, Procedure, Habit, Idea }
public enum ImprovementState { Open, Active, Declined, Unanswered, TakenBack }
/// <summary>What the numbers say after a change.</summary>
public enum ImprovementEffect
{
    /// <summary>Not a change, or none yet.</summary>
    None,
    Measuring, Better, Same, Worse,
    /// <summary>There was not enough to go by in all that time.</summary>
    TooFew,
    /// <summary>No number could show it: the user has to judge.</summary>
    NoNumber,
    /// <summary>The user has changed the same thing themselves since.</summary>
    Overtaken,
}

/// <summary>One proposal and what became of it. All its texts are the program's own.</summary>
internal sealed class Improvement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ImprovementKind Kind { get; set; }
    /// <summary>What it is about, so that the same isn't proposed again too soon.</summary>
    public string Key { get; set; } = "";
    public ImprovementState State { get; set; }
    public ImprovementEffect Effect { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    /// <summary>Nobody had asked for it.</summary>
    public bool WasUnasked { get; set; }
    /// <summary>Before → after, in the user's language.</summary>
    public string What { get; set; } = "";
    public string Evidence { get; set; } = "";
    /// <summary>A habit or an idea, letter for letter as it is kept.</summary>
    public string Text { get; set; } = "";

    public ImprovementSetting? Setting { get; set; }
    public int From { get; set; }
    public int To { get; set; }

    public string Procedure { get; set; } = "";
    /// <summary>The steps he put in: taking it back takes out just these.</summary>
    public List<string> Added { get; set; } = [];
    /// <summary>The version it is about; after the yes, the one it made.</summary>
    public DateTimeOffset ProcedureAt { get; set; }
    public int WorkedThen { get; set; }
    public int FailedThen { get; set; }

    public int BadBefore { get; set; }
    public int AllBefore { get; set; }
    public int BadAfter { get; set; }
    public int AllAfter { get; set; }
    /// <summary>What a run of the test tasks after the change showed, in the user's language.</summary>
    public string Trials { get; set; } = "";

    [JsonIgnore] public bool IsMeasured => State == ImprovementState.Active && Effect == ImprovementEffect.Measuring;
}

/// <summary>What one day was like, in numbers. Only days on which he ran.</summary>
internal sealed class ImprovementDay
{
    public DateOnly Day { get; set; }
    public bool HitLimit { get; set; }
    public bool NotesFull { get; set; }
    /// <summary>How long after its hour the morning report could be told. Null: there was none.</summary>
    public int? ReportLate { get; set; }
    public Dictionary<string, ToolDay> Tools { get; set; } = [];
}
internal sealed class ToolDay { public int Worked { get; set; } public int Failed { get; set; } }

/// <summary>What stays from one start to the next.</summary>
internal sealed class ImprovementsData
{
    /// <summary>He may bring one up by himself.</summary>
    public bool Unasked { get; set; } = true;
    /// <summary>Not before then.</summary>
    public DateTimeOffset? NextAt { get; set; }
    /// <summary>The latest last.</summary>
    public List<Improvement> Items { get; set; } = [];
    public List<string> Ideas { get; set; } = [];
    public List<ImprovementDay> Days { get; set; } = [];
    /// <summary>All that the AI was given the last time.</summary>
    public string ForAi { get; set; } = "";
}
