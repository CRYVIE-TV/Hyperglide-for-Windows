using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Hyperglide;

/// <summary>Every program Hyperglide starts goes through here. When it may operate administrator windows (UIAccess), Windows would pass
/// that on to what it starts; Hyperglide.Start.exe starts it with the user's ordinary rights instead.</summary>
public static partial class ProgramStart
{
    /// <summary>This process may read and operate administrator windows without being an administrator.</summary>
    public static bool HasUiAccess { get; } = ReadUiAccess();
    /// <summary>Tests turn it on to go the long way with ordinary rights.</summary>
    internal static bool Lowers { get; set; } = HasUiAccess;
    internal static string Helper { get; set; } = Path.Combine(AppContext.BaseDirectory, "Hyperglide.Start.exe");
    private static readonly TimeSpan ShellLimit = TimeSpan.FromSeconds(15);

    /// <summary>Like Process.Start. What the shell opened may come back as null.</summary>
    /// <exception cref="Win32Exception">It couldn't be started.</exception>
    public static Process? Start(ProcessStartInfo info)
    {
        if (!Lowers) return Process.Start(info);
        if (!info.UseShellExecute) return Process.Start(Lowered(info));
        var ask = new ProcessStartInfo(Helper) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--shell", info.WorkingDirectory, info.FileName, info.Arguments } };
        foreach (var a in info.ArgumentList) ask.ArgumentList.Add(a);
        using var helper = Process.Start(ask) ?? throw new Win32Exception(31);
        if (helper.WaitForExit(ShellLimit) && helper.ExitCode != 0) throw new Win32Exception(helper.ExitCode);
        return null;
    }

    /// <summary>The same program with ordinary rights. Its input, output, exit code and end are the helper's.</summary>
    public static ProcessStartInfo Lowered(ProcessStartInfo info)
    {
        if (!Lowers || info.FileName == Helper) return info;
        if (info.UseShellExecute) throw new InvalidOperationException();
        if (!File.Exists(info.FileName)) throw new Win32Exception(2);
        if (info.Arguments.Length > 0) throw new InvalidOperationException("Use ArgumentList.");
        var args = info.ArgumentList.ToList();
        info.ArgumentList.Clear();
        foreach (var a in (string[])["--run", info.WorkingDirectory, info.FileName, .. args]) info.ArgumentList.Add(a);
        info.FileName = Helper;
        // The helper has no console to share, and a program without one of the three would lose the others.
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        return info;
    }

    private static unsafe bool ReadUiAccess()
    {
        if (!OperatingSystem.IsWindows() || OpenProcessToken(-1, 8, out nint token) == 0) return false;
        uint on = 0;
        bool read = GetTokenInformation(token, 26, &on, 4, out _) != 0;
        CloseHandle(token);
        return read && on != 0;
    }
    [LibraryImport("advapi32")] private static partial int OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32")] private static unsafe partial int GetTokenInformation(nint token, int kind, void* info, int size, out int needed);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
}
