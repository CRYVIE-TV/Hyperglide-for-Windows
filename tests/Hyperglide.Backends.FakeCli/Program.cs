// Stand-ins for the command line tools the backends drive. Synthetic data only, no network beyond 127.0.0.1.
//   -p …            Claude Code with stream-json input and output
//   serve | models  OpenCode
//   echo-args …     prints its arguments, its folder and one variable as JSON
//   sleep           waits until it is killed
//   exit <code>     writes to both outputs and exits
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var utf8 = new UTF8Encoding(false);
Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" });
Console.SetIn(new StreamReader(Console.OpenStandardInput(), utf8));
switch (args.FirstOrDefault())
{
    case "echo-args":
        Console.WriteLine(new JsonObject
        {
            ["args"] = new JsonArray([.. args.Skip(1).Select(a => (JsonNode)a)]), ["cwd"] = Environment.CurrentDirectory,
            ["value"] = Environment.GetEnvironmentVariable("FAKE_VALUE"), ["claudecode"] = Environment.GetEnvironmentVariable("CLAUDECODE"),
            ["stdin"] = Console.In.ReadToEnd(),
        }.ToJsonString());
        return 0;
    case "sleep": Console.WriteLine("ready"); Thread.Sleep(60_000); return 0;
    case "exit": Console.WriteLine("out"); Console.Error.WriteLine("err"); return int.Parse(args[1]);
    case "serve" or "models": return FakeCli.OpenCode.Run(args);
    default: return FakeCli.Claude.Run(args);
}
