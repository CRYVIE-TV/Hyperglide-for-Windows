using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
namespace Hyperglide.Commands.Tests;

/// <summary>The obs-websocket v5 server of an OBS Studio, in this process.</summary>
internal sealed class FakeObs : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly List<WebSocket> sockets = [];
    public string? Password;
    public bool Active, Paused, IgnoresStart;
    public double Duration = 65_000;
    public readonly List<string> Requests = [];
    /// <summary>Requests that fail with a code, get no answer (0) or break the connection (-1).</summary>
    public readonly Dictionary<string, int> Fails = [];
    public string? OutputPath = "C:/Nagrania/film.mp4";
    public string Hello = "";
    public string Address => $"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";

    public FakeObs() { listener.Start(); _ = AcceptAsync(); }
    private async Task AcceptAsync()
    {
        try { while (true) { var c = await listener.AcceptTcpClientAsync(stop.Token); _ = Task.Run(() => ServeAsync(c)); } } catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }
    private static string Hash(string s) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var head = "";
            var one = new byte[1];
            while (!head.EndsWith("\r\n\r\n")) { if (await stream.ReadAsync(one) == 0) return; head += (char)one[0]; }
            string Header(string name) => head.Split("\r\n").First(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)).Split(':', 2)[1].Trim();
            Assert.Equal("obswebsocket.json", Header("Sec-WebSocket-Protocol"));
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(Header("Sec-WebSocket-Key") + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\nSec-WebSocket-Protocol: obswebsocket.json\r\n\r\n"));
            using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
            var hello = new JsonObject { ["obsWebSocketVersion"] = "5.5.0", ["rpcVersion"] = 1 };
            if (Password is not null) hello["authentication"] = new JsonObject { ["challenge"] = "wyzwanie", ["salt"] = "sól" };
            if (Hello.Length > 0) await SendRaw(socket, Hello); else await Send(socket, 0, hello);
            var identify = await Receive(socket);
            if (Password is not null && (string?)identify["d"]!["authentication"] != Hash(Hash(Password + "sól") + "wyzwanie"))
            {
                await socket.CloseAsync((WebSocketCloseStatus)4009, "Authentication failed.", default);
                return;
            }
            lock (sockets) sockets.Add(socket);
            await Send(socket, 2, new() { ["negotiatedRpcVersion"] = 1 });
            while (true)
            {
                var d = (await Receive(socket))["d"]!;
                var type = (string)d["requestType"]!;
                lock (Requests) Requests.Add(type);
                if (Fails.TryGetValue(type, out int code) && code <= 0) { if (code == 0) continue; client.Close(); return; }
                var data = new JsonObject();
                if (code > 0) { }
                else if (type == "GetRecordStatus") data = new() { ["outputActive"] = Active, ["outputPaused"] = Paused, ["outputDuration"] = Duration, ["outputBytes"] = 1 };
                else if (type == "StartRecord") { if (!IgnoresStart) await ChangeAsync(true); }
                else if (type == "StopRecord") { await ChangeAsync(false); if (OutputPath is not null) data["outputPath"] = OutputPath; }
                else if (type is "PauseRecord" or "ResumeRecord") Paused = type == "PauseRecord";
                await Send(socket, 7, new() { ["requestType"] = type, ["requestId"] = (string)d["requestId"]!, ["requestStatus"] = new JsonObject { ["result"] = code == 0, ["code"] = code == 0 ? 100 : code, ["comment"] = code > 0 ? "powód" : null }, ["responseData"] = data });
            }
        }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { }
    }
    /// <summary>A recording begins or ends, by whoever's hand.</summary>
    public async Task ChangeAsync(bool on)
    {
        (Active, Paused) = (on, false);
        WebSocket[] all;
        lock (sockets) all = [.. sockets];
        foreach (var s in all.Where(s => s.State == WebSocketState.Open))
            await Send(s, 5, new() { ["eventType"] = "RecordStateChanged", ["eventIntent"] = 64, ["eventData"] = new JsonObject { ["outputActive"] = on, ["outputState"] = on ? "OBS_WEBSOCKET_OUTPUT_STARTED" : "OBS_WEBSOCKET_OUTPUT_STOPPED" } });
    }
    private Task Send(WebSocket s, int op, JsonObject d) => SendRaw(s, new JsonObject { ["op"] = op, ["d"] = d }.ToJsonString());
    private Task SendRaw(WebSocket s, string text) => s.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, stop.Token);
    private async Task<JsonNode> Receive(WebSocket s)
    {
        var buffer = new byte[65536];
        var r = await s.ReceiveAsync(buffer, stop.Token);
        return r.MessageType == WebSocketMessageType.Close ? throw new WebSocketException() : JsonNode.Parse(buffer.AsSpan(0, r.Count))!;
    }
    public int Count(string request) { lock (Requests) return Requests.Count(r => r == request); }
    public void Dispose() { stop.Cancel(); listener.Stop(); }
}

public class ObsTests
{
    private sealed class App : IObsApp
    {
        public bool IsInstalled { get; set; } = true;
        public bool IsRunning { get; set; } = true;
        public int Launches, Fronts;
        public Action? OnLaunch;
        public void Launch() { Launches++; IsRunning = true; OnLaunch?.Invoke(); }
        public void BringToFront() => Fronts++;
    }
    private static readonly ObsTimeouts Quick = new()
    {
        Connect = TimeSpan.FromSeconds(5), Read = TimeSpan.FromSeconds(5), Control = TimeSpan.FromMilliseconds(400), Finish = TimeSpan.FromMilliseconds(400), LaunchWait = TimeSpan.FromSeconds(3),
        Poll = TimeSpan.FromMilliseconds(20), StartWait = TimeSpan.FromMilliseconds(200),
    };
    private readonly App app = new();
    private readonly MemorySecrets secrets = new();
    private RecordingControl Control(FakeObs obs) => Control(obs.Address);
    private RecordingControl Control(string address) => new(() => address, secrets, app, Quick);
    private static async Task Fails(ObsError kind, Func<Task> action, string? message = null)
    {
        var e = await Assert.ThrowsAsync<ObsException>(action);
        Assert.Equal(kind, e.Kind);
        if (message is not null) Assert.Equal(message, e.Message);
    }

    [Fact] public async Task A_recording_from_start_to_finish()
    {
        using var obs = new FakeObs();
        var c = Control(obs);
        Assert.Equal(L10n.Tr("obs.msg.status_idle"), await c.PerformAsync(RecordingCommand.Status));
        Assert.Equal(L10n.Tr("obs.msg.started"), await c.PerformAsync(RecordingCommand.Start));
        Assert.Equal(L10n.Format("obs.msg.status_recording", "1:05"), await c.PerformAsync(RecordingCommand.Status));
        Assert.Equal(L10n.Format("obs.msg.marker_added", "1:05"), await c.PerformAsync(RecordingCommand.Marker));
        Assert.Equal(L10n.Format("obs.msg.paused", "1:05"), await c.PerformAsync(RecordingCommand.Pause));
        Assert.Equal(L10n.Format("obs.msg.status_paused", "1:05"), await c.PerformAsync(RecordingCommand.Status));
        Assert.Equal(L10n.Tr("obs.msg.resumed"), await c.PerformAsync(RecordingCommand.Resume));
        obs.Duration = 3_661_000;
        Assert.Equal(L10n.Format("obs.msg.finished", "1:01:01", "film.mp4"), await c.PerformAsync(RecordingCommand.Finish));
        Assert.False(obs.Active);
        Assert.Equal(0, app.Launches);
    }

    [Fact] public async Task Commands_that_do_not_fit_the_state_change_nothing()
    {
        using var obs = new FakeObs();
        var c = Control(obs);
        await Fails(ObsError.InvalidState, () => c.PerformAsync(RecordingCommand.Pause), L10n.Tr("obs.msg.nothing_to_pause"));
        await Fails(ObsError.InvalidState, () => c.PerformAsync(RecordingCommand.Resume), L10n.Tr("obs.msg.nothing_to_resume"));
        await Fails(ObsError.InvalidState, () => c.PerformAsync(RecordingCommand.Marker), L10n.Tr("obs.msg.marker_idle"));
        await Fails(ObsError.InvalidState, () => c.PerformAsync(RecordingCommand.Finish), L10n.Tr("obs.msg.nothing_to_finish"));
        obs.Active = true;
        await Fails(ObsError.InvalidState, () => c.PerformAsync(RecordingCommand.Start), L10n.Format("obs.msg.already_recording", "1:05"));
        Assert.Equal(L10n.Format("obs.msg.already_running", "1:05"), await c.PerformAsync(RecordingCommand.Resume));
        obs.Paused = true;
        Assert.Equal(L10n.Format("obs.msg.already_paused", "1:05"), await c.PerformAsync(RecordingCommand.Pause));
        await Fails(ObsError.InvalidState, () => c.PerformAsync(RecordingCommand.Marker), L10n.Tr("obs.msg.marker_paused"));
        Assert.All(obs.Requests, r => Assert.Equal("GetRecordStatus", r));
    }

    [Fact] public async Task The_password_is_answered_as_OBS_asks()
    {
        using var obs = new FakeObs { Password = "tajne żółte" };
        await Fails(ObsError.PasswordNeeded, () => Control(obs).PerformAsync(RecordingCommand.Status));
        secrets.Write("obs-websocket", "złe");
        await Fails(ObsError.WrongPassword, () => Control(obs).PerformAsync(RecordingCommand.Status));
        secrets.Write("obs-websocket", "tajne żółte");
        await Control(obs).PerformAsync(RecordingCommand.Status);
        // The example of the protocol's own documentation.
        Assert.Equal("1Ct943GAT+6YQUUX47Ia/ncufilbe6+oD6lY+5kaCu4=", ObsClient.Answer("supersecretpassword", "lM1GncleQOaCu9lT1yeUZhFYnqhsLLP1G5lAGo3ixaI=", "+IxH4CnCiqpX1rM9scsNynZzbOe4KhDeYcTNS3PDaeY="));
    }

    [Fact] public async Task A_silent_or_missing_OBS_is_named_as_what_it_is()
    {
        const string dead = "ws://127.0.0.1:1";
        await Fails(ObsError.ServerOff, () => Control(dead).PerformAsync(RecordingCommand.Status));
        await Fails(ObsError.ServerOff, () => Control(dead).PerformAsync(RecordingCommand.Start));
        app.IsRunning = false;
        foreach (var c in new[] { RecordingCommand.Status, RecordingCommand.Pause, RecordingCommand.Resume, RecordingCommand.Marker, RecordingCommand.Finish })
            await Fails(ObsError.NotRunning, () => Control(dead).PerformAsync(c));
        app.IsInstalled = false;
        await Fails(ObsError.NotInstalled, () => Control(dead).PerformAsync(RecordingCommand.Start));
        await Fails(ObsError.NotInstalled, () => Control(dead).PerformAsync(RecordingCommand.OpenControls));
        await Fails(ObsError.BadAddress, () => Control("127.0.0.1").PerformAsync(RecordingCommand.Start));
        await Fails(ObsError.BadAddress, () => Control("http://127.0.0.1:4455").PerformAsync(RecordingCommand.Start));
        Assert.Equal(0, app.Launches);
    }

    [Fact] public async Task Start_launches_a_closed_OBS_and_waits_until_it_is_ready()
    {
        using var obs = new FakeObs();
        var address = "ws://127.0.0.1:1";
        app.IsRunning = false;
        obs.Fails["GetRecordStatus"] = 207;
        app.OnLaunch = () => { address = obs.Address; _ = Task.Delay(150).ContinueWith(_ => obs.Fails.Clear()); };
        // The address is read once per command, so the server answers at the one it had: launch, then connect.
        var control = new RecordingControl(() => obs.Address, secrets, app, Quick);
        await Fails(ObsError.Refused, () => control.PerformAsync(RecordingCommand.Status));
        obs.Fails.Clear();
        await control.PerformAsync(RecordingCommand.Start);
        Assert.Equal(1, obs.Count("StartRecord"));
        app.IsRunning = false;
        app.OnLaunch = null;
        await Fails(ObsError.ServerOff, () => Control("ws://127.0.0.1:1").PerformAsync(RecordingCommand.Start));
        Assert.Equal(1, app.Launches);
    }

    [Fact] public async Task A_change_without_an_answer_is_never_repeated()
    {
        using var obs = new FakeObs();
        obs.Fails["StartRecord"] = 0;
        await Fails(ObsError.NoResponse, () => Control(obs).PerformAsync(RecordingCommand.Start));
        obs.Fails["StartRecord"] = -1;
        await Fails(ObsError.Interrupted, () => Control(obs).PerformAsync(RecordingCommand.Start));
        obs.Fails.Clear();
        obs.IgnoresStart = true;
        await Fails(ObsError.StartUnconfirmed, () => Control(obs).PerformAsync(RecordingCommand.Start));
        Assert.Equal(3, obs.Count("StartRecord"));
        obs.Active = true;
        obs.Fails["StopRecord"] = 0;
        await Fails(ObsError.NoResponse, () => Control(obs).PerformAsync(RecordingCommand.Finish));
        Assert.Equal(1, obs.Count("StopRecord"));
        obs.Fails["PauseRecord"] = 702;
        await Fails(ObsError.Refused, () => Control(obs).PerformAsync(RecordingCommand.Pause), L10n.Format("obs.error.refused", L10n.Tr("obs.action.pause"), "powód"));
    }

    [Fact] public async Task Markers_explain_what_they_need()
    {
        using var obs = new FakeObs { Active = true };
        obs.Fails["CreateRecordChapter"] = 204;
        await Fails(ObsError.ChaptersNeedUpdate, () => Control(obs).PerformAsync(RecordingCommand.Marker));
        obs.Fails["CreateRecordChapter"] = 702;
        await Fails(ObsError.ChaptersNeedFormat, () => Control(obs).PerformAsync(RecordingCommand.Marker));
        Assert.True(obs.Active);
    }

    [Fact] public async Task A_question_holds_for_the_same_recording_only()
    {
        using var obs = new FakeObs { Active = true };
        int asked = 0;
        await Control(obs).PerformAsync(RecordingCommand.Pause, () => { asked++; return Task.CompletedTask; });
        Assert.Equal((1, true), (asked, obs.Paused));
        await Fails(ObsError.InvalidState, () => Control(obs).PerformAsync(RecordingCommand.Resume, async () => { await obs.ChangeAsync(false); await obs.ChangeAsync(true); obs.Paused = true; }), L10n.Tr("risk.consent.stopped_changed"));
        await Fails(ObsError.InvalidState, () => Control(obs).PerformAsync(RecordingCommand.Resume, () => { obs.Paused = false; return Task.CompletedTask; }), L10n.Tr("risk.consent.stopped_changed"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Control(obs).PerformAsync(RecordingCommand.Finish, () => throw new OperationCanceledException()));
        asked = 0;
        await Control(obs).PerformAsync(RecordingCommand.Status, () => { asked++; return Task.CompletedTask; });
        Assert.Equal((0, 0, 0), (asked, obs.Count("ResumeRecord"), obs.Count("StopRecord")));
    }

    [Fact] public async Task One_command_at_a_time_and_a_stopped_one_sends_nothing()
    {
        using var obs = new FakeObs { Active = true };
        var c = Control(obs);
        var gate = new TaskCompletionSource();
        var stop = new CancellationTokenSource();
        var first = c.PerformAsync(RecordingCommand.Finish, () => gate.Task, stop.Token);
        await Fails(ObsError.Busy, () => c.PerformAsync(RecordingCommand.Status));
        stop.Cancel();
        gate.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.PerformAsync(RecordingCommand.Pause, cancel: new(true)));
        Assert.Equal(0, obs.Count("StopRecord") + obs.Count("PauseRecord"));
        await c.PerformAsync(RecordingCommand.Status);
    }

    [Fact] public async Task Opening_the_window_needs_no_server_and_status_is_reported()
    {
        await Control("ws://127.0.0.1:1").PerformAsync(RecordingCommand.OpenControls);
        app.IsRunning = false;
        await Control("ws://127.0.0.1:1").PerformAsync(RecordingCommand.OpenControls);
        Assert.Equal((1, 1), (app.Fronts, app.Launches));
        using var obs = new FakeObs { Active = true, Paused = true };
        var c = Control(obs);
        var seen = new List<bool>();
        c.OnStatus = seen.Add;
        await c.PerformAsync(RecordingCommand.Status);
        obs.Active = false;
        await c.PerformAsync(RecordingCommand.Status);
        Assert.Equal([true, false], seen);
    }

    [Fact] public async Task Another_server_is_not_taken_for_OBS()
    {
        foreach (var hello in new[] { "cześć", "[]", """{"op":3,"d":{}}""", """{"op":0,"d":{}}""" })
        {
            using var obs = new FakeObs { Hello = hello };
            await Fails(ObsError.Protocol, () => Control(obs).PerformAsync(RecordingCommand.Status));
        }
    }
}
