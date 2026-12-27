namespace Hyperglide.Assistant.Tools;

/// <summary>What the user switched on, their connections, and the way back from the last changes of files.</summary>
internal sealed class ToolsData
{
    public bool ReadsFiles { get; set; } = true;
    public bool ChangesFiles { get; set; }
    public bool UsesCalendar { get; set; }
    /// <summary>For the next sign-in: also adding, changing and removing.</summary>
    public bool WritesCalendar { get; set; }
    public bool UsesPhone { get; set; }
    public bool UsesConnections { get; set; }
    public List<Connection> Connections { get; set; } = [];
    /// <summary>The latest last.</summary>
    public List<FileOperation> Operations { get; set; } = [];
}

internal enum FileWork { Move, Rename, Copy, NewFolder }

/// <summary>Kept before anything is moved, so that a crash in the middle loses no way back.</summary>
internal sealed class FileOperation
{
    public Guid Key { get; set; } = Guid.NewGuid();
    public FileWork Work { get; set; }
    public DateTimeOffset At { get; set; }
    public List<FileStep> Steps { get; set; } = [];
    /// <summary>Folders made for it, the outer ones first.</summary>
    public List<string> Folders { get; set; } = [];
}
internal sealed class FileStep
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>Of the file at To. Of a copy: empty until it is made.</summary>
    public string Id { get; set; } = "";
    public long Size { get; set; }
    public DateTime Modified { get; set; }
}

/// <summary>A service the user described on the card. The model learns its name only: the address of a webhook is a secret too.</summary>
internal sealed record Connection
{
    public Guid Key { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public bool IsPost { get; init; }
    public string HeaderName { get; init; } = "";
    public string Secret { get; init; } = "";
    /// <summary>JSON; {text} stands inside a string.</summary>
    public string Body { get; init; } = "";
    /// <summary>The user says that calling it changes nothing.</summary>
    public bool IsReading { get; init; }
}
