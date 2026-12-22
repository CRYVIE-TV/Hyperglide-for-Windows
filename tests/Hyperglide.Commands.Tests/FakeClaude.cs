using System.Text.Json.Nodes;
namespace Hyperglide.Commands.Tests;

/// <summary>This program run on its own is a stand-in for the Claude CLI: "scenario log".</summary>
internal static class FakeClaude
{
    public static int Main(string[] args)
    {
        if (args is not [var scenario, var log, ..]) return 0;
        if (scenario == "shelf") return WindowTests.Show(log);
        var input = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false));
        var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        void Log(string text) { using var f = new StreamWriter(new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)); f.WriteLine(text); }
        Log("start " + Environment.CurrentDirectory + " " + Directory.GetFileSystemEntries(Environment.CurrentDirectory).Length);
        if (scenario == "early") output.WriteLine(Init);
        if (scenario == "tainted") output.WriteLine("""{"type":"assistant","message":{}}""");
        if (scenario == "exits") return 3;
        var line = input.ReadLine();
        if (line is null) { Log("closed"); return 0; }
        Log("asked " + (string?)JsonNode.Parse(line)!["message"]!["content"]![0]!["text"]);
        if (scenario == "hangs") { Thread.Sleep(60_000); return 0; }
        if (scenario != "early") output.WriteLine(Init);
        foreach (var l in Reply("shelf copy abc")) output.WriteLine(l);
        if (scenario == "lingers") { Thread.Sleep(60_000); return 0; }
        input.ReadLine();
        return scenario == "fails" ? 1 : 0;
    }
    public const string Init = """{"type":"system","subtype":"init","session_id":"s","model":"m"}""";
    public static string[] Reply(string text, string stop = "end_turn") =>
    [
        Event("""{"type":"message_start","message":{"content":[]}}"""), Event("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}"""),
        Event("""{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"hm"}}"""), Event("""{"type":"content_block_stop","index":0}"""),
        Event("""{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}"""), Event("""{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"@"}}""".Replace("@", text)),
        """{"type":"assistant","message":{"model":"m","stop_reason":null,"content":[{"type":"text","text":"@"}]}}""".Replace("@", text), Event("""{"type":"content_block_stop","index":1}"""),
        Event("""{"type":"message_delta","delta":{"stop_reason":"@"}}""".Replace("@", stop)), Event("""{"type":"message_stop"}"""),
        """{"type":"result","subtype":"success","is_error":false,"result":"@","stop_reason":"#","terminal_reason":"completed"}""".Replace("@", text).Replace("#", stop),
    ];
    public static string Event(string e) => """{"type":"stream_event","event":@}""".Replace("@", e);
}
