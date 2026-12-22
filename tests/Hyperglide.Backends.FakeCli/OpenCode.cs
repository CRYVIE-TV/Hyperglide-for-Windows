using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
namespace FakeCli;

/// <summary>FAKE_ROOT stands for where OpenCode keeps its sign-ins. The "account" is auth.json there, read once at launch. Every start is
/// appended to launched.jsonl; every prompt to requests.jsonl with the account and everything said in that session: what
/// would go to the provider. Prompts are answered with "done"; LOOK answers "look"; HOLD waits for a file "release"; TOOL
/// asks for a permission and, once rejected, goes idle. "version" is what it reports. "fails" makes it misbehave:
/// launch, noport, session, session-secret, silent, error-secret, retry, models-hang, models-error, models-empty, and
/// "wrapper-…": like an npm shim, this process only starts the real one. It always writes PRIVATE-STDERR to stderr.</summary>
internal static class OpenCode
{
    private static readonly string Root = Environment.GetEnvironmentVariable("FAKE_ROOT")!;
    private static readonly string Expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + Environment.GetEnvironmentVariable("OPENCODE_SERVER_PASSWORD")));
    private const string Secret = "SYNTH-SECRET-7Q sk-synthetic-0000 someone@example.invalid https://auth.example.invalid/login?code=SYNTH";
    private static readonly Dictionary<string, JsonArray> Sessions = [];
    private static readonly BlockingCollection<string> Events = [];
    private static readonly ConcurrentDictionary<string, TaskCompletionSource<string>> Permissions = new();
    private static string account = "", version = "", fails = "";

    private static string Read(string name, string missing) { try { return File.ReadAllText(Path.Combine(Root, name)); } catch (IOException) { return missing; } }
    private static void Log(string file, JsonObject o)
    {
        while (true) // Two servers may write at once.
            try { using var stream = new FileStream(Path.Combine(Root, file), FileMode.Append, FileAccess.Write, FileShare.Read); stream.Write(Encoding.UTF8.GetBytes(o.ToJsonString() + "\n")); return; }
            catch (IOException) { Thread.Sleep(1); }
    }

    public static int Run(string[] args)
    {
        Console.Error.WriteLine("fake-opencode: PRIVATE-STDERR");
        bool child = Environment.GetEnvironmentVariable("FAKE_CHILD") == "1";
        (account, version, fails) = (Read("auth.json", ""), Read("version", "1.18.3"), Read("fails", ""));
        if (child && fails.StartsWith("wrapper")) fails = fails["wrapper".Length..].TrimStart('-');
        Log("launched.jsonl", new() { ["pid"] = Environment.ProcessId, ["mode"] = args[0] + (child ? "-child" : "") });
        if (fails.StartsWith("wrapper"))
        {
            var info = new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false };
            info.Environment["FAKE_CHILD"] = "1";
            using var real = Process.Start(info)!;
            real.WaitForExit();
            return real.ExitCode;
        }
        if (args[0] == "models")
        {
            if (fails == "models-hang") Thread.Sleep(60_000);
            if (fails == "models-error") return 2;
            if (fails != "models-empty") Console.WriteLine("opencode/paid-model\nopencode/free-model-free\nother/some-model");
            return 0;
        }
        if (fails == "launch") return 3;
        if (fails == "noport") Thread.Sleep(60_000);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        // A local address that is no announcement, then the announcement in two pieces: the first names a shorter port.
        Console.WriteLine("fake-opencode: see http://127.0.0.1:0 before it listens");
        var announcement = $"opencode server listening on http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        Console.Write(announcement[..^2]);
        Thread.Sleep(50);
        Console.WriteLine(announcement[^2..]);
        while (true)
        {
            var client = listener.AcceptTcpClient();
            new Thread(() => { try { using (client) Serve(client.GetStream()); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } }) { IsBackground = true }.Start();
        }
    }

    private static void Serve(NetworkStream stream)
    {
        var head = new StringBuilder();
        while (!head.ToString().EndsWith("\r\n\r\n")) { int b = stream.ReadByte(); if (b < 0) return; head.Append((char)b); }
        var lines = head.ToString().Split("\r\n");
        string Header(string name) => lines.FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim() ?? "";
        var body = new byte[int.TryParse(Header("Content-Length"), out var n) ? n : 0];
        stream.ReadExactly(body);
        void Reply(int status, string text) => stream.Write(Encoding.UTF8.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: {Encoding.UTF8.GetByteCount(text)}\r\nConnection: close\r\n\r\n{text}"));
        if (Header("Authorization") != Expected) { Reply(401, ""); return; }
        var path = lines[0].Split(' ')[1].Trim('/').Split('/');
        switch (path)
        {
            case ["global", "health"] when version.Length > 0: Reply(200, new JsonObject { ["version"] = version }.ToJsonString()); break;
            case ["event"]:
                stream.Write("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n"u8);
                foreach (var e in Events.GetConsumingEnumerable()) stream.Write(Encoding.UTF8.GetBytes($"data: {e}\n\n"));
                break;
            case ["session"] when fails == "session": Reply(500, ""); break;
            case ["session"] when fails == "session-secret": Reply(500, Secret); break;
            case ["session"]:
                string id;
                lock (Sessions) Sessions[id = $"ses_{Environment.ProcessId}_{Sessions.Count + 1}"] = [];
                Reply(200, new JsonObject { ["id"] = id }.ToJsonString());
                break;
            case ["session", var s, "prompt_async"]: Reply(200, "{}"); Prompt(s, JsonNode.Parse(body)!); break;
            case ["session", _, "abort"]: Reply(200, "true"); break;
            case ["permission", var p, "reply"]:
                Reply(200, "true");
                Permissions[p].TrySetResult(Encoding.UTF8.GetString(body));
                break;
            default: Reply(404, ""); break;
        }
    }

    private static void Emit(string type, string session, JsonObject properties)
    {
        properties["sessionID"] = session;
        Events.Add(new JsonObject { ["type"] = type, ["properties"] = properties }.ToJsonString());
    }
    private static void Status(string session, string type, string? message = null) =>
        Emit("session.status", session, new() { ["status"] = new JsonObject { ["type"] = type, ["message"] = message } });

    private static void Prompt(string session, JsonNode body)
    {
        int number;
        lock (Sessions)
        {
            Sessions[session].Add(body["parts"]!.DeepClone());
            number = Sessions[session].Count;
            Log("requests.jsonl", new() { ["pid"] = Environment.ProcessId, ["dir"] = Path.GetDirectoryName(Environment.CurrentDirectory), ["account"] = account, ["session"] = session,
                ["agent"] = (string?)body["agent"], ["model"] = $"{body["model"]!["providerID"]}|{body["model"]!["modelID"]}", ["conversation"] = Sessions[session].ToJsonString() });
        }
        if (fails == "silent") return;
        Status(session, "busy");
        if (fails == "error-secret") { Emit("session.error", session, new() { ["error"] = new JsonObject { ["name"] = "APIError", ["data"] = new JsonObject { ["message"] = Secret } } }); return; }
        if (fails == "retry") { Status(session, "retry", "Free usage exceeded"); return; }
        var said = string.Concat(body["parts"]!.AsArray().Select(p => (string?)p!["text"]));
        if (said.Contains("TOOL"))
        {
            var answer = Permissions["per_1"] = new();
            Emit("permission.asked", session, new() { ["id"] = "per_1", ["permission"] = "read" });
            Log("rejected.jsonl", new() { ["body"] = answer.Task.Result });
            Status(session, "idle");
            return;
        }
        while (said.Contains("HOLD") && !File.Exists(Path.Combine(Root, "release"))) Thread.Sleep(2);
        var message = "msg_" + number;
        Emit("message.updated", session, new() { ["info"] = new JsonObject { ["id"] = message, ["role"] = "assistant" } });
        Emit("message.part.updated", session, new() { ["part"] = new JsonObject { ["id"] = "prt_" + number, ["type"] = "text", ["messageID"] = message, ["text"] = said.Contains("LOOK") ? "look\n" : "done" } });
        Status(session, "idle");
    }
}
