using Hyperglide.Assistant.Care;
namespace Hyperglide.Assistant.Tests;

/// <summary>A PC made of lists. What was changed on it is kept in Done.</summary>
internal sealed class CareFakePc : IPcCare
{
    public const long GB = 1L << 30;
    public const string Me = @"C:\Users\me";
    public int? Gpu = 50;
    public List<DiskState> AllDisks = [new(0, "Disk A", 40, DiskHealth.Healthy)];
    public List<DriveSpace> AllDrives = [new("C:", 500 * GB, 1000 * GB)];
    public long Clock = 1000, MemoryFree = 20 * GB;
    public readonly List<ProcessTimes> Running = [new(100, 4, "game", 5000, default, GB, 1), new(200, 4, "notes", 6000, default, 2 * GB, 1)];
    public readonly Dictionary<int, ProcessTarget> Targets = new() { [100] = new(100, "game", 5000, @"D:\Games\game.exe", 1, false, false) };
    public List<AutostartEntry> Entries = [Entry("Chat"), Entry("Machine", AutostartPlace.MachineKey, canSwitch: false)];
    public WindowsUpdates? Windows = new(["Update 1"], false);
    public List<ProgramUpdate>? Programs = [new("Editor", "Maker.Editor", "1.0", "2.0")];
    public readonly Dictionary<string, FileTarget> Files = new(StringComparer.OrdinalIgnoreCase);
    public long? Room = 100 * GB;
    public readonly List<string> Done = [], ProgramFolders = [], Looked = [];
    public readonly List<IReadOnlyList<string>> Searched = [];
    public Action? OnRead;
    public Func<string, Exception?> Fail = _ => null;

    public static AutostartEntry Entry(string name, AutostartPlace place = AutostartPlace.UserKey, bool canSwitch = true, byte[]? mark = null) =>
        new(place, name, $@"C:\Apps\{name}.exe", "print of " + name, mark, PcCare.IsOn(mark), canSwitch);
    public FileTarget File(string path, long size = GB, FileAttributes attributes = FileAttributes.Archive, bool isLink = false, string? real = null) =>
        Files[path] = new(real ?? path, "id " + (real ?? path), size, new(2025, 1, 1), attributes, isLink);
    /// <summary>A minute goes by in which each named program takes that share of the processor.</summary>
    public void Minute(params (string Name, double Percent)[] loads)
    {
        Clock += 60_000;
        for (int i = 0; i < Running.Count; i++)
            foreach (var l in loads) if (Running[i].Name == l.Name) Running[i] = Running[i] with { Cpu = Running[i].Cpu + TimeSpan.FromMilliseconds(60_000 * 10 * l.Percent / 100) };
    }

    private T Seen<T>(string what, T value) { lock (Looked) Looked.Add(what); OnRead?.Invoke(); return value; }
    private void Do(string what) { if (Fail(what) is { } e) throw e; Done.Add(what); }
    public int? GpuTemperature() => Seen("gpu", Gpu);
    public IReadOnlyList<DiskState> Disks(bool withHealth) => Seen("disks", (List<DiskState>)[.. AllDisks.Select(d => withHealth ? d : d with { Health = null })]);
    public IReadOnlyList<DriveSpace> Drives() => Seen("drives", AllDrives);
    public ProcessSample Processes() => Seen("processes", new ProcessSample(Clock++, [.. Running], 32 * GB, MemoryFree, 10));
    public ProcessTarget? FindProcess(int id) => Seen("process", Targets.GetValueOrDefault(id));
    public IReadOnlyList<AutostartEntry> Autostart() => Seen("autostart", (List<AutostartEntry>)[.. Entries]);
    public Task<WindowsUpdates?> WindowsUpdatesAsync(bool online, CancellationToken cancel) => Task.FromResult(Seen(online ? "windows online" : "windows", Windows));
    public Task<IReadOnlyList<ProgramUpdate>?> ProgramUpdatesAsync(CancellationToken cancel) => Task.FromResult(Seen("programs", (IReadOnlyList<ProgramUpdate>?)Programs));
    public BigFiles FindBigFiles(IReadOnlyList<string> folders, DateTime oldBefore, CancellationToken cancel) { Searched.Add(folders); return new([new(Me + @"\Videos\film.mkv", 9 * GB, new(2026, 1, 2))], [], 10, true); }
    public CarePlaces Places { get; } = new(Me, [@"C:\Windows", @"C:\Program Files", @"C:\ProgramData", @"E:\OurData"], [Me + @"\Desktop", Me + @"\Downloads", Me + @"\Videos", @"D:\Mine"]);
    public FileTarget? LookAt(string path) => Files.GetValueOrDefault(path);
    public long? BinRoom(string path) => Room;
    public bool HasPrograms(string folder) => ProgramFolders.Contains(folder, StringComparer.OrdinalIgnoreCase);

    public void End(ProcessTarget target) => Do("end " + target.Id);
    public void SetMark(AutostartEntry entry, byte[]? mark)
    {
        Do($"mark {entry.Name} {(mark is null ? "none" : mark[0])}");
        Entries = [.. Entries.Select(e => e.Id == entry.Id ? e with { Mark = mark, IsOn = PcCare.IsOn(mark) } : e)];
    }
    public Task UpgradeAsync(ProgramUpdate update, CancellationToken cancel) { Do($"upgrade {update.Id} {update.Available}"); return Task.CompletedTask; }
    public void Recycle(FileTarget file) => Do("recycle " + file.Path);
}
