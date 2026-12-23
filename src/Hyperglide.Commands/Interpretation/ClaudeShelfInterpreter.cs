using System.Collections;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Hyperglide.Backends;
namespace Hyperglide.Commands;

/// <summary>The CLI and the exact model value the user chose; never guessed or mapped.</summary>
public sealed record ClaudeShelfLaunch(string ExecutablePath, string Model, string Effort = "low");

/// <summary>Asks Claude Code. Every interpretation has a process of its own with only the fixed prompt and an empty working folder, closed
/// after one answer and never shared with the agent. One spare is started in the background, because starting the CLI takes longer
/// than answering; it is dropped as soon as the model, the CLI or the account changes. UI thread.</summary>
public sealed class ClaudeShelfInterpreter(Func<ClaudeShelfLaunch?> launch, bool keepsSpare = true) : IShelfInterpreter, IDisposable
{
    private static readonly TimeSpan SpareDelay = TimeSpan.FromSeconds(1.5);
    private readonly HashSet<ShelfProcess> running = [];
    private ShelfProcess? spare;
    private CancellationTokenSource? spareTimer;
    private bool disposed;

    /// <summary>Who is signed in to Claude Code, null when that can't be told.</summary>
    internal Func<string?> Account { get; init; } = new ClaudeSignIn().Read;
    internal TimeSpan ExitGrace { get; init; } = TimeSpan.FromSeconds(1.5);
    internal int ReplyLimit { get; init; } = HTTPModelTransport.DefaultReplyLimit;
    /// <summary>Starts the CLI. Tests start a stand-in.</summary>
    internal Func<ClaudeShelfLaunch, string, ProcessStartInfo?> StartInfo { get; init; } = MakeStartInfo;
    internal bool HasSpare => spare is { IsUsable: true };

    public async Task<string> InterpretAsync(ShelfInterpretationRequest request, Func<Task> beforeSending, CancellationToken cancel)
    {
        static ShelfInterpretationException No(ShelfInterpretationFailure f) => new(f);
        spareTimer?.Cancel();
        if (disposed || launch() is not { } config || Account() is not { } account) { DropSpare(); throw No(ShelfInterpretationFailure.Unavailable); }
        await beforeSending();
        cancel.ThrowIfCancellationRequested();
        ShelfProcess process;
        if (spare is { IsUsable: true } ready && ready.Config == config && ready.Account == account) { process = ready; spare = null; }
        else { DropSpare(); process = Start(config, account) ?? throw No(ShelfInterpretationFailure.Unavailable); }
        running.Add(process);
        try
        {
            if (disposed) throw No(ShelfInterpretationFailure.Unavailable);
            if (launch() != config || Account() != account) throw No(ShelfInterpretationFailure.ConnectionChanged);
            return await process.AskAsync(request.Message, cancel);
        }
        finally
        {
            running.Remove(process);
            process.Dispose();
            if (!disposed && keepsSpare) StartSpareLater();
        }
    }

    /// <summary>True for as long as the same account is signed in. Null when it can't be told who is.</summary>
    public Func<bool>? CaptureAccountCheck() => Account() is { } account ? () => Account() == account : null;

    /// <summary>Starts the spare process when none waits.</summary>
    public void Prewarm()
    {
        spareTimer?.Cancel();
        if (disposed || !keepsSpare || running.Count > 0 || HasSpare || launch() is not { } config || Account() is not { } account) return;
        DropSpare();
        spare = Start(config, account);
    }

    /// <summary>Call after the model, the CLI path or the interpretation setting changed.</summary>
    public void SyncConfiguration()
    {
        if (spare is null || spare.Config == launch() && spare.Account == Account()) return;
        spareTimer?.Cancel();
        DropSpare();
    }

    private async void StartSpareLater()
    {
        var timer = spareTimer = new();
        try { await Task.Delay(SpareDelay, timer.Token); } catch (OperationCanceledException) { return; }
        Prewarm();
    }

    private void DropSpare()
    {
        spare?.Dispose();
        spare = null;
    }

    private ShelfProcess? Start(ClaudeShelfLaunch config, string account)
    {
        string? folder = null;
        try
        {
            folder = Directory.CreateTempSubdirectory("hyperglide-shelf-").FullName;
            if (StartInfo(config, folder) is { } info) return new(config, account, info, folder, ExitGrace, ReplyLimit);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        if (folder is not null) ShelfProcess.Delete(folder);
        return null;
    }

    private static ProcessStartInfo? MakeStartInfo(ClaudeShelfLaunch config, string folder)
    {
        if (CliCommand.Resolve(config.ExecutablePath) is not { } command) return null;
        var info = new ProcessStartInfo(command.FileName);
        foreach (var a in command.PrefixArguments.Concat(new ModelLaunchConfig(config.ExecutablePath, config.Model, config.Effort, ShelfInterpretationRequest.SystemPrompt, folder).Arguments())) info.ArgumentList.Add(a);
        foreach (var name in info.Environment.Keys.Where(n => !ClaudeSignIn.Keeps(n.ToUpperInvariant())).ToList()) info.Environment.Remove(name);
        return info;
    }

    public void Dispose()
    {
        disposed = true;
        spareTimer?.Cancel();
        DropSpare();
        foreach (var process in running.ToList()) process.Dispose();
    }
}

/// <summary>One CLI process for one question.</summary>
internal sealed class ShelfProcess : IDisposable
{
    private readonly Process process;
    private readonly string folder;
    private readonly TimeSpan grace;
    private readonly int limit;
    private readonly ClaudeReply reply = new();
    private readonly Lock gate = new();
    private readonly TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task output;
    private bool asked, tainted;
    private int disposed;

    public ClaudeShelfLaunch Config { get; }
    public string Account { get; }
    public bool IsUsable { get { lock (gate) return !asked && !tainted && !output.IsCompleted; } }

    public ShelfProcess(ClaudeShelfLaunch config, string account, ProcessStartInfo info, string folder, TimeSpan grace, int limit)
    {
        (Config, Account, this.folder, this.grace, this.limit) = (config, account, folder, grace, limit);
        info.WorkingDirectory = folder;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardInputEncoding = new UTF8Encoding(false);
        info.StandardOutputEncoding = new UTF8Encoding(false, true);
        process = ProgramStart.Start(info) ?? throw new IOException();
        process.ErrorDataReceived += (_, _) => { }; // Read so that the pipe never fills; never kept.
        process.BeginErrorReadLine();
        output = Task.Run(ReadAsync);
    }

    private async Task ReadAsync()
    {
        var buffer = new char[16384];
        var line = new StringBuilder();
        long total = 0;
        bool sound = true;
        try
        {
            while (await process.StandardOutput.ReadAsync(buffer) is var n and > 0)
            {
                if ((total += n) > limit) { sound = false; break; }
                foreach (char c in buffer.AsSpan(0, n))
                    if (c != '\n') line.Append(c);
                    else { Take(line.ToString().TrimEnd('\r')); line.Clear(); }
            }
            if (sound && line.Length > 0) Take(line.ToString());
        }
        catch (Exception e) when (e is IOException or DecoderFallbackException or InvalidOperationException) { sound = false; }
        if (sound) return;
        lock (gate) { tainted = true; reply.Fail(ShelfInterpretationFailure.Failed); }
        Kill();
    }

    private void Take(string line)
    {
        lock (gate)
        {
            if (asked) { if (reply.Take(line)) done.TrySetResult(); return; }
            if (tainted || reply.Idle(line)) return;
            tainted = true;
        }
        Kill();
    }

    public async Task<string> AskAsync(string message, CancellationToken cancel)
    {
        lock (gate)
        {
            if (asked || tainted) throw new ShelfInterpretationException(ShelfInterpretationFailure.Failed);
            asked = true;
        }
        using var stop = cancel.Register(Kill);
        try
        {
            await process.StandardInput.WriteAsync(ClaudeStreamEncoder.UserMessage(message));
            await process.StandardInput.FlushAsync(cancel);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException) { lock (gate) reply.Fail(ShelfInterpretationFailure.Failed); }
        await Task.WhenAny(done.Task, output);
        CloseInput();
        // The answer counts only once the process is gone and its output was read to the end.
        var exit = Task.WhenAll(output, process.WaitForExitAsync(CancellationToken.None));
        bool ended = await Task.WhenAny(exit, Task.Delay(grace, CancellationToken.None)) == exit;
        cancel.ThrowIfCancellationRequested();
        if (!ended) throw new ShelfInterpretationException(ShelfInterpretationFailure.Failed);
        lock (gate) return reply.Finish(process.ExitCode);
    }

    private void CloseInput() { try { process.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException) { } }
    private void Kill()
    {
        try { process.Kill(true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Kill();
        _ = Task.Run(async () =>
        {
            await Task.WhenAny(Task.WhenAll(output, process.WaitForExitAsync()), Task.Delay(3000));
            process.Dispose();
            Delete(folder);
        });
    }

    public static void Delete(string folder) { try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
}

/// <summary>Whom Claude Code is signed in as, without looking at a token. Backends has the same knowledge, but only for itself. Null: it
/// could be anyone, so the Shelf's list is never sent.</summary>
internal sealed class ClaudeSignIn
{
    private static readonly string[] Fixed = ["ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN"];
    private static readonly string[] Changing = ["CLAUDE_CODE_USE_", "ANTHROPIC_PROFILE", "ANTHROPIC_FEDERATION", "ANTHROPIC_IDENTITY"];
    private const int SizeLimit = 8 << 20;
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private readonly string accountFile;
    private readonly string[] settingsFiles;
    private readonly string[] names;

    public ClaudeSignIn(IDictionary? environment = null, IEnumerable<string>? managedFolders = null)
    {
        environment ??= Environment.GetEnvironmentVariables();
        string? Get(string name) => environment[name] as string is { Length: > 0 } value ? value : null;
        names = [.. environment.Keys.Cast<string>().Where(n => Get(n) is not null).Select(n => n.ToUpperInvariant())];
        var home = Get("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var configured = Get("CLAUDE_CONFIG_DIR");
        accountFile = Path.Combine(configured ?? home, ".claude.json");
        managedFolders ??= new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.CommonApplicationData }.Select(Environment.GetFolderPath);
        settingsFiles = [Path.Combine(configured ?? Path.Combine(home, ".claude"), "settings.json"), .. managedFolders.Select(f => Path.Combine(f, "ClaudeCode", "managed-settings.json"))];
    }

    /// <summary>What a CLI started from here may see: not that it might run inside another Claude Code session.</summary>
    public static bool Keeps(string name) => name.StartsWith("CLAUDE_CODE_", StringComparison.Ordinal)
        ? new[] { "CLAUDE_CODE_USE_", "CLAUDE_CODE_SKIP_", "CLAUDE_CODE_CLIENT_" }.Any(p => name.StartsWith(p, StringComparison.Ordinal))
            || name is "CLAUDE_CODE_OAUTH_TOKEN" or "CLAUDE_CODE_API_KEY_HELPER_TTL_MS" or "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"
        : !(name is "CLAUDECODE" or "CLAUDE_PID" or "CLAUDE_EFFORT" || name.StartsWith("CLAUDE_AGENT_SDK", StringComparison.Ordinal));

    private static bool IsChanging(string name) => Changing.Any(c => name.StartsWith(c, StringComparison.OrdinalIgnoreCase));

    public string? Read()
    {
        if (names.Any(IsChanging) || settingsFiles.Any(NamesCredentials)) return null;
        if (names.Any(Fixed.Contains)) return "environment";
        var account = ReadObject(accountFile).Get("oauthAccount");
        return account.NonEmpty("accountUuid") is { } user ? Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(user + "\n" + account.NonEmpty("organizationUuid")))) : null;
    }

    private static bool NamesCredentials(string file)
    {
        if (!File.Exists(file)) return false;
        if (ReadObject(file) is not { } settings) return true;
        return settings.Get("apiKeyHelper") is not null || settings.Get("env").Keys().Any(k => IsChanging(k) || Fixed.Contains(k, StringComparer.OrdinalIgnoreCase));
    }

    private static System.Text.Json.JsonElement? ReadObject(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // The CLI may be replacing it.
            if (stream.Length > SizeLimit) return null;
            using var reader = new StreamReader(stream);
            return JsonRead.ParseObject(reader.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
