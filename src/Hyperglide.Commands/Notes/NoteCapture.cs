namespace Hyperglide.Commands;

public sealed record NoteContents(string Quote = "", byte[]? Jpeg = null);

/// <summary>These reads happen only for the corresponding explicit command. Nothing watches the clipboard.
/// captureStill: one JPEG of the screen under the pointer, or null.</summary>
public sealed class NoteCapture(AppSettings settings, ICommandClipboard clipboard, ICommandInput input, Func<Task<byte[]?>> captureStill)
{
    private const int MaxClipboardImage = 48_000_000, MaxImageSide = 2048;
    internal Func<FrontApp?> Front { get; init; } = Desktop.Front;
    internal Func<FrontApp, (string? Text, bool IsKnown)> Selected { get; init; } = Desktop.SelectedText;
    /// <summary>The focused field is readable and no password field: only then may ctrl+c be pressed.</summary>
    internal Func<FrontApp, bool> MayCopy { get; init; } = app => Desktop.Focused(app) is { } e && Desktop.Security(e) == FieldSecurity.NotSecure;
    internal TimeSpan CopyWait { get; init; } = TimeSpan.FromMilliseconds(700);

    public async Task<NoteContents> ReadAsync(NoteKind kind, CancellationToken cancel = default)
    {
        switch (kind)
        {
            case NoteKind.Clipboard: return await FromClipboardAsync(clipboard);
            case NoteKind.Selection: return new(await SelectionAsync(cancel) ?? throw new NoteException(NoteError.NoSelection));
            case NoteKind.Screen:
                if (settings.ScreenshotPolicy == ScreenshotPolicy.Never) throw new NoteException(NoteError.Disabled);
                var bytes = await captureStill();
                if (settings.ScreenshotPolicy == ScreenshotPolicy.Never) throw new NoteException(NoteError.Disabled);
                return new(Jpeg: bytes is { Length: > 0 } ? bytes : throw new NoteException(NoteError.NoScreenshot));
            default: return new();
        }
    }

    private async Task<string?> SelectionAsync(CancellationToken cancel)
    {
        FrontApp? app = null;
        // The bar gives the keyboard back when the command starts; that may take a moment.
        for (int i = 0; i < 10 && (app = Front()) is not { HasKeyboard: true }; i++) await Task.Delay(50, cancel);
        if (app is not { HasKeyboard: true }) return null;
        var (text, known) = await Task.Run(() => Selected(app), cancel);
        if (text is null && !known) text = await CopiedAsync(app, cancel);
        return string.IsNullOrWhiteSpace(text) || Front()?.Pid != app.Pid ? null : text.Trim();
    }

    /// <summary>For apps that don't tell their selection: ctrl+c, and the user's clipboard back right after. Never in a terminal,
    /// where it stops the running program.</summary>
    private async Task<string?> CopiedAsync(FrontApp app, CancellationToken cancel)
    {
        if (FrontApp.IsTerminalApp(app.AppId, app.WindowClass) || !await Task.Run(() => MayCopy(app), cancel)) return null;
        uint version = clipboard.Sequence;
        var saved = await clipboard.ReadAsync();
        cancel.ThrowIfCancellationRequested();
        if (saved is null || ClipboardFormats.IsProtected(saved) || clipboard.Sequence != version || Front() is not { HasKeyboard: true } now || now.Window != app.Window
            || !input.Send(CommandKeys.Copy)) return null;
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (clipboard.Sequence == version && waiting.Elapsed < CopyWait) await Task.Delay(20, CancellationToken.None);
        if (clipboard.Sequence == version) return null;
        await Task.Delay(60, CancellationToken.None); // Apps write their formats one after another.
        uint copied = clipboard.Sequence;
        var items = await clipboard.ReadAsync();
        await clipboard.GiveBackAsync(saved, copied);
        cancel.ThrowIfCancellationRequested();
        return items is null || ClipboardFormats.IsProtected(items) ? null : ClipboardFormats.TextOf(items);
    }

    public static async Task<NoteContents> FromClipboardAsync(ICommandClipboard clipboard)
    {
        uint version = clipboard.Sequence;
        var items = await clipboard.ReadAsync() ?? throw new NoteException(NoteError.NoClipboard);
        if (ClipboardFormats.IsProtected(items)) throw new NoteException(NoteError.Restricted);
        if (version != clipboard.Sequence || items.Any(i => i.Format == ClipboardFormats.Files)) throw new NoteException(NoteError.NoClipboard);
        if (ClipboardFormats.TextOf(items)?.ReplaceLineEndings("\n").Trim() is { Length: > 0 } text) return new(text);
        foreach (uint format in new[] { ClipboardFormats.Png, ClipboardFormats.PngMime, ClipboardFormats.Jpeg, ClipboardFormats.JpegMime, ClipboardFormats.DibV5, ClipboardFormats.Dib })
        {
            if (items.FirstOrDefault(i => i.Format == format) is not { } item) continue;
            if (item.Data.Length > MaxClipboardImage) throw new NoteException(NoteError.TooLarge);
            var jpeg = await Task.Run(() => (format is ClipboardFormats.Dib or ClipboardFormats.DibV5 ? Images.FromDib(item.Data) : item.Data) is { } file ? Images.Jpeg(file, MaxImageSide) : null);
            if (jpeg is not null) return new(Jpeg: jpeg);
        }
        throw new NoteException(NoteError.NoClipboard);
    }

    /// <summary>What copying a note puts on the clipboard.</summary>
    public static IReadOnlyList<ClipboardItem> ItemsFor(ClipNote note, byte[]? image)
    {
        if (!note.HasImage) return note.Text.Length > 0 ? [ClipboardFormats.Text(note.Text)] : throw new NoteException(NoteError.Empty);
        if (image is null || Images.Png(image, int.MaxValue) is not { } png || Images.DibItem(image) is not { } dib) throw new NoteException(NoteError.MissingImage);
        return [new(ClipboardFormats.Png, png), dib];
    }
}
