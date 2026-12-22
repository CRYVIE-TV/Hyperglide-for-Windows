using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
namespace FakeCli;

/// <summary>Prints a system/init line and answers each user message with a streamed reply: say "first word[ +image]", done. Magic
/// words: SLOW (streams slowly, can be interrupted), CONTROL (asks for permission first, reports the answer), BIG (a 3 MB
/// line first), CRASH (writes to stderr, exits with 3), PROMPT (replies with the system prompt's length). Exits at the
/// end of its input.</summary>
internal static class Claude
{
    private static readonly BlockingCollection<JsonNode?> Inbox = [];
    private static readonly Queue<JsonNode?> Pending = new();
    private static string id = "", model = "fake-model";
    private static int promptLength;

    public static int Run(string[] args)
    {
        string? After(string flag) => Array.IndexOf(args, flag) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        id = "fake-" + Environment.ProcessId;
        model = After("--model") ?? model;
        promptLength = (After("--system-prompt") ?? (After("--system-prompt-file") is { } f ? File.ReadAllText(f) : "")).Length;
        new Thread(() =>
        {
            while (Console.In.ReadLine() is { } line) if (line.Trim().Length > 0) Inbox.Add(JsonNode.Parse(line));
            Inbox.Add(null);
        }) { IsBackground = true }.Start();
        Emit(new() { ["type"] = "system", ["subtype"] = "init", ["session_id"] = id, ["model"] = model });
        while ((Pending.Count > 0 ? Pending.Dequeue() : Inbox.Take()) is { } m)
        {
            if ((string?)m["type"] == "user") Turn(m["message"]!["content"]!.AsArray());
            else if ((string?)m["type"] == "control_request") Answer(m);
        }
        return 0;
    }

    private static void Emit(JsonObject o) => Console.WriteLine(o.ToJsonString());
    private static void Stream(JsonObject e) => Emit(new() { ["type"] = "stream_event", ["event"] = e, ["session_id"] = id });
    private static void Answer(JsonNode m) =>
        Emit(new() { ["type"] = "control_response", ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = (string?)m["request_id"] } });

    private static bool Interrupted()
    {
        while (Inbox.TryTake(out var m))
        {
            if (m is not null && (string?)m["request"]?["subtype"] == "interrupt") { Answer(m); return true; }
            Pending.Enqueue(m);
            if (m is null) return false;
        }
        return false;
    }

    private static void Turn(JsonArray content)
    {
        var clock = Stopwatch.StartNew();
        var text = string.Concat(content.Where(b => (string?)b!["type"] == "text").Select(b => (string?)b!["text"]));
        bool image = content.Any(b => (string?)b!["type"] == "image"), slow = text.Contains("SLOW");
        var first = text.Split(' ', '\n')[0];
        if (text.Contains("CRASH")) { Console.Error.WriteLine("fake crash: something went wrong"); Environment.Exit(3); }
        if (text.Contains("PROMPT")) first = "prompt " + promptLength;
        if (text.Contains("BIG")) Emit(new() { ["type"] = "big_payload", ["data"] = new string('x', 3 * 1024 * 1024) });
        if (text.Contains("CONTROL"))
        {
            Emit(new() { ["type"] = "control_request", ["request_id"] = "req-1", ["request"] = new JsonObject { ["subtype"] = "can_use_tool" } });
            while (true)
            {
                var m = Inbox.Take();
                if (m is null) return;
                if ((string?)m["type"] == "control_response") { first = "got " + (string?)m["response"]!["subtype"]; break; }
                Pending.Enqueue(m);
            }
        }
        var reply = $"say \"{first}{(image ? " +image" : "")}\"\ndone";
        if (slow) reply = string.Concat(Enumerable.Range(0, 40).Select(i => $"say \"step {i}\"\n")) + "done";
        Stream(new() { ["type"] = "message_start", ["message"] = new JsonObject() });
        Stream(new() { ["type"] = "content_block_start", ["index"] = 0, ["content_block"] = new JsonObject { ["type"] = "text" } });
        for (int i = 0; i < reply.Length; i += 3)
        {
            if (slow)
            {
                Thread.Sleep(20);
                if (Interrupted())
                {
                    Emit(new() { ["type"] = "result", ["subtype"] = "error_during_execution", ["is_error"] = true, ["duration_ms"] = clock.ElapsedMilliseconds, ["terminal_reason"] = "interrupted" });
                    return;
                }
            }
            Stream(new() { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = reply[i..Math.Min(i + 3, reply.Length)] } });
        }
        Emit(new() { ["type"] = "assistant", ["message"] = new JsonObject { ["model"] = model, ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply }) } });
        Stream(new() { ["type"] = "message_stop" });
        Emit(new() { ["type"] = "result", ["subtype"] = "success", ["is_error"] = false, ["duration_ms"] = clock.ElapsedMilliseconds, ["result"] = reply,
            ["usage"] = new JsonObject { ["input_tokens"] = 10, ["output_tokens"] = 5 }, ["terminal_reason"] = "completed" });
    }
}
