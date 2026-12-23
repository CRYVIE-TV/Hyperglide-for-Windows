using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Backends;

/// <summary>What Google says about a limit that was reached: whether it is the day's, whether the model has no free use at all, and how
/// long to wait. From the error's details, else from its words.</summary>
public sealed partial record GoogleQuota(bool IsDaily, bool IsNotFree, TimeSpan? RetryAfter)
{
    internal static GoogleQuota? Of(JsonElement? error)
    {
        var message = error.Str("message") ?? "";
        bool said = error.Str("code") == "quota_exceeded", daily = said, none = false;
        TimeSpan? wait = null;
        foreach (var item in error.Get("details").List() ?? [])
        {
            var o = item.AsObject();
            var kind = o.Str("@type") ?? "";
            if (kind.EndsWith("google.rpc.RetryInfo", StringComparison.Ordinal)) wait = Seconds(o.Str("retryDelay"));
            if (!kind.EndsWith("google.rpc.QuotaFailure", StringComparison.Ordinal)) continue;
            said = true;
            foreach (var v in o.Get("violations").List() ?? [])
            {
                var violation = v.AsObject();
                daily |= (violation.Str("quotaId") ?? "").Contains("PerDay", StringComparison.OrdinalIgnoreCase);
            }
        }
        // "… Quota exceeded for metric: …free_tier_requests, limit: 0, model: gemini-4-carbon\nPlease retry in 34.07s."
        none = NoneFree().IsMatch(message);
        if (RetryIn().Match(message) is { Success: true } m) { wait ??= Seconds(m.Groups[1].Value); said = true; }
        return said || none || wait is not null ? new(daily, none, wait) : null;
    }

    private static TimeSpan? Seconds(string? text) =>
        double.TryParse(text?.TrimEnd('s'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var s) && s is >= 0 and < 86_400 * 2 ? TimeSpan.FromSeconds(s) : null;

    /// <summary>The day's quotas start anew at midnight in California.</summary>
    internal static DateTimeOffset NextDay(DateTimeOffset now)
    {
        var there = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        var midnight = TimeZoneInfo.ConvertTime(now, there).Date.AddDays(1);
        return new DateTimeOffset(midnight, there.GetUtcOffset(midnight));
    }

    [GeneratedRegex(@"free_tier[^\n]*limit: 0\b")] private static partial Regex NoneFree();
    [GeneratedRegex(@"retry in ([0-9.]+)s")] private static partial Regex RetryIn();
}
