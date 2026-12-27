using System.Net;
using System.Text.Json;
namespace Hyperglide.Assistant.Research;

internal sealed record SearchHit(string Title, Uri Address, string Snippet, DateOnly? Date = null);

/// <summary>The service has enough of questions for now.</summary>
/// <param name="After">When it may be asked again, as it says itself.</param>
internal sealed class SearchBusyException(string message, TimeSpan? after) : Exception(message) { public TimeSpan? After => after; }

/// <summary>A service that is asked for pages about some words. It throws ToolException when it doesn't answer, SearchBusyException when it refuses for now. Any thread.</summary>
internal interface ISearchSource
{
    string Name { get; }
    /// <summary>Whose limit it counts against: two of the same one are not asked in one breath.</summary>
    string Service { get; }
    /// <summary>How long it is left alone after a failure.</summary>
    TimeSpan Rest { get; }
    /// <summary>Counts one question where the service allows only so many. Null: it may be asked. UI thread.</summary>
    string? TakeOne() => null;
    Task<IReadOnlyList<SearchHit>> FindAsync(string words, CancellationToken cancel);
}

internal abstract class JsonSource(HttpClient client) : ISearchSource
{
    public abstract string Name { get; }
    public virtual string Service => Name;
    public virtual TimeSpan Rest => TimeSpan.FromMinutes(5);
    public virtual string? TakeOne() => null;
    protected abstract Uri Address(string words);
    protected virtual void Prepare(HttpRequestMessage request) { }
    protected abstract IEnumerable<SearchHit?> Hits(JsonElement root);

    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, CancellationToken cancel)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Address(words));
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            Prepare(request);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable) throw new SearchBusyException($"{Name} answered {(int)response.StatusCode}", response.Headers.RetryAfter is { } r ? r.Delta ?? r.Date - DateTimeOffset.UtcNow : null);
            if (response.StatusCode != HttpStatusCode.OK) throw new ToolException($"{Name} answered {(int)response.StatusCode}");
            var (bytes, _) = await WebReader.BytesAsync(response.Content, time.Token);
            using var json = JsonDocument.Parse(bytes);
            return [.. Hits(json.RootElement).OfType<SearchHit>()];
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new ToolException($"{Name} took too long"); }
        // Never the message: it may hold the address with the words.
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException or KeyNotFoundException) { throw new ToolException($"{Name} did not answer properly"); }
    }

    protected static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    /// <summary>Null: nothing one could read.</summary>
    protected static SearchHit? Hit(string title, string address, string snippet, string date = "")
    {
        try { return new(Short(HtmlText.Plain(title), 150), WebAddress.Checked(address), Short(HtmlText.Plain(snippet), 300), HtmlText.Date(date)); }
        catch (ToolException) { return null; }
    }
    private static string Short(string s, int most) => s.Length <= most ? s : s[..most] + "…";
    protected static IEnumerable<JsonElement> List(JsonElement e, params string[] path)
    {
        foreach (var name in path) if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e)) return [];
        return e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];
    }
}

/// <summary>The search of an encyclopedia, through the interface it offers to programs.</summary>
internal sealed class WikipediaSource(HttpClient client, string language) : JsonSource(client)
{
    public override string Name => "Wikipedia (" + language + ")";
    public const string Called = "Wikipedia";
    public override string Service => Called;
    protected override Uri Address(string words) => new($"https://{language}.wikipedia.org/w/api.php?action=query&list=search&srlimit=5&srprop=snippet%7Ctimestamp&format=json&formatversion=2&srsearch={Uri.EscapeDataString(words)}");
    protected override IEnumerable<SearchHit?> Hits(JsonElement root) => List(root, "query", "search").Select(r =>
        Hit(Text(r, "title") + " – Wikipedia", $"https://{language}.wikipedia.org/wiki/{Uri.EscapeDataString(Text(r, "title").Replace(' ', '_'))}", Text(r, "snippet"), Text(r, "timestamp")));
}

/// <summary>A small search engine of its own, run by volunteers. Without a key it may be asked 1000 times a month, once a second.</summary>
internal sealed class MwmblSource(HttpClient client, Func<bool> takeOne) : JsonSource(client)
{
    public const int MostInAMonth = 1000;
    public const string Called = "Mwmbl";
    public override string Name => Called;
    public override string? TakeOne() => takeOne() ? null : $"{Called} has had its {MostInAMonth} questions of this month";
    public override TimeSpan Rest => TimeSpan.FromHours(1); // Refused, it is most likely the month's number.
    protected override Uri Address(string words) => new("https://api.mwmbl.org/api/v2/search/?q=" + Uri.EscapeDataString(words));
    protected override IEnumerable<SearchHit?> Hits(JsonElement root) => List(root, "results").Take(8).Select(r => Hit(Text(r, "title"), Text(r, "url"), Text(r, "content")));
}

/// <summary>With the user's own key.</summary>
internal sealed class BraveSource(HttpClient client, string key) : JsonSource(client)
{
    public override string Name => "Brave Search";
    protected override Uri Address(string words) => new("https://api.search.brave.com/res/v1/web/search?count=8&text_decorations=false&q=" + Uri.EscapeDataString(words));
    protected override void Prepare(HttpRequestMessage request) => request.Headers.TryAddWithoutValidation("X-Subscription-Token", key);
    protected override IEnumerable<SearchHit?> Hits(JsonElement root) => List(root, "web", "results").Take(8).Select(r => Hit(Text(r, "title"), Text(r, "url"), Text(r, "description"), Text(r, "page_age")));
}

/// <summary>A SearXNG the user named. It may be on their own PC, so this one address isn't held to be public; it leads nowhere else.</summary>
internal sealed class SearxSource(HttpClient client, Uri at) : JsonSource(client)
{
    public override string Name => at.Host;
    protected override Uri Address(string words) => new(at, "search?format=json&q=" + Uri.EscapeDataString(words));
    protected override IEnumerable<SearchHit?> Hits(JsonElement root) => List(root, "results").Take(8).Select(r => Hit(Text(r, "title"), Text(r, "url"), Text(r, "content"), Text(r, "publishedDate")));
    /// <summary>Null: no address of a web service.</summary>
    public static Uri? Checked(string address) => Uri.TryCreate(address.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 ? uri : null;
}
