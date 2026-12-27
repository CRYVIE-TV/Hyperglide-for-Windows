namespace Hyperglide.Assistant.Research;

/// <summary>Asks the search services one after another, gently: one question at a time, a pause between two to the same one, and one that refused is left alone for a while. UI thread.</summary>
/// <param name="groups">The preferred services first; the next group only when a group found nothing.</param>
internal sealed class WebSearch(Func<IReadOnlyList<IReadOnlyList<ISearchSource>>> groups, Func<DateTimeOffset> now)
{
    private const int MostHits = 10;
    private readonly SemaphoreSlim gate = new(1);
    private readonly Dictionary<string, DateTimeOffset> resting = [], asked = [];
    /// <summary>Between two questions to one service.</summary>
    internal TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(1.2);
    internal static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(10), LongestRest = TimeSpan.FromDays(1);
    /// <summary>What was wrong with the service the user set up, when it last failed. Null: nothing.</summary>
    public string? Problem { get; private set; }
    /// <summary>After a change in the settings nothing old counts of the user's own service; the free ones still want their rest.</summary>
    public void Reset()
    {
        foreach (var name in resting.Keys.Where(k => k != MwmblSource.Called && !k.StartsWith(WikipediaSource.Called, StringComparison.Ordinal)).ToList()) resting.Remove(name);
        Problem = null;
    }
    private bool IsResting(string name) => resting.TryGetValue(name, out var until) && now() < until && until - now() <= LongestRest; // The clock may have been set back.

    /// <summary>Failures are named only when some service answered; when none did it throws ToolException.</summary>
    public async Task<(IReadOnlyList<SearchHit> Hits, IReadOnlyList<string> Failures)> FindAsync(string words, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        try
        {
            var failures = new List<string>();
            bool didAnswer = false;
            var all = groups();
            foreach (var group in all)
            {
                var found = new List<IReadOnlyList<SearchHit>>();
                foreach (var source in group)
                {
                    if (IsResting(source.Name) || IsResting(source.Service)) { failures.Add(source.Name + " is not available now"); continue; }
                    try
                    {
                        found.Add(await AskAsync(source, words, cancel));
                        didAnswer = true;
                        if (all.Count > 1 && group == all[0]) Problem = null;
                    }
                    catch (Exception e) when (e is ToolException or SearchBusyException or UsedUpException)
                    {
                        // Its own word counts, within reason, and for all it offers.
                        if (e is SearchBusyException { After: var after }) resting[source.Service] = now() + (after is not { } a ? source.Rest : a < TimeSpan.Zero ? TimeSpan.Zero : a < LongestRest ? a : LongestRest);
                        else if (e is not UsedUpException) resting[source.Name] = now() + source.Rest;
                        failures.Add(e.Message);
                        if (all.Count > 1 && group == all[0]) Problem = e.Message;
                    }
                }
                // By turns, so that no service fills the list alone.
                var hits = Enumerable.Range(0, found.Select(f => f.Count).DefaultIfEmpty().Max()).SelectMany(i => found.Where(f => i < f.Count).Select(f => f[i])).DistinctBy(h => WebAddress.Key(h.Address)).Take(MostHits).ToList();
                if (hits.Count > 0) return (hits, failures);
            }
            return didAnswer ? ([], failures) : throw new ToolException("no search service answers now: " + string.Join("; ", failures));
        }
        finally { gate.Release(); }
    }

    /// <summary>Told to come back in a few seconds, it does so, once.</summary>
    private async Task<IReadOnlyList<SearchHit>> AskAsync(ISearchSource source, string words, CancellationToken cancel)
    {
        for (bool isAgain = false; ; isAgain = true)
        {
            if (asked.TryGetValue(source.Service, out var last) && Pause - (now() - last) is { Ticks: > 0 } wait) await Task.Delay(wait < Pause ? wait : Pause, cancel);
            if (source.TakeOne() is { } no) throw new UsedUpException(no);
            asked[source.Service] = now();
            try { return await Task.Run(() => source.FindAsync(words, cancel), cancel); }
            catch (SearchBusyException e) when (!isAgain && e.After is { } after && after <= LongestWait) { await Task.Delay((after < TimeSpan.Zero ? TimeSpan.Zero : after) + Pause, cancel); }
        }
    }
    private sealed class UsedUpException(string message) : Exception(message);
}
