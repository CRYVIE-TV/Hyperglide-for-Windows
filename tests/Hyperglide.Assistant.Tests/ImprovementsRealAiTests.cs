using Hyperglide.Assistant.Improvements;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Backends;
using Xunit.Abstractions;
namespace Hyperglide.Assistant.Tests;

/// <summary>For developers: how the real AI chooses. Two answers of the plan, so it only runs with HYPERGLIDE_REAL_AI=1, like the set of tasks.</summary>
public sealed class ImprovementsRealAiTests(ITestOutputHelper output)
{
    private sealed class ImprovementsRealAiFact : FactAttribute { public ImprovementsRealAiFact() { if (Environment.GetEnvironmentVariable("HYPERGLIDE_REAL_AI") != "1") Skip = "HYPERGLIDE_REAL_AI=1 runs it"; } }

    [ImprovementsRealAiFact, Trait("Category", "RealAI")] public void TheRealModelAnswersInTheFormAskedFor()
    {
        var model = new AgentSettings { Model = new AppSettings().Model, Effort = new AppSettings().Effort };
        int read = 0;
        TrialsThread.Run(async () =>
        {
            foreach (var cause in new[] { OutcomeCause.NoEffect, OutcomeCause.StepFailed })
            {
                ImprovementCandidate[] found = [new(new() { Kind = ImprovementKind.Habit }, $"advice to himself against {cause} (5 of 14 tasks)"), new(new() { Kind = ImprovementKind.Setting }, "setting NotesADay from 10 to 5 (7 of 12 speak for it)")];
                var table = $"Tasks in 14 days: 14, not done or not certain: 6\nCauses: {cause} 5, NotSeen 1\nCandidates:\n" + string.Join('\n', found.Select((c, i) => $"{i + 1}. {c.ForAi}"));
                using var talk = new AiTalk(new ClaudeSession(() => ClaudeCLI.MakeLaunchConfig(model, ImprovementWording.Instructions), false), _ => { }, () => null, default);
                var answer = await talk.AskAsync(table, default);
                if (ImprovementWording.Read(answer, found) is not null) read++;
                output.WriteLine($"[{L10n.Language}] {cause} -> {answer}");
            }
        });
        Assert.Equal(2, read);
    }
}
