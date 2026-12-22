using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Hyperglide.Backends;

public enum OpenCodeErrorKind { NotInstalled, LaunchFailed, Failed }

public sealed class OpenCodeException(OpenCodeErrorKind kind, string detail = "") : UserFacingException
{
    public OpenCodeErrorKind Kind => kind;
    internal string Detail => detail;
    public override string Message => kind switch
    {
        OpenCodeErrorKind.NotInstalled => L10n.Tr("opencode.error.not_installed"),
        OpenCodeErrorKind.LaunchFailed => L10n.Format("opencode.error.launch_failed", detail.Length == 0 ? "" : ": " + detail),
        _ => detail,
    };
}

/// <summary>Finds the OpenCode CLI (opencode.ai) and describes how opencode serve is run: bound to 127.0.0.1 with a random password, so
/// other apps can't use it; with its own empty config folder and the user's skills, plugins and project config off (they
/// slow the first step down and end up in the prompt), while sign-ins are kept; with a "glide" agent: our system prompt,
/// and every tool denied except read, which must ask and is always rejected, so the model only writes commands.</summary>
public static partial class OpenCodeCLI
{
    /// <summary>The agent defined in the server's config and named in every message.</summary>
    public const string AgentName = "glide";
    /// <summary>The OpenCode provider of a model id without one ("deepseek-v4.1-flash-free").</summary>
    public const string DefaultProvider = "opencode";

    // ---- Locating

    /// <summary>Whether OpenCode is installed; only looks at files.</summary>
    public static bool IsInstalled => Locate() is not null;
    internal static CliCommand? Locate() => Locate(CliSearch.Home, null);
    internal static CliCommand? Locate(string home, string? path) =>
        CandidatePaths(home, path).Select(CliCommand.Resolve).FirstOrDefault(c => c is not null);

    internal static IEnumerable<string> CandidatePaths(string home, string? path)
    {
        var local = Path.Combine(home, "AppData", "Local");
        return CliSearch.InFolders("opencode", CliSearch.PathFolders(path).Prepend(Path.Combine(home, ".opencode", "bin")).Concat(CliSearch.KnownFolders(home)))
            .Concat([Path.Combine(local, "OpenCode", "opencode-cli.exe"), Path.Combine(local, "Programs", "OpenCode", "opencode-cli.exe")]);
    }

    /// <summary>"x" → ("opencode", "x"); "github-copilot/gpt-5.4-mini" → ("github-copilot", "gpt-5.4-mini").</summary>
    public static (string ProviderID, string ModelID) Split(string model)
    {
        var m = model.Trim();
        return m.IndexOf('/') is var slash && slash < 0 ? (DefaultProvider, m) : (m[..slash], m[(slash + 1)..]);
    }

    // ---- Sign-ins

    /// <summary>Where OpenCode 1.x keeps its sign-ins. Never opened, only looked at for when it changed.</summary>
    internal static string SignInFile(IReadOnlyDictionary<string, string>? environment = null)
    {
        environment ??= ProcessEnvironment.Current();
        var data = environment.GetValueOrDefault("XDG_DATA_HOME") is { Length: > 0 } x ? x
            : Path.Combine(environment.GetValueOrDefault("USERPROFILE") is { Length: > 0 } h ? h : CliSearch.Home, ".local", "share");
        return Path.Combine(data, "opencode", "auth.json");
    }

    /// <summary>Tells a model list or a test made before a sign-in, a sign-out or a renewed token from one made after. An equal mark
    /// confirms no session.</summary>
    public static FileMark CurrentSignInMark() => new(SignInFile());

    /// <summary>Whether a server of this version keeps its sign-ins in SignInFile: a released 1.x and nothing else. OpenCode 2 only
    /// imports the file once, and its betas call themselves "0.0.0-beta-…".</summary>
    internal static bool KeepsSignInsInFile(string? version) => version is not null && ReleasedOne().IsMatch(version);
    [GeneratedRegex(@"^1\.[0-9]+\.[0-9]+\z")] private static partial Regex ReleasedOne();

    // ---- Launch settings

    /// <summary>The system prompt plus the example exchange: OpenCode keeps the conversation itself, so the example can't be sent as
    /// earlier messages.</summary>
    internal static string AgentPrompt(string systemPrompt, string exampleUser, string exampleReply)
    {
        const string noTools = "\n\nYou have no tools here, and any working directory or environment details you are shown are "
            + "not part of the task: never read files or call a tool. Write every command as a plain line of text.";
        return systemPrompt + noTools + (exampleUser.Length == 0 || exampleReply.Length == 0 ? ""
            : $"\n\n# Example\nThis message:\n{exampleUser}\n\nis answered with exactly:\n{exampleReply}");
    }

    /// <summary>OPENCODE_CONFIG_CONTENT. Why read isn't denied too: OpenCode's free models answer a request that offers no tools with
    /// "Free usage exceeded". One tool that has to ask is accepted, and every request is rejected. The later, more specific
    /// rule wins, so "*" comes first.</summary>
    internal static string ConfigContent(string agentPrompt) => Json.Line(new JsonObject
    {
        ["$schema"] = "https://opencode.ai/config.json", ["autoupdate"] = false, ["share"] = "disabled",
        ["agent"] = new JsonObject
        {
            [AgentName] = new JsonObject
            {
                ["mode"] = "primary", ["description"] = "Hyperglide: controls the PC with line commands", ["prompt"] = agentPrompt,
                ["permission"] = new JsonObject { ["*"] = "deny", ["read"] = "ask" },
            },
        },
    });

    private static readonly string[] Switches = ["CLAUDE_CODE", "EXTERNAL_SKILLS", "DEFAULT_PLUGINS", "PROJECT_CONFIG", "LSP_DOWNLOAD", "AUTOUPDATE", "SHARE"];

    internal static Dictionary<string, string> LaunchEnvironment(IReadOnlyDictionary<string, string> source, string configHome, string password, string configContent)
    {
        var env = ClaudeEnvironment.Sanitized(source);
        foreach (var key in env.Keys.Where(k => k.StartsWith("OPENCODE_", StringComparison.OrdinalIgnoreCase)).ToList()) env.Remove(key);
        env["XDG_CONFIG_HOME"] = configHome;
        env["OPENCODE_SERVER_PASSWORD"] = password;
        env["OPENCODE_CONFIG_CONTENT"] = configContent;
        foreach (var s in Switches) env["OPENCODE_DISABLE_" + s] = "1";
        return env;
    }

    /// <summary>The whole line "opencode server listening on http://127.0.0.1:52811" → that URL: 127.0.0.1 or localhost and a port,
    /// nothing else. Any other line naming a local address says nothing about where the server listens.</summary>
    internal static Uri? ListeningURL(string line) =>
        Listening().Match(line.Trim()) is { Success: true } m && int.Parse(m.Groups[2].Value) is > 0 and < 65536 and var port ? new($"http://{m.Groups[1].Value}:{port}") : null;
    [GeneratedRegex(@"^opencode server listening on http://(127\.0\.0\.1|localhost):([0-9]{1,5})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Listening();

    internal static string RandomPassword() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    // ---- Models

    /// <summary>The models OpenCode offers: its own without their provider, free ones first, then other signed-in providers' as
    /// "provider/model". Throws OpenCodeException.</summary>
    public static Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default) => ListModelsAsync(Locate, TimeSpan.FromSeconds(30), null, cancel);

    internal static async Task<IReadOnlyList<string>> ListModelsAsync(Func<CliCommand?> locate, TimeSpan timeout, IReadOnlyDictionary<string, string>? environment, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var command = locate() ?? throw new OpenCodeException(OpenCodeErrorKind.NotInstalled);
        var output = await Task.Run(() =>
        {
            var env = LaunchEnvironment(environment ?? ProcessEnvironment.Current(), WorkFolders.Create("opencode-config"), RandomPassword(), ConfigContent(""));
            return CommandRunner.RunAsync(command, ["models"], env, WorkFolders.Create("opencode"), timeout, cancel);
        }, CancellationToken.None).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        return output is { TimedOut: false, Status: 0 } ? ParseModelList(output.Stdout) : throw new OpenCodeException(OpenCodeErrorKind.Failed, L10n.Tr("opencode.error.list_failed"));
    }

    internal static List<string> ParseModelList(string text)
    {
        const string prefix = DefaultProvider + "/";
        var ids = text.Split('\n', '\r').Select(l => l.Trim()).Where(IsModelID).ToList();
        // "opencode/x" is listed as "x"; "opencode/team/x" stays whole, as Split would read "team" as the provider.
        var own = ids.Where(i => i.StartsWith(prefix, StringComparison.Ordinal)).Select(i => i[prefix.Length..].Contains('/') ? i : i[prefix.Length..]).ToList();
        static bool Free(string id) => id.EndsWith("-free", StringComparison.Ordinal);
        return [.. own.Where(Free), .. own.Where(i => !Free(i)), .. ids.Where(i => !i.StartsWith(prefix, StringComparison.Ordinal))];
    }

    /// <summary>"provider/model" or "provider/group/model": no empty part, and nothing a path, an address or a query is made of.</summary>
    private static bool IsModelID(string id) => id.Split('/') is { Length: >= 2 } parts && !parts[0].Contains(':')
        && parts.All(p => p is not ("" or "." or "..") && p.All(c => char.IsLetterOrDigit(c) || "._:+-".Contains(c)));
}

/// <summary>One opencode serve process. It lives in a job that ends with the app, so none is ever left behind.</summary>
internal sealed class OpenCodeServer
{
    private readonly ChildProcess process;
    public Uri Url { get; }
    public string AgentPrompt { get; }
    public string Authorization { get; }
    public bool IsRunning => process.IsRunning;
    /// <summary>Completes once it and what it started are gone.</summary>
    public Task Stopped => process.Exited;
    internal int Pid => process.Id;

    private OpenCodeServer(ChildProcess process, Uri url, string password, string agentPrompt)
    {
        (this.process, Url, AgentPrompt) = (process, url, agentPrompt);
        Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password));
    }

    /// <summary>Starts a server in folder and waits until it says where it listens. A cancel, the time limit or an early exit stops what
    /// was started here and returns once it is gone.</summary>
    /// <param name="onExit">Called on a background thread, also when it never listened.</param>
    public static async Task<OpenCodeServer> LaunchAsync(CliCommand command, string agentPrompt, string folder, IReadOnlyDictionary<string, string> environment,
        TimeSpan portTimeout, Action onExit, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var password = OpenCodeCLI.RandomPassword();
        var listening = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        // An unfinished line is never read: its port may be cut short.
        var splitter = new LineSplitter(keepEmpty: false, 1 << 20);
        ChildProcess process;
        try
        {
            var work = Directory.CreateDirectory(Path.Combine(folder, "workdir")).FullName;
            var config = Directory.CreateDirectory(Path.Combine(folder, "config")).FullName;
            process = new(command, ["serve", "--hostname", "127.0.0.1", "--port", "0", "--pure"],
                OpenCodeCLI.LaunchEnvironment(environment, config, password, OpenCodeCLI.ConfigContent(agentPrompt)), work, chunk =>
                {
                    if (listening.Task.IsCompleted) return;
                    try { foreach (var line in splitter.Push(chunk.Span)) if (OpenCodeCLI.ListeningURL(line) is { } url) listening.TrySetResult(url); }
                    catch (InvalidDataException) { }
                });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new OpenCodeException(OpenCodeErrorKind.LaunchFailed); // Its message names the path.
        }
        _ = process.Exited.ContinueWith(_ =>
        {
            listening.TrySetException(new OpenCodeException(OpenCodeErrorKind.LaunchFailed));
            onExit();
        }, TaskScheduler.Default);
        try { return new(process, await listening.Task.WaitAsync(portTimeout, cancel).ConfigureAwait(false), password, agentPrompt); }
        catch (Exception e)
        {
            process.Kill();
            await process.Exited.ConfigureAwait(false);
            _ = listening.Task.Exception;
            if (e is OperationCanceledException or OpenCodeException) throw;
            throw new OpenCodeException(OpenCodeErrorKind.LaunchFailed);
        }
    }

    public void Stop() => process.Kill();
}
