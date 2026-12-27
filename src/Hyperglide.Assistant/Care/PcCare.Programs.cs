using System.Collections;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
namespace Hyperglide.Assistant.Care;

// What starts with Windows, and updates.
internal sealed partial class PcCare
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        Marks = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private static (RegistryKey Root, string Key) MarkOf(AutostartPlace place) => place switch
    {
        AutostartPlace.UserKey => (Registry.CurrentUser, Marks + "Run"),
        AutostartPlace.MachineKey => (Registry.LocalMachine, Marks + "Run"),
        AutostartPlace.MachineKey32 => (Registry.LocalMachine, Marks + "Run32"),
        AutostartPlace.UserFolder => (Registry.CurrentUser, Marks + "StartupFolder"),
        AutostartPlace.MachineFolder => (Registry.LocalMachine, Marks + "StartupFolder"),
        _ => throw new ToolException(L10n.Tr("care.fail.autostart")),
    };
    private static bool CanSwitch(AutostartPlace place) => place is AutostartPlace.UserKey or AutostartPlace.UserFolder || place != AutostartPlace.Task && Environment.IsPrivilegedProcess;

    public IReadOnlyList<AutostartEntry> Autostart()
    {
        var all = new List<AutostartEntry>();
        void Add(AutostartPlace place, string name, string command, string program)
        {
            var (root, key) = MarkOf(place);
            var mark = Try(() => { using var marks = root.OpenSubKey(key); return marks?.GetValue(name) as byte[]; });
            all.Add(new(place, name, program, Print(command), mark, IsOn(mark), CanSwitch(place)));
        }
        foreach (var (place, root, path) in new[] { (AutostartPlace.UserKey, Registry.CurrentUser, RunKey), (AutostartPlace.MachineKey, Registry.LocalMachine, RunKey), (AutostartPlace.MachineKey32, Registry.LocalMachine, RunKey32) })
            Try(() =>
            {
                using var key = root.OpenSubKey(path);
                foreach (var name in key?.GetValueNames() ?? [])
                    // Some programs keep numbers of their own there.
                    if (name.Length > 0 && key!.GetValue(name) is string command && command.Contains('.')) Add(place, name, command, ProgramOf(command));
                return true;
            });
        foreach (var (place, folder) in new[] { (AutostartPlace.UserFolder, Environment.SpecialFolder.Startup), (AutostartPlace.MachineFolder, Environment.SpecialFolder.CommonStartup) })
            Try(() =>
            {
                foreach (var f in new DirectoryInfo(Environment.GetFolderPath(folder)).EnumerateFiles())
                    if (f.Name != "desktop.ini") Add(place, f.Name, $"{f.FullName} {f.Length} {f.LastWriteTimeUtc.Ticks}", f.Name);
                return true;
            });
        Try(() =>
        {
            var service = Com("Schedule.Service");
            service.Connect();
            AddTasks(service.GetFolder("\\"), all, 0);
            return true;
        });
        return all;
    }

    /// <summary>Only shown: switching a task needs other rights, and there would be no sure way back.</summary>
    private static void AddTasks(dynamic folder, List<AutostartEntry> all, int depth)
    {
        foreach (dynamic task in (IEnumerable)folder.GetTasks(0))
            Try(() =>
            {
                foreach (dynamic trigger in (IEnumerable)task.Definition.Triggers)
                {
                    if ((int)trigger.Type != 9 || !(bool)trigger.Enabled) continue; // At logon.
                    var program = Try(() => { foreach (dynamic action in (IEnumerable)task.Definition.Actions) if ((int)action.Type == 0) return (string?)action.Path; return null; }) ?? "";
                    all.Add(new(AutostartPlace.Task, ((string)task.Path).TrimStart('\\'), program.Trim('"'), Print(program), null, (bool)task.Enabled, false));
                    break;
                }
                return true;
            });
        if (depth > 6) return;
        foreach (dynamic inner in (IEnumerable)folder.GetFolders(0))
            Try(() => { if ((string)inner.Path != @"\Microsoft") AddTasks(inner, all, depth + 1); return true; }); // Windows' own.
    }

    /// <summary>Windows: an odd first byte means switched off.</summary>
    internal static bool IsOn(byte[]? mark) => mark is not { Length: > 0 } || (mark[0] & 1) == 0;
    internal static string ProgramOf(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command is ['"', .. var rest]) return rest.Split('"')[0];
        return ProgramPart().Match(command) is { Success: true } m ? m.Value : command.Split(' ')[0];
    }
    [GeneratedRegex(@"^.*?\.(exe|com|bat|cmd|lnk|vbs|ps1)(?=\s|$)", RegexOptions.IgnoreCase)] private static partial Regex ProgramPart();
    private static string Print(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public void SetMark(AutostartEntry entry, byte[]? mark)
    {
        if (!CanSwitch(entry.Place)) throw new ToolException(L10n.Format("care.no.autostart", entry.Name));
        var (root, path) = MarkOf(entry.Place);
        try { WriteMark(root, path, entry.Name, mark); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { throw new ToolException(L10n.Format("care.fail.rights", entry.Name)); }
    }

    internal static void WriteMark(RegistryKey root, string path, string name, byte[]? mark)
    {
        using var key = root.CreateSubKey(path, true);
        if (mark is null) key.DeleteValue(name, false); else key.SetValue(name, mark, RegistryValueKind.Binary);
    }

    // ---- Updates

    public Task<WindowsUpdates?> WindowsUpdatesAsync(bool online, CancellationToken cancel) => Task.Run(() => Try(() =>
    {
        var searcher = Com("Microsoft.Update.Session").CreateUpdateSearcher();
        searcher.Online = online;
        var titles = new List<string>();
        var result = searcher.Search("IsInstalled=0 and IsHidden=0");
        foreach (dynamic update in (IEnumerable)result.Updates) titles.Add((string)update.Title);
        if (titles.Count == 0 && (int)result.ResultCode != 2) return null; // It didn't fully succeed: none found is not none there.
        return new WindowsUpdates(titles, (bool)Com("Microsoft.Update.SystemInfo").RebootRequired);
    }), cancel);

    public async Task<IReadOnlyList<ProgramUpdate>?> ProgramUpdatesAsync(CancellationToken cancel)
    {
        try
        {
            var (code, text) = await WingetAsync(["upgrade", "--source", "winget", "--disable-interactivity"], TimeSpan.FromSeconds(90), cancel);
            var found = WingetTable.Read(text);
            // A table that can't be read is no empty one.
            return found.Count > 0 || code == 0 && text.Length > 0 && !WingetTable.IsIn(text) ? found : null;
        }
        catch (Exception e) when (IsRefusal(e) || e is TimeoutException) { return null; }
    }

    public async Task UpgradeAsync(ProgramUpdate update, CancellationToken cancel)
    {
        int code;
        // Exactly the version that was asked about, from the same source.
        try { (code, _) = await WingetAsync(["upgrade", "--id", update.Id, "--exact", "--version", update.Available, "--source", "winget", "--silent", "--accept-package-agreements", "--disable-interactivity"], TimeSpan.FromMinutes(20), cancel); }
        catch (TimeoutException) { throw new ToolException(L10n.Format("care.fail.slow", update.Name)); }
        catch (Exception e) when (IsRefusal(e)) { throw new ToolException(L10n.Tr("care.fail.winget")); }
        if (code != 0) throw new ToolException(L10n.Format("care.fail.update", update.Name, $"0x{code:X8}"));
    }

    // Its fixed place: a winget.exe elsewhere in the path could be anything.
    private static Task<(int Code, string Text)> WingetAsync(string[] arguments, TimeSpan longest, CancellationToken cancel) =>
        RunAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe"), arguments, longest, cancel);
    internal static async Task<(int Code, string Text)> RunAsync(string file, string[] arguments, TimeSpan longest, CancellationToken cancel)
    {
        using var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8 })
            ?? throw new InvalidOperationException();
        process.StandardInput.Close();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(longest);
        try
        {
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            var text = process.StandardOutput.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            // An updated program that starts again may hold the output open for as long as it runs.
            try { await Task.WhenAll(text, errors).WaitAsync(TimeSpan.FromSeconds(3), limit.Token); } catch (TimeoutException) { return (process.ExitCode, ""); }
            return (process.ExitCode, await text);
        }
        catch (OperationCanceledException)
        {
            // An installer with more rights than ours can't be ended.
            try { process.Kill(true); } catch (Exception e) when (IsRefusal(e) || e is AggregateException) { }
            cancel.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
    }
}

/// <summary>winget has no other output than a table for people, with headers in the language of Windows: only the columns' places count.</summary>
internal static partial class WingetTable
{
    public static List<ProgramUpdate> Read(string text)
    {
        var found = new List<ProgramUpdate>();
        // The progress bar writes over itself in the same line.
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l[(l.TrimEnd('\r').LastIndexOf('\r') + 1)..].TrimEnd()).ToList();
        int[]? at = null;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Length > 20 && line.All(c => c == '-')) { at = i > 0 && Word().Matches(lines[i - 1]) is { Count: 4 or 5 } heads ? [.. heads.Select(h => h.Index)] : null; continue; }
            if (at is null || line.Length <= at[3] || at.Skip(1).Take(3).Any(x => line[x - 1] != ' ')) continue;
            string Cell(int n) => (n + 1 < at.Length && at[n + 1] < line.Length ? line[at[n]..at[n + 1]] : line[at[n]..]).Trim();
            // A cut name ends with "…": such an id can't be used.
            if (IsId(Cell(1)) && Version().IsMatch(Cell(3)) && Cell(2).Length > 0) found.Add(new(Cell(0), Cell(1), Cell(2), Cell(3)));
        }
        return [.. found.DistinctBy(u => u.Id)];
    }
    public static bool IsIn(string text) => text.Split('\n').Any(l => l.TrimEnd() is { Length: > 20 } line && line.All(c => c == '-'));
    public static bool IsId(string id) => Id().IsMatch(id);
    [GeneratedRegex(@"\S+")] private static partial Regex Word();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_+\-]*(\.[A-Za-z0-9_+\-]+)+\z")] private static partial Regex Id();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.+\-]*\z")] private static partial Regex Version();
}
