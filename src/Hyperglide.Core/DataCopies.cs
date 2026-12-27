using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
namespace Hyperglide.Core;

public enum CopyReason { Daily, Update, Asked, BeforeRestore }

/// <summary>Copies of the settings and the memory, to go back to when a change turned out bad. What is encrypted stays encrypted. The log of actions isn't part of it: it only ever grows.
/// Going back happens at the next start, before anything is read; the state left behind is copied first.</summary>
/// <param name="root">The folder of all the app's data.</param>
public sealed class DataCopies(string root, string version, Func<DateTimeOffset>? clock = null)
{
    public const int Most = 10;
    private const string About = "about.json", Pending = "restore.txt", Form = "yyyy-MM-dd HH-mm-ss";
    private static readonly string[] Files = ["settings.json", "bar.json"];
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    private string Folder => Path.Combine(root, "Backups");

    public sealed record Copy(string Name, DateTimeOffset At, string Version, CopyReason Reason);
    private sealed record Facts(DateTimeOffset At, string Version, CopyReason Reason);

    /// <summary>The newest first.</summary>
    public IReadOnlyList<Copy> All
    {
        get
        {
            var found = new List<Copy>();
            try
            {
                foreach (var folder in Directory.EnumerateDirectories(Folder))
                    try { if (JsonSerializer.Deserialize<Facts>(File.ReadAllBytes(Path.Combine(folder, About))) is { } f) found.Add(new(Path.GetFileName(folder), f.At, f.Version, f.Reason)); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { } // Unfinished.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return [.. found.OrderByDescending(c => c.At)];
        }
    }

    /// <summary>At every start: once a day, and after an update.</summary>
    public bool MakeIfDue() => All.FirstOrDefault() is not { } last ? Make(CopyReason.Daily) : last.Version != version ? Make(CopyReason.Update) : now() - last.At < TimeSpan.FromDays(1) || Make(CopyReason.Daily);

    /// <summary>False when it couldn't be made. When nothing has changed, the newest one does.</summary>
    /// <param name="spared">The name of a copy that must not make room for the new one.</param>
    public bool Make(CopyReason reason, string? spared = null)
    {
        string? folder = null;
        try
        {
            var items = Items(root);
            if (items.Count == 0) return false;
            var all = All;
            if (reason != CopyReason.Update && all.FirstOrDefault() is { } last && IsSame(Path.Combine(Folder, last.Name), items)) return true;
            var name = now().LocalDateTime.ToString(Form, CultureInfo.InvariantCulture);
            for (int i = 2; Directory.Exists(Path.Combine(Folder, name)); i++) name = now().LocalDateTime.ToString(Form, CultureInfo.InvariantCulture) + " " + i;
            folder = Path.Combine(Folder, name);
            foreach (var item in items)
            {
                var to = Path.Combine(folder, item);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                FileRetry.Run(() => File.Copy(Path.Combine(root, item), to, true));
            }
            // Last: without it the copy doesn't count.
            FileRetry.WriteThrough(Path.Combine(folder, About), JsonSerializer.SerializeToUtf8Bytes(new Facts(now(), version, reason)));
            foreach (var old in all.Where(c => c.Name != spared).Skip(all.Any(c => c.Name == spared) ? Most - 2 : Most - 1)) Directory.Delete(Path.Combine(Folder, old.Name), true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return folder is not null && File.Exists(Path.Combine(folder, About)); }
    }

    private static List<string> Items(string from)
    {
        var memory = Path.Combine(from, "Memory");
        return [.. Files.Where(f => File.Exists(Path.Combine(from, f))), .. Directory.Exists(memory) ? Directory.EnumerateFiles(memory, "*.bin").Select(f => Path.Combine("Memory", Path.GetFileName(f))) : []];
    }
    private bool IsSame(string copy, List<string> items) => Items(copy).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(items)
        && items.All(i => SHA256.HashData(File.ReadAllBytes(Path.Combine(copy, i))).AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, i)))));

    /// <summary>To be carried out by RestoreIfAsked at the next start.</summary>
    public bool AskToRestore(Copy copy)
    {
        try { File.WriteAllText(Path.Combine(Folder, Pending), copy.Name); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Before anything else reads the data. Null: nothing was asked for; false: everything stayed as it was.</summary>
    public bool? RestoreIfAsked()
    {
        var note = Path.Combine(Folder, Pending);
        try
        {
            if (!File.Exists(note)) return null;
            var name = File.ReadAllText(note).Trim();
            File.Delete(note); // First: a failure must not come back at every start.
            if (All.FirstOrDefault(c => c.Name == name) is not { } copy) return false;
            var from = Path.Combine(Folder, copy.Name);
            var back = Items(from);
            // With nothing in it, all there is now would be deleted for nothing.
            if (back.Count == 0 || !Make(CopyReason.BeforeRestore, copy.Name)) return false;
            foreach (var item in back)
            {
                var to = Path.Combine(root, item);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                FileRetry.Run(() => File.Copy(Path.Combine(from, item), to + ".new", true));
            }
            foreach (var item in back) FileRetry.Replace(Path.Combine(root, item + ".new"), Path.Combine(root, item));
            // What came later isn't part of that state; it is in the copy just made.
            foreach (var item in Items(root).Except(back, StringComparer.OrdinalIgnoreCase)) File.Delete(Path.Combine(root, item));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Takes one file out of every copy: what the user had erased must not come back.</summary>
    public void Erase(string item)
    {
        foreach (var copy in All) try { File.Delete(Path.Combine(Folder, copy.Name, item)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    public void DeleteAll()
    {
        foreach (var copy in All) try { Directory.Delete(Path.Combine(Folder, copy.Name), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
