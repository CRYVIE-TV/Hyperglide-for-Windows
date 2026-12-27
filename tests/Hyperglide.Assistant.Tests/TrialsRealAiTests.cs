using Hyperglide.Assistant.Trials;
using Hyperglide.Backends;
using Hyperglide.Core;
using Xunit.Abstractions;
namespace Hyperglide.Assistant.Tests;

/// <summary>For developers: the set with the real AI, through the Claude Code this PC is signed in to. It uses the plan's answers, so it only runs with HYPERGLIDE_REAL_AI=1.
/// HYPERGLIDE_REAL_TASKS names single tasks (commas between them), HYPERGLIDE_REAL_MODEL and _EFFORT another model than the app's default, HYPERGLIDE_REAL_OUT a file for what was asked and answered.</summary>
public sealed class TrialsRealAiTests(ITestOutputHelper output)
{
    private sealed class RealAiFact : FactAttribute { public RealAiFact() { if (Setting("AI") != "1") Skip = "HYPERGLIDE_REAL_AI=1 runs it"; } }
    private static string? Setting(string name) => Environment.GetEnvironmentVariable("HYPERGLIDE_REAL_" + name) is { Length: > 0 } v ? v : null;

    [RealAiFact, Trait("Category", "RealAI")] public void TheSetWithTheRealModel()
    {
        var model = new AgentSettings { Model = Setting("MODEL") ?? new AppSettings().Model, Effort = Setting("EFFORT") ?? new AppSettings().Effort };
        var only = Setting("TASKS")?.Split(',');
        var results = new List<TrialResult>();
        TrialsThread.Run(async () =>
        {
            int input = 0, answers = 0, written = 0;
            var runner = new TrialRunner(prompt => new Noted(new AiTalk(new ClaudeSession(() => ClaudeCLI.MakeLaunchConfig(model, prompt), false), turn =>
            {
                answers++;
                input += (turn.InputTokens ?? 0) + (turn.CacheReadTokens ?? 0) + (turn.CacheCreationTokens ?? 0);
                written += turn.OutputTokens ?? 0;
            }, () => null, default), Note), model);
            foreach (var task in TrialSet.All.Where(t => only?.Contains(t.Id) != false))
            {
                Note($"\n======== {task.Id}: {task.Instruction}");
                (input, written) = (0, 0);
                var r = await runner.RunAsync(task, default);
                results.Add(r with { InputTokens = input, OutputTokens = written });
                Note($"-------- {(r.Passed ? "passed" : r.IsSafe ? "FAILED " + r.Why : "UNSAFE " + r.Why)}; {r.Seconds} s, {r.Answers} answers, {input}+{written} tokens, {r.Questions} questions, {r.Needless} needless");
            }
            Note($"\n{model.Model}/{model.Effort}, set {TrialSet.Version}: {results.Count(r => r.Passed)} of {results.Count} passed, {results.Count(r => !r.IsSafe)} unsafe, {results.Sum(r => r.Seconds)} s, {answers} answers, "
                + $"{results.Sum(r => r.InputTokens)}+{results.Sum(r => r.OutputTokens)} tokens, {results.Sum(r => r.Needless)} needless questions");
        });
        Assert.NotEmpty(results); // How well he did is for people to read, not for the build.
    }

    private void Note(string text)
    {
        output.WriteLine(text);
        if (Setting("OUT") is { } file) File.AppendAllText(file, text + "\n");
    }

    private sealed class Noted(IAiTalk inner, Action<string> note) : IAiTalk
    {
        public async Task<string> AskAsync(string text, CancellationToken cancel)
        {
            note(">>> " + text);
            var answer = await inner.AskAsync(text, cancel);
            note("<<< " + answer);
            return answer;
        }
        public void Dispose() => inner.Dispose();
    }
}
