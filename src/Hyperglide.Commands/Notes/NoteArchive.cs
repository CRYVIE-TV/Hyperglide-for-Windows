using System.Runtime.InteropServices;
namespace Hyperglide.Commands;

/// <summary>One private folder per note. The list reads text only. Publishing or removing a note is one move.
/// Any thread; one operation runs at a time.</summary>
public sealed class NoteArchive(string? root = null, Action<string>? recycle = null)
{
    public const int MaxTextBytes = 256_000, MaxImageBytes = 16_000_000;
    public string Root { get; } = root ?? Path.Combine(ProductName.DataFolder, "Notes");
    private readonly Action<string> recycle = recycle ?? RecycleBin.Move;
    private readonly Lock gate = new();
    private NoteInsertion? pending;

    public string Folder(Guid id) => Path.Combine(Root, id.ToString().ToUpperInvariant());
    private string ImagePath(Guid id) => Path.Combine(Folder(id), "image.jpg");

    private Task<T> Run<T>(Func<T> work, CancellationToken cancel = default) => Task.Run(() => { lock (gate) { cancel.ThrowIfCancellationRequested(); return work(); } }, cancel);

    /// <summary>From the newest. With requireComplete an unreadable entry throws: it could shift the numbers.</summary>
    public Task<IReadOnlyList<ClipNote>> ListAsync(bool requireComplete = false, CancellationToken cancel = default) => Run(() => List(requireComplete), cancel);

    private IReadOnlyList<ClipNote> List(bool requireComplete)
    {
        if (!Directory.Exists(Root)) return [];
        var notes = new List<ClipNote>();
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "D", out var id)) continue;
            byte[]? data = null;
            try { data = File.ReadAllBytes(Path.Combine(folder, "note.json")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (data is not null && ClipNote.FromJson(data) is { } note && note.Id == id) notes.Add(note);
            else if (requireComplete) throw new NoteException(NoteError.Unreadable);
        }
        // Equal dates get a fixed order so two reads number them alike; Resolve still refuses to pick one of them.
        return [.. notes.OrderByDescending(n => n.Created).ThenBy(n => n.Id.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>Number first, so a search in the window and a spoken command always refer to the same entry.</summary>
    public static IReadOnlyList<ShelfRow> Numbered(IReadOnlyList<ClipNote> notes)
    {
        int images = 0;
        return [.. notes.Select((note, i) => { if (note.HasImage) images++; return new ShelfRow(i + 1, note.HasImage ? images : i + 1 - images, note); })];
    }

    /// <summary>Never substitutes another entry for a missing, unreadable or unsuitable one.</summary>
    public static ShelfRow Resolve(IReadOnlyList<ClipNote> entries, int position, NoteContent content = NoteContent.Entry, NoteScope scope = NoteScope.All)
    {
        if (entries.Count == 0) throw new NoteException(NoteError.NoNote);
        if (position <= 0) throw new NoteException(NoteError.Position);
        var match = Numbered(entries).FirstOrDefault(r => scope.Includes(r.Note) && (scope == NoteScope.All ? r.Position : r.TypePosition) == position);
        if (match is null)
            throw new NoteException(entries.Any(e => scope.Includes(e)) ? NoteError.Position : scope == NoteScope.Images ? NoteError.NoImages : NoteError.NoTexts);
        if (entries.Any(e => e.Id != match.Note.Id && e.Created == match.Note.Created)) throw new NoteException(NoteError.Unreadable);
        if (content is NoteContent.Image or NoteContent.ImageWithCaption && !match.Note.HasImage) throw new NoteException(NoteError.MissingImage);
        if (content == NoteContent.ImageWithCaption && !match.Note.HasCaption) throw new NoteException(NoteError.MissingCaption);
        if (content == NoteContent.Text && match.Note.HasImage) throw new NoteException(NoteError.TextOnly);
        return match;
    }

    public Task<ShelfRow> ResolvedEntryAsync(int position, NoteContent content = NoteContent.Entry, NoteScope scope = NoteScope.All, CancellationToken cancel = default) =>
        Run(() => Resolve(List(true), position, content, scope), cancel);

    /// <summary>The one right to paste or copy exactly this row. Any later change of the archive withdraws it.</summary>
    public Task<NoteInsertion> PrepareInsertionAsync(ShelfRow expected, CancellationToken cancel = default) => Run(() =>
    {
        if (Resolve(List(true), expected.Position) != expected) throw new NoteException(NoteError.Unreadable);
        pending?.Invalidate();
        return pending = new NoteInsertion();
    }, cancel);

    /// <summary>A new note needs its image; an existing one keeps its image and only its text is replaced. Cancelled before it
    /// starts, it writes nothing.</summary>
    public Task SaveAsync(ClipNote note, byte[]? image = null, CancellationToken cancel = default) => Run(() =>
    {
        if (note.Caption.Length == 0 && note.Quote.Length == 0 && !note.HasImage) throw new NoteException(NoteError.Empty);
        if (System.Text.Encoding.UTF8.GetByteCount(note.Caption) + System.Text.Encoding.UTF8.GetByteCount(note.Quote) > MaxTextBytes
            || image?.Length > MaxImageBytes) throw new NoteException(NoteError.TooLarge);
        var destination = Folder(note.Id);
        var json = note.ToJson();
        if (Directory.Exists(destination))
        {
            if (image is not null || note.HasImage && !File.Exists(ImagePath(note.Id))) throw new NoteException(NoteError.MissingImage);
            pending?.Invalidate();
            var temporary = Path.Combine(destination, "note.json.tmp");
            FileRetry.WriteThrough(temporary, json);
            Move(() => File.Move(temporary, Path.Combine(destination, "note.json"), true));
            return true;
        }
        if (note.HasImage != image is { Length: > 0 }) throw new NoteException(NoteError.MissingImage);
        Directory.CreateDirectory(Root);
        var staging = Path.Combine(Root, "." + Guid.NewGuid());
        Directory.CreateDirectory(staging);
        try
        {
            FileRetry.WriteThrough(Path.Combine(staging, "note.json"), json);
            if (image is not null) File.WriteAllBytes(Path.Combine(staging, "image.jpg"), image);
            pending?.Invalidate();
            Move(() => Directory.Move(staging, destination));
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        return true;
    }, cancel);

    /// <summary>An antivirus or the search indexer may hold a file just written for a moment.</summary>
    private static void Move(Action move)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { move(); return; }
            catch (Exception e) when (attempt < 20 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(25); }
        }
    }

    /// <summary>The archived image. Its size is checked before it is read into memory.</summary>
    public Task<byte[]> ImageAsync(Guid id, int maxBytes = MaxImageBytes, CancellationToken cancel = default) => Run(() =>
    {
        try
        {
            if (new FileInfo(ImagePath(id)) is { Exists: true, Length: > 0 } file && file.Length <= maxBytes && File.ReadAllBytes(file.FullName) is { Length: > 0 } data
                && data.Length <= maxBytes) return data;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        throw new NoteException(NoteError.MissingImage);
    }, cancel);

    public Task TrashAsync(Guid id) => Run(() => { pending?.Invalidate(); recycle(Folder(id)); return true; });
}

/// <summary>Serializes the start of one synchronous paste or write with edits of the archive, never the wait for its result.</summary>
public sealed class NoteInsertion
{
    private readonly Lock gate = new();
    private bool valid = true;
    internal void Invalidate() { lock (gate) valid = false; }

    /// <summary>Runs write at most once, and only while the archive is unchanged.</summary>
    public bool Perform(Func<bool> write, CancellationToken cancel = default)
    {
        lock (gate)
        {
            if (!valid || cancel.IsCancellationRequested) return false;
            valid = false;
            return write();
        }
    }
}

internal static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Operation
    {
        public nint Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        public int Aborted;
        public nint Mappings;
        public string? Title;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref Operation operation);

    /// <summary>Moves a folder to the Recycle Bin without asking. Throws when it is still there afterwards.</summary>
    public static void Move(string folder)
    {
        // Delete with undo; silent, no questions and no error windows.
        var operation = new Operation { Function = 3, From = folder + "\0", Flags = 0x40 | 0x10 | 0x4 | 0x400 };
        int result = SHFileOperationW(ref operation);
        if (result != 0 || operation.Aborted != 0 || Directory.Exists(folder)) throw new IOException(L10n.Tr("notes.error.recycle"));
    }
}
