using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Core;

/// <summary>What the user and the assistant said to each other, kept on this PC so a new conversation can pick up from there. Never what
/// was on the screen. One encrypted file; one that can't be read counts as empty. UI thread.</summary>
/// <param name="service">Whom the conversation is held with: what one service was told is never passed on to another.</param>
public sealed partial class ConversationMemory(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect, Func<bool> isOn, Func<string> service, Func<DateTimeOffset>? clock = null)
{
    private const int MostLines = 600, LongestLine = 600, RecalledLines = 60, RecalledLetters = 7000;
    private static readonly TimeSpan Kept = TimeSpan.FromDays(60);
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    private List<Line>? lines;

    internal sealed record Line(DateTimeOffset At, bool User, string Text, string Service);

    /// <summary>Said near a secret, a line isn't kept at all; long numbers (cards, accounts) are left out of the others.</summary>
    [GeneratedRegex(@"has[lł]|passw|passphrase|passcode|\bpin\w{0,3}\b|\bcv[vc]2?\b|\btoken|klucz\w* (?:api|prywatn)|api.?key|private key|\bsecrets?\b|\bsekret(?!ar)|\bkod\w*\W+(?:\w+\W+){0,3}?\d|\bkod\w* (?:sms|blik|weryfik|dost[eę]p|jednoraz)|\bblik|one.time code|verification code", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();
    [GeneratedRegex(@"\d(?:[ -]?\d){8,}")] private static partial Regex LongNumber();

    public static bool HoldsSecret(string text) => Secret().IsMatch(text) || LongNumber().IsMatch(text);
    /// <summary>What may be kept of a text.</summary>
    public static string WithoutSecrets(string text) => Secret().IsMatch(text) ? "[not kept: it mentioned a secret]" : LongNumber().Replace(text, "[number]");

    /// <summary>For a line that others might hear: without the sentences about secrets, and without long numbers.</summary>
    public static string ForOpenLine(string text, string leftOut)
    {
        if (Secret().IsMatch(text))
        {
            var kept = Sentence().Split(text).Where(s => !Secret().IsMatch(s)).ToList();
            text = string.Join(' ', kept).Trim();
            text = text.Length == 0 || Secret().IsMatch(text) ? leftOut : text + " " + leftOut;
        }
        return Address().Replace(LongNumber().Replace(text, "…"), "…");
    }
    [GeneratedRegex(@"(?<=[.!?…])\s+|\n+")] private static partial Regex Sentence();
    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")] private static partial Regex Address();

    /// <summary>Not kept while the file is only held by another program: the next line would then be written over all that is in it.</summary>
    private List<Line> Lines => lines ?? (Load() is { } read ? lines = read : unsaved);
    private readonly List<Line> unsaved = [];
    public bool IsEmpty => Lines.Count == 0;

    public void Heard(string text) => Add(true, text);
    public void Said(string text) => Add(false, text);

    private void Add(bool user, string text)
    {
        text = text.Trim();
        if (!isOn() || text.Length == 0) return;
        text = WithoutSecrets(text);
        if (text.Length > LongestLine) text = text[..LongestLine] + "…";
        // A request an instant command could not carry out starts again as a task.
        if (user && Lines is [.., { User: true } last] && last.Text == text && now() - last.At < TimeSpan.FromMinutes(1)) return;
        var all = Lines;
        if (lines is not null && unsaved.Count > 0) { all.AddRange(unsaved); unsaved.Clear(); }
        all.Add(new(now(), user, text, service()));
        Trim(all);
        if (lines is not null) Save();
    }

    private void Trim(List<Line> all)
    {
        all.RemoveAll(l => now() - l.At > Kept);
        if (all.Count > MostLines) all.RemoveRange(0, all.Count - MostLines);
    }

    /// <summary>The latest lines with this service, oldest first, for the first message of a new conversation; null when there are none.</summary>
    /// <param name="instruction">The request that is about to go out: it was already noted.</param>
    public string? Recall(string instruction)
    {
        if (!isOn()) return null;
        var with = service();
        var mine = Lines.Where(l => l.Service == with && now() - l.At <= Kept).ToList();
        if (mine is [.., { User: true } last] && (last.Text == instruction.Trim() || last.Text.StartsWith('['))) mine.RemoveAt(mine.Count - 1);
        var picked = new List<string>();
        int letters = 0;
        foreach (var line in Enumerable.Reverse(mine).Take(RecalledLines))
        {
            var text = $"{line.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} {(line.User ? "User" : "You")}: {line.Text.ReplaceLineEndings(" ").Replace('<', '‹').Replace('>', '›')}";
            if ((letters += text.Length) > RecalledLetters) break;
            picked.Insert(0, text);
        }
        return picked.Count == 0 ? null : string.Join('\n', picked);
    }

    public void Forget()
    {
        lines = [];
        unsaved.Clear();
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Save(); }
    }

    /// <summary>Null when the file is there but can't be read now.</summary>
    private List<Line>? Load()
    {
        try
        {
            var all = JsonSerializer.Deserialize<List<Line>>(unprotect(FileRetry.Run(() => File.ReadAllBytes(path)))) ?? [];
            Trim(all);
            return all;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException or System.Security.Cryptography.CryptographicException or NotSupportedException) { return []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var next = path + ".new";
            FileRetry.WriteThrough(next, protect(JsonSerializer.SerializeToUtf8Bytes(Lines)));
            File.Move(next, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { } // Remembered until the app ends.
    }
}
