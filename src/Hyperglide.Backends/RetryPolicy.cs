using System.Globalization;
namespace Hyperglide.Backends;

/// <summary>When a failed request is worth sending again. Pure: asked after every failure before any visible text arrived
/// (once text has streamed, a line of it may already have run). Retried: a pooled connection the server closed (at
/// once), connection and TLS setup failures, 500/502/503/504/529 and a cut-off stream (after a backoff), and 429 only
/// when the server asks for a short wait. Never: auth, billing, other 4xx, redirects, timeouts, being offline.</summary>
public sealed record HTTPRetryPolicy
{
    /// <summary>Retries after the first attempt.</summary>
    public int MaxRetries { get; init; } = 2;
    /// <summary>No retry starts once this much time has passed since the first attempt, the wait included.</summary>
    public TimeSpan Budget { get; init; } = TimeSpan.FromSeconds(6);
    /// <summary>The wait before each retry (the last entry repeats), scaled by Jitter.</summary>
    public ValueList<TimeSpan> Backoff { get; init; } = [TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(1200)];
    public TimeSpan MaxRetryAfter { get; init; } = TimeSpan.FromSeconds(3);
    public Func<double> Jitter { get; init; } = () => 0.8 + Random.Shared.NextDouble() * 0.4;

    public static readonly HTTPRetryPolicy Standard = new();
    /// <summary>Settings' Test button reports the first error as it is.</summary>
    public static readonly HTTPRetryPolicy None = new() { MaxRetries = 0 };

    /// <summary>The wait before the next attempt, or null to give up. serverIsLocal: "can't connect" then means it isn't running.</summary>
    internal TimeSpan? RetryDelay(HTTPModelFailure failure, TimeSpan? retryAfter, int attempt, TimeSpan elapsed, bool serverIsLocal = false)
    {
        if (attempt >= MaxRetries) return null;
        TimeSpan? delay = failure switch
        {
            HTTPModelFailure.Transport { Error: TransportError.ConnectionLost } => TimeSpan.Zero,
            HTTPModelFailure.Transport { Error: TransportError.CannotConnect } => serverIsLocal ? null : BackoffDelay(attempt),
            HTTPModelFailure.Transport { Error: TransportError.Tls or TransportError.DnsLookupFailed } or HTTPModelFailure.Truncated => BackoffDelay(attempt),
            HTTPModelFailure.Api a => HTTPModelErrors.EffectiveStatus(a.Status, a.Type, a.Code) switch
            {
                500 or 502 or 503 or 504 or 529 => BackoffDelay(attempt),
                429 when retryAfter <= MaxRetryAfter => retryAfter,
                _ => null,
            },
            _ => null,
        };
        return elapsed + delay > Budget ? null : delay;
    }

    private TimeSpan BackoffDelay(int attempt) => Backoff.Count == 0 ? TimeSpan.Zero : Backoff[Math.Min(attempt, Backoff.Count - 1)] * Math.Max(0, Jitter());

    /// <summary>A Retry-After in seconds. HTTP dates are ignored: servers use them for long waits, never retried anyway.</summary>
    internal static TimeSpan? ParseRetryAfter(string? header) =>
        double.TryParse(header?.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var s) && double.IsFinite(s)
            ? TimeSpan.FromMilliseconds(Math.Round(Math.Min(s, 86_400) * 1000)) : null;
}
