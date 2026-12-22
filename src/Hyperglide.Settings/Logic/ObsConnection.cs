using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Hyperglide.Settings;

/// <summary>The connection test for OBS Studio: signs in over obs-websocket v5 and leaves. It asks OBS for nothing else.</summary>
public static class ObsConnection
{
    public const string SecretName = "obs-websocket";

    /// <summary>Null for an address that isn't ws:// or wss:// with a host, or that carries a user name, a query or a fragment.</summary>
    public static Uri? ParseAddress(string text)
    {
        var t = text.Trim();
        if (t.Length > 0 && !t.Contains("://")) t = "ws://" + t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "ws" or "wss" && u is { Host.Length: > 0, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 } ? u : null;
    }

    /// <summary>What is wrong, or null when OBS let Hyperglide in.</summary>
    public static async Task<string?> TestAsync(string address, string password, CancellationToken cancel)
    {
        if (ParseAddress(address) is not { } url) return L10n.Tr("settings.obs.error.address");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        using var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("obswebsocket.json");
        try
        {
            await socket.ConnectAsync(url, limit.Token);
            if (await ReceiveAsync(socket, limit.Token) is not { } hello || Op(hello) != 0) return Refused(socket);
            string? authentication = null;
            if (hello.GetProperty("d").TryGetProperty("authentication", out var a))
            {
                if (password.Length == 0) return L10n.Tr("settings.obs.error.password_needed");
                authentication = Authentication(password, a.GetProperty("salt").GetString() ?? "", a.GetProperty("challenge").GetString() ?? "");
            }
            object identify = authentication is null ? new { rpcVersion = 1, eventSubscriptions = 0 } : new { rpcVersion = 1, eventSubscriptions = 0, authentication };
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { op = 1, d = identify }), WebSocketMessageType.Text, true, limit.Token);
            if (await ReceiveAsync(socket, limit.Token) is not { } answer || Op(answer) != 2) return Refused(socket);
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token); } catch (WebSocketException) { }
            return null;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return L10n.Tr("settings.obs.error.unreachable"); }
        catch (WebSocketException) { return L10n.Tr("settings.obs.error.unreachable"); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IOException) { return L10n.Tr("settings.obs.error.protocol"); }
    }

    internal static string Authentication(string password, string salt, string challenge)
    {
        static string Hash(string s) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        return Hash(Hash(password + salt) + challenge);
    }
    private static int Op(JsonElement e) => e.TryGetProperty("op", out var op) && op.TryGetInt32(out int n) ? n : -1;
    // 4009: the password was wrong.
    private static string Refused(ClientWebSocket s) => L10n.Tr((int?)s.CloseStatus == 4009 ? "settings.obs.error.password" : "settings.obs.error.protocol");
    private static async Task<JsonElement?> ReceiveAsync(ClientWebSocket socket, CancellationToken cancel)
    {
        using var all = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer, cancel);
            if (part.MessageType == WebSocketMessageType.Close || all.Length > 1 << 20) return null;
            all.Write(buffer, 0, part.Count);
            if (part.EndOfMessage) return JsonSerializer.Deserialize<JsonElement>(all.ToArray());
        }
    }
}
