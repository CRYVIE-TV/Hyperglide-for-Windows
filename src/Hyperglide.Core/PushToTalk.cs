namespace Hyperglide.Core;

public enum PushToTalkPhase { Idle, PendingHold, Starting, Recording }
public enum PushToTalkEffectKind { ScheduleHoldTimer, CancelHoldTimer, TogglePanel, BeginListening, CancelListening, CommitListening }
/// <summary>SessionId is 0 for CancelHoldTimer and TogglePanel.</summary>
public readonly record struct PushToTalkEffect(PushToTalkEffectKind Kind, ulong SessionId = 0);

/// <summary>Pure state machine for a short press (toggle the bar) and a hold (push to talk) on one global shortcut. Handles key
/// auto-repeats, duplicate release signals, async microphone startup, early release during startup, and explicit cancellation without
/// leaving a microphone open.</summary>
public sealed class PushToTalkStateMachine
{
    /// <summary>How long the shortcut must be held before it means push to talk instead of toggling the bar.</summary>
    public static readonly TimeSpan HoldThreshold = TimeSpan.FromMilliseconds(200);

    private ulong session;
    public PushToTalkPhase Phase { get; private set; }
    /// <summary>The current session, 0 when idle.</summary>
    public ulong SessionId => Phase == PushToTalkPhase.Idle ? 0 : session;
    public bool IsKeyDown { get; private set; }
    public bool IsSessionActive => Phase != PushToTalkPhase.Idle;
    public bool IsListeningOrStarting => Phase is PushToTalkPhase.Starting or PushToTalkPhase.Recording;

    private static PushToTalkEffect Effect(PushToTalkEffectKind kind, ulong id = 0) => new(kind, id);
    private bool Is(PushToTalkPhase phase, ulong id) => Phase == phase && session == id;

    public IReadOnlyList<PushToTalkEffect> HotkeyPressed(bool pttEnabled)
    {
        if (IsKeyDown) return [];
        IsKeyDown = true;
        if (!pttEnabled) return [Effect(PushToTalkEffectKind.TogglePanel)];
        var effects = Cancel().ToList();
        if (++session == 0) session = 1;
        Phase = PushToTalkPhase.PendingHold;
        effects.Add(Effect(PushToTalkEffectKind.ScheduleHoldTimer, session));
        return effects;
    }

    public IReadOnlyList<PushToTalkEffect> HoldThresholdElapsed(ulong sessionId)
    {
        if (!IsKeyDown || !Is(PushToTalkPhase.PendingHold, sessionId)) return [];
        Phase = PushToTalkPhase.Starting;
        return [Effect(PushToTalkEffectKind.BeginListening, sessionId)];
    }

    public IReadOnlyList<PushToTalkEffect> ListeningStarted(ulong sessionId)
    {
        if (Is(PushToTalkPhase.Starting, sessionId))
        {
            Phase = IsKeyDown ? PushToTalkPhase.Recording : PushToTalkPhase.Idle;
            if (IsKeyDown) return [];
        }
        return [Effect(PushToTalkEffectKind.CancelListening, sessionId)];
    }

    public IReadOnlyList<PushToTalkEffect> ListeningFailed(ulong sessionId)
    {
        if (IsListeningOrStarting && session == sessionId) Phase = PushToTalkPhase.Idle;
        return [];
    }

    public IReadOnlyList<PushToTalkEffect> HotkeyReleased()
    {
        if (!IsKeyDown) return [];
        IsKeyDown = false;
        bool wasPending = Phase == PushToTalkPhase.PendingHold;
        var effects = ManualVoiceStoppedOrCommitted();
        return wasPending ? [.. effects, Effect(PushToTalkEffectKind.TogglePanel)] : effects;
    }

    /// <summary>Cancels any active or pending session without committing speech. Keeps IsKeyDown, so a later physical release does not
    /// toggle the bar.</summary>
    public IReadOnlyList<PushToTalkEffect> Cancel()
    {
        var was = Phase;
        Phase = PushToTalkPhase.Idle;
        return was switch
        {
            PushToTalkPhase.Idle => [],
            PushToTalkPhase.PendingHold => [Effect(PushToTalkEffectKind.CancelHoldTimer)],
            _ => [Effect(PushToTalkEffectKind.CancelListening, session)],
        };
    }

    /// <summary>Stops or commits the current session when the user clicks the listening control or uses the conversation shortcut.</summary>
    public IReadOnlyList<PushToTalkEffect> ManualVoiceStoppedOrCommitted()
    {
        if (Phase != PushToTalkPhase.Recording) return Cancel();
        Phase = PushToTalkPhase.Idle;
        return [Effect(PushToTalkEffectKind.CommitListening, session)];
    }

    /// <summary>Full reset (system sleep, shortcut change, or app shutdown).</summary>
    public IReadOnlyList<PushToTalkEffect> ResetAll()
    {
        IsKeyDown = false;
        return Cancel();
    }
}
