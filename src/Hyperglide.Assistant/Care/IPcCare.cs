namespace Hyperglide.Assistant.Care;

/// <summary>Everything this part asks of Windows, and the few things it changes. Called off the UI thread. A reading that fails gives null or less, never an exception.</summary>
internal interface IPcCare
{
    int? GpuTemperature();
    IReadOnlyList<DiskState> Disks(bool withHealth);
    IReadOnlyList<DriveSpace> Drives();
    ProcessSample Processes();
    /// <summary>What is running and its rights; null: gone.</summary>
    ProcessTarget? FindProcess(int id);
    IReadOnlyList<AutostartEntry> Autostart();
    Task<WindowsUpdates?> WindowsUpdatesAsync(bool online, CancellationToken cancel);
    Task<IReadOnlyList<ProgramUpdate>?> ProgramUpdatesAsync(CancellationToken cancel);
    BigFiles FindBigFiles(IReadOnlyList<string> folders, DateTime oldBefore, CancellationToken cancel);
    CarePlaces Places { get; }
    /// <summary>The file or folder itself, with every link on the way followed. Null: there is none.</summary>
    FileTarget? LookAt(string path);
    /// <summary>What the Recycle Bin of that drive still takes without throwing anything away. Null: there is no bin, or it is not known.</summary>
    long? BinRoom(string path);

    /// <summary>Whether programs lie right in this folder.</summary>
    bool HasPrograms(string folder);

    // Changes, only after a yes. They throw ToolException when they fail; what is ended or thrown away is checked once more while it is held.
    void End(ProcessTarget target);
    /// <param name="mark">Windows' own mark that says on or off, as the Task Manager writes it. Null: none.</param>
    void SetMark(AutostartEntry entry, byte[]? mark);
    Task UpgradeAsync(ProgramUpdate update, CancellationToken cancel);
    void Recycle(FileTarget file);
}

internal sealed record ProcessTimes(int Id, int Parent, string Name, long Started, TimeSpan Cpu, long Memory, int Session);
/// <param name="At">Milliseconds since Windows started.</param>
internal sealed record ProcessSample(long At, IReadOnlyList<ProcessTimes> All, long MemorySize, long MemoryFree, int Cores);
/// <param name="Path">Null: Windows doesn't tell us, so it isn't ours to end.</param>
internal sealed record ProcessTarget(int Id, string Name, long Started, string? Path, int Session, bool IsCritical, bool IsOurs);

internal enum AutostartPlace { UserKey, MachineKey, MachineKey32, UserFolder, MachineFolder, Task }
/// <param name="Program">Only the program's file: the rest of the command may hold anything.</param>
/// <param name="Fingerprint">Of the whole command, so that a changed one is noticed.</param>
internal sealed record AutostartEntry(AutostartPlace Place, string Name, string Program, string Fingerprint, byte[]? Mark, bool IsOn, bool CanSwitch)
{
    public string Id => $"{Place}/{Name}";
}

internal sealed record FoundFile(string Path, long Size, DateTime Modified);
internal sealed record BigFiles(IReadOnlyList<FoundFile> Biggest, IReadOnlyList<FoundFile> Old, int Seen, bool IsPartial);
/// <param name="Path">The real one.</param>
/// <param name="Id">Volume and file number: another file under the same name has another.</param>
internal sealed record FileTarget(string Path, string Id, long Size, DateTime Modified, FileAttributes Attributes, bool IsLink);
/// <param name="Forbidden">Windows, programs, their data.</param>
/// <param name="Own">The user's folders, wherever they were moved to.</param>
internal sealed record CarePlaces(string Profile, IReadOnlyList<string> Forbidden, IReadOnlyList<string> Own);
