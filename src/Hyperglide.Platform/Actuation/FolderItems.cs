using Hyperglide.Core;
using Interop.UIAutomationClient;
namespace Hyperglide.Platform;

/// <summary>What opening an item of File Explorer or the desktop would start. Windows hides the endings of files unless told otherwise:
/// "invoice" may be invoice.exe, so the files themselves are looked at.</summary>
internal static class FolderItems
{
    private const int MaxItems = 3000, MaxSelected = 200, MaxMs = 800;
    private static readonly EnumerationOptions All = new() { AttributesToSkip = 0, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };

    public static bool IsDesktop(HWND window) => Win.ClassName(window) is "Progman" or "WorkerW";
    public static bool IsFolderWindow(HWND window) => IsDesktop(window) || Win.ClassName(window) is "CabinetWClass" or "ExploreWClass";

    /// <param name="at">What is under the mouse, or has the keyboard.</param>
    /// <param name="withSelection">Return opens everything that is selected.</param>
    /// <returns>False also when it isn't an item of a folder. Null: it can't be told.</returns>
    public static bool? StartsProgram(UiaClient c, IUIAutomationElement at, HWND window, bool withSelection)
    {
        var names = new List<string>();
        IUIAutomationElement? e = at;
        for (int i = 0; i < 6 && e is not null; i++, e = c.Parent(e))
        {
            int kind = UiaClient.Try(() => e.CurrentControlType);
            if (kind is UIA_ControlTypeIds.UIA_ListItemControlTypeId or UIA_ControlTypeIds.UIA_DataItemControlTypeId) { names.Add(UiaClient.Try(() => e.CurrentName) ?? ""); break; }
            if (kind is UIA_ControlTypeIds.UIA_ListControlTypeId or UIA_ControlTypeIds.UIA_DataGridControlTypeId) break;
        }
        if (withSelection)
            for (int i = 0; i < 4 && e is not null; i++, e = c.Parent(e))
                if (UiaClient.Try(() => e.GetCurrentPattern(UIA_PatternIds.UIA_SelectionPatternId)) is IUIAutomationSelectionPattern list)
                {
                    if (UiaClient.Try(() => list.GetCurrentSelection()) is not { } items) break;
                    if (items.Length > MaxSelected) return null;
                    for (int n = 0; n < items.Length; n++) names.Add(UiaClient.Try(() => items.GetElement(n).CurrentName) ?? "");
                    break;
                }
        if (names.Count == 0) return false;
        if (Folders(window) is not { Count: > 0 } folders) return null;
        return Together(names.Distinct().Select(n => Judge(n, folders)));
    }

    /// <summary>One program is enough; one unknown leaves it unknown.</summary>
    internal static bool? Together(IEnumerable<bool?> verdicts)
    {
        var all = verdicts.ToList();
        return all.Contains(true) ? true : all.Contains(null) ? null : false;
    }

    /// <summary>Several folders are the tabs of one window, or the user's and the common desktop: one that has a program of that name is enough.</summary>
    internal static bool? Judge(string name, IReadOnlyList<Place> folders)
    {
        var known = folders.Select(f => InFiles(f.Path, name) ?? InShell(f.Shell, name)).Where(v => v is not null).ToList();
        return known.Count == 0 ? null : known.Contains(true);
    }

    /// <param name="Path">Null: not a folder on a disk, such as This PC.</param>
    /// <param name="Shell">The Folder object of Windows' shell.</param>
    internal sealed record Place(string? Path, object? Shell);

    private static List<Place>? Folders(HWND window)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            if (IsDesktop(window))
                return [new(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), null), new(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), null), new(null, shell.NameSpace(0))];
            var found = new List<Place>();
            foreach (dynamic? tab in shell.Windows())
                if (tab is not null && (nint)(long)tab.HWND == window) found.Add(Of(tab.Document.Folder));
            return found;
        }
        catch (Exception e) when (UiaClient.IsFailure(e) || e is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
    }
    internal static Place Of(dynamic folder) => new((string)folder.Self.Path is { } path && Path.IsPathFullyQualified(path) ? path : null, folder);

    /// <summary>Null: no file or folder there is shown by that name.</summary>
    internal static bool? InFiles(string? folder, string name)
    {
        if (folder is null || name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        // A share that went away may keep us waiting.
        var look = Task.Run(() =>
        {
            bool found = false;
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos(name + "*", All))
            {
                bool isFile = entry is FileInfo;
                if (!Same(entry.Name, name) && !(isFile && Same(Path.GetFileNameWithoutExtension(entry.Name), name))) continue;
                if (isFile && IsProgram(entry.FullName)) return true;
                found = true;
            }
            return found ? false : (bool?)null;
        });
        try { return look.Wait(MaxMs) ? look.Result : null; } catch (AggregateException) { return null; }
    }

    /// <summary>By the names Windows shows, which may be translated.</summary>
    internal static bool? InShell(object? folder, string name)
    {
        if (folder is null || name.Length == 0) return null;
        try
        {
            long start = Stopwatch.GetTimestamp();
            int seen = 0;
            bool? found = null;
            foreach (dynamic item in ((dynamic)folder).Items())
            {
                if (++seen > MaxItems || Stopwatch.GetElapsedTime(start).TotalMilliseconds > MaxMs) return null;
                if (!Same((string)item.Name, name)) continue;
                if (!(bool)item.IsFolder && IsProgram((string)item.Path)) return true;
                found = false;
            }
            return found;
        }
        catch (Exception e) when (UiaClient.IsFailure(e) || e is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The shortcuts of the desktop are how the user starts their programs; anywhere else one may lead to anything.</summary>
    internal static bool IsProgram(string path) => RiskGate.IsProgramFile("explorer", Path.GetFileName(path))
        && !(Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" && Path.GetDirectoryName(path) is { } folder
            && new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory }.Any(d => Same(folder, Environment.GetFolderPath(d))));
}