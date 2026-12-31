using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Backends;

/// <summary>Finds the user's Claude Code CLI, reports whether it is installed and signed in, and builds the launch
/// configuration. Finding it only looks at files, so it is cheap enough for the UI thread.</summary>
public static partial class ClaudeCLI
{
    public static readonly ClaudeLocator SharedLocator = new(new());

    /// <summary>The program to run: customPath when it names one, else an installed one; null when there is none.</summary>
    public static string? Locate(string customPath = "") => SharedLocator.Locate(customPath);

    /// <summary>Whether the CLI is installed and signed in. Never throws; problems end up in Detail.</summary>
    /// <param name="exactPath">For a choice the user is about to make: customPath is checked as given, --version must print a Claude Code
    /// version first, and only JSON on stdout saying "loggedIn": true counts as signed in.</param>
    public static Task<ClaudeStatus> StatusAsync(string customPath = "", bool exactPath = false, CancellationToken cancel = default) => SharedLocator.StatusAsync(customPath, exactPath, cancel);

    /// <summary>The launch configuration for the settings, or null when the CLI can't be found.</summary>
    /// <param name="systemPrompt">Core's SystemPrompt for settings.CustomInstructions.</param>
    public static ModelLaunchConfig? MakeLaunchConfig(AgentSettings settings, string systemPrompt) => SharedLocator.MakeLaunchConfig(settings, systemPrompt, WorkingDirectory);

    /// <summary>An empty folder, so the CLI never picks up a project's CLAUDE.md or settings.</summary>
    public static string WorkingDirectory()
    {
        try { return WorkFolders.Create("claude"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Path.GetTempPath(); }
    }

    // ---- Reading the CLI's answers

    internal static ClaudeStatus InterpretStatus(string path, CommandOutput? version, CommandOutput? auth, bool hasAPIKey, bool hasSavedLogin = false)
    {
        bool ran = version is { TimedOut: false, Status: 0 };
        var parsed = auth is { TimedOut: false } ? ParseAuthStatus(auth.Stdout, auth.Stderr) : null;
        var status = new ClaudeStatus(path, ran ? ParseVersion(version!.Stdout) : null, parsed?.LoggedIn ?? false, parsed?.AuthMethod);
        if (!status.LoggedIn && hasAPIKey) status = status with { LoggedIn = true, AuthMethod = "api_key" };
        // Only while the CLI gives no clear answer: after a sign-in has run out its file is still there, with nothing in it.
        if (!status.LoggedIn && parsed?.LoggedIn is null && hasSavedLogin) return status with { LoggedIn = true, AuthMethod = "claude.ai", Detail = L10n.Tr("claude.status.saved_login") };
        return status with
        {
            Detail = status.LoggedIn ? DescribeSignIn(status.AuthMethod, parsed?.ApiProvider)
                : parsed?.LoggedIn == false ? L10n.Tr("claude.status.not_signed_in_detail")
                : auth?.TimedOut == true ? L10n.Tr("claude.status.auth_timed_out")
                : !ran ? L10n.Format("claude.status.broken_install", path)
                : L10n.Tr("claude.status.unknown_auth"),
        };
    }

    /// <summary>For a choice the user makes: words on stderr or around the JSON and a failed, stopped or timed-out command count for
    /// nothing; a "not signed in" in them only picks the message. No name the CLI made up is shown.</summary>
    internal static ClaudeStatus InterpretConfirmedStatus(string path, CommandOutput? version, CommandOutput? auth)
    {
        if (ConfirmedVersion(version) is not { } number) return new(path, Detail: L10n.Format("claude.status.broken_install", path));
        var status = new ClaudeStatus(path, number);
        if (auth is { Cancelled: false, TimedOut: false, Status: 0 } && ConfirmedSession(auth.Stdout) is { LoggedIn: true } session)
            return status with { LoggedIn = true, AuthMethod = session.AuthMethod, Detail = DescribeSignIn(session.AuthMethod, session.ApiProvider, true) };
        return status with
        {
            Detail = L10n.Tr(auth is { TimedOut: true, Cancelled: false } ? "claude.status.auth_timed_out"
                : auth is { Cancelled: false } && ParseAuthStatus(auth.Stdout, auth.Stderr)?.LoggedIn == false ? "claude.status.not_signed_in_detail"
                : "claude.status.unknown_auth"),
        };
    }

    /// <summary>The version of a --version that ended normally, only when its whole output is one Claude Code version number.</summary>
    internal static string? ConfirmedVersion(CommandOutput? output)
    {
        if (output is not { Status: 0, TimedOut: false, Cancelled: false } || output.Stdout.Trim() is not { Length: <= 64 } text) return null;
        return ExactVersion().Match(text) is { Success: true } m ? m.Groups[1].Value : null;
    }
    [GeneratedRegex(@"^([0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}(?:-[A-Za-z0-9.\-]+)?)(?: \(Claude Code\))?\z")] private static partial Regex ExactVersion();

    internal sealed record AuthInfo(bool? LoggedIn = null, string? AuthMethod = null, string? ApiProvider = null);

    /// <summary>auth status stdout that is one JSON object, nothing around it. loggedIn counts only as a JSON boolean.</summary>
    internal static AuthInfo? ConfirmedSession(string stdout) =>
        Json.ParseObject(stdout.Trim()) is { } o ? new(o.Get("loggedIn").Bool(), ((JsonElement?)o).NonEmpty("authMethod"), o.Get("apiProvider").Text()) : null;

    /// <summary>"2.1.337 (Claude Code)" → "2.1.337". Falls back to the first line.</summary>
    internal static string? ParseVersion(string output)
    {
        if (output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is not { } line) return null;
        return line.Split(' ').FirstOrDefault(t => t.Length > 0 && char.IsDigit(t[0])) ?? HTTPModelErrors.Cut(line, 40);
    }

    /// <summary>JSON (possibly surrounded by noise), else plain text.</summary>
    internal static AuthInfo? ParseAuthStatus(string stdout, string stderr)
    {
        int start = stdout.IndexOf('{'), end = stdout.LastIndexOf('}');
        if (start >= 0 && end > start && Json.ParseObject(stdout[start..(end + 1)]) is { } o)
        {
            var flag = o.Get("loggedIn");
            return new(flag.Bool() ?? (flag.Text() is { } s ? s.ToLowerInvariant() is "true" or "yes" or "1" : null), ((JsonElement?)o).NonEmpty("authMethod"), o.Get("apiProvider").Text());
        }
        var text = (stdout + "\n" + stderr).ToLowerInvariant();
        if (text.Contains("not logged in") || text.Contains("not signed in") || text.Contains("logged out")) return new(false);
        return text.Contains("logged in") || text.Contains("signed in") ? new(true) : null;
    }

    /// <param name="knownOnly">Only provider and method names known here are shown.</param>
    internal static string DescribeSignIn(string? method, string? provider, bool knownOnly = false)
    {
        if (!string.IsNullOrEmpty(provider) && !provider.Equals("firstparty", StringComparison.OrdinalIgnoreCase))
        {
            var known = provider.ToLowerInvariant() switch { "bedrock" => "Amazon Bedrock", "vertex" => "Google Vertex AI", "foundry" => "Microsoft Foundry", _ => null };
            if (known is not null || !knownOnly) return L10n.Format("claude.signin.provider", known ?? provider);
        }
        var m = (method ?? "").ToLowerInvariant();
        if (m.Contains("claude.ai") || m.Contains("claudeai") || m.Contains("oauth") || m.Contains("subscription")) return L10n.Tr("claude.signin.claude_ai");
        if (m.Contains("api")) return L10n.Tr("claude.signin.api_key");
        if (m.Contains("console")) return L10n.Tr("claude.signin.console");
        return m.Length == 0 || m == "none" || knownOnly ? L10n.Tr("claude.signin.generic") : L10n.Format("claude.signin.generic_method", method);
    }
}

/// <summary>What the locator reads from the PC; tests replace it.</summary>
internal sealed record ClaudeLocatorEnvironment
{
    public string Home { get; init; } = CliSearch.Home;
    /// <summary>Null: this process's PATH, then Windows' current one.</summary>
    public string? Path { get; init; }
    public Func<Dictionary<string, string>> Variables { get; init; } = ProcessEnvironment.Current;
    public Func<CliCommand, string[], IReadOnlyDictionary<string, string>, string, TimeSpan, CancellationToken, Task<CommandOutput?>> Run { get; init; } = CommandRunner.RunAsync;
}

public sealed class ClaudeLocator
{
    private readonly ClaudeLocatorEnvironment environment;
    private volatile string? cached;
    internal ClaudeLocator(ClaudeLocatorEnvironment environment) => this.environment = environment;

    public string? Locate(string customPath = "")
    {
        if (CustomPath(customPath) is { } custom) return custom;
        if (cached is { } known && File.Exists(known)) return known;
        return cached = CandidatePaths().FirstOrDefault(IsRunnable);
    }

    internal IEnumerable<string> CandidatePaths() => CliSearch.InFolders("claude", CliSearch.PathFolders(environment.Path)
        .Concat(CliSearch.KnownFolders(environment.Home)).Append(Path.Combine(environment.Home, ".claude", "local"))).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>A program, or a shim whose program is there.</summary>
    private static bool IsRunnable(string path) => CliCommand.Resolve(path) is not null;

    private string? CustomPath(string text)
    {
        var path = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        if (path.Length == 0) return null;
        if (path is "~" || path.StartsWith(@"~\", StringComparison.Ordinal) || path.StartsWith("~/", StringComparison.Ordinal)) path = environment.Home + path[1..];
        return Path.IsPathFullyQualified(path) && IsRunnable(path) ? path : null;
    }

    public async Task<ClaudeStatus> StatusAsync(string customPath = "", bool exactPath = false, CancellationToken cancel = default)
    {
        var path = exactPath && customPath.Trim().Length > 0 ? CustomPath(customPath) : Locate(customPath);
        if (path is null || CliCommand.Resolve(path) is not { } command) return new(Detail: L10n.Tr("claude.status.not_installed_detail"));
        var env = ClaudeEnvironment.Sanitized(environment.Variables());
        var folder = ClaudeCLI.WorkingDirectory();
        Task<CommandOutput?> Run(params string[] arguments) => Task.Run(() => environment.Run(command, arguments, env, folder, TimeSpan.FromSeconds(5), cancel), CancellationToken.None);
        // What a stopped command said proves nothing.
        ClaudeStatus Stopped() => new(path, Detail: L10n.Tr("claude.status.unknown_auth"));
        if (exactPath)
        {
            var number = await Run("--version").ConfigureAwait(false);
            if (cancel.IsCancellationRequested) return Stopped();
            if (ClaudeCLI.ConfirmedVersion(number) is null) return ClaudeCLI.InterpretConfirmedStatus(path, number, null);
            var session = await Run("auth", "status").ConfigureAwait(false);
            return cancel.IsCancellationRequested ? Stopped() : ClaudeCLI.InterpretConfirmedStatus(path, number, session);
        }
        var (version, auth) = (Run("--version"), Run("auth", "status"));
        await Task.WhenAll(version, auth).ConfigureAwait(false);
        return cancel.IsCancellationRequested ? Stopped()
            : ClaudeCLI.InterpretStatus(path, version.Result, auth.Result, !string.IsNullOrWhiteSpace(env.GetValueOrDefault("ANTHROPIC_API_KEY")), HasSavedLogin());
    }

    /// <summary>Whether Claude Code has a stored sign-in: a credentials file (never opened) or an account in .claude.json. It may have
    /// run out, so a clear "not signed in" from the CLI goes before it.</summary>
    internal bool HasSavedLogin()
    {
        var folder = environment.Variables().GetValueOrDefault("CLAUDE_CONFIG_DIR") is { Length: > 0 } d ? d : Path.Combine(environment.Home, ".claude");
        return File.Exists(Path.Combine(folder, ".credentials.json"))
            || ClaudeAccountReader.ReadObject(Path.Combine(environment.Home, ".claude.json")).Obj("oauthAccount") is { } account && account.EnumerateObject().Any();
    }

    internal ModelLaunchConfig? MakeLaunchConfig(AgentSettings settings, string systemPrompt, Func<string> workingDirectory) =>
        Locate(settings.ClaudePath) is not { } path ? null
        : new(path, settings.Model.Trim() is { Length: > 0 } m ? m : "haiku", settings.Effort.Trim() is { Length: > 0 } e ? e : "low", systemPrompt, workingDirectory());
}

/// <summary>Whom Claude Code is signed in as, as far as can be told without its credentials. In memory only.</summary>
internal sealed record ClaudeAccountMark(string Value)
{
    /// <summary>Credentials in the environment the app was started with: the same for as long as it runs.</summary>
    public static readonly ClaudeAccountMark Environment = new("environment");
    /// <summary>No account noted, a cloud provider, a key helper, a profile, or no way to look: it could be anyone.</summary>
    public static readonly ClaudeAccountMark Unknown = new("unknown");
}

/// <summary>Works out ClaudeAccountMark by the order Claude Code picks its credentials in, from the names of environment variables
/// and settings, and the account noted in .claude.json, of which only an HMAC of the ids is kept, under a key made anew at
/// every launch. Files are read again only once they changed. The tokens are never looked at.</summary>
internal sealed class ClaudeAccountReader
{
    /// <summary>Claude Code keeps more in these files than is needed here, and reading them must stay quick.</summary>
    internal const int SizeLimit = 8 * 1024 * 1024;
    private static readonly string[] FixedCredentials = ["ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN"];
    /// <summary>A cloud provider's or profile's own sign-in, which can change by itself.</summary>
    private static readonly string[] ChangingCredentials = ["CLAUDE_CODE_USE_", "ANTHROPIC_PROFILE", "ANTHROPIC_FEDERATION", "ANTHROPIC_IDENTITY"];

    private readonly string accountFile;
    private readonly string[] settingsFiles;
    private readonly ClaudeAccountMark? environmentMark;
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private (FileMark[] Files, ClaudeAccountMark Account)? last;
    /// <summary>A file was there but couldn't be read: what follows from that counts only for a moment.</summary>
    private bool unreadable;
    private long unreadableUntil;

    public ClaudeAccountReader(IReadOnlyDictionary<string, string>? environment = null, string? managedSettings = null)
    {
        var env = ClaudeEnvironment.Sanitized(environment ?? ProcessEnvironment.Current()).Where(e => e.Value.Length > 0).ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);
        var home = env.GetValueOrDefault("USERPROFILE") ?? CliSearch.Home;
        var configured = env.GetValueOrDefault("CLAUDE_CONFIG_DIR");
        accountFile = Path.Combine(configured ?? home, ".claude.json");
        settingsFiles = [Path.Combine(configured ?? Path.Combine(home, ".claude"), "settings.json"),
            .. managedSettings is not null ? new[] { managedSettings } : [
                Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "ClaudeCode", "managed-settings.json"),
                Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData), "ClaudeCode", "managed-settings.json")]];
        environmentMark = env.Keys.Any(IsChanging) ? ClaudeAccountMark.Unknown : FixedCredentials.Any(env.ContainsKey) ? ClaudeAccountMark.Environment : null;
    }

    public ClaudeAccountMark Read()
    {
        if (environmentMark == ClaudeAccountMark.Unknown) return environmentMark;
        var files = settingsFiles.Append(accountFile).Select(f => new FileMark(f)).ToArray();
        if (last is { } known && known.Files.Zip(files).All(p => p.First.IsSameAs(p.Second)) && (!unreadable || Environment.TickCount64 < unreadableUntil)) return known.Account;
        unreadable = false;
        var account = settingsFiles.Any(MayNameCredentials) ? ClaudeAccountMark.Unknown : environmentMark ?? NotedAccount();
        last = (files, account);
        unreadableUntil = Environment.TickCount64 + 1000;
        return account;
    }

    private static bool IsChanging(string name) => ChangingCredentials.Any(c => name.StartsWith(c, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a settings file sets credentials of its own, or can't be understood.</summary>
    private bool MayNameCredentials(string file)
    {
        if (new FileMark(file).IsAbsent) return false;
        if (ReadAgain(file) is not { } settings) return true;
        return settings.Get("apiKeyHelper") is not null || settings.Get("env").Keys().Any(k => IsChanging(k) || FixedCredentials.Contains(k, StringComparer.OrdinalIgnoreCase));
    }

    private ClaudeAccountMark NotedAccount()
    {
        var account = ReadAgain(accountFile).Get("oauthAccount");
        return account.NonEmpty("accountUuid") is { } user
            ? new(Convert.ToHexString(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new[] { user, account.Str("organizationUuid") ?? "" })))) : ClaudeAccountMark.Unknown;
    }

    /// <summary>Another Claude Code, a backup or an antivirus may hold the file, or have written half of it.</summary>
    private JsonElement? ReadAgain(string file)
    {
        for (int i = 0; ; i++)
        {
            if (ReadObject(file) is { } read) return read;
            if (new FileMark(file).IsAbsent) return null;
            if (i == 4) { unreadable = true; return null; }
            Thread.Sleep(20);
        }
    }

    /// <summary>The JSON object in a file of at most SizeLimit, else null.</summary>
    internal static JsonElement? ReadObject(string file)
    {
        try
        {
            // The CLI may be replacing it right now.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > SizeLimit) return null;
            var data = new MemoryStream();
            stream.CopyTo(data);
            var bytes = data.GetBuffer().AsMemory(0, (int)data.Length);
            return Json.Parse(bytes.Span.StartsWith("\uFEFF"u8) ? bytes[3..] : bytes).AsObject();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }
}

/// <summary>Launch sequence for Claude Code: warm up at once when the CLI is there, then a status check that blocks nothing.
/// Used on the UI thread.</summary>
public sealed class ClaudeStartupCoordinator(Action prewarm, Action<ClaudeStatus>? onStatus = null, ClaudeLocator? locator = null)
{
    private readonly ClaudeLocator locator = locator ?? ClaudeCLI.SharedLocator;
    private CancellationTokenSource? checking;
    public string? DetectedPath { get; private set; }

    /// <summary>Also warms up another backend; Claude Code only when it is installed.</summary>
    public async Task LaunchAsync(bool usesClaudeCode, string customPath)
    {
        checking?.Cancel();
        if (!usesClaudeCode) { prewarm(); return; }
        DetectedPath = locator.Locate(customPath);
        if (DetectedPath is not null) prewarm();
        var mine = checking = new();
        var status = await locator.StatusAsync(customPath, cancel: mine.Token);
        if (!mine.IsCancellationRequested) onStatus?.Invoke(status);
    }
}
