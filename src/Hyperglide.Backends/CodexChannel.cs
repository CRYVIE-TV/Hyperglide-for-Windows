using System.ComponentModel;
namespace Hyperglide.Backends;

/// <summary>A line-based connection to one app-server. CodexTransport opens one per request and closes it when the request
/// ends, whatever the outcome.</summary>
internal interface ICodexChannel
{
    /// <summary>Codex's working directory.</summary>
    string WorkDirectory { get; }
    /// <summary>Queues one complete line (ending in a newline). Throws ProcessExited once the channel is closed or the process gone.</summary>
    void Send(byte[] line);
    /// <summary>The next line; null once the server closed its output. Throws TimedOut after timeout without a line, and
    /// OperationCanceledException when cancelled or the channel is closed.</summary>
    Task<string?> NextLineAsync(TimeSpan timeout, CancellationToken cancel);
    /// <summary>Ends the server (input closed, killed after the given time, 2 s by default) and removes its working directory.
    /// Idempotent; safe from any thread, also while NextLineAsync is waiting.</summary>
    void Close(TimeSpan? killAfter = null);
}

/// <summary>Opens channels: the real process, or a scripted fake in tests.</summary>
internal interface ICodexLauncher
{
    ICodexChannel Launch();
}

/// <summary>Lines received from the server, waiting to be read. Thread-safe; at most one reader.</summary>
internal sealed class CodexLineQueue
{
    private readonly Lock gate = new();
    private readonly Queue<string> buffer = new();
    private bool ended;
    private Exception? endError;
    private TaskCompletionSource<string?>? waiter;

    public void Push(string line)
    {
        lock (gate)
        {
            if (ended) return;
            if (waiter is null) { buffer.Enqueue(line); return; }
            waiter.SetResult(line);
            waiter = null;
        }
    }

    /// <summary>No more lines. Buffered ones are still read first, except after an error, which drops them.</summary>
    public void Finish(Exception? error = null)
    {
        lock (gate)
        {
            if (ended) return;
            (ended, endError) = (true, error);
            if (error is not null) buffer.Clear();
            if (error is null) waiter?.SetResult(null); else waiter?.SetException(error);
            waiter = null;
        }
    }

    public async Task<string?> NextAsync(TimeSpan timeout, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        TaskCompletionSource<string?> mine;
        lock (gate)
        {
            if (buffer.TryDequeue(out var line)) return line;
            if (ended) return endError is null ? null : throw endError;
            if (timeout <= TimeSpan.Zero) throw CodexException.TimedOut(TimeSpan.Zero);
            waiter = mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try { return await mine.Task.WaitAsync(timeout, cancel).ConfigureAwait(false); }
        catch (Exception e) when (e is TimeoutException || cancel.IsCancellationRequested)
        {
            lock (gate)
            {
                if (waiter == mine) waiter = null;
                else if (e is TimeoutException && mine.Task.IsCompletedSuccessfully) return mine.Task.Result; // It came at the last moment.
            }
            cancel.ThrowIfCancellationRequested();
            throw CodexException.TimedOut(timeout);
        }
    }
}

/// <summary>Launches the real app-server in a fresh, empty working directory. Its error output is discarded: nothing the server
/// prints is kept or logged.</summary>
internal sealed class CodexProcessLauncher(Func<CliCommand?> locate) : ICodexLauncher
{
    public ICodexChannel Launch() => new CodexProcessChannel(locate() ?? throw new CodexException(CodexFailureKind.NotInstalled));
}

internal sealed class CodexProcessChannel : ICodexChannel
{
    private readonly ChildProcess process;
    private readonly CodexLineQueue queue = new();
    private int closed;
    public string WorkDirectory { get; }
    internal ChildProcess Process => process;

    public CodexProcessChannel(CliCommand command)
    {
        WorkDirectory = WorkFolders.CreateTemporary("codex");
        var splitter = new LineSplitter(keepEmpty: false, 64 * 1024 * 1024);
        bool failed = false;
        try
        {
            process = new ChildProcess(command, CodexAppServer.LaunchArguments(), CodexAppServer.LaunchEnvironment(ProcessEnvironment.Current()), WorkDirectory, chunk =>
            {
                if (failed) return;
                try { foreach (var line in splitter.Push(chunk.Span)) queue.Push(line); }
                catch (InvalidDataException)
                {
                    failed = true;
                    queue.Finish(CodexException.Protocol("line too long"));
                }
            });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            WorkFolders.Delete(WorkDirectory);
            throw new CodexException(CodexFailureKind.LaunchFailed, e.GetType().Name);
        }
        _ = process.Exited.ContinueWith(_ =>
        {
            queue.Finish();
            WorkFolders.Delete(WorkDirectory);
        }, TaskScheduler.Default);
    }

    public void Send(byte[] line)
    {
        if (Volatile.Read(ref closed) != 0 || !process.Write(line)) throw new CodexException(CodexFailureKind.ProcessExited);
    }

    public Task<string?> NextLineAsync(TimeSpan timeout, CancellationToken cancel) => queue.NextAsync(timeout, cancel);

    public void Close(TimeSpan? killAfter = null)
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        queue.Finish(new OperationCanceledException());
        process.End(killAfter ?? TimeSpan.FromSeconds(2));
    }
}

/// <summary>Empty working directories for the CLIs, away from any project files.</summary>
internal static class WorkFolders
{
    private static string Root => Path.Combine(ProductName.DataFolder, "Work");
    private static int swept;

    /// <summary>A lasting empty folder.</summary>
    public static string Create(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    /// <summary>A new folder for one process, deleted when that ends.</summary>
    public static string CreateTemporary(string name)
    {
        if (Interlocked.Exchange(ref swept, 1) == 0) Sweep();
        return Create($"{name}-{Guid.NewGuid():N}");
    }

    public static void Delete(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Swept next time.
    }

    /// <summary>What an app that was killed left behind. A folder a running process works in can't be deleted.</summary>
    private static void Sweep()
    {
        try
        {
            foreach (var folder in Directory.Exists(Root) ? Directory.GetDirectories(Root, "*-*") : [])
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > TimeSpan.FromHours(1)) Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
