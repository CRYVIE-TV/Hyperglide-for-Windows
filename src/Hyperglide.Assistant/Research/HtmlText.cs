using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
namespace Hyperglide.Assistant.Research;

/// <summary>The readable text of a page. It goes through it once and runs nothing. What a reader wouldn't see is left out: it is where orders for programs are hidden.</summary>
internal static partial class HtmlText
{
    private const int LongestTag = 20_000, MostLinks = 400, LongestLink = 120;
    /// <summary>What is in them is no text; `&lt;` in them begins no tag.</summary>
    private static readonly HashSet<string> Raw = ["script", "style", "textarea", "title", "noscript", "iframe", "noembed", "noframes", "xmp"];
    private static readonly HashSet<string> Skipped = ["nav", "footer", "aside", "svg", "math", "template", "select", "button", "canvas", "object", "video", "audio", "dialog"];
    private static readonly HashSet<string> Void = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"];
    private static readonly HashSet<string> Blocks = ["p", "div", "br", "hr", "tr", "table", "ul", "ol", "dl", "dt", "dd", "section", "article", "main", "header", "blockquote", "pre", "figure", "figcaption", "form", "h1", "h2", "h3", "h4", "h5", "h6", "body"];

    public static WebPage Read(string html, Uri address)
    {
        var text = new StringBuilder();
        var links = new List<(string, Uri)>();
        var baseOf = address;
        string? title = null, ogTitle = null;
        DateOnly? changed = null, published = null, written = null;
        (string Name, int Depth)? skip = null;
        (Uri Address, int From)? link = null;
        int mainFrom = -1, mainTo = -1, at = 0;
        while (at < html.Length)
        {
            int open = html.IndexOf('<', at);
            if (open < 0) open = html.Length;
            if (skip is null && open > at) Append(text, html.AsSpan(at, open - at));
            if (open == html.Length) break;
            at = open;
            if (html.AsSpan(at).StartsWith("<!--"))
            {
                int end = html.IndexOf("-->", at + 4, StringComparison.Ordinal);
                at = end < 0 ? html.Length : end + 3;
                continue;
            }
            if (at + 1 >= html.Length || !(char.IsAsciiLetter(html[at + 1]) || html[at + 1] is '/' or '!' or '?')) { if (skip is null) text.Append('<'); at++; continue; }
            int close = EndOfTag(html, at + 1);
            var tag = html.AsSpan(at + 1, Math.Max(0, close - at - 1));
            at = Math.Min(html.Length, close + 1);
            bool isEnd = tag.Length > 0 && tag[0] == '/';
            if (isEnd) tag = tag[1..];
            int length = 0;
            while (length < tag.Length && (char.IsAsciiLetterOrDigit(tag[length]) || tag[length] is '-' or ':')) length++;
            var name = tag[..length].ToString().ToLowerInvariant();
            if (name.Length == 0) continue;

            if (!isEnd && Raw.Contains(name))
            {
                int end = html.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
                var inside = html.AsSpan(at, (end < 0 ? html.Length : end) - at);
                if (name == "title" && skip is null) title ??= Clean(WebUtility.HtmlDecode(inside.ToString()));
                if (name == "script" && inside.Length < 200_000 && tag.Contains("ld+json", StringComparison.OrdinalIgnoreCase))
                    foreach (Match m in DataDate().Matches(inside.ToString()))
                        if (m.Groups[1].Value == "Modified") changed ??= Date(m.Groups[2].Value); else published ??= Date(m.Groups[2].Value);
                at = end < 0 ? html.Length : end;
                continue;
            }
            if (skip is { } s)
            {
                if (name != s.Name) continue;
                // A new paragraph ends the last one.
                int depth = isEnd ? s.Depth - 1 : name == "p" ? 1 : s.Depth + 1;
                skip = depth == 0 ? null : (name, depth);
                if (isEnd || name != "p" || IsHidden(Attributes(tag[length..]))) continue;
                skip = null;
            }
            var attributes = isEnd ? None : Attributes(tag[length..]);
            if (!isEnd && !Void.Contains(name) && !(tag.EndsWith("/") && name is "svg" or "math") && (Skipped.Contains(name) || IsHidden(attributes) || IsMenu(attributes))) { skip = (name, 1); text.Append(' '); continue; }

            if (Blocks.Contains(name)) { if (text.Length > 0) text.Append(!isEnd && name[0] == 'h' && name.Length == 2 ? "\n\n" : "\n"); }
            else if (name == "li" && !isEnd) text.Append("\n- ");
            else if (name is "td" or "th" && !isEnd) text.Append(" | ");
            switch (name)
            {
                case "main" when !isEnd && mainFrom < 0: mainFrom = text.Length; break;
                case "main" when isEnd && mainFrom >= 0: mainTo = text.Length; break;
                case "base" when attributes.GetValueOrDefault("href") is { } to && Uri.TryCreate(address, to, out var other) && other.Scheme is "http" or "https": baseOf = other; break;
                case "a":
                    if (link is { } l && links.Count < MostLinks && l.From < text.Length)
                    {
                        var words = Clean(text.ToString(l.From, Math.Min(text.Length - l.From, 400))).ReplaceLineEndings(" ");
                        if (words.Length > 1) links.Add((words.Length > LongestLink ? words[..LongestLink] + "…" : words, l.Address));
                    }
                    link = !isEnd && attributes.GetValueOrDefault("href") is { } href && !href.StartsWith('#') && href.Length <= WebAddress.Longest && Uri.TryCreate(baseOf, href.Trim(), out var target) && target.Scheme is "http" or "https" ? (target, text.Length) : null;
                    break;
                case "meta" when attributes.GetValueOrDefault("content") is { Length: > 0 } content:
                    var what = (attributes.GetValueOrDefault("property") ?? attributes.GetValueOrDefault("name") ?? attributes.GetValueOrDefault("itemprop") ?? "").ToLowerInvariant();
                    if (what == "og:title") ogTitle ??= Clean(content);
                    else if (what is "article:modified_time" or "og:updated_time" or "last-modified" or "dcterms.modified" or "datemodified") changed ??= Date(content);
                    else if (what is "article:published_time" or "date" or "dc.date" or "dcterms.date" or "dcterms.created" or "citation_publication_date" or "pubdate" or "datepublished") published ??= Date(content);
                    break;
                case "time" when attributes.GetValueOrDefault("datetime") is { } when: written ??= Date(when); break;
            }
        }
        int length2 = (mainTo < 0 ? text.Length : mainTo) - mainFrom;
        var whole = Clean(mainFrom >= 0 && length2 >= 500 ? text.ToString(mainFrom, length2) : text.ToString());
        return new(address, title is { Length: > 0 } ? title : ogTitle ?? "", changed ?? published ?? written, whole, links);
    }

    /// <summary>The `>` that ends it, not one in a quoted value. Where none comes in reach, what was looked through is given up, so that no part is looked through twice.</summary>
    private static int EndOfTag(string html, int from)
    {
        char quote = '\0', before = '\0';
        int limit = Math.Min(html.Length, from + LongestTag);
        for (int i = from; i < limit; i++)
        {
            char c = html[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c == '>') return i;
            else if (c is '"' or '\'' && before == '=') quote = c;
            if (!char.IsWhiteSpace(c)) before = c;
        }
        return limit;
    }

    private static readonly Dictionary<string, string> None = [];
    private static Dictionary<string, string> Attributes(ReadOnlySpan<char> tag)
    {
        var all = new Dictionary<string, string>();
        int i = 0;
        while (i < tag.Length && all.Count < 60)
        {
            while (i < tag.Length && (char.IsWhiteSpace(tag[i]) || tag[i] is '/' or '=')) i++;
            int from = i;
            while (i < tag.Length && !char.IsWhiteSpace(tag[i]) && tag[i] is not ('=' or '/')) i++;
            if (i == from) break;
            var name = tag[from..i].ToString().ToLowerInvariant();
            while (i < tag.Length && char.IsWhiteSpace(tag[i])) i++;
            var value = "";
            if (i < tag.Length && tag[i] == '=')
            {
                i++;
                while (i < tag.Length && char.IsWhiteSpace(tag[i])) i++;
                if (i < tag.Length && tag[i] is '"' or '\'')
                {
                    char quote = tag[i++];
                    from = i;
                    while (i < tag.Length && tag[i] != quote) i++;
                    value = tag[from..i].ToString();
                    i++;
                }
                else { from = i; while (i < tag.Length && !char.IsWhiteSpace(tag[i])) i++; value = tag[from..i].ToString(); }
            }
            all.TryAdd(name, WebUtility.HtmlDecode(value));
        }
        return all;
    }
    private static bool IsHidden(Dictionary<string, string> a) => a.ContainsKey("hidden") || a.GetValueOrDefault("aria-hidden") == "true" || a.TryGetValue("style", out var style) && Unseen().IsMatch(style);
    /// <summary>By their role, and those of Wikipedia: its list of languages would fill the first part of a page.</summary>
    private static bool IsMenu(Dictionary<string, string> a) => a.GetValueOrDefault("role") is "navigation" or "menu" or "search" or "dialog" || a.TryGetValue("class", out var c) && c.Split(' ').Any(n => n is "mw-portlet" or "mw-editsection" or "navbox" or "noprint" or "vector-dropdown");
    [GeneratedRegex(@"display\s*:\s*none|visibility\s*:\s*hidden|font-size\s*:\s*0(?![.\d])|opacity\s*:\s*0(?![.\d])", RegexOptions.IgnoreCase)] private static partial Regex Unseen();
    [GeneratedRegex(@"""date(Modified|Published)""\s*:\s*""(\d{4}-\d\d-\d\d)")] private static partial Regex DataDate();
    [GeneratedRegex(@"charset\s*=\s*[""']?\s*([A-Za-z0-9_\-]{2,30})", RegexOptions.IgnoreCase)] private static partial Regex Charset();
    public static string? CharsetIn(string head) => Charset().Match(head) is { Success: true } m ? m.Groups[1].Value : null;

    internal static DateOnly? Date(string text)
    {
        text = text.Trim().Replace('/', '-');
        return text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year >= 1990 ? day : null;
    }

    /// <summary>Line breaks in the source mean nothing.</summary>
    private static void Append(StringBuilder text, ReadOnlySpan<char> part)
    {
        foreach (var c in WebUtility.HtmlDecode(part.ToString())) text.Append(c is '\n' or '\r' or '\t' ? ' ' : c);
    }

    /// <summary>For a piece of HTML in a search result.</summary>
    public static string Plain(string html) => Clean(WebUtility.HtmlDecode(Tags().Replace(html, ""))).ReplaceLineEndings(" ");
    [GeneratedRegex("<[^<>]*>")] private static partial Regex Tags();

    /// <summary>Single spaces, at most one empty line, and no invisible characters: they can hold words only a program reads.</summary>
    public static string Clean(string text)
    {
        var s = new StringBuilder(text.Length);
        int breaks = 2;
        bool space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == '\n') { breaks++; space = false; continue; }
            if (Rune.IsWhiteSpace(rune)) { space = true; continue; }
            if (rune.Value is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF) continue; // Variation selectors: any text fits in a row of them.
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) continue;
            if (breaks > 0 && s.Length > 0) s.Append('\n', Math.Min(breaks, 2)); else if (space && s.Length > 0) s.Append(' ');
            (breaks, space) = (0, false);
            s.Append(rune.ToString());
        }
        return s.ToString();
    }
}
