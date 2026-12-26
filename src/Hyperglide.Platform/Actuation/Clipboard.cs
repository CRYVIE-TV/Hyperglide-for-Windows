using Windows.Win32.System.Memory;
namespace Hyperglide.Platform;

/// <summary>A copy of everything on the clipboard that can be given back.</summary>
public sealed record ClipboardSnapshot(IReadOnlyList<(uint Format, byte[] Data)> Items);

/// <summary>The text on the clipboard.</summary>
/// <param name="IsKnown">False when it couldn't be read, or comes from a password manager. Text is null when something other than text is there.</param>
/// <param name="Stamp">The clipboard's state it was read in.</param>
public sealed record ClipboardText(bool IsKnown, string? Text, uint Stamp)
{
    public override string ToString() => $"ClipboardText(known: {IsKnown})"; // Never the text: it may be logged.
}

/// <summary>The clipboard steps of a paste; tests use a private one.</summary>
public interface IClipboard
{
    uint Sequence { get; }
    Task<ClipboardText> TextAsync();
    /// <summary>Null when the content must not be replaced or can't be kept (a password manager's, or another app holds the clipboard).</summary>
    Task<ClipboardSnapshot?> SnapshotAsync();
    /// <summary>Writes text that clipboard history and monitors skip, only while the clipboard is still in the expected state.
    /// The new sequence number, or null.</summary>
    Task<uint?> WriteAsync(string text, uint expected);
    /// <summary>Gives the snapshot back unless something newer is there.</summary>
    Task<bool> RestoreAsync(ClipboardSnapshot snapshot, uint expected);
}

public sealed class SystemClipboard : IClipboard
{
    private const uint UnicodeText = 13;
    private const long MaxBytes = 256L << 20;
    // Handles that aren't plain memory; Windows makes them again from the DIB or the text beside them.
    private static readonly HashSet<uint> NotMemory = [2, 3, 9, 14, 0x80, 0x82, 0x83, 0x8E];
    private static readonly uint Excluded = PInvoke.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint IgnoredByViewers = PInvoke.RegisterClipboardFormat("Clipboard Viewer Ignore");
    private static readonly uint InHistory = PInvoke.RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint InCloud = PInvoke.RegisterClipboardFormat("CanUploadToCloudClipboard");

    // Reading may have to wait for the app that owns the content to render it, so never on the UI thread.
    private readonly WorkerThread worker = new("Hyperglide clipboard");

    public uint Sequence => PInvoke.GetClipboardSequenceNumber();

    public async Task<ClipboardText> TextAsync()
    {
        uint stamp = Sequence;
        var read = worker.Run(() => WithClipboard(() => ReadText(stamp)));
        return await Task.WhenAny(read, Task.Delay(1500)) == read && await read is { } text ? text : new(false, null, stamp);
    }

    private static unsafe ClipboardText ReadText(uint stamp)
    {
        if (PInvoke.GetClipboardSequenceNumber() != stamp || PInvoke.IsClipboardFormatAvailable(Excluded) || PInvoke.IsClipboardFormatAvailable(IgnoredByViewers)) return new(false, null, stamp);
        if (!PInvoke.IsClipboardFormatAvailable(UnicodeText)) return new(true, null, stamp);
        var handle = new HGLOBAL(PInvoke.GetClipboardData(UnicodeText).Value);
        var source = handle.IsNull ? null : PInvoke.GlobalLock(handle);
        if (source is null) return new(false, null, stamp);
        try
        {
            var size = (long)PInvoke.GlobalSize(handle);
            if (size > MaxBytes) return new(false, null, stamp);
            var text = new ReadOnlySpan<char>(source, (int)(size / sizeof(char)));
            int end = text.IndexOf('\0');
            return new(true, new string(end < 0 ? text : text[..end]), stamp);
        }
        finally { PInvoke.GlobalUnlock(handle); }
    }

    public async Task<ClipboardSnapshot?> SnapshotAsync()
    {
        var read = worker.Run(() => WithClipboard(Copy));
        return await Task.WhenAny(read, Task.Delay(3000)) == read ? await read : null;
    }
    public Task<uint?> WriteAsync(string text, uint expected) => worker.Run<uint?>(() =>
    {
        var items = new List<(uint, byte[])> { (UnicodeText, Encoding.Unicode.GetBytes(text.ReplaceLineEndings("\r\n") + "\0")), (Excluded, [0]), (IgnoredByViewers, [0]), (InHistory, new byte[4]), (InCloud, new byte[4]) };
        return Replace(items, expected);
    });
    public async Task<bool> RestoreAsync(ClipboardSnapshot snapshot, uint expected)
    {
        for (int i = 0; i < 10; i++) // Another app may hold the clipboard for longer than one try takes.
        {
            if (i > 0) await Task.Delay(100);
            if (await worker.Run(() => Replace(snapshot.Items, expected) is not null)) return true;
            if (Sequence != expected) return false;
        }
        return false;
    }

    private uint? Replace(IReadOnlyList<(uint Format, byte[] Data)> items, uint expected)
    {
        bool written = WithClipboard(() =>
        {
            if (Sequence != expected || !PInvoke.EmptyClipboard()) return false;
            bool first = true;
            foreach (var (format, data) in items)
            {
                bool put = Put(format, data);
                if (first && !put) return false;
                first = false;
            }
            return true;
        });
        return written ? Sequence : null;
    }

    private static unsafe bool Put(uint format, byte[] data)
    {
        var memory = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)Math.Max(1, data.Length));
        if (memory.IsNull) return false;
        var target = PInvoke.GlobalLock(memory);
        data.CopyTo(new Span<byte>(target, data.Length));
        PInvoke.GlobalUnlock(memory);
        if (!PInvoke.SetClipboardData(format, new HANDLE(memory.Value)).IsNull) return true; // Windows owns the memory now.
        PInvoke.GlobalFree(memory);
        return false;
    }

    private static unsafe ClipboardSnapshot? Copy()
    {
        var items = new List<(uint, byte[])>();
        long total = 0;
        for (uint format = PInvoke.EnumClipboardFormats(0); format != 0; format = PInvoke.EnumClipboardFormats(format))
        {
            if (format == Excluded || format == IgnoredByViewers) return null;
            if (NotMemory.Contains(format) || format is >= 0x300 and <= 0x3FF) continue;
            var handle = new HGLOBAL(PInvoke.GetClipboardData(format).Value);
            if (handle.IsNull) continue;
            var source = PInvoke.GlobalLock(handle);
            if (source is null) continue;
            try
            {
                var size = (long)PInvoke.GlobalSize(handle);
                if ((total += size) > MaxBytes) return null;
                var data = new Span<byte>(source, (int)size).ToArray();
                if (format == InHistory && data.Length >= 4 && BitConverter.ToInt32(data) == 0) return null;
                items.Add((format, data));
            }
            finally { PInvoke.GlobalUnlock(handle); }
        }
        return new(items);
    }

    /// <summary>Another app may hold the clipboard for a moment, so opening it is retried for up to 200 ms.</summary>
    private static T? WithClipboard<T>(Func<T?> body)
    {
        for (int i = 0; !PInvoke.OpenClipboard(default); i++)
        {
            if (i == 20) return default;
            Thread.Sleep(10);
        }
        try { return body(); }
        finally { PInvoke.CloseClipboard(); }
    }
}
