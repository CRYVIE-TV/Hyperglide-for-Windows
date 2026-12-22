namespace Hyperglide;

/// <summary>A user phrase. TargetId is an entry of Commands' catalog, or "agent" with an Instruction.</summary>
public sealed record CommandAlias
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Phrase { get; init; } = "";
    public string TargetId { get; init; } = "effort";
    public string Instruction { get; init; } = "";
    public bool? ReplacesBuiltin { get; init; }
    public const string Agent = "agent";
}

/// <summary>What Settings turns off and on. Names are saved in settings.json (camelCase): never rename them.
/// Start…Status control OBS Studio on Windows (upstream: Screen Studio).</summary>
public enum CommandFamily
{
    Model, Effort, SaveScreen, Note, Quote, Paste, Recall, ShelfT3, Show, OpenT3, DraftT3,
    Start, Marker, Pause, Resume, Finish, Status,
    OpenSettings, NewConversation, StartConversation, EndConversation, HideBar, ClearDrawings, Help,
}
public static class CommandFamilies
{
    /// <summary>What stops something always works.</summary>
    public static bool CanBeDisabled(this CommandFamily f) => f is not (CommandFamily.Pause or CommandFamily.Finish or CommandFamily.EndConversation);
}
