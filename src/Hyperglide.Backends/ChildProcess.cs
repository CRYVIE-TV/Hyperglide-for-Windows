using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
namespace Hyperglide.Backends;

/// <summary>A program to start: npm's .cmd shims are resolved to the real executable or to Node and its script, because
/// cmd.exe would break arguments with quotes, newlines, % and &amp;.</summary>
public sealed record CliCommand(string FileName, ValueList<string> PrefixArguments)
{
    /// <summary>Null for a script nothing here can start directly.</summary>
    public static CliCommand? Resolve(string path)
    {
        if (!File.Exists(path)) return null;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".exe" or ".com") return new(path, []);
        if (extension is ".js" or ".cjs" or ".mjs") return Node(path, Path.GetDirectoryName(path)!);
        if (extension is not (".cmd" or ".bat") || ShimTarget(path) is not { } target) return null;
        return target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? new(target, []) : Node(target, Path.GetDirectoryName(path)!);
    }

    /// <summary>What an npm, pnpm or yarn .cmd shim runs: the last quoted path next to the shim that isn't Node itself.</summary>
    internal static string? ShimTarget(string shim)
    {
        try
        {
            if (new FileInfo(shim).Length > 64 * 1024) return null;
            var folder = Path.GetDirectoryName(Path.GetFullPath(shim))!;
            return Regex.Matches(File.ReadAllText(shim), "\"%(?:~dp0|dp0%)\\\\?([^\"%]+)\"", RegexOptions.IgnoreCase)
                .Select(m => Path.GetFullPath(Path.Combine(folder, m.Groups[1].Value)))
                .LastOrDefault(t => !Path.GetFileName(t).Equals("node.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(t));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static CliCommand? Node(string script, string shimFolder)
    {
        var node = new[] { Path.Combine(shimFolder, "node.exe") }
            .Concat(CliSearch.PathFolders().Select(p => Path.Combine(p, "node.exe")))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"))
            .FirstOrDefault(File.Exists);
        return node is null ? null : new(node, [script]);
    }
}

/// <summary>Where command line tools are installed on Windows.</summary>
internal static class CliSearch
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>PATH as this process has it, then as Windows has it now: a tool installed since the app started counts too.</summary>
    public static IEnumerable<string> PathFolders(string? path = null) =>
        (path ?? string.Join(';', new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
            .Select(t => Environment.GetEnvironmentVariable("PATH", t)))).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => Environment.ExpandEnvironmentVariables(p.Trim('"'))).Where(Path.IsPathFullyQualified)
        // Aliases of Store apps: "claude.exe" there may be the desktop app.
        .Where(p => !p.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folders package managers and installers put tools in, most common first. They count even when the app was started
    /// before the installation changed PATH.</summary>
    public static IEnumerable<string> KnownFolders(string home, string? appData = null, string? localAppData = null)
    {
        appData ??= Path.Combine(home, "AppData", "Roaming");
        localAppData ??= Path.Combine(home, "AppData", "Local");
        return [Path.Combine(home, ".local", "bin"), Path.Combine(appData, "npm"), Path.Combine(home, ".bun", "bin"),
            Path.Combine(localAppData, "Volta", "bin"), Path.Combine(localAppData, "pnpm"), Path.Combine(localAppData, "Yarn", "bin"),
            Path.Combine(home, "scoop", "shims"), Path.Combine(localAppData, "Microsoft", "WinGet", "Links"),
            Path.Combine(home, ".npm-global")];
    }

    /// <summary>name.exe before name.cmd in every folder.</summary>
    public static IEnumerable<string> InFolders(string name, IEnumerable<string> folders) =>
        folders.SelectMany(f => new[] { Path.Combine(f, name + ".exe"), Path.Combine(f, name + ".cmd") });
}

/// <summary>Environment variables as Windows compares them: names without case.</summary>
internal static class ProcessEnvironment
{
    public static Dictionary<string, string> Current()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables()) env[(string)e.Key] = (string?)e.Value ?? "";
        return env;
    }
}

/// <summary>A child process with redirected pipes, in a job of its own that is killed with everything it started when it is
/// ended here, disposed, or when the app dies in any way.</summary>
internal sealed class ChildProcess : IDisposable
{
    private readonly Process process;
    private readonly JobObject job;
    private readonly Channel<Func<byte[]>> input = Channel.CreateUnbounded<Func<byte[]>>(new() { SingleReader = true });
    private readonly StringBuilder errorTail = new();
    private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private const int ErrorTailLength = 4000;

    public int Id { get; }
    public DateTime StartTimeUtc { get; }
    /// <summary>Completes with the exit code once the process is gone and its output was read to the end.</summary>
    public Task<int> Exited => exited.Task;
    public bool IsRunning => !process.HasExited;
    /// <summary>The last part of what the program wrote to its error output. Never shown or logged unfiltered.</summary>
    public string ErrorTail { get { lock (errorTail) return errorTail.ToString(); } }

    /// <param name="onOutput">Called on a background thread, one chunk at a time, in order.</param>
    public ChildProcess(CliCommand command, IEnumerable<string> arguments, IReadOnlyDictionary<string, string> environment, string workingDirectory,
        Action<ReadOnlyMemory<byte>> onOutput, bool keepErrors = false)
    {
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(command.FileName)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
        };
        foreach (var a in command.PrefixArguments.Concat(arguments)) info.ArgumentList.Add(a);
        info.Environment.Clear();
        foreach (var (k, v) in environment) info.Environment[k] = v;
        job = new JobObject();
        process = new Process { StartInfo = ProgramStart.Lowered(info) };
        try
        {
            process.Start();
            job.Add(process);
        }
        catch
        {
            job.Dispose();
            process.Dispose();
            throw;
        }
        Id = process.Id;
        StartTimeUtc = StartTime(process) ?? DateTime.UtcNow;
        var output = Task.Run(() => ReadAsync(process.StandardOutput.BaseStream, onOutput));
        var errors = Task.Run(() => ReadAsync(process.StandardError.BaseStream, chunk =>
        {
            if (!keepErrors) return;
            lock (errorTail)
            {
                errorTail.Append(Encoding.UTF8.GetString(chunk.Span));
                if (errorTail.Length > ErrorTailLength) errorTail.Remove(0, errorTail.Length - ErrorTailLength);
            }
        }));
        _ = Task.Run(WriteAsync);
        _ = Task.Run(async () =>
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            int code = process.ExitCode;
            var reads = Task.WhenAll(output, errors);
            // Something it started may hold the pipes open: it has no business outliving the program.
            if (await Task.WhenAny(reads, Task.Delay(500)).ConfigureAwait(false) != reads) job.Kill();
            await Task.WhenAny(reads, Task.Delay(2000)).ConfigureAwait(false);
            input.Writer.TryComplete();
            job.Dispose();
            exited.TrySetResult(code);
        });
    }

    public static DateTime? StartTime(Process p)
    {
        try { return p.StartTime.ToUniversalTime(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return null; }
    }

    private static async Task ReadAsync(Stream stream, Action<ReadOnlyMemory<byte>> onChunk)
    {
        var buffer = new byte[64 * 1024];
        try { while (await stream.ReadAsync(buffer).ConfigureAwait(false) is var n and > 0) onChunk(buffer.AsMemory(0, n)); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    private async Task WriteAsync()
    {
        var stream = process.StandardInput.BaseStream;
        try
        {
            await foreach (var data in input.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await stream.WriteAsync(data()).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { input.Writer.TryComplete(); } // The exit is reported on its own.
        try { stream.Close(); } catch (IOException) { }
    }

    /// <summary>Queues bytes for the program's input without waiting. False once the input is closed.</summary>
    public bool Write(byte[] data) => input.Writer.TryWrite(() => data);
    /// <summary>The same with the encoding done on the writer's thread, in order: a screenshot takes milliseconds.</summary>
    public bool Write(Func<byte[]> data) => input.Writer.TryWrite(data);

    /// <summary>Closes the input once everything queued was written: how these programs are asked to end.</summary>
    public void CloseInput() => input.Writer.TryComplete();

    /// <summary>Ends the process and everything it started, at once.</summary>
    public void Kill()
    {
        CloseInput();
        job.Kill();
    }

    /// <summary>Asks it to end, and kills it when it is still there after the grace period.</summary>
    public void End(TimeSpan grace)
    {
        CloseInput();
        if (grace <= TimeSpan.Zero) { Kill(); return; }
        _ = Task.WhenAny(Exited, Task.Delay(grace)).ContinueWith(_ => { if (!Exited.IsCompleted) job.Kill(); }, TaskScheduler.Default);
    }

    public void Dispose() => Kill();
}

/// <summary>A Windows job that kills its processes when its last handle closes, which the system does when the app ends.</summary>
internal sealed partial class JobObject : IDisposable
{
    private readonly SafeFileHandle handle;
    private readonly Lock gate = new();
    private bool closed;

    public JobObject()
    {
        handle = CreateJobObjectW(0, 0);
        if (handle.IsInvalid) throw new Win32Exception();
        var limits = new ExtendedLimits { Basic = { LimitFlags = 0x2000 } }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (!SetInformationJobObject(handle, 9, ref limits, Marshal.SizeOf<ExtendedLimits>())) throw new Win32Exception();
    }

    public void Add(Process process)
    {
        if (AssignProcessToJobObject(handle, process.Handle) || process.HasExited) return;
        int error = Marshal.GetLastPInvokeError();
        process.Kill(true);
        throw new Win32Exception(error);
    }

    public void Kill() { lock (gate) if (!closed) TerminateJobObject(handle, 1); }
    public void Dispose() { lock (gate) { closed = true; handle.Dispose(); } }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial SafeFileHandle CreateJobObjectW(nint attributes, nint name);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits info, int length);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle job, nint process);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(SafeFileHandle job, uint exitCode);
}

/// <summary>Output of a finished, timed-out or cancelled command.</summary>
internal sealed record CommandOutput(int Status, string Stdout, string Stderr = "", bool TimedOut = false, bool Cancelled = false);

/// <summary>Runs short helper commands (claude --version…) with a time limit.</summary>
internal static class CommandRunner
{
    /// <summary>Null when it couldn't be started. A cancel stops it like the time limit, and never throws.</summary>
    public static async Task<CommandOutput?> RunAsync(CliCommand command, IEnumerable<string> arguments, IReadOnlyDictionary<string, string> environment,
        string workingDirectory, TimeSpan timeout, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return new(-1, "", Cancelled: true);
        var output = new MemoryStream();
        string Text() { lock (output) return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length); }
        ChildProcess process;
        try { process = new(command, arguments, environment, workingDirectory, chunk => { lock (output) output.Write(chunk.Span); }, keepErrors: true); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { return null; }
        process.CloseInput();
        try { return new(await process.Exited.WaitAsync(timeout, cancel).ConfigureAwait(false), Text(), process.ErrorTail); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            process.Kill();
            await Task.WhenAny(process.Exited, Task.Delay(2000, CancellationToken.None)).ConfigureAwait(false);
            return new(-1, Text(), process.ErrorTail, e is TimeoutException, e is not TimeoutException);
        }
    }
}

internal static class Clock
{
    /// <summary>A steady clock, unaffected by changes of the system time.</summary>
    public static TimeSpan Now => Stopwatch.GetElapsedTime(0);
}
