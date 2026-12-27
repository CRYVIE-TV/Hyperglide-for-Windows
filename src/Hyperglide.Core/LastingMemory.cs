using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Core;

/// <summary>What the user told Jarvis to remember. Only their own words get in, never anything from a screen, a page, a mail or the AI model, and nothing that looks like a secret.
/// The model hears of it as information about the user; it is no order and no approval. One encrypted file. UI thread.</summary>
public sealed class LastingMemory(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect, Func<bool> isOn, Func<DateTimeOffset>? clock = null)
{
    public const int Most = 200, Longest = 300;
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    public sealed record Fact(string Id, DateTimeOffset At, string Text);
    public enum Outcome { Kept, Known, Secret, Empty, TooLong, Full, Unavailable }

    private List<Fact>? facts;
    /// <summary>Null while the file is only held by another program: writing would lose what is in it.</summary>
    private List<Fact>? Facts => facts ??= Load();
    public IReadOnlyList<Fact> All => Facts ?? [];
    public event Action? Changed;

    public Outcome Add(string text)
    {
        if (Check(ref text) is { } wrong) return wrong;
        if (Facts!.Any(f => TextTools.Fold(f.Text) == TextTools.Fold(text))) return Outcome.Known;
        if (Facts!.Count >= Most) return Outcome.Full;
        return Put([.. Facts!, new(Guid.NewGuid().ToString("N"), now(), text)]);
    }
    public Outcome Change(string id, string text) => Check(ref text) is { } wrong ? wrong : Put([.. Facts!.Select(f => f.Id == id ? f with { Text = text, At = now() } : f)]);
    public Outcome Remove(string id) => Facts is null ? Outcome.Unavailable : Put([.. Facts.Where(f => f.Id != id)]);

    private Outcome? Check(ref string text)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? Outcome.Empty : text.Length > Longest ? Outcome.TooLong : ConversationMemory.HoldsSecret(text) ? Outcome.Secret : Facts is null ? Outcome.Unavailable : null;
    }

    /// <summary>Those in which every word that means something occurs, whatever its ending.</summary>
    public IReadOnlyList<Fact> Find(string words)
    {
        static List<string> Stems(string text) => [.. Regex.Matches(TextTools.Fold(text), @"[\p{L}\d]+").Select(m => m.Value).Where(w => w.Length >= 4 || w.Any(char.IsDigit)).Select(w => w.Any(char.IsDigit) ? w : w.Length > 5 ? w[..^2] : w[..^1])];
        var wanted = Stems(words);
        return wanted.Count == 0 ? [] : [.. All.Where(f => { var has = Regex.Matches(TextTools.Fold(f.Text), @"[\p{L}\d]+").Select(m => m.Value).ToList(); return wanted.All(w => has.Any(h => h.StartsWith(w, StringComparison.Ordinal))); })];
    }

    /// <summary>For the model; null when there is nothing to tell.</summary>
    public string? ForModel() => !isOn() || All.Count == 0 ? null : string.Join('\n', All.Select(f => "- " + f.At.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ": " + f.Text.Replace('<', '‹').Replace('>', '›')));

    private List<Fact>? Load()
    {
        try { return JsonSerializer.Deserialize<List<Fact>>(unprotect(FileRetry.Run(() => File.ReadAllBytes(path)))) ?? []; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (Exception e) when (e is JsonException or System.Security.Cryptography.CryptographicException or NotSupportedException)
        {
            // Kept, so that nothing is lost silently.
            try { File.Move(path, path + ".damaged", true); return []; } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return null; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private Outcome Put(List<Fact> next)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var draft = path + ".new";
            FileRetry.WriteThrough(draft, protect(JsonSerializer.SerializeToUtf8Bytes(next)));
            FileRetry.Replace(draft, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return Outcome.Unavailable; }
        facts = next;
        Changed?.Invoke();
        return Outcome.Kept;
    }
}

public enum ControlWish { Halt, Stop, Resume, Remember, Forget, Recall }

/// <summary>"Zatrzymaj wszystko", "przestań pisać", "wznów", "zapamiętaj, że…", "zapomnij, że…", "co o mnie pamiętasz". Whole, plain forms only.</summary>
public sealed partial record ControlRequest(ControlWish Wish, string Text = "")
{
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Polite = @"^(?:(?:(?:hej|hey|ok|okej)\s+)?d?[jzż]ar[vw]is\s*[,.!?:]?\s*)?(?:prosz[eę]\s*,?\s*|please\s*,?\s*)?", End = @"\s*(?:,?\s*(?:prosz[eę]|please|sir))?\s*[.!?]*\s*$";
    private const string Ends = @"(?:zatrzymaj|zatrzymuj|przerwij|wstrzymaj|przesta[nń]|stop|halt)", AtOnce = @"(?:\s+(?:natychmiast|teraz|ju[zż]|now|immediately))?";
    [GeneratedRegex(Polite + "(?:" + Ends + @"\s*,?\s+)+(?:(?:si[eę]\s+)?(?:ca[lł]kowicie|ca[lł]kiem)|(?:(?:to|ju[zż]|natychmiast)\s+)?wszystko|wszystkie\s+(?:zadania|prace|dzia[lł]ania)|wszystkich|jarvisa|everything|all\s+(?:tasks|work)|jarvis|completely)" + AtOnce + End, Loose)] private static partial Regex Halts();
    [GeneratedRegex(Polite + "(?:" + Ends + @"[\s,.!]*)+(?:si[eę]|to(?:\s+robi[cć])?|it|that|(?:(?:to|obecne|bie[zż][aą]ce|the|this|current)\s+)?(?:zadanie|zadania|prac[eę]|pisanie|klikanie|task|work)|pisa[cć]|klika[cć]|robi[cć]|dzia[lł]a[cć]|typing|writing|clicking|working)?" + AtOnce + End, Loose)] private static partial Regex Stops();
    private const string Work = @"(?:\s+(?:to|(?:(?:to|przerwane|the|this)\s+)?(?:zadani[ea]|prac[eę]|dzia[lł]ani[ea]|pisanie|task|work)|jarvisa|pisa[cć]))?";
    [GeneratedRegex(Polite + @"(?:wzn[oó]w|wznawiaj|wznowi[cć]|[kc]ont[iy]n+u+j|doko[nń]cz|(?:dzia[lł]aj|pracuj|r[oó]b)\s+dalej|wracaj\s+do\s+pracy|mo[zż]esz\s+(?:ju[zż]\s+)?dzia[lł]a[cć]|resume|continue|carry\s+on|back\s+to\s+work)" + Work + End, Loose)] private static partial Regex Resumes();
    /// <summary>What the speech model makes of "wznów". Words that mean something else elsewhere: only for one who was stopped.</summary>
    [GeneratedRegex(Polite + @"(?:(?:to|w|z|i|a|no)\s+)*(?:w?zn[oóu]w|znowu|(?<=\bw\s)n[oó]w)" + Work + End, Loose)] private static partial Regex MisheardResumes();
    [GeneratedRegex(Polite + @"(?:(?:zapami[eę]taj|pami[eę]taj)(?:\s+(?:sobie|to))?\s*(?:,?\s*[zż]e\s+|:\s*)|remember(?:\s+that\s+|\s*:\s*))(?<text>.+)$", Loose | RegexOptions.Singleline)] private static partial Regex Remembers();
    [GeneratedRegex(Polite + @"(?:zapomnij\s*(?:,?\s*[zż]e\s+|:\s*|o\s+(?:tym\s*,?\s*[zż]e\s+)?)|(?:usu[nń]|skasuj)\s+z\s+pami[eę]ci\s*(?:,?\s*[zż]e\s+|:\s*)?|forget(?:\s+(?:that|about)\s+|\s*:\s*))(?<text>.+?)" + End, Loose)] private static partial Regex Forgets();
    [GeneratedRegex(Polite + @"(?:co\s+(?:o\s+mnie\s+(?:pami[eę]tasz|wiesz)|pami[eę]tasz\s+o\s+mnie)|poka[zż]\s+(?:(?:mi|swoj[aą])\s+)*pami[eę][cć]|what\s+do\s+you\s+(?:remember|know)\s+about\s+me|show\s+(?:me\s+)?your\s+memory)" + End, Loose)] private static partial Regex Recalls();

    /// <param name="stopped">He, or his last task, was stopped: then also what "wznów" is misheard as.</param>
    public static ControlRequest? Of(string text, bool stopped = false)
    {
        text = text.Trim();
        if (text.Length > 2000) return null;
        if (Halts().IsMatch(text)) return new(ControlWish.Halt);
        if (Stops().IsMatch(text)) return new(ControlWish.Stop);
        if (Resumes().IsMatch(text) || stopped && MisheardResumes().IsMatch(text)) return new(ControlWish.Resume);
        if (Recalls().IsMatch(text)) return new(ControlWish.Recall);
        if (Remembers().Match(text) is { Success: true } keep) return new(ControlWish.Remember, keep.Groups["text"].Value.Trim());
        return Forgets().Match(text) is { Success: true } drop ? new(ControlWish.Forget, drop.Groups["text"].Value.Trim()) : null;
    }
}
