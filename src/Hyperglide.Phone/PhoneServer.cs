using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
namespace Hyperglide.Phone;

/// <summary>The page for the phone and its live line, on this PC's own address only: Tailscale brings the phone here. Every request must
/// come through it from the owner's own Tailscale account, before the pairing and the PIN are even looked at.</summary>
internal sealed class PhoneServer(PhoneAccess access, string host, string owner, int port, Action<PhoneLine> onLine) : IAsyncDisposable
{
    private const string Device = "__Host-hyperglide";
    private static readonly TimeSpan HelloWithin = TimeSpan.FromSeconds(10);
    private static readonly Dictionary<string, (string File, string Type)> Files = new()
    {
        ["/"] = ("index.html", "text/html; charset=utf-8"), ["/app.js"] = ("app.js", "text/javascript; charset=utf-8"), ["/app.css"] = ("app.css", "text/css; charset=utf-8"),
        ["/manifest.webmanifest"] = ("manifest.webmanifest", "application/manifest+json"), ["/icon.png"] = ("icon.png", "image/png"),
        ["/worker.js"] = ("worker.js", "text/javascript; charset=utf-8"), ["/sound.js"] = ("sound.js", "text/javascript; charset=utf-8"),
    };
    private sealed record Words(string? Code, string? Pin, string? Session);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private WebApplication? app;
    private string Origin => "https://" + host;

    /// <exception cref="IOException">Another program has the port.</exception>
    public async Task StartAsync()
    {
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 4096;
            k.Limits.MaxConcurrentConnections = 32;
            k.Listen(IPAddress.Loopback, port);
        });
        app = builder.Build();
        app.UseWebSockets(new() { KeepAliveInterval = TimeSpan.FromSeconds(10), KeepAliveTimeout = TimeSpan.FromSeconds(15) });
        app.Run(AnswerAsync);
        await app.StartAsync();
    }

    private async Task AnswerAsync(HttpContext c)
    {
        var (request, response) = (c.Request, c.Response);
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Permissions-Policy"] = "microphone=(self), camera=(), geolocation=()";
        response.Headers.ContentSecurityPolicy = $"default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; manifest-src 'self'; worker-src 'self'; connect-src 'self' wss://{host}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        // Another web page on this PC could reach the port under a name of its own (DNS rebinding); the name must be ours. Tailscale names
        // the visitor itself and drops the header from anyone who sends it; someone from outside (Funnel) has none.
        if (!string.Equals(request.Host.Host, host, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(request.Headers["Tailscale-User-Login"], owner, StringComparison.OrdinalIgnoreCase)) { response.StatusCode = 403; return; }

        var path = request.Path.Value ?? "";
        if (HttpMethods.IsGet(request.Method) && Files.TryGetValue(path, out var file))
        {
            response.ContentType = file.Type;
            await using var stream = typeof(PhoneServer).Assembly.GetManifestResourceStream("web/" + file.File)!;
            await stream.CopyToAsync(response.Body);
            return;
        }
        if (HttpMethods.IsGet(request.Method) && path == "/api/state") { await Send(c, new { paired = access.Knows(request.Cookies[Device]) }); return; }
        // Everything else changes something: only our own page may ask for it.
        if (request.Headers.Origin != Origin) { response.StatusCode = 403; return; }
        if (path == "/api/live" && c.WebSockets.IsWebSocketRequest) { await LiveAsync(c); return; }
        if (!HttpMethods.IsPost(request.Method) || !request.HasJsonContentType()) { response.StatusCode = 404; return; }
        Words? words;
        try { words = await JsonSerializer.DeserializeAsync<Words>(request.Body, Json); }
        catch (Exception e) when (e is JsonException or BadHttpRequestException) { words = null; }
        switch (path)
        {
            case "/api/pair":
                var paired = access.Pair(words?.Code ?? "", words?.Pin ?? "", out var device);
                if (paired == PairResult.Paired)
                    response.Cookies.Append(Device, device, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(400) });
                await Send(c, new { result = paired.ToString() });
                break;
            case "/api/enter":
                var entered = access.Enter(request.Cookies[Device], words?.Pin ?? "", out var session, out int left);
                await Send(c, new { result = entered.ToString(), session, triesLeft = left });
                break;
            default: response.StatusCode = 404; break;
        }
    }

    private static Task Send(HttpContext c, object what) => c.Response.WriteAsJsonAsync(what, Json);

    private async Task LiveAsync(HttpContext c)
    {
        using var socket = await c.WebSockets.AcceptWebSocketAsync();
        var device = c.Request.Cookies[Device];
        string? session = null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted);
            limit.CancelAfter(HelloWithin);
            var buffer = new byte[1024];
            var hello = await socket.ReceiveAsync(buffer.AsMemory(), limit.Token);
            if (hello is { MessageType: WebSocketMessageType.Text, EndOfMessage: true }) session = JsonSerializer.Deserialize<Words>(buffer.AsSpan(0, hello.Count), Json)?.Session;
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or JsonException) { }
        if (!access.IsOpen(device, session)) { await PhoneLine.CloseAsync(socket, "pin"); return; }
        var line = new PhoneLine(socket, () => access.IsOpen(device, session), () => access.HasEnded(device, session));
        onLine(line);
        await line.ReadAsync(c.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        if (app is null) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await app.StopAsync(limit.Token); } catch (OperationCanceledException) { }
        await app.DisposeAsync();
    }
}
