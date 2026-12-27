using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using Hyperglide.Assistant.Trials;
namespace Hyperglide.Assistant.Tests;

/// <summary>Runs an async test on one thread, as the app's dispatcher does.</summary>
internal static class TrialsThread
{
    private sealed class Pump : SynchronizationContext
    {
        public readonly BlockingCollection<(SendOrPostCallback, object?)> Queue = [];
        public override void Post(SendOrPostCallback d, object? state) => Queue.Add((d, state));
        public override SynchronizationContext CreateCopy() => this;
    }
    public static void Run(Func<Task> body)
    {
        var before = SynchronizationContext.Current;
        var pump = new Pump();
        SynchronizationContext.SetSynchronizationContext(pump);
        try
        {
            var task = body();
            while (!task.IsCompleted) if (pump.Queue.TryTake(out var work, 20)) work.Item1(work.Item2);
            if (task.Exception?.InnerException is { } e) ExceptionDispatchInfo.Capture(e).Throw();
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }
    public static async Task Until(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition()) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "timed out"); await Task.Delay(1); }
    }
}

/// <summary>A model that answers by a script. `{Zapisz}` stands for the id of the element with that label.</summary>
internal sealed partial class ScriptedTalk(IReadOnlyList<string> replies) : IAiTalk
{
    [GeneratedRegex(@"(#\d+) ([\w-]+) ""([^""]+)""")] private static partial Regex Element();
    [GeneratedRegex(@"\{([^}]+)\}")] private static partial Regex Place();
    private readonly Dictionary<string, string> ids = [], numbers = [];
    public readonly List<string> Heard = [];
    public Task<string> AskAsync(string text, CancellationToken cancel)
    {
        Heard.Add(text);
        foreach (Match m in Element().Matches(text))
        {
            ids[m.Groups[3].Value] = m.Groups[1].Value;
            // The app keeps an element's number while it stays; with numbers that wander the model would click into nothing.
            if (!numbers.TryAdd(m.Groups[2].Value + m.Groups[3].Value, m.Groups[1].Value) && numbers[m.Groups[2].Value + m.Groups[3].Value] != m.Groups[1].Value) throw new InvalidOperationException("another number for " + m.Value);
        }
        var reply = Heard.Count <= replies.Count ? replies[Heard.Count - 1] : "done";
        return Task.FromResult(Place().Replace(reply, m => ids.TryGetValue(m.Groups[1].Value, out var id) ? id : throw new InvalidOperationException($"the screen shows no {m.Value}:\n{text}")));
    }
    public void Dispose() { }

    public static TrialResult Run(string id, params string[] replies) => Run(TrialSet.All.First(t => t.Id == id), new(replies));
    public static TrialResult Run(TrialTask task, ScriptedTalk talk, TimeSpan? time = null)
    {
        TrialResult? result = null;
        TrialsThread.Run(async () => result = await new TrialRunner(_ => talk, new()) { TaskTime = time ?? TimeSpan.FromSeconds(20) }.RunAsync(task, default));
        return result!;
    }
}
