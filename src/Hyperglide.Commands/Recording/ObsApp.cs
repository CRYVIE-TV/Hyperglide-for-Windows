using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
namespace Hyperglide.Commands;

public interface IObsApp
{
    bool IsInstalled { get; }
    bool IsRunning { get; }
    /// <summary>Starts OBS. Throws ObsException when that fails.</summary>
    void Launch();
    void BringToFront();
}

public sealed class ObsApp : IObsApp
{
    private static string? Exe()
    {
        var folders = new List<string>();
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            using (var key = hive.OpenSubKey(@"SOFTWARE\OBS Studio")) if (key?.GetValue(null) is string { Length: > 0 } path) folders.Add(path);
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio"));
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamapps", "common", "OBS Studio"));
        return folders.Select(f => Path.Combine(f, "bin", "64bit", "obs64.exe")).FirstOrDefault(File.Exists);
    }
    private static Process[] Running() => Process.GetProcessesByName("obs64");

    public bool IsInstalled => IsRunning || Exe() is not null;
    public bool IsRunning
    {
        get
        {
            var found = Running();
            foreach (var process in found) process.Dispose();
            return found.Length > 0;
        }
    }

    public void Launch()
    {
        var exe = Exe() ?? throw new ObsException(ObsError.NotInstalled);
        // OBS finds its data only from its own folder.
        try { using var _ = ProgramStart.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { throw new ObsException(ObsError.LaunchFailed, e.Message); }
    }

    public void BringToFront()
    {
        foreach (var process in Running())
            using (process)
            {
                nint window = process.MainWindowHandle;
                if (window == 0) continue;
                if (IsIconic(window)) ShowWindow(window, 9);
                SetForegroundWindow(window);
                return;
            }
    }
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
}
