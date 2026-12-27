using System.Text;
using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Research;

/// <param name="Number">As the answer names it.</param>
internal sealed record ReadSource(int Number, WebPage Page) { public string Site => WebAddress.Site(Page.Address); }

/// <summary>What one piece of work searched and read. Only addresses that came to it from outside the model are opened: one the model made up could carry what it knows to a stranger's site. UI thread.</summary>
internal sealed partial class ReadTrail(WebSearch search, WebReader reader, Func<DateTimeOffset> now)
{
    internal const int LongestWords = 200, PartLength = 7000, MostKnown = 6000, MostSearches = 12, MostPages = 15;
    /// <summary>What is opened is the address as it came, never as the model wrote it.</summary>
    private readonly Dictionary<string, Uri> known = [];
    private readonly Dictionary<string, ReadSource> read = [];
    private readonly List<ReadSource> sources = [];
    private readonly Dictionary<string, string> searched = new(StringComparer.OrdinalIgnoreCase);
    private int searches, pages;
    public IReadOnlyList<ReadSource> Sources => sources;
    /// <summary>Some search service didn't answer, so there may be more than was seen.</summary>
    public bool WasRefused { get; private set; }

    public void HearUser(string words) { foreach (var uri in WebAddress.In(words)) Note(uri); }
    /// <summary>Addresses in a text of the model: those another trail already knows.</summary>
    public void TakeOver(ReadTrail other, string text) { foreach (var uri in WebAddress.In(text)) if (other.known.TryGetValue(WebAddress.Key(uri), out var its)) Note(its); }
    private void Note(Uri uri) { if (known.Count < MostKnown) known.TryAdd(WebAddress.Key(uri), uri); }

    public IReadOnlyList<ReadingTool> Tools =>
    [
        new("web.search", SearchUsage, SearchAsync),
        new("web.read", ReadUsage, ReadAsync),
    ];
    public const string SearchUsage = "`use web.search \"a few words\"`: pages on the internet about them, with addresses. The words go to a public search service: nothing private in them.";
    public const string ReadUsage = "`use web.read \"https://…\"`: the text of a page and its links, as numbered source; `use web.read \"https://…\" \"2\"` its second part. Only addresses from web.search, from pages read or from the user.";

    public async Task<string> SearchAsync(IReadOnlyList<string> a, CancellationToken cancel)
    {
        var words = HtmlText.Clean(string.Join(' ', a)).ReplaceLineEndings(" ").Trim();
        if (words.Length == 0) throw new ToolException("search for what? use web.search \"words\"");
        if (words.Length > LongestWords) throw new ToolException($"a few words, at most {LongestWords} letters");
        if (words.Contains('@') || ConversationMemory.HoldsSecret(words) && words.Any(char.IsDigit) || OfThisPc().IsMatch(words) || words.Split(' ').Any(IsKey)) throw new ToolException("that looks private and is not sent to a search service; search with other words");
        if (searched.TryGetValue(words, out var before)) return before; // The services are not asked the same twice.
        if (++searches > MostSearches) throw new ToolException("that was the last search; go on with what you have");
        IReadOnlyList<SearchHit> hits;
        IReadOnlyList<string> failures;
        try { (hits, failures) = await search.FindAsync(words, cancel); } catch (ToolException) { WasRefused = true; throw; }
        WasRefused |= failures.Count > 0;
        cancel.ThrowIfCancellationRequested();
        foreach (var h in hits) Note(h.Address);
        var s = new StringBuilder(hits.Count == 0 ? "nothing found; try other words or another language" : "Found (no sources yet: read a page to use it):");
        foreach (var h in hits) s.Append($"\n- {h.Title}{(h.Date is { } d ? $" ({d:yyyy-MM-dd})" : "")}\n  {h.Address.AbsoluteUri}\n  {h.Snippet}");
        if (failures.Count > 0) s.Append("\n(" + string.Join("; ", failures) + ")");
        if (hits.Count > 0 || failures.Count == 0) searched[words] = s.ToString();
        return s.ToString();
    }
    /// <summary>A path names the user and their files. The model of a task sees the screen and copies such things from it.</summary>
    [GeneratedRegex(@"\b[A-Za-z]:[\\/](?!/)|\\\\\w")] private static partial Regex OfThisPc();
    /// <summary>Long and of letters mixed with digits: a key or a sign-in, no word.</summary>
    private static bool IsKey(string word) => word.Length >= 20 && word.Count(char.IsAsciiDigit) >= 3 && word.Count(char.IsAsciiLetter) >= 3 && !word.Contains("://", StringComparison.Ordinal);

    public async Task<string> ReadAsync(IReadOnlyList<string> a, CancellationToken cancel)
    {
        if (a.Count == 0) throw new ToolException("read what? use web.read \"https://…\"");
        int part = 1;
        if (a.Count > 1 && (!int.TryParse(a[1], out part) || part < 1)) throw new ToolException("the second argument is the number of a part");
        var key = WebAddress.Key(WebAddress.Checked(a[0]));
        if (!known.TryGetValue(key, out var address)) throw new ToolException("this address came neither from a search, nor from a page read, nor from the user, so it is not opened; search first");
        if (!read.TryGetValue(key, out var source))
        {
            if (++pages > MostPages) throw new ToolException("that was the last page; go on with what you have");
            var page = await Task.Run(() => reader.ReadAsync(address, cancel), cancel);
            cancel.ThrowIfCancellationRequested();
            if (page.Date is { } d && d > DateOnly.FromDateTime(now().LocalDateTime).AddDays(2)) page = page with { Date = null };
            var end = WebAddress.Key(page.Address);
            if (!read.TryGetValue(end, out source)) // It may lead to one read before.
            {
                source = new(sources.Count + 1, page with { Title = Numbers().Replace(Titled(page), "").Trim(), Text = Numbers().Replace(page.Text, "") });
                sources.Add(source);
                Note(page.Address);
                foreach (var l in page.Links) try { Note(WebAddress.Checked(l.Address)); } catch (ToolException) { }
            }
            read[key] = read[end] = source;
        }
        return Part(source, part);
    }
    /// <summary>A page's own footnotes would be taken for the numbers of the sources.</summary>
    [GeneratedRegex(@"\[(?:\d{1,3}(?:\s*[,;–-]\s*\d{1,3})*|[a-z]|note \d+|przyp\.[^\]]{0,20})\]")] private static partial Regex Numbers();
    private static string Titled(WebPage p)
    {
        var title = p.Title.ReplaceLineEndings(" ").Trim();
        return title.Length == 0 ? WebAddress.Site(p.Address) : title.Length > 150 ? title[..150] + "…" : title;
    }

    private static string Part(ReadSource source, int part)
    {
        var p = source.Page;
        int parts = Math.Max(1, (p.Text.Length + PartLength - 1) / PartLength);
        if (part > parts) throw new ToolException($"the page has only {parts} parts");
        int from = (part - 1) * PartLength;
        var s = new StringBuilder($"Source [{source.Number}]: {p.Title} ({source.Site}, {(p.Date is { } d ? $"dated {d:yyyy-MM-dd}" : "no date")}), part {part} of {parts}\n\n");
        s.Append(p.Text, from, Math.Min(PartLength, p.Text.Length - from));
        if (part > 1) return s.ToString();
        // Its own pages are many and mostly beside the point; those it points to elsewhere are what one looks for.
        var links = p.Links.DistinctBy(l => WebAddress.Key(l.Address)).Where(l => l.Address.AbsoluteUri.Length <= 250).ToLookup(l => l.Address.IdnHost == p.Address.IdnHost);
        var shown = links[false].Take(14).Concat(links[true].Take(10)).ToList();
        if (shown.Count > 0) s.Append("\n\nLinks:");
        foreach (var l in shown) s.Append($"\n- {l.Text}: {l.Address.AbsoluteUri}");
        return s.ToString();
    }
}
