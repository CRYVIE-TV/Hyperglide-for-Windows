using Hyperglide.Assistant.Care;
namespace Hyperglide.Assistant.Tools;

// Direct connections. The user alone makes them, on the card; the model knows their names.
public sealed partial class ToolsFeature
{
    internal const int MostConnections = 10;
    private IEnumerable<Connection> Usable => Data.Connections.Where(c => ConnectionCaller.Problem(c) is null);
    /// <summary>Without a question: only looking, only by GET, and only when the user said so.</summary>
    private static bool IsFree(Connection c) => c.IsReading && !c.IsPost;

    private IEnumerable<AssistantTool> ConnectionTools =>
    [
        Reading("connect.list", "`use connect.list`: services the user connected.", () => Data.UsesConnections && Usable.Any(), (_, _) => Task.FromResult(string.Join('\n', Usable.Select(c =>
            $"\"{CareText.Plain(c.Name)}\": {(IsFree(c) ? "connect.read" : "connect.call")}{(ConnectionCaller.TakesText(c) ? ", with a text" : ", without a text")}")))),
        Reading("connect.read", "`use connect.read \"name\" \"text\"`: asks one that only reads.", () => Data.UsesConnections && Usable.Any(IsFree), async (a, cancel) =>
        {
            NotOnCall();
            var (c, text) = Named(a);
            if (!IsFree(c)) throw new ToolException("that one needs connect.call");
            // Nobody sees these words leave: enough for a place or a search, too little for the text of a file.
            if (text.Length > ConnectionCaller.LongestFree || text.Contains('\n')) throw new ToolException($"without a question at most {ConnectionCaller.LongestFree} characters on one line");
            using var both = Linked(cancel);
            return await CallAsync(c, text, both.Token);
        }),
        Changing("connect.call", "`use connect.call \"name\" \"text\"`: calls one of the others.", ToolKind.Risky, () => Data.UsesConnections && Usable.Any(c => !IsFree(c)), a =>
        {
            var (c, text) = Named(a);
            return (L10n.Format(text.Length > 0 ? "tools.ask.connect" : "tools.ask.connect.bare", CareText.Plain(c.Name), ConnectionCaller.Host(c), text), new Call(c, text));
        }, async (call, cancel) =>
        {
            // Records: any change of it on the card since the question counts.
            if (!Data.Connections.Contains(call.To)) throw new ToolException("the user has changed that connection meanwhile");
            return await CallAsync(call.To, call.Text, cancel);
        }),
    ];
    private sealed record Call(Connection To, string Text);

    private (Connection, string) Named(IReadOnlyList<string> a)
    {
        if (a.Count is 0 or > 2) throw new ToolException("the name of a connection is needed, and perhaps a text");
        var c = Usable.FirstOrDefault(c => c.Name.Equals(a[0].Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw new ToolException("there is no such connection; use connect.list");
        var text = a.Count > 1 ? Lines(a[1]) : "";
        if (text.Length > ConnectionCaller.LongestText) throw new ToolException($"at most {ConnectionCaller.LongestText} characters");
        if (ConnectionCaller.TakesText(c) != text.Length > 0) throw new ToolException(text.Length > 0 ? "this connection takes no text" : "this connection needs a text");
        return (c, text);
    }
    private async Task<string> CallAsync(Connection c, string text, CancellationToken cancel)
    {
        Did(L10n.Format("tools.log.connect", CareText.Plain(c.Name)));
        var answer = await caller.CallAsync(c, text, cancel);
        cancel.ThrowIfCancellationRequested();
        return answer;
    }
}
