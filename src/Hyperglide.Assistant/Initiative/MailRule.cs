using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Initiative;

/// <summary>Whose mail, or mail about what, the user wants to hear of. Only the user makes one; nothing a mail says about itself does.</summary>
internal sealed partial class MailRule
{
    public string Text { get; set; } = "";
    /// <summary>Of the subject; else the sender.</summary>
    public bool IsWord { get; set; }
    /// <summary>At night too.</summary>
    public bool IsUrgent { get; set; }
    /// <summary>What was there before the rule is no news.</summary>
    public bool IsPrimed { get; set; }

    public const int Most = 30;
    [GeneratedRegex(@"^(?:mnie|kogos|kogokolwiek|kogo|wszystkich|kazdego|niej|niego|nich|me|anyone|everyone|anybody|everybody|someone|her|him|them)$", FlatText.Plain)] private static partial Regex Nobody();

    public static MailRule? Of(string words, bool isWord, bool isUrgent)
    {
        words = ObservationFormatter.Clean(words, 200).Trim(' ', '"', '\'', '„', '”', '“', '.', ',', ':', ';');
        return words.Length is < 2 or > 80 || !words.Any(char.IsLetter) || ConversationMemory.HoldsSecret(words) || !isWord && Nobody().IsMatch(FlatText.Of(words)) ? null : new() { Text = words, IsWord = isWord, IsUrgent = isUrgent };
    }
    public bool IsSame(MailRule other) => IsWord == other.IsWord && (FlatText.Of(Text) == FlatText.Of(other.Text) || !IsWord && Words(Text).Count == Words(other.Text).Count && Words(Text).Zip(Words(other.Text)).All(p => Forms(p.First).Intersect(Forms(p.Second)).Any()));

    // ---- As lines on the card: "od: Anna", "temat: faktura", with a "!" in front for the night

    public string Line => (IsUrgent ? "! " : "") + L10n.Tr(IsWord ? "initiative.rule.word" : "initiative.rule.from") + " " + Text;
    [GeneratedRegex(@"^(?<u>!)?\s*(?:(?<from>od|from|nadawca|sender)\s*:|(?<word>temat|slowo|subject|word)\s*:|(?:od|from)\s+)?\s*(?<text>.+)$", FlatText.Plain)] private static partial Regex Written();
    public static IReadOnlyList<MailRule> Read(string lines, IReadOnlyList<MailRule> before)
    {
        var rules = new List<MailRule>();
        foreach (var raw in FlatText.Whole(lines).Split(['\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (Written().Match(FlatText.Of(raw)) is not { Success: true } m || Of(raw[m.Groups["text"].Index..], m.Groups["word"].Success, m.Groups["u"].Success) is not { } rule || rules.Any(rule.IsSame) || rules.Count == Most) continue;
            rule.IsPrimed = before.Any(b => b.IsPrimed && b.IsWord == rule.IsWord && b.Text == rule.Text);
            rules.Add(rule);
        }
        return rules;
    }

    // ---- Which mail it is about

    private bool IsAddress => !IsWord && !Text.Contains(' ') && (Text.Contains('@') || Text.Contains('.'));
    private static List<string> Words(string text) => [.. FlatText.Of(text).Split([' ', ',', '.', '-', '_', '+', '@', '"', '\'', '<', '>', '‹', '›', '(', ')', '[', ']', ':', ';', '!', '?', '/'], StringSplitOptions.RemoveEmptyEntries)];
    /// <summary>"Od Anny", "od Marka", "od Kowalskiego": the name as it stands in a mail may be any of these.</summary>
    private static IEnumerable<string> Forms(string w)
    {
        yield return w;
        if (w.Length < 3) yield break;
        string But(int n) => w[..^n];
        if (w[^1] == 'y') yield return But(1) + "a";
        if (w[^1] == 'i') { yield return But(1) + "a"; yield return w + "a"; }
        if (w[^1] == 'u') yield return But(1);
        if (w[^1] == 'a' && w.Length > 3) { yield return But(1); if (w[^2] is 'k' or 'l' or 'r' or 'c') yield return But(2) + "e" + w[^2]; }
        if (w.EndsWith("ego", StringComparison.Ordinal) && w.Length > 5) { yield return But(3); yield return But(3) + "y"; }
        if (w.EndsWith("iej", StringComparison.Ordinal) && w.Length > 5) yield return But(3) + "a";
        else if (w.EndsWith("ej", StringComparison.Ordinal) && w.Length > 4) yield return But(2) + "a";
    }

    public bool Fits(MailLine mail)
    {
        if (IsWord)
        {
            var subject = Words(mail.Subject);
            var wanted = Words(Text);
            return wanted.Count > 0 && wanted.All(w => subject.Any(s => s.StartsWith(w.Length > 5 ? w[..^1] : w, StringComparison.Ordinal)));
        }
        if (IsAddress)
        {
            var (address, wanted) = (mail.Address.ToLowerInvariant(), Text.ToLowerInvariant());
            if (address.Length == 0) return false;
            if (wanted.IndexOf('@') > 0) return address == wanted;
            var host = address[(address.LastIndexOf('@') + 1)..];
            wanted = wanted.TrimStart('@');
            return host == wanted || host.EndsWith("." + wanted, StringComparison.Ordinal);
        }
        var (names, asked) = (Words(mail.Sender).Concat(Words(mail.Address)).ToHashSet(), Words(Text));
        return asked.Count > 0 && asked.All(w => Forms(w).Any(names.Contains));
    }

    /// <summary>For the mailbox's search: it narrows down, Fits decides. Nothing but letters, digits and what addresses are made of.</summary>
    public IEnumerable<string> Search()
    {
        if (IsAddress) return ["from:" + Harmless(Text)];
        var words = Words(Text).SelectMany(Forms).Concat(Text.ToLowerInvariant().Split(' ')).Select(Harmless).Where(w => w.Length > 1).Distinct();
        return words.Select(w => (IsWord ? "subject:" : "from:") + w);
        static string Harmless(string w) => new([.. w.Where(c => char.IsLetterOrDigit(c) || c is '@' or '.' or '-' or '_' or '+')]);
    }
}

/// <summary>One line of the mailbox's list. The sender writes nearly all of it, so what looks like the mailbox's own verdict counts only when it stands there once.</summary>
internal sealed partial record MailLine(string Key, bool IsUnread, bool IsFromUser, string Sender, string Address, bool IsVerified, string Subject)
{
    [GeneratedRegex(@"^mail \d+(?<u> \(unread\))?: from (?<rest>.*)$", RegexOptions.Singleline)] private static partial Regex Whole();
    [GeneratedRegex(@" \(sender (?<not>NOT )?verified\)", RegexOptions.IgnoreCase)] private static partial Regex Verdict();
    [GeneratedRegex(@"^(?<name>.*?)\s*[<‹](?<a>[^<>‹›\s]+@[^<>‹›\s]+)[>›]\s*$")] private static partial Regex Bracketed();

    public static MailLine? Of(string line)
    {
        if (Whole().Match(line) is not { Success: true } m) return null;
        var rest = m.Groups["rest"].Value;
        var verdicts = Verdict().Matches(rest);
        if (verdicts.Count == 0) return null;
        var first = verdicts[0];
        var from = rest[..first.Index].Trim();
        var after = rest[(first.Index + first.Length)..];
        const string mark = "; subject: ";
        var subject = after.StartsWith(mark, StringComparison.Ordinal) ? after[mark.Length..] : "";
        if (subject.LastIndexOf("; ", StringComparison.Ordinal) is >= 0 and var date) subject = subject[..date];
        bool isSure = verdicts.Count == 1, isVerified = isSure && !first.Groups["not"].Success;
        var (name, address) = Bracketed().Match(from) is { Success: true } b ? (b.Groups["name"].Value.Trim(' ', '\'', '"'), b.Groups["a"].Value) : (from, from.Contains('@') && !from.Contains(' ') ? from : "");
        // Another address in the name is there to deceive: whose mail was verified, nobody can tell from it.
        if (name.Contains('@') && !name.Equals(address, StringComparison.OrdinalIgnoreCase) || address.AsSpan().Count('@') > 1) isVerified = false;
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rest)))[..24];
        return new(key, m.Groups["u"].Success, isVerified && from == "me, the user", name.Length == 0 ? address : name, address, isVerified, subject.Trim());
    }
    public static IReadOnlyList<MailLine> All(string list) => [.. list.Split('\n').Select(Of).OfType<MailLine>()];
}
