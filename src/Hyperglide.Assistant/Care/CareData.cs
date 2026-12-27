namespace Hyperglide.Assistant.Care;

/// <summary>What stays from one start to the next.</summary>
internal sealed class CareData
{
    public bool IsOn { get; set; } = true;
    public bool Checks { get; set; } = true;
    public List<DriveDay> Drives { get; set; } = [];
    /// <summary>By the key of the finding.</summary>
    public Dictionary<string, CareNote> Notes { get; set; } = [];
    public DateOnly ToldDay { get; set; }
    public int ToldCount { get; set; }
    public List<SwitchedOff> Off { get; set; } = [];
}
internal sealed class CareNote
{
    public CareProblem Kind { get; set; }
    public DateTimeOffset SeenAt { get; set; }
    public DateTimeOffset? ToldAt { get; set; }
    /// <summary>Told as an urgent one: it doesn't get worse than that.</summary>
    public bool ToldUrgent { get; set; }
    public DateTimeOffset? GoneAt { get; set; }
}
/// <summary>An autostart entry Jarvis switched off, with Windows' mark from before.</summary>
internal sealed class SwitchedOff
{
    public AutostartPlace Place { get; set; }
    public string Name { get; set; } = "";
    public byte[]? Mark { get; set; }
    public DateTimeOffset At { get; set; }
    public string Id => $"{Place}/{Name}";
}
