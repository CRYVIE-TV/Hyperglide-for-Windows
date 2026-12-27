using Hyperglide.Assistant.Research;
using Hyperglide.Backends;
using Hyperglide.Core;
using Xunit.Abstractions;
namespace Hyperglide.Assistant.Tests;

/// <summary>For developers: with the real internet. A few harmless words each time.</summary>
[Trait("Category", "Desktop")]
public sealed class ResearchLiveTests(ITestOutputHelper output) : IDisposable
{
    private readonly FakeHost host = new() { Now = DateTimeOffset.Now };
    public void Dispose() => host.Dispose();
    private ResearchFeature Make() { var made = new ResearchFeature(host); host.Features = new Features(host, (w, e) => Assert.Fail(w + e), _ => [made]); return made; }

    [Fact] public async Task TheServicesAnswerAndAPageCanBeRead()
    {
        using var research = Make();
        foreach (var words in new[] { "najwyższy szczyt Polski Rysy", "sourdough bread" })
        {
            var found = await host.Tools.ReadAsync("web.search", [words], default);
            output.WriteLine(found + "\n");
            Assert.DoesNotContain("did not answer", found); Assert.Contains("wikipedia.org", found);
        }
        research.TaskBegan("read https://pl.wikipedia.org/wiki/Rysy");
        var page = await host.Tools.ReadAsync("web.read", ["https://pl.wikipedia.org/wiki/Rysy"], default);
        output.WriteLine(page);
        Assert.Contains("Source [1]: Rysy", page); Assert.Contains("dated ", page); Assert.Contains("najwyższy", page);
    }
    [Fact] public async Task ANameOfThisPcIsRefusedByTheRealConnection()
    {
        // A public name whose address is 127.0.0.1.
        using var reader = new WebReader(WebReader.Guarded(System.Net.Dns.GetHostAddressesAsync, WebReader.ConnectAsync));
        var why = (await Assert.ThrowsAsync<ToolException>(() => reader.ReadAsync(new("http://localtest.me/"), default))).Message;
        output.WriteLine(why);
        Assert.True(why.Contains("private") || why.Contains("reached")); // Some name servers hide such answers.
    }

    private sealed class RealAiFact : FactAttribute { public RealAiFact() { if (Environment.GetEnvironmentVariable("HYPERGLIDE_REAL_RESEARCH") != "1") Skip = "HYPERGLIDE_REAL_RESEARCH=1 runs it; it uses answers of the plan"; } }
    [RealAiFact] public async Task ThreeQuestionsWithTheRealModel()
    {
        const int most = 25;
        var settings = new AppSettings();
        var model = new AgentSettings { Model = settings.Model, Effort = settings.Effort };
        var talks = new Dictionary<string, AiTalk>();
        int answers = 0;
        string asked = "";
        host.Ai = (system, text) =>
        {
            if (answers++ >= most) throw new AiException("enough");
            // Every question is a conversation of its own.
            if (!talks.TryGetValue(asked, out var talk)) talk = talks[asked] = new(new ClaudeSession(() => ClaudeCLI.MakeLaunchConfig(model, system), false), _ => { }, () => null, default);
            var answer = talk.AskAsync(text, default).GetAwaiter().GetResult();
            output.WriteLine($">>> {(text.Length > 700 ? text[..700] + "…" : text)}\n<<< {answer}\n");
            return answer;
        };
        using var research = Make();
        foreach (var question in new[] { "Sprawdź w internecie, jaka jest wysokość Rysów i kto pierwszy na nie wszedł", "look up when the next total solar eclipse visible from Spain is", "look up the favourite soup of the goat Zorblax of Lower Fnordia" })
        {
            asked = question;
            Assert.True(research.Take(question, InputSource.Typed));
            await research.Running;
            var (shown, aloud, failed) = host.Told[^1];
            output.WriteLine($"======== {(failed ? "FAILED " : "")}{shown}\n-------- aloud: {aloud}\n");
        }
        output.WriteLine($"{answers} answers, {model.Model}/{model.Effort}");
        foreach (var t in talks.Values) t.Dispose();
    }
}
