namespace Hyperglide.Backends;

/// <summary>The state of a file from its metadata alone, without opening it. A hint, not proof: different marks mean a change
/// (a sign-in, a sign-out or just a renewed token), equal ones only that none shows. In memory only.</summary>
public readonly record struct FileMark
{
    private enum State { Unknown, Absent, Present }
    private readonly State state;
    private readonly long size, written, created;

    /// <summary>The file can't be looked at, so nothing says it is still the same.</summary>
    public bool IsUnknown => state == State.Unknown;
    public bool IsAbsent => state == State.Absent;

    public FileMark(string path)
    {
        try
        {
            FileSystemInfo info = new FileInfo(path);
            _ = File.GetAttributes(path); // Tells "not there" from "no access".
            if (info.LinkTarget is not null) info = info.ResolveLinkTarget(true) ?? info;
            (state, size, written, created) = (State.Present, info is FileInfo { Exists: true } f ? f.Length : -1, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { state = State.Absent; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { state = State.Unknown; }
    }

    public bool IsSameAs(FileMark other) => !IsUnknown && this == other;
}
