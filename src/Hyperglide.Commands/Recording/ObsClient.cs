using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Hyperglide.Commands;

public enum ObsError
{
    NotInstalled, NotRunning,
    /// <summary>OBS runs here, but its WebSocket server doesn't answer.</summary>
    ServerOff,
    /// <summary>Nothing answers at an address on another computer.</summary>
    Unreachable,
    BadAddress, LaunchFailed, PasswordNeeded, WrongPassword,
    /// <summary>A command that changes the recording got no answer in time. It may have happened, so it is never repeated.</summary>
    NoResponse,
    /// <summary>The connection broke while such a command was under way.</summary>
    Interrupted,
    /// <summary>OBS took the start but doesn't record yet.</summary>
    StartUnconfirmed,
    /// <summary>The command makes no sense now (nothing to pause, already recording…).</summary>
    InvalidState,
    Busy, Refused, Protocol, ChaptersNeedUpdate, ChaptersNeedFormat,
}
public sealed class ObsException(ObsError kind, params object[] details) : LocalCommandException(kind == ObsError.InvalidState
    ? (string)details[0] : L10n.Format("obs.error." + JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString()), details))
{
    public ObsError Kind => kind;
    /// <summary>OBS surely didn't start recording because of this command. Otherwise the outcome is open, or a recording runs already.</summary>
    public bool IsConfirmedFailure => kind is not (ObsError.NoResponse or ObsError.Interrupted or ObsError.StartUnconfirmed or ObsError.InvalidState or ObsError.Busy or ObsError.Protocol);
}

/// <summary>OBS answered a request with a failure.</summary>
internal sealed class ObsRequestException(int code, string? comment) : Exception(comment)
{
    public int Code => code;
}

/// <summary>One signed-in obs-websocket v5 connection. One request at a time.</summary>
internal sealed class ObsClient : IDisposable
{
    private const int MaxMessageBytes = 4 << 20, OutputEvents = 1 << 6;
    private readonly ClientWebSocket socket = new();

    /// <summary>How often a recording began or ended since the connection was made.</summary>
    public int RecordingChanges { get; private set; }

    public static Uri? ParseAddress(string? address) => Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var url) && url.Scheme is "ws" or "wss" && url.Host.Length > 0 && url.UserInfo.Length == 0 ? url : null;

    /// <summary>Throws WebSocketException when nothing answers, TimeoutException after limit.</summary>
    public static async Task<ObsClient> ConnectAsync(Uri address, Func<string?> password, TimeSpan limit, CancellationToken cancel)
    {
        var client = new ObsClient();
        try
        {
            client.socket.Options.Proxy = null;
            client.socket.Options.AddSubProtocol("obswebsocket.json");
            await Limited(limit, cancel, async token =>
            {
                await client.socket.ConnectAsync(address, token);
                await client.SignInAsync(password, token);
                return true;
            });
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private async Task SignInAsync(Func<string?> password, CancellationToken cancel)
    {
        var hello = await ReceiveAsync(cancel);
        if (Int(hello["op"]) != 0 || hello["d"] is not JsonObject greeting || Int(greeting["rpcVersion"]) is not >= 1) throw new ObsException(ObsError.Protocol);
        var identify = new JsonObject { ["rpcVersion"] = 1, ["eventSubscriptions"] = OutputEvents };
        bool asked = false;
        if (greeting["authentication"] is JsonObject challenge)
        {
            if (Text(challenge["salt"]) is not { } salt || Text(challenge["challenge"]) is not { } nonce) throw new ObsException(ObsError.Protocol);
            var secret = password();
            if (string.IsNullOrEmpty(secret)) throw new ObsException(ObsError.PasswordNeeded);
            identify["authentication"] = Answer(secret, salt, nonce);
            asked = true;
        }
        await SendAsync(1, identify, cancel);
        try { if (Int((await ReceiveAsync(cancel))["op"]) != 2) throw new ObsException(ObsError.Protocol); }
        catch (WebSocketException) when (asked && (int?)socket.CloseStatus == 4009) { throw new ObsException(ObsError.WrongPassword); }
    }

    internal static string Answer(string password, string salt, string challenge)
    {
        static string Hash(string text) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return Hash(Hash(password + salt) + challenge);
    }

    /// <summary>Sends one request, once, and returns its data. Throws ObsRequestException, WebSocketException or TimeoutException.</summary>
    public Task<JsonObject> RequestAsync(string type, TimeSpan limit, CancellationToken cancel) => Limited(limit, cancel, async token =>
    {
        var id = Guid.NewGuid().ToString();
        await SendAsync(6, new() { ["requestType"] = type, ["requestId"] = id }, token);
        while (true)
        {
            var message = await ReceiveAsync(token);
            if (Int(message["op"]) != 7 || message["d"] is not JsonObject reply || Text(reply["requestId"]) != id) continue;
            if (reply["requestStatus"] is not JsonObject status) throw new ObsException(ObsError.Protocol);
            if (status["result"]?.GetValueKind() != JsonValueKind.True) throw new ObsRequestException(Int(status["code"]) ?? 0, Text(status["comment"]));
            return reply["responseData"] as JsonObject ?? [];
        }
    });

    private Task SendAsync(int op, JsonObject data, CancellationToken cancel) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(new JsonObject { ["op"] = op, ["d"] = data }.ToJsonString()), WebSocketMessageType.Text, true, cancel);

    private async Task<JsonObject> ReceiveAsync(CancellationToken cancel)
    {
        using var message = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer, cancel);
            if (part.MessageType == WebSocketMessageType.Close) throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely);
            if (message.Length + part.Count > MaxMessageBytes) throw new ObsException(ObsError.Protocol);
            message.Write(buffer, 0, part.Count);
            if (part.EndOfMessage) break;
        }
        JsonObject? parsed;
        try { parsed = JsonNode.Parse(message.ToArray()) as JsonObject; } catch (JsonException) { parsed = null; }
        if (parsed is null) throw new ObsException(ObsError.Protocol);
        if (Int(parsed["op"]) == 5 && parsed["d"] is JsonObject e && Text(e["eventType"]) == "RecordStateChanged"
            && Text((e["eventData"] as JsonObject)?["outputState"]) is "OBS_WEBSOCKET_OUTPUT_STARTING" or "OBS_WEBSOCKET_OUTPUT_STARTED" or "OBS_WEBSOCKET_OUTPUT_STOPPING" or "OBS_WEBSOCKET_OUTPUT_STOPPED")
            RecordingChanges++;
        return parsed;
    }

    internal static int? Int(JsonNode? node) => Number(node) is { } n and > int.MinValue and < int.MaxValue ? (int)n : null;
    internal static double? Number(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out double n) ? n : null;
    internal static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static async Task<T> Limited<T>(TimeSpan limit, CancellationToken cancel, Func<CancellationToken, Task<T>> body)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        source.CancelAfter(limit);
        try { return await body(source.Token); }
        catch (Exception e) when (source.IsCancellationRequested && e is OperationCanceledException or WebSocketException && source.IsCancellationRequested)
        {
            cancel.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
    }

    public void Dispose() => socket.Dispose();
}
