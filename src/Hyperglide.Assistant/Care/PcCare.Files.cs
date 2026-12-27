using System.IO.Enumeration;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
namespace Hyperglide.Assistant.Care;

// Files: finding them, and moving them to the Recycle Bin, never anything else.
internal sealed partial class PcCare
{
    public const long Big = 100_000_000, BigForOld = 20_000_000;
    private const int MostFiles = 400_000, MostSeconds = 40, Shown = 25;

    private CarePlaces? places;
    /// <summary>Made off the UI thread: a sleeping disk takes its time.</summary>
    public CarePlaces Places => places ??= MakePlaces();
    private static CarePlaces MakePlaces()
    {
        static string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var profile = Of(Environment.SpecialFolder.UserProfile);
        string downloads = SHGetKnownFolderPath(new("374DE290-123F-4565-9164-39C4925E467B"), 0, 0, out var path) == 0 ? path : Path.Combine(profile, "Downloads");
        // The files are judged by their real paths, so folders moved elsewhere behind a link must be known by theirs too.
        static string Real(string folder) => Find(folder)?.Path ?? folder;
        return new(Real(profile),
            [.. new[] { Of(Environment.SpecialFolder.Windows), Of(Environment.SpecialFolder.ProgramFiles), Of(Environment.SpecialFolder.ProgramFilesX86), Of(Environment.SpecialFolder.CommonApplicationData),
                Of(Environment.SpecialFolder.LocalApplicationData), Of(Environment.SpecialFolder.ApplicationData), Path.GetFullPath(ProductName.DataFolder), AppContext.BaseDirectory }.Where(f => f.Length > 0).SelectMany(f => new[] { f, Real(f) }).Distinct()],
            [.. new[] { Of(Environment.SpecialFolder.DesktopDirectory), downloads, Of(Environment.SpecialFolder.MyDocuments), Of(Environment.SpecialFolder.MyPictures), Of(Environment.SpecialFolder.MyVideos), Of(Environment.SpecialFolder.MyMusic) }
                .Where(f => f.Length > 0).Select(Real).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    public bool HasPrograms(string folder)
    {
        try { return Directory.EnumerateFiles(folder).Any(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; } // Not known: not touched.
    }

    public BigFiles FindBigFiles(IReadOnlyList<string> folders, DateTime oldBefore, CancellationToken cancel)
    {
        var found = new List<FoundFile>();
        int seen = 0;
        long end = Environment.TickCount64 + MostSeconds * 1000L;
        bool isPartial = false;
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };
        foreach (var folder in folders.Where(f => !folders.Any(o => o != f && CareRules.IsIn(f, o))))
        {
            var files = new FileSystemEnumerable<FoundFile>(folder, (ref FileSystemEntry e) => new(e.ToFullPath(), e.Length, e.LastWriteTimeUtc.LocalDateTime), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) =>
                {
                    cancel.ThrowIfCancellationRequested();
                    if (e.IsDirectory || isPartial) return false;
                    if (++seen >= MostFiles || (seen & 255) == 0 && Environment.TickCount64 > end) isPartial = true;
                    return e.Length >= BigForOld && !CareRules.IsOnlyInCloud(e.Attributes);
                },
                // A link may lead anywhere, also in a circle.
                ShouldRecursePredicate = (ref FileSystemEntry e) => !isPartial && !CareRules.IsOnlyInCloud(e.Attributes) && !(e.Attributes.HasFlag(FileAttributes.ReparsePoint) && IsLink(e.ToFullPath())) && !e.FileName.StartsWith(".") && !CareRules.IsForbidden(e.ToFullPath(), Places),
            };
            try { found.AddRange(files); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return new([.. found.Where(f => f.Size >= Big).OrderByDescending(f => f.Size).Take(Shown)], [.. found.Where(f => f.Modified < oldBefore).OrderByDescending(f => f.Size).Take(Shown)], seen, isPartial);
    }

    /// <summary>A folder kept in step with a cloud has the same mark, but it leads nowhere else.</summary>
    internal static bool IsLink(string folder)
    {
        try { return new DirectoryInfo(folder).LinkTarget is not null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    public FileTarget? LookAt(string path) => Find(path);
    private static FileTarget? Find(string path)
    {
        // Only with a drive: \\server, //server and \??\UNC would already sign in to another computer.
        if (path is not [_, ':', '\\' or '/', ..] || !char.IsAsciiLetter(path[0])) return null;
        using var handle = OpenFile(path);
        return handle.IsInvalid ? null : Try(() => Look(handle, new FileInfo(path).LinkTarget is not null));
    }
    // Only its data about itself, and nobody is kept from it. Folders too.
    private static SafeFileHandle OpenFile(string path, uint access = 0x80) => CreateFileW(path, access, 7, 0, 3, 0x02000000, 0);
    private static FileTarget? Look(SafeFileHandle handle, bool isLink) => RealPath(handle) is { } real && GetFileInformationByHandle(handle, out var i)
        ? new(real, $"{i.Volume:X8}-{i.IndexHigh:X8}{i.IndexLow:X8}", (long)i.SizeHigh << 32 | i.SizeLow, DateTime.FromFileTimeUtc((long)i.WrittenHigh << 32 | i.WrittenLow), (FileAttributes)i.Attributes, isLink) : null;
    private static unsafe string? RealPath(SafeFileHandle handle)
    {
        const int longest = 32768;
        var buffer = new char[longest];
        uint length;
        fixed (char* text = buffer) length = GetFinalPathNameByHandleW(handle, text, longest, 0);
        if (length is 0 or >= longest) return null;
        var path = new string(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? null : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    public long? BinRoom(string path) => Try<long?>(() =>
    {
        // What doesn't fit, or a drive without a bin, Windows would erase for good.
        const string explorer = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        foreach (var policies in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = policies.OpenSubKey(explorer);
            if (key?.GetValue("NoRecycleFiles") is int and not 0) return null;
        }
        if (VolumeOf(path) is not { Length: 3 } root || new DriveInfo(root).DriveType != DriveType.Fixed) return null;
        if (VolumeName(root) is not { } name || name.IndexOf('{') is var from && from < 0) return null;
        using var bin = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + name[from..].TrimEnd('\\'));
        if (bin?.GetValue("MaxCapacity") is not int megabytes || bin.GetValue("NukeOnDelete") is not 0) return null;
        var info = new BinInfo { Size = (uint)Marshal.SizeOf<BinInfo>() };
        return SHQueryRecycleBinW(root, ref info) == 0 ? Math.Max(0, (long)(uint)megabytes * 1024 * 1024 - info.Bytes) : null;
    });
    private static unsafe string? VolumeOf(string path) { var b = new char[1024]; fixed (char* p = b) return GetVolumePathNameW(path, p, 1024) ? new(p) : null; }
    private static unsafe string? VolumeName(string root) { var b = new char[64]; fixed (char* p = b) return GetVolumeNameForVolumeMountPointW(root, p, 64) ? new(p) : null; }

    public void Recycle(FileTarget file)
    {
        // While it is held no folder above it can be renamed or replaced by a link.
        using var handle = OpenFile(file.Path);
        if (handle.IsInvalid || Look(handle, false) is not { } now || now != file with { IsLink = false }) throw new ToolException(L10n.Format("care.fail.changed", file.Path));
        if (BinRoom(file.Path) is not { } room || room < file.Size) throw new ToolException(L10n.Format("care.no.bin", file.Path));
        // What is in use or not ours to delete would make the shell open a window and wait for an answer.
        using (var mayDelete = OpenFile(file.Path, 0x10000))
            if (mayDelete.IsInvalid) throw new ToolException(L10n.Format(Marshal.GetLastPInvokeError() == 5 ? "care.fail.rights" : "care.fail.recycle", file.Path));
        // ALLOWUNDO | NOCONFIRMATION | SILENT | WANTNUKEWARNING: should Windows want to erase it after all, it asks the user first.
        var operation = new Operation { Function = 3, From = file.Path + "\0\0", Flags = 0x40 | 0x10 | 0x4 | 0x4000 };
        int result = SHFileOperationW(ref operation);
        if (result != 0 || operation.Aborted != 0 || File.Exists(file.Path)) throw new ToolException(L10n.Format("care.fail.recycle", file.Path));
        // The handle went along: it tells where the file is now.
        if (RealPath(handle)?.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) != true) throw new ToolException(L10n.Format("care.fail.notinbin", file.Path));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Operation { public nint Window; public uint Function; public string From; public string? To; public ushort Flags; public int Aborted; public nint Mappings; public string? Title; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BinInfo { public uint Size; public long Bytes, Items; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation { public uint Attributes, CreatedLow, CreatedHigh, ReadLow, ReadHigh, WrittenLow, WrittenHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHFileOperationW(ref Operation operation);
    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHQueryRecycleBinW(string root, ref BinInfo info);
    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out string path);
    [LibraryImport("kernel32", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
    [LibraryImport("kernel32", SetLastError = true)] private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle file, char* path, uint size, uint flags);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool GetVolumePathNameW(string path, char* root, uint size);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool GetVolumeNameForVolumeMountPointW(string root, char* name, uint size);
}
