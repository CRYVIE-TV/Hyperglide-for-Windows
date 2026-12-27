using System.Diagnostics;
namespace Hyperglide.Phone.Tests;

/// <summary>The script of the page, run by Node with a stand-in browser (page.cjs).</summary>
public class PageTests
{
    private static readonly string? Node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"))
        .Where(d => d.Length > 0).Select(d => Path.Combine(d.Trim('"'), "node.exe")).FirstOrDefault(File.Exists);
    private sealed class NodeTheory : TheoryAttribute { public NodeTheory() { if (Node is null) Skip = "Node.js isn't installed"; } }

    [NodeTheory, InlineData("drop"), InlineData("leave"), InlineData("reopen"), InlineData("shown"), InlineData("twice"), InlineData("fails")]
    public async Task ATalkEndsAtBothEndsOrGoesOnAtBoth(string scenario)
    {
        var start = new ProcessStartInfo(Node!) { RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in new[] { "page.cjs", "app.js" }) start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, a));
        start.ArgumentList.Add(scenario);
        using var node = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var wrong = node.StandardError.ReadToEndAsync(limit.Token);
        try { await node.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { node.Kill(); throw; }
        Assert.True(node.ExitCode == 0, await wrong);
    }
}
