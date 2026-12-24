namespace Hyperglide.Commands;

/// <summary>The clipboard steps of a paste into T3 Code.</summary>
internal static class T3Clipboard
{
    internal static TimeSpan ImageWait = TimeSpan.FromMilliseconds(1200);

    /// <summary>Copies text for the user to paste, with expected only while the clipboard is still in that state.</summary>
    public static bool Copy(string text, ICommandClipboard board, uint? expected) => board.Write([ClipboardFormats.Text(text)], expected).Written;

    /// <summary>Holds the image on the clipboard while paste runs, then gives the user's content back. ready is the last look at T3;
    /// after it nothing is awaited until the paste.</summary>
    public static async Task WithImageAsync(byte[] png, ICommandClipboard board, Func<bool> ready, Action paste, CancellationToken cancel)
    {
        uint version = board.Sequence;
        var saved = await board.ReadAsync() ?? throw new NoteException(NoteError.Copy);
        if (ClipboardFormats.IsProtected(saved)) throw new NoteException(NoteError.Restricted);
        cancel.ThrowIfCancellationRequested();
        var item = new ClipboardItem(ClipboardFormats.Png, png);
        var write = board.Write([item, .. ClipboardFormats.Private], version);
        if (!write.Changed) throw new NoteException(NoteError.Copy);
        try
        {
            if (!write.Written) throw new NoteException(NoteError.Copy);
            if (!ready() || cancel.IsCancellationRequested || board.Sequence != write.Stamp || !board.Holds(item)) throw new T3Exception(T3Error.ShelfFieldUnavailable);
            paste();
            await Task.Delay(ImageWait, CancellationToken.None); // Once sent, T3 gets its time even when the request is stopped.
        }
        finally { await board.GiveBackAsync(saved, write.Stamp); }
    }
}
