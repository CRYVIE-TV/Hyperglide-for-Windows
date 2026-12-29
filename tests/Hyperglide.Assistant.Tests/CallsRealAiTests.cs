using System.Collections.Concurrent;
using Hyperglide.Backends;
using Hyperglide.Core;
using Xunit.Abstractions;
namespace Hyperglide.Assistant.Tests;

/// <summary>For developers: whether the real AI calls when the words reach it. Five answers of the plan, so it only runs with HYPERGLIDE_REAL_AI=1. Nothing rings.</summary>
public sealed class CallsRealAiTests(ITestOutputHelper output)
{
    private sealed class RealFact : FactAttribute { public RealFact() { if (Environment.GetEnvironmentVariable("HYPERGLIDE_REAL_AI") != "1") Skip = "HYPERGLIDE_REAL_AI=1 runs it"; } }

    [RealFact, Trait("Category", "RealAI")] public void TheRealModelUsesTheTool()
    {
        using var host = new FakeHost { Calls = new() };
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e));
        var prompt = SystemPrompt.Build(jarvis: true, assistant: all.Prompt);
        var model = new AgentSettings { Model = new AppSettings().Model, Effort = new AppSettings().Effort };
        (string Said, string Wanted)[] cases =
        [
            ("Weź mi przedzwoń na komórę tak za minutkę, dobra?", "use phone.call \"in"),
            ("Daj mi sygnał telefonem o dwudziestej dwadzieścia trzy, bo zapomnę", "use phone.call \"today at 20:23"),
            ("Dryndnij do mnie teraz na Linphone'a", "use phone.call \"now"),
            ("Zadzwoń o 18, nie o 19, no wiesz, o wpół do ósmej wieczorem", "use phone.call \"today at 19:30"),
            ("Czy ty w ogóle umiesz do mnie dzwonić?", ""),
        ];
        var wrong = new ConcurrentBag<string>();
        TrialsThread.Run(() => Task.WhenAll(cases.Select(async c =>
        {
            using var talk = new AiTalk(new ClaudeSession(() => ClaudeCLI.MakeLaunchConfig(model, prompt), false), _ => { }, () => null, default);
            var answer = await talk.AskAsync($"<screen>\nLocal time: Wednesday 2026-03-04 10:00. Desktop, no window is open.\n</screen>\n\n<user>{c.Said}</user>", default);
            output.WriteLine($"{c.Said}\n   -> {answer.ReplaceLineEndings(" | ")}");
            if (!answer.Contains(c.Wanted) || answer.Contains("schedule.add")) wrong.Add(c.Said);
        })));
        Assert.Empty(wrong);
    }
}
