using System.Runtime.InteropServices;
using System.Text;
namespace Hyperglide.Commands;

public sealed record ClipboardItem(uint Format, byte[] Data);

/// <summary>The clipboard as local commands use it. The app needs only SystemClipboard; tests pass a private one.</summary>
public interface ICommandClipboard
{
    /// <summary>Changes with every change of the content.</summary>
    uint Sequence { get; }
    /// <summary>A copy of everything there, read off the UI thread. Null when it can't be read or kept.</summary>
    Task<IReadOnlyList<ClipboardItem>?> ReadAsync();
    /// <summary>Replaces the content, with expected only while the clipboard is still in that state. Stamp is the state afterwards,
    /// also when it was emptied but didn't take the items.</summary>
    ClipboardWrite Write(IReadOnlyList<ClipboardItem> items, uint? expected = null);
    /// <summary>The clipboard holds exactly these bytes in this format.</summary>
    bool Holds(ClipboardItem item);
}
/// <summary>Changed is false when nothing was touched.</summary>
public readonly record struct ClipboardWrite(uint Stamp, bool Changed, bool Written);

public static class ClipboardReturn
{
    internal const int Tries = 10;
    internal static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    /// <summary>Gives the user's content back while the clipboard is in the state stamp, also when another app holds it for a while.
    /// False only when it was lost; something newer there is no loss.</summary>
    public static async Task<bool> GiveBackAsync(this ICommandClipboard board, IReadOnlyList<ClipboardItem> saved, uint stamp)
    {
        for (int i = 0; i < Tries; i++)
        {
            if (i > 0) await Task.Delay(Pause);
            if (board.Sequence != stamp) return true;
            var back = board.Write(saved, stamp);
            if (back.Written) return true;
            if (back.Changed) stamp = back.Stamp; // Emptied, but it didn't take the content.
        }
        return false;
    }
}

public static class ClipboardFormats
{
    public const uint Dib = 8, UnicodeText = 13, Files = 15, DibV5 = 17;
    public static readonly uint Png = Register("PNG"), Jpeg = Register("JFIF"), JpegMime = Register("image/jpeg"), PngMime = Register("image/png");
    /// <summary>Marks what Hyperglide itself put there for a paste.</summary>
    internal static readonly uint Marker = Register("Hyperglide Shelf Paste");
    internal static readonly uint Excluded = Register("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint Ignored = Register("Clipboard Viewer Ignore"), InHistory = Register("CanIncludeInClipboardHistory"), InCloud = Register("CanUploadToCloudClipboard");
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    private static uint Register(string name) => RegisterClipboardFormatW(name);

    /// <summary>A password manager's content or something meant for a moment only. It is neither saved nor replaced.</summary>
    public static bool IsProtected(IReadOnlyList<ClipboardItem> items) => items.Any(i => i.Format == Excluded || i.Format == Ignored
        || i.Format == InHistory && i.Data.Length >= 4 && BitConverter.ToInt32(i.Data) == 0);
    /// <summary>Keeps a temporary content out of the clipboard history, the cloud and clipboard monitors.</summary>
    internal static IEnumerable<ClipboardItem> Private => [new(Excluded, [0]), new(InHistory, new byte[4]), new(InCloud, new byte[4])];

    public static ClipboardItem Text(string text) => new(UnicodeText, Encoding.Unicode.GetBytes(text.ReplaceLineEndings("\r\n") + "\0"));
    public static string? TextOf(IReadOnlyList<ClipboardItem> items)
    {
        if (items.FirstOrDefault(i => i.Format == UnicodeText) is not { } item) return null;
        var text = Encoding.Unicode.GetString(item.Data);
        int end = text.IndexOf('\0');
        return end < 0 ? text : text[..end];
    }
}

public sealed class SystemClipboard : ICommandClipboard
{
    private const long MaxBytes = 256L << 20;
    // Handles that aren't plain memory; Windows makes them again from the DIB or the text beside them.
    private static readonly HashSet<uint> NotMemory = [2, 3, 9, 14, 0x80, 0x82, 0x83, 0x8E];
    private readonly Lock gate = new();

    public uint Sequence => GetClipboardSequenceNumber();

    public async Task<IReadOnlyList<ClipboardItem>?> ReadAsync()
    {
        // The app that owns the content may have to render it first, or hang.
        var read = Task.Run(() => { lock (gate) return Open(Copy); });
        return await Task.WhenAny(read, Task.Delay(3000)) == read ? await read : null;
    }

    public ClipboardWrite Write(IReadOnlyList<ClipboardItem> items, uint? expected = null)
    {
        if (!gate.TryEnter(500)) return new(Sequence, false, false);
        try
        {
            bool changed = false;
            bool written = Open(() =>
            {
                if (expected is { } e && Sequence != e || !EmptyClipboard()) return false;
                changed = true;
                return items.All(Put);
            });
            return new(Sequence, changed, written);
        }
        finally { gate.Exit(); }
    }

    public bool Holds(ClipboardItem item)
    {
        if (!gate.TryEnter(500)) return false;
        try { return Open(() => Get(item.Format) is { } data && data.AsSpan().StartsWith(item.Data)); }
        finally { gate.Exit(); }
    }

    private static IReadOnlyList<ClipboardItem>? Copy()
    {
        var items = new List<ClipboardItem>();
        long total = 0;
        bool any = false;
        for (uint format = EnumClipboardFormats(0); format != 0; format = EnumClipboardFormats(format))
        {
            if (NotMemory.Contains(format) || format is >= 0x300 and <= 0x3FF) continue;
            any = true;
            if (Get(format) is not { } data) continue;
            if ((total += data.Length) > MaxBytes) return null;
            items.Add(new(format, data));
        }
        return any && items.Count == 0 ? null : items;
    }

    private static byte[]? Get(uint format)
    {
        nint handle = GetClipboardData(format), source = handle == 0 ? 0 : GlobalLock(handle);
        if (source == 0) return null;
        try
        {
            var size = (long)GlobalSize(handle);
            if (size > MaxBytes) return null;
            var data = new byte[size];
            Marshal.Copy(source, data, 0, data.Length);
            return data;
        }
        finally { GlobalUnlock(handle); }
    }

    private static bool Put(ClipboardItem item)
    {
        nint memory = GlobalAlloc(2, (nuint)Math.Max(1, item.Data.Length));
        if (memory == 0) return false;
        Marshal.Copy(item.Data, 0, GlobalLock(memory), item.Data.Length);
        GlobalUnlock(memory);
        if (SetClipboardData(item.Format, memory) != 0) return true; // Windows owns the memory now.
        GlobalFree(memory);
        return false;
    }

    /// <summary>Another app may hold the clipboard for a moment, so opening it is retried for up to 200 ms.</summary>
    private static T? Open<T>(Func<T?> body)
    {
        for (int i = 0; !OpenClipboard(0); i++)
        {
            if (i == 20) return default;
            Thread.Sleep(10);
        }
        try { return body(); }
        finally { CloseClipboard(); }
    }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
