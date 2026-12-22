using Microsoft.Win32;
namespace Hyperglide.Commands;

/// <summary>Finds the desktop app of T3 Code. Its exe carries the channel in its name ("T3 Code (Alpha).exe").</summary>
public static class T3Apps
{
    private static string LocalPrograms => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
    public static string UsualFolder => Path.Combine(LocalPrograms, "T3 Code");

    /// <summary>appId is an exe name without its extension.</summary>
    public static bool IsT3(string? appId) => appId is not null
        && appId.Replace('-', ' ').Replace('_', ' ').ToLowerInvariant() is var name && (name is "t3code" or "t3 code" || name.StartsWith("t3 code ", StringComparison.Ordinal) || name.StartsWith("t3code ", StringComparison.Ordinal))
        && !name.Contains("setup", StringComparison.Ordinal) && !name.Contains("uninstall", StringComparison.Ordinal);

    public static string? FindExe() => Candidates().FirstOrDefault(File.Exists);

    private static IEnumerable<string> Candidates()
    {
        foreach (var root in new[] { LocalPrograms, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            foreach (var exe in In(Folders(root))) yield return exe;
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var apps = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var name in apps?.GetSubKeyNames() ?? [])
            {
                string? folder;
                using (var app = Open(apps!, name))
                {
                    if (app?.GetValue("DisplayName") is not string title || !title.StartsWith("T3 Code", StringComparison.OrdinalIgnoreCase)) continue;
                    folder = app.GetValue("InstallLocation") as string is { Length: > 0 } place ? place
                        : (app.GetValue("DisplayIcon") as string)?.Split(',')[0].Trim('"') is { Length: > 0 } icon ? Path.GetDirectoryName(icon) : null;
                }
                if (folder is not null) foreach (var exe in In([folder.Trim('"')])) yield return exe;
            }
        }
    }
    private static RegistryKey? Open(RegistryKey parent, string name) { try { return parent.OpenSubKey(name); } catch (System.Security.SecurityException) { return null; } }

    private static IEnumerable<string> Folders(string root)
    {
        try { return Directory.Exists(root) ? [.. Directory.EnumerateDirectories(root, "*t3*")] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
    private static IEnumerable<string> In(IEnumerable<string> folders)
    {
        foreach (var folder in folders)
        {
            string[] files;
            try { files = Directory.GetFiles(folder, "*.exe"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
            foreach (var file in files) if (IsT3(Path.GetFileNameWithoutExtension(file))) yield return file;
        }
    }
}
