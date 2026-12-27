using System.ComponentModel;
using Microsoft.Win32;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;
namespace Hyperglide.Platform;

public sealed class Permissions : IPermissionsProviding
{
    public PermissionState State(PermissionKind kind) => kind == PermissionKind.ElevatedApps
        ? Elevation.OperatesAdministratorWindows ? PermissionState.Granted : PermissionState.Denied
        : Microphone();

    // Windows never asks a desktop app; the switches in Settings > Privacy > Microphone decide, and they are on unless changed.
    private static PermissionState Microphone()
    {
        const string store = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        static string? Value(RegistryKey root, string path) { using var key = root.OpenSubKey(path); return key?.GetValue("Value") as string; }
        string?[] switches = [Value(Registry.LocalMachine, store), Value(Registry.CurrentUser, store), Value(Registry.CurrentUser, store + @"\NonPackaged")];
        return switches.Contains("Deny") ? PermissionState.Denied : switches.Contains("Allow") ? PermissionState.Granted : PermissionState.NotDetermined;
    }

    public void OpenSystemSettings(PermissionKind kind)
    {
        // Windows has no page for elevation; RestartElevated is the way there.
        if (kind == PermissionKind.Microphone) Start(new("ms-settings:privacy-microphone") { UseShellExecute = true });
    }

    /// <summary>False when the user declined the prompt. On true the caller ends this instance.</summary>
    public bool RestartElevated() => Elevation.OperatesAdministratorWindows || Start(new(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", Arguments = "--restarted" });

    /// <summary>True when the next instance is starting: it waits until this one has ended.</summary>
    public static bool Restart() => Start(new(Environment.ProcessPath!) { UseShellExecute = true, Arguments = "--restarted" });

    private static bool Start(ProcessStartInfo info)
    {
        try { using var p = info.Verb == "runas" ? Process.Start(info) : ProgramStart.Start(info); return true; }
        catch (Win32Exception) { return false; }
    }
}

/// <summary>Windows drops input from a lower integrity level and hides the elements of higher windows, without an error.</summary>
public static class Elevation
{
    private const uint High = 0x3000;
    private static readonly uint Own = Level(Environment.ProcessId) ?? 0x2000;
    public static bool IsElevated => Own >= High && !ProgramStart.HasUiAccess;
    /// <summary>As an administrator, or with the right to operate their windows only (UIAccess).</summary>
    public static bool OperatesAdministratorWindows => Own >= High || ProgramStart.HasUiAccess;

    /// <summary>Whether this process may read and control that one. An unreadable process above us counts as "no".</summary>
    public static bool CanControl(int pid) => pid == Environment.ProcessId || (OperatesAdministratorWindows ? Math.Max(Own, High) : Own) >= (Level(pid) ?? High);

    private static unsafe uint? Level(int pid)
    {
        using var process = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (process.IsInvalid || !PInvoke.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token)) return null;
        using (token)
        {
            Span<byte> buffer = stackalloc byte[128];
            if (!PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, buffer, out _)) return null;
            fixed (byte* p = buffer)
            {
                var sid = ((TOKEN_MANDATORY_LABEL*)p)->Label.Sid;
                return *PInvoke.GetSidSubAuthority(sid, (uint)(*PInvoke.GetSidSubAuthorityCount(sid) - 1));
            }
        }
    }
}
