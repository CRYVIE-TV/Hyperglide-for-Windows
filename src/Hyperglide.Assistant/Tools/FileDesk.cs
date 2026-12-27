using System.IO.Enumeration;
using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tools;

internal sealed record FileSearch(IReadOnlyList<string> Words, IReadOnlyList<string> Endings, long? Smallest, long? Largest, DateTime? After, DateTime? Before)
{
    public bool Fits(string name, long size, DateTime changed)
    {
        if (Endings.Count > 0 && !Endings.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) || size < Smallest || size > Largest || changed < After || changed > Before) return false;
        if (Words.Count == 0) return true;
        var flat = FlatText.Of(FlatText.Whole(name));
        return Words.All(w => flat.Contains(FlatText.Of(FlatText.Whole(w)), StringComparison.Ordinal));
    }
}
internal sealed record PlannedStep(FileTarget File, string To);
/// <param name="Folders">To be made, the outer one first.</param>
/// <param name="IsSmall">May be done without a question.</param>
internal sealed record FilePlan(FileWork Work, IReadOnlyList<PlannedStep> Steps, IReadOnlyList<string> Folders, bool IsSmall);

/// <summary>The user's files: finding, reading, and moving without ever replacing or deleting one. What is forbidden is decided by the rules of the care for the PC. Off the UI thread.</summary>
internal sealed class FileDesk(IPcCare pc, CarePlaces? places = null)
{
    public const int MostSteps = 300, MostFound = 40, MostListed = 200;
    public const long MostCopied = 2L << 30;
    private const int MostSeen = 400_000, MostSeconds = 20;
    private CarePlaces Places => places ?? pc.Places;
    /// <summary>False in tests, whose files no index knows.</summary>
    internal bool AsksWindows { get; init; } = true;

    // ---- What may be touched

    private static string Said(string key, string path) => L10n.Format(key, CareText.Plain(path));
    private static bool IsShort(string path) => path is [_, ':', '\\' or '/', ..] && char.IsAsciiLetter(path[0]) && path.IndexOf(':', 2) < 0;
    /// <summary>It or a folder it lies in is hidden.</summary>
    private static bool IsHidden(string path)
    {
        try
        {
            for (string? at = path; at is { Length: > 3 }; at = Path.GetDirectoryName(at)) if ((File.GetAttributes(at) & (FileAttributes.Hidden | FileAttributes.System)) != 0) return true;
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
    /// <summary>The user's own folders, or a place outside them that holds no programs.</summary>
    private bool IsOpen(string folder, bool toChange)
    {
        if (CareRules.IsForbidden(folder, Places) || IsHidden(folder)) return false;
        if (toChange && !Places.Own.Any(o => CareRules.IsIn(folder, o)))
            for (string? at = folder; at is { Length: > 3 }; at = Path.GetDirectoryName(at)) if (pc.HasPrograms(at)) return false;
        return true;
    }
    private FileTarget Checked(string path, bool toChange)
    {
        var file = (IsShort(path) ? pc.LookAt(path) : null) ?? throw new ToolException(Said("care.fail.nofile", path));
        if (CareRules.Refusal(file, Places, f => toChange && pc.HasPrograms(f)) is { } no) throw new ToolException(CareText.Plain(no));
        if (IsHidden(file.Path)) throw new ToolException(Said("care.no.place", path));
        // By its real name and by the one it was asked by.
        if (FileNames.IsSecret(file.Path) || FileNames.IsSecret(path)) throw new ToolException(L10n.Tr("tools.no.secret"));
        return file;
    }
    private FileTarget Folder(string path, bool toChange)
    {
        var folder = (IsShort(path) ? pc.LookAt(path) : null) ?? throw new ToolException(Said("care.fail.nofile", path));
        if (!folder.Attributes.HasFlag(FileAttributes.Directory)) throw new ToolException("that is a file, not a folder");
        return IsOpen(folder.Path, toChange) ? folder : throw new ToolException(Said("care.no.place", path));
    }

    // ---- Looking

    /// <returns>The newest first, and whether something may be missing.</returns>
    public (List<FoundFile> Files, bool FromIndex, bool IsPartial) Find(FileSearch search, string? folder, bool walks, CancellationToken cancel)
    {
        IReadOnlyList<string> folders = folder is null ? Places.Own : [Folder(folder, false).Path];
        folders = [.. folders.Where(f => !folders.Any(o => o != f && CareRules.IsIn(f, o)))];
        if (!walks && AsksWindows && FileIndex.Find(search, folders, cancel) is { Count: > 0 } known)
        {
            // The index may be behind, and it knows no rules.
            var hidden = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool IsBarred(string at) => hidden.TryGetValue(at, out bool is_) ? is_ : hidden[at] = CareRules.IsForbidden(at, Places) || IsHidden(at);
            var files = new List<FoundFile>();
            foreach (var path in known)
            {
                cancel.ThrowIfCancellationRequested();
                try { if (new FileInfo(path) is { Exists: true } f && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && search.Fits(f.Name, f.Length, f.LastWriteTime) && !IsBarred(f.DirectoryName!)) files.Add(new(path, f.Length, f.LastWriteTime)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
            if (files.Count > 0) return ([.. files.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).OrderByDescending(f => f.Modified).Take(MostFound)], true, files.Count > MostFound || known.Count >= FileIndex.Most);
        }
        var found = new PriorityQueue<FoundFile, DateTime>();
        int seen = 0, fit = 0;
        bool isPartial = false;
        long end = Environment.TickCount64 + MostSeconds * 1000L;
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };
        foreach (var from in folders)
        {
            var files = new FileSystemEnumerable<FoundFile>(from, (ref FileSystemEntry e) => new(e.ToFullPath(), e.Length, e.LastWriteTimeUtc.LocalDateTime), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) =>
                {
                    cancel.ThrowIfCancellationRequested();
                    if (e.IsDirectory || isPartial) return false;
                    if (++seen >= MostSeen || (seen & 255) == 0 && Environment.TickCount64 > end) isPartial = true;
                    return search.Fits(e.FileName.ToString(), e.Length, e.LastWriteTimeUtc.LocalDateTime);
                },
                // A link may lead anywhere, also in a circle.
                ShouldRecursePredicate = (ref FileSystemEntry e) => !isPartial && !(e.Attributes.HasFlag(FileAttributes.ReparsePoint) && PcCare.IsLink(e.ToFullPath())) && !e.FileName.StartsWith(".") && !CareRules.IsForbidden(e.ToFullPath(), Places),
            };
            try { foreach (var f in files) { fit++; if (found.Count < MostFound) found.Enqueue(f, f.Modified); else found.EnqueueDequeue(f, f.Modified); } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { isPartial = true; }
        }
        return ([.. found.UnorderedItems.Select(i => i.Element).OrderByDescending(f => f.Modified)], false, isPartial || fit > MostFound);
    }

    public (string Folder, List<string> Folders, List<FoundFile> Files) List(string path)
    {
        var folder = Folder(path, false).Path;
        var (folders, files) = Inside(folder);
        return (folder, folders, files);
    }
    private (List<string> Folders, List<FoundFile> Files) Inside(string folder)
    {
        try
        {
            var all = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System }).Take(20_000).ToList();
            return ([.. all.OfType<DirectoryInfo>().Where(d => !CareRules.IsForbidden(d.FullName, Places)).Select(d => d.Name).Order(StringComparer.CurrentCultureIgnoreCase)],
                [.. all.OfType<FileInfo>().Select(f => new FoundFile(f.FullName, f.Length, f.LastWriteTime)).OrderByDescending(f => f.Modified)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ToolException(Said("care.fail.rights", folder)); }
    }

    public string Read(string path, CancellationToken cancel)
    {
        var file = Checked(path, false);
        try
        {
            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // What was opened, not what the name meant a moment ago.
            if (!file.Path.Equals(HeldFile.RealPath(stream.SafeFileHandle), StringComparison.OrdinalIgnoreCase)) throw new ToolException(Said("care.fail.changed", path));
            return DocumentText.Read(stream, Path.GetExtension(file.Path), cancel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ToolException(Said("tools.fail.use", path)); }
    }

    // ---- Planning

    /// <summary>Where each file will be, by its real path, with a free name. Throws when only one of them may not be touched.</summary>
    /// <param name="work">Rename: `To` is a name only.</param>
    public FilePlan Plan(FileWork work, IReadOnlyList<(string From, string To)> pairs)
    {
        var steps = new List<PlannedStep>();
        var folders = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (work == FileWork.NewFolder)
        {
            var path = Destination(pairs[0].To, folders);
            return folders.Count > 0 ? new(work, [], folders, OwnOf(folders[^1]) is not null) : throw new ToolException($"{path} is there already");
        }
        if (pairs.Count > MostSteps) throw new ToolException($"at most {MostSteps} files at once");
        foreach (var (from, to) in pairs)
        {
            var file = Checked(from, true);
            if (work != FileWork.Copy && steps.Any(s => s.File.Id == file.Id)) throw new ToolException($"{CareText.Plain(file.Path)} is named twice");
            var (folder, name) = work == FileWork.Rename ? (Path.GetDirectoryName(file.Path)!, to) : Split(file, to);
            if (work != FileWork.Rename) folder = Destination(folder, folders);
            if (!FileNames.IsGood(name)) throw new ToolException($"Windows takes no such name: {CareText.Plain(name)}");
            if (FileNames.IsSecret(name)) throw new ToolException(L10n.Tr("tools.no.secret"));
            var target = Path.Combine(folder, name);
            if (target.Equals(file.Path, StringComparison.Ordinal)) throw new ToolException($"{CareText.Plain(file.Path)} is there already");
            bool onlyCase = work != FileWork.Copy && target.Equals(file.Path, StringComparison.OrdinalIgnoreCase);
            if (!onlyCase) target = work == FileWork.Rename ? IsTaken(target, taken) ? throw new ToolException(Said("tools.fail.taken", target)) : target : Free(target, taken);
            if (target.Length >= 260) throw new ToolException(Said("care.no.path", target));
            if (work == FileWork.Copy && file.Size > MostCopied) throw new ToolException("too large to copy: at most 2 GB");
            if (work != FileWork.Copy && !char.ToUpperInvariant(target[0]).Equals(char.ToUpperInvariant(file.Path[0]))) throw new ToolException(L10n.Tr("tools.fail.drive"));
            taken.Add(target);
            steps.Add(new(file, target));
        }
        return new(work, steps, folders, IsSmall(steps));
    }
    private string? OwnOf(string path) => Places.Own.Where(o => CareRules.IsIn(path, o)).MaxBy(o => o.Length);
    /// <summary>One file that can't run, under the same ending, and still within the same one of the user's folders: words in a file it read must not make the model
    /// put a program beside another, or hand a file to a cloud or to other people, without a question.</summary>
    private bool IsSmall(List<PlannedStep> steps)
    {
        if (steps is not [var step]) return false;
        string from = step.File.Path, to = step.To;
        if (!FileNames.IsHarmless(from) || !Path.GetExtension(from).Equals(Path.GetExtension(to), StringComparison.OrdinalIgnoreCase) || OwnOf(to) is not { } own || own != OwnOf(from)) return false;
        return Path.GetDirectoryName(from)!.Equals(Path.GetDirectoryName(to), StringComparison.OrdinalIgnoreCase) || !IsSynced(Path.GetDirectoryName(to)!);
    }
    /// <summary>The path is a real one, so the mark can't be that of a link.</summary>
    private static bool IsSynced(string folder)
    {
        try
        {
            for (string? at = folder; at is { Length: > 3 }; at = Path.GetDirectoryName(at)) if (Path.Exists(at) && File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint)) return true;
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
    /// <summary>A folder, or a whole path with a new name.</summary>
    private (string Folder, string Name) Split(FileTarget file, string to)
    {
        if (!IsShort(to)) throw new ToolException(Said("care.no.path", to));
        var name = Path.GetFileName(file.Path);
        var full = Path.GetFullPath(to);
        if (to[^1] is '\\' or '/' || pc.LookAt(full) is { } there && there.Attributes.HasFlag(FileAttributes.Directory)) return (full, name);
        // "…\Pictures" for a photo is a folder that isn't there yet.
        if (Path.GetExtension(full).Length == 0 && Path.GetExtension(name).Length > 0) return (full, name);
        return (Path.GetDirectoryName(full) ?? throw new ToolException(Said("care.no.path", to)), Path.GetFileName(full));
    }
    /// <summary>The real path of a folder, there or to be made; what has to be made goes into `folders`.</summary>
    private string Destination(string path, List<string> folders)
    {
        if (!IsShort(path)) throw new ToolException(Said("care.no.path", path));
        var full = Path.GetFullPath(path);
        if (full.Length > 3) full = full.TrimEnd('\\');
        var missing = new Stack<string>();
        string at = full;
        while (pc.LookAt(at) is null)
        {
            var name = Path.GetFileName(at);
            if (!FileNames.IsGood(name)) throw new ToolException($"Windows takes no such name: {CareText.Plain(name)}");
            missing.Push(name);
            if (missing.Count > 3 || Path.GetDirectoryName(at) is not { } up) throw new ToolException(Said("care.fail.nofile", at));
            at = up;
        }
        var real = Folder(at, true).Path;
        while (missing.TryPop(out var name))
        {
            real = Path.Combine(real, name);
            if (CareRules.IsForbidden(real, Places)) throw new ToolException(Said("care.no.place", real));
            if (real.Length >= 248) throw new ToolException(Said("care.no.path", real));
            if (!folders.Contains(real, StringComparer.OrdinalIgnoreCase)) folders.Add(real);
        }
        return real;
    }
    private static bool IsTaken(string path, HashSet<string> taken) => taken.Contains(path) || Path.Exists(path);
    private static string Free(string path, HashSet<string> taken)
    {
        if (!IsTaken(path, taken)) return path;
        var start = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        for (int n = 2; n < 1000; n++) if ($"{start} ({n}){Path.GetExtension(path)}" is var other && !IsTaken(other, taken)) return other;
        throw new ToolException(Said("tools.fail.taken", path));
    }

    /// <summary>The files right in a folder that fit the patterns, each to the subfolder of the first pattern it fits.</summary>
    /// <returns>The pairs for Plan, and how many files were left out because there were too many.</returns>
    public (List<(string From, string To)> Pairs, int Left) Tidy(string path, IReadOnlyList<(string Folder, IReadOnlyList<string> Patterns)> rules)
    {
        var folder = Folder(path, true).Path;
        var pairs = new List<(string, string)>();
        int left = 0;
        foreach (var f in Inside(folder).Files)
        {
            var name = Path.GetFileName(f.Path);
            if (FileNames.IsUnfinished(name) || FileNames.IsSecret(name)) continue;
            var rule = rules.FirstOrDefault(r => r.Patterns.Any(p => FileNames.Endings(p) is { } all && !p.Contains('*') ? all.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) : FileSystemName.MatchesSimpleExpression(p, name)));
            if (rule.Folder is null) continue;
            // One that can't be moved, like a link or one that is only in the cloud, must not stop the others.
            try { Checked(f.Path, true); } catch (ToolException) { continue; }
            if (pairs.Count >= MostSteps) left++; else pairs.Add((f.Path, Path.Combine(folder, rule.Folder) + "\\"));
        }
        return (pairs, left);
    }

    // ---- Doing. Everything is checked once more, for the question took its time.

    /// <summary>Gives whether it had to be made.</summary>
    public bool MakeFolder(string path)
    {
        bool isNew = !Path.Exists(path);
        if (isNew)
        {
            var parent = Path.GetDirectoryName(path)!;
            Folder(parent, true);
            // Held, so that no link takes its place before the new one is in it.
            using var held = HeldFile.Hold(parent);
            if (!parent.Equals(held?.Path, StringComparison.OrdinalIgnoreCase)) throw new ToolException(Said("care.fail.changed", parent));
            try { Directory.CreateDirectory(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ToolException(Said("care.fail.rights", path)); }
        }
        if (!Folder(path, true).Path.Equals(path, StringComparison.OrdinalIgnoreCase)) throw new ToolException(Said("care.fail.changed", path));
        return isNew;
    }
    /// <summary>Only an empty one that is still where it was made.</summary>
    public bool RemoveEmpty(string path)
    {
        try
        {
            if (pc.LookAt(path) is not { } folder || !folder.Path.Equals(path, StringComparison.OrdinalIgnoreCase) || !folder.Attributes.HasFlag(FileAttributes.Directory) || !IsOpen(path, true)) return false;
            Directory.Delete(path, false); // Windows refuses when something is in it.
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private FileTarget Same(FileTarget file)
    {
        var now = Checked(file.Path, true);
        return now == file ? now : throw new ToolException(Said("care.fail.changed", file.Path));
    }
    /// <summary>To a free name in a folder that is there. Gives the file as it is then.</summary>
    public FileTarget Move(FileTarget file, string to)
    {
        Same(file);
        var parent = Path.GetDirectoryName(to)!;
        Folder(parent, true);
        using var folder = HeldFile.Hold(parent);
        if (!parent.Equals(folder?.Path, StringComparison.OrdinalIgnoreCase)) throw new ToolException(Said("care.fail.changed", parent));
        using var held = HeldFile.ToMove(file.Path) ?? throw new ToolException(Said("tools.fail.use", file.Path));
        if (held.Id != file.Id || !file.Path.Equals(held.Path, StringComparison.OrdinalIgnoreCase)) throw new ToolException(Said("care.fail.changed", file.Path));
        if (held.MoveTo(to) is not 0 and var error)
            throw new ToolException(error switch { 80 or 183 => Said("tools.fail.taken", to), 17 => L10n.Tr("tools.fail.drive"), 5 => Said("care.fail.rights", file.Path), _ => Said("tools.fail.use", file.Path) });
        // Some drives number a file anew when it moves.
        return file with { Path = to, Id = held.Id ?? file.Id };
    }
    public FileTarget Copy(FileTarget file, string to)
    {
        Same(file);
        var parent = Path.GetDirectoryName(to)!;
        Folder(parent, true);
        using var folder = HeldFile.Hold(parent);
        if (!parent.Equals(folder?.Path, StringComparison.OrdinalIgnoreCase)) throw new ToolException(Said("care.fail.changed", parent));
        using var held = HeldFile.Hold(file.Path) ?? throw new ToolException(Said("tools.fail.use", file.Path));
        if (held.Id != file.Id || !file.Path.Equals(held.Path, StringComparison.OrdinalIgnoreCase)) throw new ToolException(Said("care.fail.changed", file.Path));
        // Windows' own copy keeps the mark that a file came from the internet.
        try { File.Copy(file.Path, to, false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ToolException(Path.Exists(to) ? Said("tools.fail.taken", to) : Said("tools.fail.use", file.Path)); }
        return pc.LookAt(to) ?? throw new ToolException(Said("care.fail.changed", to));
    }

    /// <summary>Takes one step back. False: there was nothing to take back.</summary>
    public bool Undo(FileWork work, FileStep step)
    {
        var there = pc.LookAt(step.To);
        bool isIt = there is not null && there.Path.Equals(step.To, StringComparison.OrdinalIgnoreCase) && there.Id == step.Id;
        if (work == FileWork.Copy)
        {
            if (there is null) return false;
            // The app ended right after this copy was made: whose it is can't be told any more.
            // Someone has worked on the copy since: it is theirs now.
            if (!isIt || there.Size != step.Size || there.Modified != step.Modified) throw new ToolException(Said("care.fail.changed", step.To));
            pc.Recycle(Checked(step.To, true));
            return true;
        }
        if (!isIt)
        {
            if (pc.LookAt(step.From) is { } back && back.Id == step.Id) return false; // It never went, or is back already.
            throw new ToolException(Said(there is null ? "care.fail.gone" : "care.fail.changed", step.To));
        }
        if (!step.From.Equals(step.To, StringComparison.OrdinalIgnoreCase) && Path.Exists(step.From)) throw new ToolException(Said("tools.fail.taken", step.From));
        Move(Checked(step.To, true), step.From);
        return true;
    }
}
