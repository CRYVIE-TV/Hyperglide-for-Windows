using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Shell;
namespace Hyperglide.Platform;

/// <summary>Who a process is. AppId is the package family name of a packaged app, otherwise the lower-case exe name.</summary>
public sealed record AppIdentity(int Pid, string AppId, string Name, string? ExePath, string? Aumid, string ExeName)
{
    private static readonly ConcurrentDictionary<(uint Pid, long Started), AppIdentity> Cache = new();

    private static readonly ConcurrentDictionary<string, string?> Versions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The program's full version: many apps only count up its last parts. An update shows after the program has started again.</summary>
    public string? Version => ExePath is null ? null : Versions.GetOrAdd(ExePath + "|" + Pid, _ =>
    {
        try { return FileVersionInfo.GetVersionInfo(ExePath) is { FileMajorPart: var a, FileMinorPart: var b, FileBuildPart: var c, FilePrivatePart: var d } && a + b + c + d > 0 ? $"{a}.{b}.{c}.{d}" : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    });

    /// <summary>Null when the process is gone. A protected or elevated process still gives its name.</summary>
    public static AppIdentity? Of(int pid)
    {
        if (pid <= 0) return null;
        using var process = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (process.IsInvalid) return ByName(pid);
        if (!GetProcessTimes(process, out long started, out _, out _, out _)) started = 0;
        var key = ((uint)pid, started);
        if (Cache.TryGetValue(key, out var known)) return known;
        if (Cache.Count > 500) Cache.Clear();
        return Cache[key] = Read(pid, process);
    }

    private static AppIdentity? ByName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return new(pid, p.ProcessName.ToLowerInvariant(), p.ProcessName, null, null, p.ProcessName.ToLowerInvariant());
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    private static AppIdentity Read(int pid, SafeFileHandle process)
    {
        Span<char> buffer = stackalloc char[1024];
        uint length = (uint)buffer.Length;
        string? path = PInvoke.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, ref length) ? new(buffer[..(int)length]) : null;
        length = (uint)buffer.Length;
        string? family = PInvoke.GetPackageFamilyName(process, ref length, buffer) == WIN32_ERROR.ERROR_SUCCESS ? new(buffer[..(int)(length - 1)]) : null;
        length = (uint)buffer.Length;
        string? aumid = PInvoke.GetApplicationUserModelId(process, ref length, buffer) == WIN32_ERROR.ERROR_SUCCESS ? new(buffer[..(int)(length - 1)]) : null;
        var exe = Path.GetFileNameWithoutExtension(path ?? "").ToLowerInvariant();
        return new(pid, family ?? exe, FriendlyName(path, aumid, exe), path, aumid, exe);
    }

    private static string FriendlyName(string? path, string? aumid, string exe)
    {
        if (exe == "explorer") return "File Explorer";
        if (aumid is not null && ShellName(@"shell:AppsFolder\" + aumid) is { Length: > 0 } packaged) return packaged;
        try
        {
            if (path is not null && FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 and <= 60 } described)
                return described.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? described[..^4] : described;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return exe.Length > 0 ? char.ToUpperInvariant(exe[0]) + exe[1..] : "?";
    }

    internal static unsafe string? ShellName(string parsingName)
    {
        try
        {
            if (PInvoke.SHCreateItemFromParsingName(parsingName, null, out IShellItem item).Failed) return null;
            item.GetDisplayName(SIGDN.SIGDN_NORMALDISPLAY, out var name);
            var text = name.ToString();
            Marshal.FreeCoTaskMem((nint)name.Value);
            return text;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return null; }
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeFileHandle process, out long creation, out long exit, out long kernel, out long user);
}
