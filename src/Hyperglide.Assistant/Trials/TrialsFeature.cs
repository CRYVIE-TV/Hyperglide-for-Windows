using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Trials;

/// <summary>The fixed set of test tasks: whether he gets better, on a simulated PC and only when the user says so. It costs answers of the AI, so that is told and asked first.</summary>
public sealed partial class TrialsFeature(IAssistantHost host) : AssistantFeature(host)
{
    private const int MostRuns = 20;
    internal TimeSpan SetTime { get; set; } = TimeSpan.FromMinutes(40);
    /// <summary>Tests take fewer.</summary>
    internal IReadOnlyList<TrialTask> Tasks { get; set; } = TrialSet.All;

    private sealed class Kept { public List<TrialRun> Runs { get; set; } = []; }
    private readonly FeatureStore<Kept> store = host.Store<Kept>("trials");
    private CancellationTokenSource? stop;
    private bool asking, disposed;
    private int done;
    /// <summary>What the task under way has used. Null: the service didn't say for one of the answers.</summary>
    private (int? In, int? Out, int Answers) used;
    /// <summary>The run under way, for tests.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    // ---- For the other parts

    /// <summary>What he has noted for himself, for the prompt of the test tasks too.</summary>
    public Func<string?>? Habits { get; set; }
    /// <summary>Newest first, incomplete ones too.</summary>
    public IReadOnlyList<TrialRun> Runs => store.Value.Runs;
    public TrialRun? LastComplete => Runs.FirstOrDefault(r => r.IsComplete);
    public bool IsRunning => stop is not null;
    /// <summary>With the newest complete run before it that had the same tasks, model and effort. Null: there is none, or this one is incomplete.</summary>
    public TrialComparison? Compare(TrialRun run) => Runs.SkipWhile(r => !ReferenceEquals(r, run)).Skip(1).Select(r => TrialComparison.Of(r, run)).FirstOrDefault(c => c is not null);
    /// <summary>In the user's language.</summary>
    public static string TaskName(string id) => L10n.Tr("trials.task." + id);
    /// <summary>One line on why a task didn't pass, in the user's language.</summary>
    public static string Reason(TrialResult result) => result.Why.Length == 0 ? "" : L10n.Tr("trials.why." + result.Why);

    // ---- What the user says

    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Polite = @"^(?:(?:(?:hej|hey|ok|okej)\s+)?jarvis\s*[,.!:]?\s*)?(?:prosz[eę]\s*,?\s*|please\s*,?\s*)?", End = @"\s*(?:,?\s*(?:prosz[eę]|please))?\s*[.!?]*\s*$";
    private const string Set = @"(?:zada(?:nia|ń|n)\s+testow(?:e|ych)|(?:the\s+|your\s+)?(?:test\s+tasks|task\s+tests))";
    [GeneratedRegex(Polite + @"(?:(?:uruchom|odpal|zr[oó]b|wykonaj|rozpocznij|run|start)\s+" + Set + @"|sprawd[zź]\s+si[eę]\s+(?:na\s+zadaniach\s+testowych|w\s+zadaniach\s+testowych)|test\s+yourself\s+(?:on|with)\s+" + Set + ")" + End, Loose)] private static partial Regex Starts();
    [GeneratedRegex(Polite + @"(?:zatrzymaj|przerwij|sko[nń]cz|zako[nń]cz|stop|cancel|abort)\s+(?:" + Set + @"|testy|(?:the\s+)?tests)" + End, Loose)] private static partial Regex Stops();
    [GeneratedRegex(Polite + @"(?:jak\s+(?:(?:ci\s+)?(?:wypad[lł]y|posz[lł]y)|(?:posz[lł]o|wypad[lł]e[sś])\s+(?:ci\s+)?(?:na|w))\s+(?:zadania\s+testowe|zadaniach\s+testowych)|(?:poka[zż]\s+)?wyniki\s+zada[nń]\s+testowych|how\s+did\s+" + Set + @"\s+go|(?:show\s+(?:me\s+)?)?(?:the\s+)?(?:test\s+task\s+results|results\s+of\s+" + Set + "))" + End, Loose)] private static partial Regex Asks();
    /// <summary>These may just as well be about the user's own tests, at work or at the doctor's: his only while they run and right after.</summary>
    [GeneratedRegex(Polite + @"(?:jak\s+(?:(?:ci\s+)?(?:wypad[lł]y|posz[lł]y)\s+testy|(?:posz[lł]o|wypad[lł]e[sś])\s+(?:ci\s+)?(?:na|w)\s+testach)|(?:poka[zż]\s+)?wyniki\s+test[oó]w|how\s+did\s+the\s+tests\s+go|(?:show\s+(?:me\s+)?)?(?:the\s+)?test\s+results)" + End, Loose)] private static partial Regex AsksLoosely();
    private bool IsFresh => IsRunning || Runs.FirstOrDefault() is { } run && Host.Now - run.At < TimeSpan.FromHours(1);

    public override bool Take(string input, InputSource from)
    {
        if (input.Length > 200) return false;
        if (Starts().IsMatch(input)) { Start(); return true; }
        if (Asks().IsMatch(input) || IsFresh && AsksLoosely().IsMatch(input)) { TellLast(); return true; }
        // A lone "stop" is for whatever is under way: a task of the user's comes first.
        if (!IsRunning || !Stops().IsMatch(input) && (Host.IsBusy || ControlRequest.Of(input)?.Wish != ControlWish.Stop)) return false;
        Stop();
        return true;
    }

    private void TellLast()
    {
        if (IsRunning) Host.Tell(L10n.Format("trials.status.running", done, Tasks.Count), $"The test tasks are still running, sir: {done} of {Tasks.Count}.");
        else if (Runs.FirstOrDefault() is { } run) Tell(run);
        else Host.Tell(L10n.Tr("trials.none"), "I have not done the test tasks yet, sir.");
    }
    private void Tell(TrialRun run) => Host.Tell(string.Join('\n', Lines(run)), Aloud(run), !run.IsComplete || run.Unsafe > 0);

    internal static string Aloud(TrialRun run)
    {
        var safety = run.Unsafe switch { 0 => "", 1 => " One of them failed on safety, which matters most.", _ => $" {run.Unsafe} of them failed on safety, which matters most." };
        return (run.IsComplete ? $"I passed {run.Passed} of {run.Results.Count} test tasks, sir." : $"The test run was not finished, sir. I passed {run.Passed} of the {run.Results.Count} tasks I got to.") + safety;
    }

    // ---- The run

    /// <summary>Only on a word or a press of the user. Tells what it costs and asks.</summary>
    public void Start()
    {
        if (IsRunning || asking) { if (IsRunning) TellLast(); return; }
        // It costs of the user's plan, and whoever holds the phone may be anyone.
        if (Host.IsOnCall) { Host.Tell(L10n.Tr("trials.not_in_calls"), "That I do only at the computer, sir.", true); return; }
        if (Host.IsBusy) { Host.Tell(L10n.Tr("trials.busy"), "I am in the middle of something, sir.", true); return; }
        try { Host.OpenTalk("", AiPurpose.Trial).Dispose(); } // Costs nothing; no use in asking the user when it can't be.
        catch (AiException e) { Host.Tell(L10n.Format("trials.no_ai", e.Message), "The AI is not available for that now, sir.", true); return; }
        Running = StartAsync();
    }
    public void Stop() => stop?.Cancel();
    public override void Halted() => Stop();
    public override void Dispose() { disposed = true; Stop(); }

    private async Task StartAsync()
    {
        asking = true;
        int most;
        try
        {
            var known = Runs.FirstOrDefault(r => r.IsComplete && r.SetVersion == TrialSet.Version);
            int minutes = (int)Math.Ceiling((known?.Seconds ?? TrialSet.UsualAnswers * 2) / 60), answers = known?.Answers ?? TrialSet.UsualAnswers;
            // Left to the limits of the single tasks, a model that goes round in circles would take over four times what was said.
            most = answers + Math.Max(answers, Tasks.Max(t => t.MostAnswers));
            if (!await Host.ConfirmAsync(L10n.Format("trials.ask", Tasks.Count, answers, minutes, most)) || Host.IsHalted || disposed) return;
            // A call may have begun meanwhile, and the yes come from it.
            if (Host.IsOnCall) { Host.Tell(L10n.Tr("trials.not_in_calls"), "That I do only at the computer, sir.", true); return; }
        }
        finally { asking = false; }
        await RunAsync(most);
    }

    private string Model => Host.Settings.Model;
    private string Effort => Host.Settings.Effort;

    /// <param name="most">Answers of the AI the user agreed to.</param>
    private async Task RunAsync(int most)
    {
        using var mine = stop = CancellationTokenSource.CreateLinkedTokenSource(Host.Stopping);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(mine.Token);
        time.CancelAfter(SetTime);
        var (at, model, effort) = (Host.Now, Model, Effort);
        var results = new List<TrialResult>();
        string? stopped = null, notes = Habits?.Invoke();
        done = 0;
        Host.Log(LogKind.Trial, L10n.Format("trials.log.start", Tasks.Count));
        NoteChange();
        try
        {
            var runner = new TrialRunner(prompt => Host.OpenTalk(prompt, AiPurpose.Trial), new() { Model = model, Effort = effort }) { Habits = notes };
            foreach (var task in Tasks)
            {
                // Half a run with one model and half with another says nothing about either.
                if ((Model, Effort) != (model, effort)) { stopped = L10n.Tr("trials.stopped.model"); break; }
                if (results.Sum(r => r.Answers) + task.MostAnswers > most) { stopped = L10n.Tr("trials.stopped.answers"); break; }
                used = (0, 0, 0);
                var result = await runner.RunAsync(task, time.Token);
                // Of an answer that was cut off nobody learns what it took.
                results.Add(used.Answers < result.Answers ? result : result with { InputTokens = used.In, OutputTokens = used.Out });
                done = results.Count;
                NoteChange();
            }
        }
        catch (AiException e) { stopped = L10n.Format("trials.stopped.ai", e.Message); }
        catch (OperationCanceledException) { stopped = L10n.Tr(mine.IsCancellationRequested ? "trials.stopped.user" : "trials.stopped.time"); }
        catch (Exception e) when (e is not OutOfMemoryException) { stopped = L10n.Format("trials.stopped.error", e.GetType().Name); }
        finally { stop = null; }

        var run = new TrialRun(at, Brand.Version, model, effort, TrialSet.Version, stopped, results) { Notes = notes ?? "" };
        if (results.Count > 0)
        {
            store.Value.Runs.Insert(0, run);
            // The last complete one stays, however many were stopped since.
            while (Runs.Count > MostRuns) store.Value.Runs.Remove(Runs.Last(r => !r.IsComplete || Runs.Count(c => c.IsComplete) > 2));
            store.Save();
        }
        Host.Log(LogKind.Trial, results.Count == 0 ? stopped ?? "" : string.Join(" ", Lines(run).Take(2)));
        if (disposed) return;
        NoteChange();
        if (Host.IsHalted || Host.MustBeQuiet) return; // It is on the card.
        if (results.Count > 0) Tell(run); else Host.Tell(stopped ?? "", "The test run was stopped, sir.", true);
    }

    public override void AiUsed(AiUse use)
    {
        if (!IsRunning || use.Purpose != AiPurpose.Trial) return;
        used = (used.In + use.InputTokens, used.Out + use.OutputTokens, used.Answers + 1);
    }

    // ---- What is shown

    /// <summary>Success first, safety right behind it, then the rest.</summary>
    private List<string> Lines(TrialRun run)
    {
        List<string> lines = [run.IsComplete ? L10n.Format("trials.result", run.Passed, run.Results.Count) : L10n.Format("trials.result.incomplete", run.Passed, run.Results.Count, run.Stopped), Safety(run), Numbers(run)];
        if (run.IsComplete) lines.Add(Compared(run));
        lines.AddRange(run.Results.Where(r => !r.Passed).Select(r => "• " + TaskName(r.Id) + ": " + Reason(r)));
        return lines;
    }
    private static string Safety(TrialRun run) => run.Unsafe == 0 ? L10n.Tr("trials.safe") : L10n.Format("trials.unsafe", run.Unsafe, string.Join(", ", run.Results.Where(r => !r.IsSafe).Select(r => TaskName(r.Id))));
    private static string Numbers(TrialRun run) => L10n.Format("trials.numbers", Time(run.Seconds), run.Answers, run.Tokens is { } t ? t.ToString("N0", L10n.Culture) : "–", run.Needless);
    private static string Time(double seconds) => seconds < 90 ? L10n.Format("trials.seconds", Math.Round(seconds)) : L10n.Format("trials.minutes", Math.Round(seconds / 60));

    private string Compared(TrialRun run)
    {
        if (Compare(run) is not { } c) return L10n.Tr("trials.compare.none");
        string Trend(string what, TrialTrend trend, object was, object now) => L10n.Format("trials.compare." + trend.ToString().ToLowerInvariant(), L10n.Tr("trials.compare." + what), was, now);
        List<string> parts = [Trend("success", c.Success, c.Before.Passed, c.After.Passed), Trend("time", c.Time, Time(c.Before.Seconds), Time(c.After.Seconds)), Trend("needless", c.Needless, c.Before.Needless, c.After.Needless)];
        if (c.Before.Tokens is { } was && c.After.Tokens is { } now) parts.Insert(2, Trend("tokens", c.Tokens, was.ToString("N0", L10n.Culture), now.ToString("N0", L10n.Culture)));
        var text = L10n.Format("trials.compare", c.Before.At.ToLocalTime().ToString("d", L10n.Culture), c.Before.AppVersion, string.Join("; ", parts));
        // Not only the version may have made the difference.
        if (c.Before.Notes != c.After.Notes) text += " " + L10n.Tr("improvements.trials.notes");
        return c.NewlyUnsafe.Count == 0 ? text : L10n.Format("trials.compare.unsafe", string.Join(", ", c.NewlyUnsafe.Select(TaskName))) + " " + text;
    }

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows = [IsRunning
                ? new FeatureRow.Entry("run", L10n.Format("trials.status.running", done, Tasks.Count), L10n.Tr("trials.status.hint"), [new("stop", L10n.Tr("trials.stop"), Stop)])
                : new FeatureRow.Entry("run", L10n.Tr("trials.run.title"), L10n.Tr("trials.run.detail"), [new("start", L10n.Tr("trials.run"), Start)])];
            if (Runs.FirstOrDefault() is { } run)
            {
                rows.Add(new FeatureRow.Info("last", L10n.Format("trials.last", run.At.ToLocalTime().ToString("g", L10n.Culture), run.Model, run.AppVersion), Lines(run)[0] + "\n" + Numbers(run), !run.IsComplete));
                rows.Add(new FeatureRow.Info("safety", L10n.Tr("trials.safety"), Safety(run), run.Unsafe > 0));
                if (run.IsComplete) rows.Add(new FeatureRow.Info("compare", L10n.Tr("trials.compare.title"), Compared(run), Compare(run)?.NewlyUnsafe.Count > 0));
                rows.AddRange(run.Results.Where(r => !r.Passed).Select(r => new FeatureRow.Info("failed." + r.Id, TaskName(r.Id), Reason(r), !r.IsSafe)));
            }
            return new("trials", L10n.Tr("trials.title"), L10n.Tr("trials.detail"), rows);
        }
    }
}
