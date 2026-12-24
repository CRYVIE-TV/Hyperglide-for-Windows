using System.Net.WebSockets;
using System.Text.Json;
namespace Hyperglide.Phone;

/// <summary>The live line to the phone while its page is open: JSON messages and sound. Events come on any thread.</summary>
public sealed class PhoneLine
{
    private const int LongestMessage = 64 * 1024;
    private readonly WebSocket socket;
    private readonly Func<bool> isOpen, hasEnded;
    private readonly SemaphoreSlim sending = new(1, 1);
    private readonly CancellationTokenSource ended = new();
    private int ending;

    internal PhoneLine(WebSocket socket, Func<bool> isOpen, Func<bool> hasEnded) => (this.socket, this.isOpen, this.hasEnded) = (socket, isOpen, hasEnded);

    /// <summary>A page left open tells nothing any more once its visit is over. True: it has ended.</summary>
    internal bool EndIfOver()
    {
        if (!IsEnded && hasEnded()) End("pin");
        return IsEnded;
    }

    public event Action<JsonElement>? Message;
    public event Action<ReadOnlyMemory<byte>>? Sound;
    public event Action? Ended;
    public bool IsEnded => Volatile.Read(ref ending) != 0;

    /// <summary>False when the line is gone.</summary>
    public Task<bool> SendAsync(object message) => SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web), WebSocketMessageType.Text);
    public Task<bool> SendSoundAsync(ReadOnlyMemory<byte> sound) => SendAsync(sound, WebSocketMessageType.Binary);

    private async Task<bool> SendAsync(ReadOnlyMemory<byte> bytes, WebSocketMessageType type)
    {
        if (EndIfOver()) return false;
        try
        {
            await sending.WaitAsync(ended.Token);
            try { await socket.SendAsync(bytes, type, true, ended.Token); return true; }
            finally { sending.Release(); }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException) { return false; }
    }

    internal async Task ReadAsync(CancellationToken cancel)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, ended.Token);
        var buffer = new byte[LongestMessage];
        var why = "bye";
        try
        {
            while (true)
            {
                int length = 0;
                ValueWebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(buffer.AsMemory(length), both.Token);
                    length += part.Count;
                    if (length == LongestMessage && !part.EndOfMessage) return;
                } while (!part.EndOfMessage);
                if (part.MessageType == WebSocketMessageType.Close) return;
                if (!isOpen()) { why = "pin"; return; } // Unpaired, or open for too long.
                if (part.MessageType == WebSocketMessageType.Binary) Sound?.Invoke(buffer.AsMemory(0, length));
                else
                {
                    using var json = JsonDocument.Parse(buffer.AsMemory(0, length));
                    Message?.Invoke(json.RootElement.Clone());
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or JsonException) { }
        finally
        {
            if (Interlocked.Exchange(ref ending, 1) == 0) await CloseAsync(socket, why);
            ended.Cancel();
            Ended?.Invoke();
        }
    }

    /// <summary>Hangs up and tells the phone why, so it doesn't call again by itself: "hangup", "elsewhere" (another page took over) or "pin".</summary>
    public void End(string why = "hangup")
    {
        if (Interlocked.Exchange(ref ending, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            // A canceled read or write would tear the line down before the reason is through.
            bool mine = await sending.WaitAsync(TimeSpan.FromSeconds(1));
            if (mine) { await CloseAsync(socket, why); sending.Release(); }
            await Task.Delay(TimeSpan.FromSeconds(1));
            ended.Cancel();
        });
    }

    internal static async Task CloseAsync(WebSocket socket, string why)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived) await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, why, limit.Token); }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException) { }
    }
}
