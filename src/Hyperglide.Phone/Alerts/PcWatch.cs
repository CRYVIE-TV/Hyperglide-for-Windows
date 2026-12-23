using System.Runtime.InteropServices;
namespace Hyperglide.Phone;

/// <summary>Little space on a disk, or a graphics card that stays too hot. Looked at once a minute, off the UI thread.</summary>
public sealed partial class PcWatch(Func<IReadOnlyList<(string Name, long Free, long Size)>>? disks = null, Func<int?>? temperature = null)
{
    public const int TooHot = 87, HotMinutes = 3;
    private readonly Dictionary<string, int> levels = [];
    private int hot;

    /// <summary>What is new since the last look.</summary>
    public IReadOnlyList<Alert> Look()
    {
        var found = new List<Alert>();
        foreach (var (name, free, size) in (disks ?? Disks)())
        {
            if (size <= 0) continue;
            double left = 100.0 * free / size;
            int before = levels.GetValueOrDefault(name), level = left < 2 ? 2 : left < 10 ? 1 : 0;
            // Told again only after there was clearly room in between.
            if (level < before && left < (before == 2 ? 3 : 12)) level = before;
            levels[name] = level;
            if (level <= before) continue;
            var text = L10n.Format("phone.alert.disk.body", name, Math.Round(free / 1e9));
            found.Add(new("disk " + name + level, level == 2 ? AlertWay.Call : AlertWay.Notify, "A disk in your computer is almost full.", L10n.Tr("phone.alert.disk.title"), text, text));
        }
        hot = (temperature ?? Gpu)() >= TooHot ? hot + 1 : 0;
        if (hot == HotMinutes)
            found.Add(new("heat", AlertWay.Call, "The graphics card in your computer is overheating.", L10n.Tr("phone.alert.heat.title"), L10n.Tr("phone.alert.heat.body"), L10n.Tr("phone.alert.heat.body")));
        return found;
    }

    private static IReadOnlyList<(string, long, long)> Disks()
    {
        var all = new List<(string, long, long)>();
        foreach (var d in DriveInfo.GetDrives())
            try { if (d is { DriveType: DriveType.Fixed, IsReady: true }) all.Add((d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return all;
    }

    // NVIDIA's own library, which comes with the driver. Without it nothing is known.
    private static bool? started;
    private static int? Gpu()
    {
        try
        {
            started ??= nvmlInit_v2() == 0;
            return started == true && nvmlDeviceGetHandleByIndex_v2(0, out nint device) == 0 && nvmlDeviceGetTemperature(device, 0, out uint degrees) == 0 ? (int)degrees : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { started = false; return null; }
    }
    [LibraryImport("nvml")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int nvmlInit_v2();
    [LibraryImport("nvml")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [LibraryImport("nvml")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int nvmlDeviceGetTemperature(nint device, int sensor, out uint degrees);
}
