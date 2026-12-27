namespace Hyperglide.Assistant.Care;

/// <summary>What must never be touched, whoever says yes.</summary>
internal static class CareRules
{
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "secure system", "memory compression", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost", "explorer", "sihost",
        "ctfmon", "taskhostw", "runtimebroker", "shellexperiencehost", "startmenuexperiencehost", "searchhost", "conhost", "dllhost", "wudfhost", "spoolsv", "audiodg", "logonui", "userinit", "taskmgr",
        "msmpeng", "nissrv", "mpdefendercoreservice", "securityhealthservice", "securityhealthsystray", "trustedinstaller", "tiworker", "msiexec", "wmiprvse",
    };

    /// <summary>Why it may not be ended, in the user's language. Null: it may.</summary>
    public static string? Refusal(ProcessTarget p, string windows)
    {
        if (p.IsOurs || p.Name.StartsWith("Hyperglide", StringComparison.OrdinalIgnoreCase)) return L10n.Format("care.no.own", p.Name);
        if (p.Id <= 4 || p.Session == 0 || p.IsCritical || Critical.Contains(p.Name) || p.Path is null || p.Started <= 0 || IsIn(p.Path, windows)) return L10n.Format("care.no.system", p.Name);
        return null;
    }

    public static string? Refusal(AutostartEntry e)
    {
        if (e.Name.Contains("Hyperglide", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(e.Program).StartsWith("Hyperglide", StringComparison.OrdinalIgnoreCase)) return L10n.Format("care.no.own", e.Name);
        if (e.Name.StartsWith("SecurityHealth", StringComparison.OrdinalIgnoreCase)) return L10n.Format("care.no.system", e.Name);
        return e.CanSwitch ? null : L10n.Format("care.no.autostart", e.Name);
    }

    /// <summary>Why this file may not go to the Recycle Bin. `file.Path` is the real path already.</summary>
    /// <param name="hasPrograms">Whether a folder holds programs of its own.</param>
    public static string? Refusal(FileTarget file, CarePlaces places, Func<string, bool> hasPrograms)
    {
        var path = file.Path;
        if (file.Attributes.HasFlag(FileAttributes.Directory)) return L10n.Format("care.no.folder", path);
        if (file.IsLink || IsOnlyInCloud(file.Attributes)) return L10n.Format("care.no.link", path);
        // The shell takes no longer paths.
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0 || path.Length >= 260) return L10n.Format("care.no.path", path);
        if (file.Attributes.HasFlag(FileAttributes.System) || IsForbidden(path, places)) return L10n.Format("care.no.place", path);
        // Outside the user's folders a file beside programs belongs to them.
        if (!places.Own.Any(o => IsIn(path, o)))
            for (var folder = Path.GetDirectoryName(path); folder is { Length: > 3 }; folder = Path.GetDirectoryName(folder))
                if (hasPrograms(folder)) return L10n.Format("care.no.place", path);
        return null;
    }

    /// <summary>System and program folders, other people's folders and hidden settings (.ssh). Also for looking.</summary>
    public static bool IsForbidden(string path, CarePlaces places)
    {
        if (places.Forbidden.Any(f => IsIn(path, f))) return true;
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        // The same names on every drive: another Windows may live there.
        if (parts.Length > 1 && (parts[1] is ['$', ..] || Top.Contains(parts[1]))) return true;
        if (parts.Skip(1).Any(p => p is ['.', _, ..] || p.Equals("AppData", StringComparison.OrdinalIgnoreCase))) return true;
        var users = Path.GetDirectoryName(places.Profile);
        return users is not null && IsIn(path, users) && !IsIn(path, places.Profile);
    }
    private static readonly HashSet<string> Top = new(StringComparer.OrdinalIgnoreCase)
        { "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "WindowsApps", "System Volume Information", "Recovery", "Boot", "EFI", "MSOCache", "PerfLogs" };

    /// <summary>Reading or moving such a file would fetch it first, and deleting it deletes it everywhere.</summary>
    private static bool IsOnlyInCloud(FileAttributes a) => a.HasFlag(FileAttributes.Offline) || ((int)a & 0x440000) != 0; // RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS

    public static bool IsIn(string path, string folder)
    {
        folder = folder.TrimEnd('\\');
        return folder.Length > 0 && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\');
    }
}
