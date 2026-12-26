namespace Hyperglide.Voice;

public enum AstraClipStatus { Idle, Starting, Recording, Analyzing }

/// <summary>JPEG frames in time order and the system sound as a mono WAV (empty: silence).</summary>
public sealed record AstraClip(IReadOnlyList<byte[]> Frames, byte[] AudioWav);

/// <summary>Sends a clip and returns its description.</summary>
public delegate Task<string> AnalyzeClip(string prompt, AstraClip clip, CancellationToken cancel);

internal interface IClipCapture
{
    Task StartAsync();
    Task<AstraClip> FinishAsync();
    void Cancel();
}

/// <summary>A push-and-hold clip of the screen and its sound, then its read-only analysis. Descriptions are text for display,
/// never parsed or run. UI thread.</summary>
/// <param name="bindAnalysis">Called on every press before anything is captured: the analysis this clip will be sent with, bound
/// to what holds at the press (the account it may go to). Throwing refuses the press.</param>
internal sealed class AstraClipController(IClipCapture capture, Func<AnalyzeClip> bindAnalysis, Func<string> prompt,
    Action<AstraClipStatus> onStatus, Action<string> onResult, Action<Exception> onError, Func<TimeSpan, Task>? delay = null)
{
    public static readonly TimeSpan MaxRecording = TimeSpan.FromSeconds(10);
    private enum Phase { Idle, Starting, Recording, Finishing, Analyzing }

    private readonly Func<TimeSpan, Task> delay = delay ?? Task.Delay;
    private Phase phase;
    /// <summary>What an earlier session still awaits is ignored once this moved on.</summary>
    private int session;
    private int analysesInFlight;
    private AnalyzeClip? analyze;
    private CancellationTokenSource? cancel;
    private bool enabled;

    public AstraClipStatus Status { get; private set; }
    public bool IsKeyDown { get; private set; }
    /// <summary>From the press until the analysis it sent has come back, also once it was cancelled: no other model may be
    /// activated meanwhile.</summary>
    public bool IsConnectionInUse => phase != Phase.Idle || analysesInFlight > 0;
    /// <summary>Turning this off cancels a session without sending anything.</summary>
    public bool IsEnabled { get => enabled; set { enabled = value; if (!value) Cancel(); } }

    /// <summary>Key repeats while held are ignored.</summary>
    public void Pressed()
    {
        if (!IsEnabled || IsKeyDown) return;
        IsKeyDown = true;
        AnalyzeClip bound;
        try { bound = bindAnalysis(); }
        catch (Exception e) { onError(e); return; } // Captures nothing and leaves a running analysis alone.
        if (phase != Phase.Idle) Invalidate();
        int mine = ++session;
        (analyze, phase) = (bound, Phase.Starting);
        SetStatus(AstraClipStatus.Starting);
        if (mine == session && phase == Phase.Starting) _ = Start(mine);
    }

    private async Task Start(int mine)
    {
        try { await capture.StartAsync(); }
        catch (Exception e)
        {
            if (mine == session && phase == Phase.Starting) Fail(e);
            return;
        }
        if (mine != session || phase != Phase.Starting) return; // Cancel stopped the capture already.
        phase = Phase.Recording;
        SetStatus(AstraClipStatus.Recording);
        if (mine != session || phase != Phase.Recording) return;
        await delay(MaxRecording);
        if (mine == session && phase == Phase.Recording) _ = Commit(mine);
    }

    /// <summary>A release after the limit already sent the clip does nothing.</summary>
    public void Released()
    {
        if (!IsKeyDown) return;
        IsKeyDown = false;
        if (phase == Phase.Starting) Invalidate();
        else if (phase == Phase.Recording) _ = Commit(session);
    }

    private async Task Commit(int mine)
    {
        var (send, source) = (analyze!, cancel = new());
        phase = Phase.Finishing;
        SetStatus(AstraClipStatus.Analyzing);
        if (mine != session || phase != Phase.Finishing) return;
        try
        {
            var clip = await capture.FinishAsync();
            if (mine != session || phase != Phase.Finishing) return;
            phase = Phase.Analyzing;
            string result;
            analysesInFlight++;
            try { result = await send(prompt(), clip, source.Token); }
            finally { analysesInFlight--; }
            if (mine != session || phase != Phase.Analyzing) return;
            (phase, analyze) = (Phase.Idle, null);
            SetStatus(AstraClipStatus.Idle);
            onResult(result);
        }
        catch (Exception e) { if (mine == session && phase is Phase.Finishing or Phase.Analyzing) Fail(e); }
    }

    /// <summary>Nothing is sent and no late result reported. IsKeyDown stays, so the physical release does nothing.</summary>
    public bool Cancel()
    {
        if (phase == Phase.Idle) return false;
        Invalidate();
        return true;
    }

    public void Reset()
    {
        IsKeyDown = false;
        Cancel();
    }

    private void Invalidate()
    {
        bool capturing = phase is Phase.Starting or Phase.Recording or Phase.Finishing;
        End();
        if (capturing) capture.Cancel();
    }

    private void Fail(Exception e)
    {
        End();
        onError(e);
    }

    private void End()
    {
        session++;
        (phase, analyze) = (Phase.Idle, null);
        cancel?.Cancel();
        cancel = null;
        SetStatus(AstraClipStatus.Idle);
    }

    private void SetStatus(AstraClipStatus status)
    {
        if (Status == status) return;
        Status = status;
        onStatus(status);
    }
}
