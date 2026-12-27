using System.Globalization;
using System.Text.Json;
namespace Hyperglide.Core;

public enum LogKind { Asked, Step, Question, Approved, Declined, Ordered, Failed, Done, TaskFailed, Stopped, Command, Phone, Notice, Memory, Copy, Halted, Resumed, Refused, Tool, Care, Schedule, Report, LongTask, Check, Procedure, Background, Goal, Trial, Improvement, Limit }

/// <summary>All Jarvis did, for the user to look up: what was asked for, every step, every question and its answer. Never typed text, and nothing said near a secret.
/// One file a day, each line encrypted by itself, so that a line written is never written again. No AI model gets it. UI thread.</summary>
public sealed class ActionLog(string folder, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect, Func<DateTimeOffset>? clock = null)
{
    public const int DaysKept = 90;
    private const int Longest = 400, MostWaiting = 500;
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    private readonly Queue<(DateOnly Day, string Line)> waiting = new();
    private DateOnly cleaned;

    public sealed record Entry(DateTimeOffset At, LogKind Kind, string Text);
    public event Action? Changed;
    /// <summary>After an entry was made, with its text as it stands there.</summary>
    public Action<LogKind, string>? OnWritten { get; set; }

    public void Write(LogKind kind, string text)
    {
        var at = now();
        var day = DateOnly.FromDateTime(at.LocalDateTime);
        text = ConversationMemory.WithoutSecrets(text.ReplaceLineEndings(" ").Trim());
        if (text.Length > Longest) text = text[..(Longest - 1)] + "…";
        try { waiting.Enqueue((day, Convert.ToBase64String(protect(JsonSerializer.SerializeToUtf8Bytes(new Entry(at, kind, text)))))); }
        catch (System.Security.Cryptography.CryptographicException) { return; }
        if (waiting.Count > MostWaiting) waiting.Dequeue();
        if (cleaned != day) Clean(day);
        try
        {
            Directory.CreateDirectory(folder);
            // The rest stays for the next time, should another program hold the file.
            while (waiting.TryPeek(out var next)) { File.AppendAllText(FileOf(next.Day), next.Line + "\n"); waiting.Dequeue(); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Changed?.Invoke();
        OnWritten?.Invoke(kind, text);
    }

    /// <summary>The newest first.</summary>
    public IReadOnlyList<DateOnly> Days
    {
        get
        {
            try { return [.. Directory.EnumerateFiles(folder, "*.log").Select(DayOf).OfType<DateOnly>().OrderDescending()]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }
    }
    /// <summary>Of one day, the newest first. A damaged line is left out.</summary>
    public IReadOnlyList<Entry> Read(DateOnly day)
    {
        var found = new List<Entry>();
        try
        {
            foreach (var line in File.ReadLines(FileOf(day)))
                try { if (JsonSerializer.Deserialize<Entry>(unprotect(Convert.FromBase64String(line))) is { } entry) found.Add(entry); }
                catch (Exception e) when (e is FormatException or JsonException or System.Security.Cryptography.CryptographicException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        found.Reverse();
        return found;
    }

    public void Forget()
    {
        waiting.Clear();
        foreach (var day in Days) Delete(day);
        Changed?.Invoke();
    }

    private void Clean(DateOnly today)
    {
        cleaned = today;
        foreach (var day in Days.Where(d => d.AddDays(DaysKept) < today)) Delete(day);
    }
    private void Delete(DateOnly day) { try { File.Delete(FileOf(day)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    private string FileOf(DateOnly day) => Path.Combine(folder, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
    private static DateOnly? DayOf(string file) => DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}
