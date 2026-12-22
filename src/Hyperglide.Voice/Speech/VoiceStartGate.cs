namespace Hyperglide.Voice;

/// <summary>Decides which voice start may still touch the listener. A start can finish after the user already cancelled it and
/// began a newer session. Every start and every explicit stop claims a new token; a start that comes back only goes on, or
/// stops the listener, while its token is still the current one.</summary>
public sealed class VoiceStartGate
{
    public ulong Current { get; private set; }
    /// <summary>A new owner: a session that starts, or an explicit stop.</summary>
    public ulong Claim() => ++Current;
    public bool Owns(ulong token) => token == Current;

    /// <summary>True when the session holding the token is still the current one and should go on. A cancelled start that still
    /// owns the listener stops it; a superseded one never does.</summary>
    public async Task<bool> RunAsync(ulong token, Func<Task> start, Func<bool> isListening, Action stop, CancellationToken cancel = default)
    {
        await start();
        if (!Owns(token)) return false;
        if (!cancel.IsCancellationRequested) return true;
        if (isListening()) stop();
        return false;
    }
}
