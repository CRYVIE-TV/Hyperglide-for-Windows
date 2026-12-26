using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace Hyperglide.Mail;

internal sealed record Attachment(string Path, string Name, byte[] Data);

/// <summary>A message as it goes out. What the user approves (Question) and what is sent (Mime) come from the same values, which never change.</summary>
internal sealed partial record Letter(string From, IReadOnlyList<string> To, IReadOnlyList<string> Cc, string Subject, string Body, IReadOnlyList<Attachment> Files)
{
    public const int MostRecipients = 20, LongestBody = 20_000, LongestSubject = 250;
    public const long MostBytes = 18L << 20;
    /// <summary>The message it answers.</summary>
    public (string Thread, string MessageId, string References, string Who)? Answers { get; init; }

    // ASCII only: a look-alike letter from another alphabet could name somebody else.
    [GeneratedRegex(@"^[A-Za-z0-9._%+\-]{1,64}@(?:[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}$")] private static partial Regex Plain();
    public static bool IsAddress(string text) => Plain().IsMatch(text);

    /// <summary>The addresses in a list the model wrote. "me" is the user, whose address the model isn't told.</summary>
    public static List<string> Addresses(string list, string user)
    {
        var all = new List<string>();
        foreach (var part in list.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var one = part;
            if (one.Equals("me", StringComparison.OrdinalIgnoreCase)) one = user.Length > 0 ? user : throw new MailException(L10n.Tr("mail.error.no_user"));
            if (one.EndsWith('>') && one.LastIndexOf('<') is >= 0 and var at) one = one[(at + 1)..^1].Trim();
            if (!IsAddress(one)) throw new MailException(L10n.Format("mail.error.address", Visible(one, false)));
            if (!all.Contains(one, StringComparer.OrdinalIgnoreCase)) all.Add(one);
        }
        return all;
    }

    /// <summary>Without characters that can't be seen, or that turn the direction of writing: the approval must show all there is.</summary>
    public static string Visible(string text, bool lines)
    {
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.ReplaceLineEndings("\n").EnumerateRunes())
        {
            if (rune.Value is '\n' or '\t') { result.Append(lines ? (char)rune.Value : ' '); continue; }
            // Joins the parts of emoji.
            if (rune.Value == 0x200D || Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)) result.Append(rune.ToString());
        }
        return result.ToString().Trim();
    }

    public string Question
    {
        get
        {
            var text = new StringBuilder(L10n.Tr("mail.ask.title"));
            void Line(string key, string value) => text.Append('\n').Append(L10n.Format("mail.ask." + key, value));
            Line("from", From);
            Line("to", string.Join(", ", To));
            if (Cc.Count > 0) Line("cc", string.Join(", ", Cc));
            if (Answers is { } a) Line("answers", a.Who);
            Line("subject", Subject.Length == 0 ? L10n.Tr("mail.ask.none") : Subject);
            foreach (var f in Files) Line("file", $"{f.Path} ({Size(f.Data.Length)})");
            return text.Append("\n\n").Append(Body.Length == 0 ? L10n.Tr("mail.ask.empty") : Body).ToString();
        }
    }
    private static string Size(int bytes) => bytes < 1 << 20 ? $"{Math.Max(1, bytes / 1024)} KB" : (bytes / 1048576.0).ToString("0.0", L10n.Culture) + " MB";

    // ---- The message itself (RFC 5322, 2045-2047, 2231)

    public byte[] Mime()
    {
        var text = new StringBuilder();
        void Header(string name, string value) => text.Append(name).Append(": ").Append(value).Append("\r\n");
        Header("From", $"Jarvis <{From}>");
        Header("To", string.Join(",\r\n ", To));
        if (Cc.Count > 0) Header("Cc", string.Join(",\r\n ", Cc));
        Header("Subject", Encoded(Subject));
        if (Answers is { MessageId.Length: > 0 } a)
        {
            Header("In-Reply-To", a.MessageId);
            Header("References", (a.References.Length > 0 ? a.References + "\r\n " : "") + a.MessageId);
        }
        Header("MIME-Version", "1.0");
        void Part(string type, byte[] data, string? disposition = null)
        {
            Header("Content-Type", type);
            if (disposition is not null) Header("Content-Disposition", disposition);
            Header("Content-Transfer-Encoding", "base64");
            text.Append("\r\n").Append(Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks)).Append("\r\n");
        }
        var body = Encoding.UTF8.GetBytes(Body.Replace("\n", "\r\n"));
        if (Files.Count == 0) Part("text/plain; charset=utf-8", body);
        else
        {
            var between = "hyperglide-" + Guid.NewGuid().ToString("N");
            Header("Content-Type", $"multipart/mixed; boundary=\"{between}\"");
            text.Append("\r\n--").Append(between).Append("\r\n");
            Part("text/plain; charset=utf-8", body);
            foreach (var f in Files)
            {
                text.Append("--").Append(between).Append("\r\n");
                Part("application/octet-stream", f.Data, "attachment;\r\n filename*=UTF-8''" + Uri.EscapeDataString(f.Name));
            }
            text.Append("--").Append(between).Append("--\r\n");
        }
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    internal static string Encoded(string text)
    {
        if (text.All(c => c is >= ' ' and <= '~') && !text.Contains("=?") && text.Length <= 200) return text;
        var words = new List<string>();
        var word = new List<byte>();
        foreach (var rune in text.EnumerateRunes())
        {
            var bytes = Encoding.UTF8.GetBytes(rune.ToString());
            if (word.Count + bytes.Length > 42) { words.Add(Convert.ToBase64String([.. word])); word.Clear(); }
            word.AddRange(bytes);
        }
        words.Add(Convert.ToBase64String([.. word]));
        return string.Join("\r\n ", words.Select(w => $"=?UTF-8?B?{w}?="));
    }
}
