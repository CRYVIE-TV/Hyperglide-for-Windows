using System.Net.WebSockets;
using System.Text.Json.Nodes;
namespace Hyperglide.Commands;

/// <summary>Limits of the single steps.</summary>
public sealed record ObsTimeouts
{
    public TimeSpan Connect { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan Read { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan Control { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Stopping writes the end of the file first.</summary>
    public TimeSpan Finish { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>For OBS to answer after it was started.</summary>
    public TimeSpan LaunchWait { get; init; } = TimeSpan.FromSeconds(25);
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>For the recording to run after OBS took the start.</summary>
    public TimeSpan StartWait { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>Controls a recording in OBS Studio. Each command reads the state first and acts only when it fits. A command that changes
/// the recording is sent once and never repeated. Nothing is ever discarded. OBS is started only for Start and OpenControls.
/// With approve, a change asks after the state is known and goes on only for the same recording: the connection stays open during
/// the question, and OBS tells over it when a recording begins or ends.</summary>
public sealed class RecordingControl(Func<string> address, ISecretStore secrets, IObsApp? app = null, ObsTimeouts? timeouts = null)
{
    public const string PasswordName = "obs-websocket";
    private enum Phase { Idle, Recording, Paused }
    private readonly record struct State(Phase Phase, double Milliseconds) { public string Clock => RecordingControl.Clock(Milliseconds); }

    private readonly IObsApp app = app ?? new ObsApp();
    private readonly ObsTimeouts timeouts = timeouts ?? new();
    private int busy;

    /// <summary>What a status answer said: a recording is there (also paused) or not.</summary>
    public Action<bool>? OnStatus { get; set; }

    /// <summary>Returns what to tell the user. Errors are ObsException.</summary>
    public async Task<string> PerformAsync(RecordingCommand command, Func<Task>? approve = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new ObsException(ObsError.Busy);
        try
        {
            if (command == RecordingCommand.OpenControls) return await OpenControlsAsync(approve, cancel);
            using var client = await ConnectAsync(command == RecordingCommand.Start, cancel);
            return command switch
            {
                RecordingCommand.Start => await StartAsync(client, cancel),
                RecordingCommand.Pause => await PauseAsync(client, approve, cancel),
                RecordingCommand.Resume => await ResumeAsync(client, approve, cancel),
                RecordingCommand.Marker => await MarkerAsync(client, approve, cancel),
                RecordingCommand.Finish => await FinishAsync(client, approve, cancel),
                _ => await StatusAsync(client, cancel),
            };
        }
        finally { busy = 0; }
    }

    private static ObsException Invalid(string key, params object[] args) => new(ObsError.InvalidState, L10n.Format(key, args));

    private async Task<string> StartAsync(ObsClient client, CancellationToken cancel)
    {
        var state = await ReadAsync(client, cancel);
        if (state.Phase != Phase.Idle) throw Invalid("obs.msg.already_recording", state.Clock);
        await SendAsync(client, "StartRecord", "obs.action.start", timeouts.Control, cancel);
        // OBS answers before the encoder runs, and shows its own window when that fails.
        for (var waiting = System.Diagnostics.Stopwatch.StartNew(); ;)
        {
            try { if ((await ReadAsync(client, cancel)).Phase != Phase.Idle) return L10n.Tr("obs.msg.started"); }
            catch (ObsException) { throw new ObsException(ObsError.StartUnconfirmed); }
            if (waiting.Elapsed > timeouts.StartWait) throw new ObsException(ObsError.StartUnconfirmed);
            await Task.Delay(timeouts.Poll < TimeSpan.FromMilliseconds(200) ? timeouts.Poll : TimeSpan.FromMilliseconds(200), cancel);
        }
    }

    private async Task<string> PauseAsync(ObsClient client, Func<Task>? approve, CancellationToken cancel)
    {
        var state = await ReadAsync(client, cancel);
        if (state.Phase == Phase.Paused) return L10n.Format("obs.msg.already_paused", state.Clock);
        if (state.Phase == Phase.Idle) throw Invalid("obs.msg.nothing_to_pause");
        state = await ApprovedAsync(client, state, approve, cancel, Phase.Recording);
        await SendAsync(client, "PauseRecord", "obs.action.pause", timeouts.Control, cancel);
        return L10n.Format("obs.msg.paused", state.Clock);
    }

    private async Task<string> ResumeAsync(ObsClient client, Func<Task>? approve, CancellationToken cancel)
    {
        var state = await ReadAsync(client, cancel);
        if (state.Phase == Phase.Recording) return L10n.Format("obs.msg.already_running", state.Clock);
        if (state.Phase == Phase.Idle) throw Invalid("obs.msg.nothing_to_resume");
        await ApprovedAsync(client, state, approve, cancel, Phase.Paused);
        await SendAsync(client, "ResumeRecord", "obs.action.resume", timeouts.Control, cancel);
        return L10n.Tr("obs.msg.resumed");
    }

    private async Task<string> MarkerAsync(ObsClient client, Func<Task>? approve, CancellationToken cancel)
    {
        var state = await ReadAsync(client, cancel);
        if (state.Phase == Phase.Paused) throw Invalid("obs.msg.marker_paused");
        if (state.Phase == Phase.Idle) throw Invalid("obs.msg.marker_idle");
        state = await ApprovedAsync(client, state, approve, cancel, Phase.Recording);
        try { await SendAsync(client, "CreateRecordChapter", "obs.action.marker", timeouts.Control, cancel); }
        // 204: a request this version doesn't know. The others: the output can't take chapters (only Hybrid MP4 and MOV can).
        catch (ObsRequestException e) when (e.Code == 204) { throw new ObsException(ObsError.ChaptersNeedUpdate); }
        catch (ObsRequestException e) when (e.Code is 205 or 504 or >= 600 and < 800) { throw new ObsException(ObsError.ChaptersNeedFormat); }
        catch (ObsRequestException e) { throw Refused("obs.action.marker", e); }
        return L10n.Format("obs.msg.marker_added", state.Clock);
    }

    private async Task<string> FinishAsync(ObsClient client, Func<Task>? approve, CancellationToken cancel)
    {
        var state = await ReadAsync(client, cancel);
        if (state.Phase == Phase.Idle) throw Invalid("obs.msg.nothing_to_finish");
        state = await ApprovedAsync(client, state, approve, cancel, Phase.Recording, Phase.Paused);
        var result = await SendAsync(client, "StopRecord", "obs.action.finish", timeouts.Finish, cancel);
        return ObsClient.Text(result["outputPath"]) is { Length: > 0 } path && Path.GetFileName(path.Replace('/', '\\')) is { Length: > 0 } name
            ? L10n.Format("obs.msg.finished", state.Clock, name) : L10n.Format("obs.msg.finished_no_file", state.Clock);
    }

    private async Task<string> StatusAsync(ObsClient client, CancellationToken cancel)
    {
        var state = await ReadAsync(client, cancel);
        OnStatus?.Invoke(state.Phase != Phase.Idle);
        return state.Phase == Phase.Idle ? L10n.Tr("obs.msg.status_idle") : L10n.Format(state.Phase == Phase.Paused ? "obs.msg.status_paused" : "obs.msg.status_recording", state.Clock);
    }

    /// <summary>Only a window is shown, so OBS needn't answer over its server.</summary>
    private async Task<string> OpenControlsAsync(Func<Task>? approve, CancellationToken cancel)
    {
        if (!app.IsInstalled) throw new ObsException(ObsError.NotInstalled);
        if (approve is not null) await approve();
        cancel.ThrowIfCancellationRequested();
        if (app.IsRunning) app.BringToFront(); else app.Launch();
        return L10n.Tr("obs.msg.opened");
    }

    /// <summary>Asks once, then reads the state again: the same recording, in a phase that still fits.</summary>
    private async Task<State> ApprovedAsync(ObsClient client, State state, Func<Task>? approve, CancellationToken cancel, params Phase[] phases)
    {
        if (approve is null) return state;
        int changes = client.RecordingChanges;
        await approve();
        cancel.ThrowIfCancellationRequested();
        State current;
        try { current = await ReadAsync(client, cancel); }
        catch (ObsException) { throw Invalid("risk.consent.stopped_unverifiable"); }
        return client.RecordingChanges == changes && phases.Contains(current.Phase) ? current : throw Invalid("risk.consent.stopped_changed");
    }

    private async Task<State> ReadAsync(ObsClient client, CancellationToken cancel)
    {
        try
        {
            var data = await client.RequestAsync("GetRecordStatus", timeouts.Read, cancel);
            if (data["outputActive"] is not JsonValue active || !active.TryGetValue(out bool on)) throw new ObsException(ObsError.Protocol);
            bool paused = data["outputPaused"] is JsonValue p && p.TryGetValue(out bool value) && value;
            return new(!on ? Phase.Idle : paused ? Phase.Paused : Phase.Recording, ObsClient.Number(data["outputDuration"]) ?? 0);
        }
        catch (ObsRequestException e) { throw Refused("obs.action.status", e); }
        catch (Exception e) when (e is WebSocketException or TimeoutException or InvalidOperationException) { throw Silent(); }
    }

    private static ObsException Refused(string action, ObsRequestException e) =>
        new(ObsError.Refused, L10n.Tr(action), string.IsNullOrWhiteSpace(e.Message) ? $"{e.Code}" : e.Message.Trim());

    private static async Task<JsonObject> SendAsync(ObsClient client, string request, string action, TimeSpan limit, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try { return await client.RequestAsync(request, limit, cancel); }
        catch (ObsRequestException e) when (request != "CreateRecordChapter") { throw Refused(action, e); }
        catch (TimeoutException) { throw new ObsException(ObsError.NoResponse, L10n.Tr(action), (int)limit.TotalSeconds); }
        catch (Exception e) when (e is WebSocketException or InvalidOperationException) { throw new ObsException(ObsError.Interrupted, L10n.Tr(action)); }
    }

    private bool IsLocal => ObsClient.ParseAddress(address())?.IsLoopback != false;
    private ObsException Silent() => new(IsLocal ? ObsError.ServerOff : ObsError.Unreachable);

    private async Task<ObsClient> ConnectAsync(bool launch, CancellationToken cancel)
    {
        var url = ObsClient.ParseAddress(address()) ?? throw new ObsException(ObsError.BadAddress);
        // OBS that is surely closed needn't be waited for.
        if (await TryConnectAsync(url, cancel) is { } client) return client;
        if (!url.IsLoopback) throw new ObsException(ObsError.Unreachable);
        if (app.IsRunning) throw new ObsException(ObsError.ServerOff);
        if (!app.IsInstalled) throw new ObsException(ObsError.NotInstalled);
        if (!launch) throw new ObsException(ObsError.NotRunning);
        cancel.ThrowIfCancellationRequested();
        app.Launch();
        for (var waiting = System.Diagnostics.Stopwatch.StartNew(); waiting.Elapsed < timeouts.LaunchWait;)
        {
            await Task.Delay(timeouts.Poll, cancel);
            if (await TryConnectAsync(url, cancel) is not { } started) continue;
            try
            {
                // Until its scenes are loaded, OBS answers every request with "not ready" (207).
                await started.RequestAsync("GetRecordStatus", timeouts.Read, cancel);
                return started;
            }
            catch (Exception e) when (e is ObsRequestException or WebSocketException or TimeoutException) { started.Dispose(); }
            catch { started.Dispose(); throw; }
        }
        throw new ObsException(ObsError.ServerOff);
    }

    private async Task<ObsClient?> TryConnectAsync(Uri url, CancellationToken cancel)
    {
        try { return await ObsClient.ConnectAsync(url, () => secrets.Read(PasswordName), timeouts.Connect, cancel); }
        catch (Exception e) when (e is WebSocketException or TimeoutException)
        {
            cancel.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>"m:ss" or "h:mm:ss".</summary>
    internal static string Clock(double milliseconds)
    {
        long total = (long)Math.Max(0, milliseconds / 1000);
        return total >= 3600 ? $"{total / 3600}:{total % 3600 / 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
    }
}
