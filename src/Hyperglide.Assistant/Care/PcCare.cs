using System.Collections;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Hyperglide.Assistant.Care;

/// <summary>The real PC, with the rights of an ordinary user.</summary>
internal sealed partial class PcCare : IPcCare
{
    /// <summary>What Windows and its COM parts throw when they won't say.</summary>
    private static bool IsRefusal(Exception e) => e is IOException or UnauthorizedAccessException or COMException or System.ComponentModel.Win32Exception or InvalidCastException or InvalidOperationException
        or System.Security.SecurityException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or DllNotFoundException or EntryPointNotFoundException or ArgumentException or NotSupportedException;
    private static T? Try<T>(Func<T?> read) { try { return read(); } catch (Exception e) when (IsRefusal(e)) { return default; } }
    private static dynamic Com(string name) => Activator.CreateInstance(Type.GetTypeFromProgID(name) ?? throw new NotSupportedException(name))!;

    // ---- Temperatures, disks, drives

    // NVIDIA's own library, which comes with the driver. Without it nothing is known.
    private static readonly Lazy<bool> Nvml = new(() => Try(() => nvmlInit_v2() == 0));
    public int? GpuTemperature() => Try<int?>(() =>
        Nvml.Value && nvmlDeviceGetHandleByIndex_v2(0, out nint device) == 0 && nvmlDeviceGetTemperature(device, 0, out uint degrees) == 0 ? (int)degrees : null);

    private volatile IReadOnlyList<(int Number, string Name)> known = [];
    public IReadOnlyList<DiskState> Disks(bool withHealth)
    {
        var health = new Dictionary<int, DiskHealth?>();
        if (withHealth || known.Count == 0)
        {
            var found = new List<(int, string)>();
            Try(() =>
            {
                var storage = Com("WbemScripting.SWbemLocator").ConnectServer(".", @"root\Microsoft\Windows\Storage");
                foreach (dynamic d in (IEnumerable)storage.ExecQuery("SELECT DeviceId, FriendlyName, HealthStatus FROM MSFT_PhysicalDisk"))
                {
                    // By name through Properties_: as d.DeviceId only the first disk of a list answers.
                    object? Of(string name) => d.Properties_.Item(name).Value;
                    if (!int.TryParse(Of("DeviceId") as string, out int number)) continue;
                    found.Add((number, (Of("FriendlyName") as string)?.Trim() is { Length: > 0 } name ? name : "Disk " + number));
                    health[number] = Convert.ToInt32(Of("HealthStatus")) switch { 0 => DiskHealth.Healthy, 1 => DiskHealth.Warning, 2 => DiskHealth.Failing, _ => null };
                }
                return true;
            });
            // Two disks of one model must not pass for one.
            if (found.Count > 0) known = [.. found.OrderBy(d => d.Item1).Select(d => found.Count(x => x.Item2 == d.Item2) > 1 ? (d.Item1, $"{d.Item2} #{d.Item1}") : d)];
        }
        return [.. known.Select(d => new DiskState(d.Number, d.Name, DiskTemperature(d.Number), withHealth ? health.GetValueOrDefault(d.Number) : null))];
    }

    /// <summary>What the Task Manager shows: asking for a property needs no right to the disk's content.</summary>
    private static unsafe int? DiskTemperature(int number)
    {
        using var disk = CreateFileW($@"\\.\PhysicalDrive{number}", 0, 3, 0, 3, 0, 0);
        if (disk.IsInvalid) return null;
        byte* buffer = stackalloc byte[560];
        uint* query = (uint*)buffer;
        foreach (uint property in new uint[] { 52, 51 }) // StorageDeviceTemperatureProperty, then that of its controller.
        {
            new Span<byte>(buffer, 560).Clear();
            query[0] = property;
            if (DeviceIoControl(disk, 0x2D1400, buffer, 12, buffer, 560, out uint length, 0) && length >= 28 && *(ushort*)(buffer + 12) > 0 && Sane(*(short*)(buffer + 26)) is { } degrees) return degrees;
        }
        // Some NVMe disks tell it only in their own health log, in kelvins.
        new Span<byte>(buffer, 560).Clear();
        (query[0], query[2], query[3], query[4], query[6], query[7]) = (50, 3, 2, 2, 40, 512); // StorageDeviceProtocolSpecificProperty: NVMe, log page 2, 512 bytes after the 40 of the header.
        return DeviceIoControl(disk, 0x2D1400, buffer, 560, buffer, 560, out uint read, 0) && read >= 51 ? Sane((buffer[49] | buffer[50] << 8) - 273) : null;
        static int? Sane(int degrees) => degrees is > 0 and < 150 ? degrees : null;
    }

    public IReadOnlyList<DriveSpace> Drives()
    {
        var all = new List<DriveSpace>();
        foreach (var d in Try(DriveInfo.GetDrives) ?? [])
            Try(() => { if (d is { DriveType: DriveType.Fixed, IsReady: true }) all.Add(new(d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize)); return true; });
        return all;
    }

    // ---- Processes

    /// <summary>All at once, also those of the system, whose times the Process class may not read.</summary>
    public unsafe ProcessSample Processes()
    {
        var all = new List<ProcessTimes>();
        for (uint size = 1 << 20; size <= 1 << 26; size *= 2)
        {
            var buffer = NativeMemory.Alloc(size);
            try
            {
                int status = NtQuerySystemInformation(5, buffer, size, out _);
                if (status == unchecked((int)0xC0000004)) continue; // Too small.
                if (status != 0) break;
                for (byte* p = (byte*)buffer; ;)
                {
                    var name = *(char**)(p + 64) is var text && text is null ? "Idle" : new string(text, 0, *(ushort*)(p + 56) / 2);
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                    all.Add(new((int)*(nint*)(p + 80), (int)*(nint*)(p + 88), name, *(long*)(p + 32), new(*(long*)(p + 40) + *(long*)(p + 48)), *(long*)(p + 8), *(int*)(p + 100)));
                    if (*(uint*)p is var next && next == 0) break;
                    p += next;
                }
                break;
            }
            finally { NativeMemory.Free(buffer); }
        }
        var memory = new MemoryStatus { Length = (uint)sizeof(MemoryStatus) };
        bool isKnown = GlobalMemoryStatusEx(ref memory);
        return new(Environment.TickCount64, all, isKnown ? (long)memory.Total : 0, isKnown ? (long)memory.Free : 0, Environment.ProcessorCount);
    }

    public ProcessTarget? FindProcess(int id)
    {
        var all = Processes().All.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
        if (!all.TryGetValue(id, out var p)) return null;
        bool isOurs = false;
        // A parent that is younger only got the number of the real one.
        for (var (at, steps) = (p, 0); steps < 32; steps++)
        {
            if (at.Id == Environment.ProcessId) { isOurs = true; break; }
            if (!all.TryGetValue(at.Parent, out var up) || up.Started > at.Started || up.Id == at.Id) break;
            at = up;
        }
        using var handle = OpenProcess(QueryLimited, false, id);
        bool isCritical = true; // Unless Windows says otherwise.
        if (!handle.IsInvalid && !IsProcessCritical(handle, out isCritical)) isCritical = true;
        return new(id, p.Name, p.Started, handle.IsInvalid ? null : PathOf(handle), p.Session, isCritical, isOurs);
    }
    private static unsafe string? PathOf(SafeProcessHandle process)
    {
        const int longest = 32768;
        var buffer = new char[longest];
        uint length = longest;
        fixed (char* text = buffer) return QueryFullProcessImageNameW(process, 0, text, ref length) ? new(text, 0, (int)length) : null;
    }

    public void End(ProcessTarget target)
    {
        // Held from here on: its number can't pass to another one between the look and the end.
        using var handle = OpenProcess(QueryLimited | 0x100001, false, target.Id); // SYNCHRONIZE | TERMINATE
        if (handle.IsInvalid) throw new ToolException(L10n.Format(Marshal.GetLastPInvokeError() == 5 ? "care.fail.rights" : "care.fail.gone", target.Name));
        if (!GetProcessTimes(handle, out long started, out _, out _, out _) || started != target.Started || !string.Equals(PathOf(handle), target.Path, StringComparison.OrdinalIgnoreCase))
            throw new ToolException(L10n.Format("care.fail.changed", target.Name));
        if (!TerminateProcess(handle, 1)) throw new ToolException(L10n.Format("care.fail.rights", target.Name));
        if (WaitForSingleObject(handle, 5000) != 0) throw new ToolException(L10n.Format("care.fail.lives", target.Name));
    }

    private const uint QueryLimited = 0x1000;
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }

    [LibraryImport("nvml")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int nvmlInit_v2();
    [LibraryImport("nvml")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [LibraryImport("nvml")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int nvmlDeviceGetTemperature(nint device, int sensor, out uint degrees);
    [LibraryImport("ntdll")] private static unsafe partial int NtQuerySystemInformation(int kind, void* buffer, uint size, out uint needed);
    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, nint overlapped);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [LibraryImport("kernel32", SetLastError = true)] private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsProcessCritical(SafeProcessHandle process, [MarshalAs(UnmanagedType.Bool)] out bool isCritical);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* name, ref uint size);
    [LibraryImport("kernel32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetProcessTimes(SafeProcessHandle process, out long created, out long ended, out long kernel, out long user);
    [LibraryImport("kernel32", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool TerminateProcess(SafeProcessHandle process, uint code);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}
