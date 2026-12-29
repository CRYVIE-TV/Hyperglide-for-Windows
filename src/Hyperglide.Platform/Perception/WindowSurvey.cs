using System.Globalization;
using Hyperglide.Core;
namespace Hyperglide.Platform;

/// <summary>How well the windows open now can be read, to compare one version with the next. Only programs, numbers and kinds of controls come out of it, never a name, a text or a title.</summary>
public static class WindowSurvey
{
    /// <param name="Controls">Controls in the whole tree that can be seen.</param>
    /// <param name="Listed">Of these, in the list the model gets.</param>
    /// <param name="Findable">Of these, in the list or found when asked for.</param>
    /// <param name="Learnable">Of the listed controls, those that something could be noted about.</param>
    public sealed record Row(string App, string Framework, int Nodes, int Controls, int Listed, int Findable, int Texts, int TextsListed, int TextsFindable, int Lines, bool Cut, int Learnable, long Milliseconds, int FromPicture = 0)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"{App,-22} {Framework,-14} nodes {Nodes,5}  controls {Listed,3}/{Controls,-4} findable {Findable,4}  texts {TextsListed,3}/{Texts,-4} findable {TextsFindable,4}  lines {Lines,3}{(Cut ? " cut" : "    ")}  learnable {Learnable,3}  {Milliseconds} ms{(FromPicture > 0 ? $"  read from the picture {FromPicture}" : "")}");
    }

    /// <summary>Large windows that aren't minimized, the front ones first.</summary>
    public static async Task<IReadOnlyList<Row>> RunAsync(int most = 16)
    {
        var rows = new List<Row>();
        using var reader = new WindowReader();
        using var tracker = new ForegroundTracker();
        using var engine = new PerceptionEngine(new AppSettings(), tracker);
        var screens = Display.All().Aggregate(RectD.Zero, (all, d) => all.Area > 0 ? all.Union(d.Frame) : d.Frame);
        foreach (var h in Win.TopLevel(h => (Win.IsAppWindow(h) || Win.Title(h).Length > 0) && Win.IsShown(h) && Win.Pid(h) != Win.OwnPid && Win.Frame(h) is { Width: >= 250, Height: >= 150 }).Take(most))
        {
            if (AppIdentity.Of((int)Win.AppPid(h)) is not { } app || !Elevation.CanControl((int)Win.Pid(h))) continue;
            await reader.ReadAsync(h, screens, screens, CancellationToken.None); // Some apps build their tree only once they are asked.
            await Task.Delay(200);
            long start = Stopwatch.GetTimestamp();
            var read = await reader.ReadAsync(h, screens, screens, CancellationToken.None);
            long ms = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var row = await Task.Run(() => Count(h, app.ExeName, read, screens, ms));
            engine.WindowForTesting = h;
            rows.Add(row.Lines > 12 ? row : row with { FromPicture = (await engine.ObserveAsync(false)).Elements.Count(e => e.IsFromPicture) });
        }
        return rows;
    }

    private static Row Count(HWND h, string app, WindowReading read, RectD screens, long ms)
    {
        var client = new UiaClient(2000, 3000);
        var nodes = new List<UiNode>();
        void Walk(UiNode n, RectD clip)
        {
            if (n.UsableFrame is { } f)
            {
                var seen = f.Intersection(clip);
                if (seen.Width < 1 || seen.Height < 1) return;
                if (Roles.Clipping.Contains(n.Role)) clip = seen;
                nodes.Add(n);
            }
            foreach (var child in n.Children()) Walk(child, clip);
        }
        try { if (client.FromWindow(h) is { } e && client.ReadTree(e) is { } root) Walk(root, screens); }
        catch (UiaTimeoutException) { }
        var listed = read.Elements.Select(e => e.Node.Key).ToHashSet();
        var findable = Findable(client, h, screens);
        var controls = nodes.Where(n => Roles.IsInteractive(n.Role, n.Subrole) && n.Role != "AXTextArea").ToList();
        var texts = nodes.Where(n => n.Role == "AXStaticText").ToList();
        var infos = read.Elements.Select(e => e.Info).ToList();
        return new(app, string.Join('/', nodes.Select(n => n.Framework).Where(f => f.Length > 0).Distinct()), nodes.Count, controls.Count, controls.Count(n => listed.Contains(n.Key)), controls.Count(n => findable.Contains(n.Key)),
            texts.Count, texts.Count(n => listed.Contains(n.Key)), texts.Count(n => findable.Contains(n.Key)), infos.Count, read.Truncated, InterfaceMemory.CountLearnable(infos), ms);
    }

    /// <summary>What a `find` could bring: everything the walk meets.</summary>
    private static HashSet<string> Findable(UiaClient client, HWND h, RectD screens)
    {
        UiNode? root;
        try { root = client.FromWindow(h) is { } e ? client.ReadTree(e) : null; }
        catch (UiaTimeoutException) { root = null; }
        if (root is null) return [];
        var walk = new ElementWalk(screens, screens, () => false);
        walk.Run([new(root, RootKind.Window)]);
        return [.. walk.Keys];
    }
}
