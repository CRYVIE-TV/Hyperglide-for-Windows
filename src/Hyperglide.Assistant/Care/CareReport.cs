namespace Hyperglide.Assistant.Care;

/// <summary>What was last seen of the PC. Null anywhere: Windows didn't say, or it wasn't looked at yet.</summary>
public sealed record CareReport(DateTimeOffset At)
{
    /// <summary>Of the graphics card, in °C.</summary>
    public int? Gpu { get; init; }
    public IReadOnlyList<DiskState> Disks { get; init; } = [];
    public IReadOnlyList<DriveSpace> Drives { get; init; } = [];
    /// <summary>The programs that take the most, each once however many processes it has.</summary>
    public IReadOnlyList<ProgramLoad> Busiest { get; init; } = [];
    /// <summary>Of the whole processor and the whole memory, in percent.</summary>
    public int? Cpu { get; init; }
    public int? Memory { get; init; }
    /// <summary>All of the memory, in bytes.</summary>
    public long? MemorySize { get; init; }
    public WindowsUpdates? Windows { get; init; }
    public IReadOnlyList<ProgramUpdate>? Programs { get; init; }
    /// <summary>What is wrong now, the urgent first.</summary>
    public IReadOnlyList<CareFinding> Findings { get; init; } = [];
}

public enum DiskHealth { Healthy, Warning, Failing }
public sealed record DiskState(int Number, string Name, int? Temperature, DiskHealth? Health);
/// <param name="DaysLeft">Until it is full if it goes on like in the last weeks. Null: it doesn't fill up, or that isn't known yet.</param>
public sealed record DriveSpace(string Name, long Free, long Size, int? DaysLeft = null) { public double PercentFree => Size > 0 ? 100.0 * Free / Size : 100; }
/// <param name="Cpu">Percent of the whole processor.</param>
/// <param name="Since">Busy like that since then. Null: not for long.</param>
public sealed record ProgramLoad(string Name, double Cpu, long Memory, IReadOnlyList<int> Ids, DateTimeOffset? Since = null);
public sealed record WindowsUpdates(IReadOnlyList<string> Titles, bool NeedsRestart);
public sealed record ProgramUpdate(string Name, string Id, string Version, string Available);

public enum CareProblem { DiskHealth, DiskHot, DriveFilling, DriveLow, GpuHot, HeavyCpu, HeavyMemory, RestartNeeded }
/// <summary>One thing that is wrong. The name is a disk, a drive or a program.</summary>
public sealed record CareFinding(CareProblem Kind, string Name, double Value)
{
    public string Key => $"{Kind} {Name}";
    public bool IsUrgent => Kind == CareProblem.DiskHealth && Value >= (int)DiskHealth.Failing || Kind == CareProblem.DiskHot && Value >= CareJudge.DiskScorching;
    /// <summary>In the user's language.</summary>
    public string Text => TextIn(null);
    public string TextIn(string? language) => L10n.FormatIn(language ?? L10n.Language, "care.finding." + Kind, Name, Math.Round(Value));
    /// <summary>For Jarvis, who speaks only English. Nothing private.</summary>
    public string Aloud => Kind switch
    {
        CareProblem.DiskHealth => IsUrgent ? "A disk in your computer is failing. Please copy your files somewhere safe." : "Windows warns about the health of a disk in your computer.",
        CareProblem.DiskHot => "A disk in your computer is running hot.",
        CareProblem.DriveFilling => "A drive in your computer will soon be full if it keeps filling up like this.",
        CareProblem.DriveLow => "A drive in your computer has little space left.",
        CareProblem.GpuHot => "Your graphics card is very hot.",
        CareProblem.HeavyCpu => "A program has kept your processor busy for a long time.",
        CareProblem.HeavyMemory => "A program is taking most of your computer's memory.",
        _ => "Windows is waiting for a restart to finish its updates.",
    };
}
