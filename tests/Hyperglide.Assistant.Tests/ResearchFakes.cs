using System.Net;
using System.Text;
namespace Hyperglide.Assistant.Tests;

/// <summary>The internet for a test: whole addresses, or a function for the rest. Everything asked for is kept.</summary>
internal sealed class FakeWeb : HttpMessageHandler
{
    public readonly List<HttpRequestMessage> Asked = [];
    public IEnumerable<string> Addresses => Asked.Select(r => r.RequestUri!.AbsoluteUri);
    public readonly Dictionary<string, Func<HttpResponseMessage>> Pages = [];
    public Func<Uri, HttpResponseMessage?> Else = _ => null;
    /// <summary>Holds every answer back until it is done.</summary>
    public TaskCompletionSource? Gate;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        lock (Asked) Asked.Add(request);
        if (Gate is { } gate) await gate.Task.WaitAsync(cancel);
        return Pages.TryGetValue(request.RequestUri!.AbsoluteUri, out var page) ? page() : Else(request.RequestUri) ?? new(HttpStatusCode.NotFound) { Content = new StringContent("") };
    }

    public void Html(string address, string html) => Pages[address] = () => Of(html, "text/html");
    public void To(string address, string next) => Pages[address] = () => { var r = new HttpResponseMessage(HttpStatusCode.Found) { Content = new StringContent("") }; r.Headers.TryAddWithoutValidation("Location", next); return r; };
    public static HttpResponseMessage Of(string text, string type, string charset = "utf-8") => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8) { Headers = { ContentType = new(type) { CharSet = charset } } } };

    /// <summary>Wikipedia finds nothing; Mwmbl these.</summary>
    public void Finds(params (string Title, string Address)[] hits) => Else = u => u.Host.EndsWith("wikipedia.org") ? Of("""{"query":{"search":[]}}""", "application/json") : u.Host == "api.mwmbl.org"
        ? Of(System.Text.Json.JsonSerializer.Serialize(new { results = hits.Select(h => new { title = h.Title, url = h.Address, content = "about it" }) }), "application/json") : null;
}

/// <summary>A connection that gives one prepared answer.</summary>
internal sealed class FakeConnection(string answer) : Stream
{
    private readonly MemoryStream from = new(Encoding.Latin1.GetBytes(answer));
    public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => from.Read(buffer, offset, count);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) { }
}
