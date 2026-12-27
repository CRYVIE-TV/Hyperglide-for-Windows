using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Hyperglide.Assistant.Tools;

/// <summary>A file or folder held by its handle: what is checked is what is moved, whatever happens to the names meanwhile.</summary>
internal sealed partial class HeldFile : IDisposable
{
    private const uint LookOnly = 0x80, Data = 0x1, Delete = 0x10000;
    private readonly SafeFileHandle handle;
    private HeldFile(SafeFileHandle handle) => this.handle = handle;
    public void Dispose() => handle.Dispose();

    /// <summary>Nobody can rename it, nor a folder above it. Null: it is gone or in use.</summary>
    // Without the right to its data Windows wouldn't count this handle, and let others rename it.
    public static HeldFile? Hold(string path) => Open(path, LookOnly | Data, 3);
    public static HeldFile? ToMove(string path) => Open(path, LookOnly | Delete, 7);
    // The link itself, never what it leads to.
    private static HeldFile? Open(string path, uint access, uint share) => CreateFileW(path, access, share, 0, 3, 0x02200000, 0) is { IsInvalid: false } h ? new(h) : null;

    public string? Path => RealPath(handle);
    /// <summary>As in FileTarget.</summary>
    public string? Id => GetFileInformationByHandle(handle, out var i) ? $"{i.Volume:X8}-{i.IndexHigh:X8}{i.IndexLow:X8}" : null;

    public static unsafe string? RealPath(SafeFileHandle handle)
    {
        const int longest = 32768;
        var buffer = new char[longest];
        uint length;
        fixed (char* text = buffer) length = GetFinalPathNameByHandleW(handle, text, longest, 0);
        if (length is 0 or >= longest) return null;
        var path = new string(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? null : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    /// <summary>Gives it another place on the same drive and never takes that of another file. Gives Windows' error, 0 when it is done.</summary>
    public unsafe int MoveTo(string path)
    {
        // FILE_RENAME_INFO: replace (no), root (none), length, name.
        var data = new byte[20 + path.Length * 2 + 2];
        BitConverter.TryWriteBytes(data.AsSpan(16), path.Length * 2);
        MemoryMarshal.AsBytes(path.AsSpan()).CopyTo(data.AsSpan(20));
        fixed (byte* p = data) return SetFileInformationByHandle(handle, 3, p, (uint)data.Length) ? 0 : Marshal.GetLastPInvokeError();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Information { public uint Attributes, CreatedLow, CreatedHigh, ReadLow, ReadHigh, WrittenLow, WrittenHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] private static partial SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint how, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetFileInformationByHandle(SafeFileHandle file, out Information information);
    [LibraryImport("kernel32", SetLastError = true)] private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle file, char* path, uint size, uint flags);
    [LibraryImport("kernel32", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte* data, uint size);
}
