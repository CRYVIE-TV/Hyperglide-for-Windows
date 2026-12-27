using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Mail;

/// <summary>A received message as Gmail gives it, made into plain text. Links are only text, attachments only names: nothing is fetched or opened.</summary>
internal sealed partial class Received
{
    private const int LongestText = 8000;
    private readonly Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> files = [];
    private string? plain, html;
    public string Id { get; }
    public string Thread { get; }
    public bool IsUnread { get; }
    static Received() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public Received(JsonElement message)
    {
        Id = Text(message, "id");
        Thread = Text(message, "threadId");
        IsUnread = message.TryGetProperty("labelIds", out var labels) && labels.EnumerateArray().Any(l => l.GetString() == "UNREAD");
        if (!message.TryGetProperty("payload", out var payload)) return;
        if (payload.TryGetProperty("headers", out var all))
            foreach (var h in all.EnumerateArray())
            {
                var (name, value) = (Text(h, "name"), Text(h, "value"));
                // Only what Gmail itself found out: whoever sends a message can put the same header into it.
                if (name.Equals("Authentication-Results", StringComparison.OrdinalIgnoreCase) && !value.TrimStart().StartsWith("mx.google.com;", StringComparison.OrdinalIgnoreCase)) continue;
                headers.TryAdd(name, value);
            }
        Walk(payload, 0);
    }

    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    public string Header(string name) => headers.GetValueOrDefault(name, "");

    private void Walk(JsonElement part, int depth)
    {
        if (depth > 20) return;
        var type = Text(part, "mimeType");
        var file = Text(part, "filename");
        if (file.Length > 0) files.Add(file);
        else if (type is "text/plain" or "text/html" && part.TryGetProperty("body", out var body) && Text(body, "data") is { Length: > 0 } data)
        {
            var text = Decode(data, part);
            if (type == "text/plain") plain ??= text; else html ??= text;
        }
        if (part.TryGetProperty("parts", out var parts)) foreach (var p in parts.EnumerateArray()) Walk(p, depth + 1);
    }

    [GeneratedRegex(@"charset\s*=\s*""?([\w\-]+)", RegexOptions.IgnoreCase)] private static partial Regex Charset();
    private static string Decode(string data, JsonElement part)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(data.Replace('-', '+').Replace('_', '/').TrimEnd('=') is var s ? s + new string('=', (4 - s.Length % 4) % 4) : ""); }
        catch (FormatException) { return ""; }
        var type = part.TryGetProperty("headers", out var all) ? all.EnumerateArray().Where(h => Text(h, "name").Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Select(h => Text(h, "value")).FirstOrDefault() ?? "" : "";
        try { if (Charset().Match(type) is { Success: true } m) return Encoding.GetEncoding(m.Groups[1].Value).GetString(bytes); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { } // Unknown, or one that .NET refuses, like utf-7.
        return Encoding.UTF8.GetString(bytes);
    }

    [GeneratedRegex(@"<(script|style|head|title)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)] private static partial Regex Unseen();
    [GeneratedRegex(@"<(?:br|/p|/div|/tr|/li|/h\d)\b[^>]*>", RegexOptions.IgnoreCase, 1000)] private static partial Regex Break();
    [GeneratedRegex(@"<[^>]*>", RegexOptions.None, 1000)] private static partial Regex Tag();
    internal static string FromHtml(string html)
    {
        try { return WebUtility.HtmlDecode(Tag().Replace(Break().Replace(Unseen().Replace(html.ReplaceLineEndings(" "), " "), "\n"), " ")); }
        catch (RegexMatchTimeoutException) { return ""; }
    }

    [GeneratedRegex(@"<([^<>\s]+@[^<>\s]+)>\s*$")] private static partial Regex Bracketed();
    internal static string AddressOf(string from) => Bracketed().Match(from) is { Success: true } m ? m.Groups[1].Value : from.Trim();
    /// <summary>Where an answer goes.</summary>
    public string Sender => AddressOf(Header("Reply-To") is { Length: > 0 } r ? r : Header("From"));

    [GeneratedRegex(@"\([^()]*\)|""[^""]*""")] private static partial Regex Aside();
    public string From(string user)
    {
        // Comments and quoted names are the sender's to choose.
        bool isVerified = Aside().Replace(Header("Authentication-Results"), "").Split(';').Any(p => p.Trim().ToLowerInvariant() is var r && (r == "dmarc=pass" || r.StartsWith("dmarc=pass ", StringComparison.Ordinal)));
        if (isVerified && user.Length > 0 && AddressOf(Header("From")).Equals(user, StringComparison.OrdinalIgnoreCase)) return "me, the user (sender verified)";
        return ObservationFormatter.Clean(Header("From"), 120) + (isVerified ? " (sender verified)" : " (sender NOT verified)");
    }

    public string Line(int number, string user) => $"mail {number}{(IsUnread ? " (unread)" : "")}: from {From(user)}; subject: {ObservationFormatter.Clean(Header("Subject"), 150)}; {ObservationFormatter.Clean(Header("Date"), 40)}";

    public string Whole(int number, string user)
    {
        var text = string.IsNullOrWhiteSpace(plain) ? FromHtml(html ?? "") : plain;
        // Line by line, so that no tag of ours can be imitated.
        var lines = new StringBuilder();
        int empty = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = ObservationFormatter.Clean(raw, 1000);
            if ((empty = line.Length == 0 ? empty + 1 : 0) > 1) continue;
            if (lines.Length + line.Length > LongestText) { lines.Append("… (cut: the message is longer)"); break; }
            lines.Append(line).Append('\n');
        }
        return Line(number, user) + (files.Count == 0 ? "" : "\nattachments (not opened): " + string.Join(", ", files.Take(20).Select(f => ObservationFormatter.Clean(f, 80))))
            + "\ntext:\n" + (lines.ToString().Trim() is { Length: > 0 } t ? t : "(no text)");
    }
}
