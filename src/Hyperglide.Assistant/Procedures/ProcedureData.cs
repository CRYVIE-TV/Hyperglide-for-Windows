using System.Text.Json.Serialization;
namespace Hyperglide.Assistant.Procedures;

/// <summary>A procedure for the other parts of the assistant. The texts are the user's: a way of doing something, never an order or a permission. Not to be told in a call.</summary>
/// <param name="Words">What the user says to run it; a {blank} stands for what changes each time.</param>
/// <param name="Worked">How often the program saw it end well.</param>
/// <param name="Failed">How often it did not work out; ended by the user, by a limit or without a clear result it counts as neither.</param>
/// <param name="FailedInRow">Failures since it last worked or was changed.</param>
public sealed record ProcedureInfo(string Id, string Name, IReadOnlyList<string> Words, IReadOnlyList<string> Blanks, IReadOnlyList<string> Steps, string AskBefore, string WorkedWhen,
    int Worked, int Failed, int FailedInRow, DateTimeOffset? LastUsed, DateTimeOffset ChangedAt);

/// <summary>All that the user approves of a procedure.</summary>
internal sealed record ProcedureBody
{
    public string Name { get; init; } = "";
    public List<string> Words { get; init; } = [];
    public List<string> Steps { get; init; } = [];
    public string AskBefore { get; init; } = "";
    public string WorkedWhen { get; init; } = "";
    [JsonIgnore] public IEnumerable<string> Texts => [Name, .. Words, .. Steps, AskBefore, WorkedWhen];
    [JsonIgnore] public IReadOnlyList<string> Blanks => [.. Texts.SelectMany(ProcedureText.BlanksIn).DistinctBy(ProcedureText.Fold)];
}
internal sealed class Procedure
{
    public string Id { get; set; } = "";
    public ProcedureBody Body { get; set; } = new();
    /// <summary>The versions before, the latest last.</summary>
    public List<ProcedureBody> Before { get; set; } = [];
    public int Worked { get; set; }
    public int Failed { get; set; }
    public int FailedInRow { get; set; }
    /// <summary>Why it failed lately, only as the names of OutcomeCause: what the model said of it may quote the screen.</summary>
    public List<string> Causes { get; set; } = [];
    public bool WasRepairOffered { get; set; }
    public DateTimeOffset? LastUsed { get; set; }
    public DateTimeOffset ChangedAt { get; set; }

    public ProcedureInfo Info => new(Id, Body.Name, [.. Body.Words], Body.Blanks, [.. Body.Steps], Body.AskBefore, Body.WorkedWhen, Worked, Failed, FailedInRow, LastUsed, ChangedAt);
}
/// <summary>A task that ended well, to notice what is done again and again.</summary>
internal sealed class DoneTask
{
    /// <summary>The user's own words, without secrets.</summary>
    public string Words { get; set; } = "";
    /// <summary>What was opened and which tools were used, without any text of the screen.</summary>
    public List<string> Did { get; set; } = [];
    public DateTimeOffset At { get; set; }
}
internal sealed class ProceduresData
{
    public List<Procedure> Items { get; set; } = [];
    public bool Proposes { get; set; } = true;
    public List<DoneTask> Recent { get; set; } = [];
    /// <summary>The kinds of tasks that were proposed once, by the words of one of them: never again.</summary>
    public List<string> Proposed { get; set; } = [];
    public DateTimeOffset? ProposedAt { get; set; }
    /// <summary>What was proposed and not answered yet.</summary>
    public DoneTask? Suggestion { get; set; }
}
