using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Channels;
namespace Hyperglide.Avatar;

/// <summary>The program that draws the sphere, seen from Hyperglide: started while it is wanted, started again when it fails, given up when
/// it keeps failing. Nothing here waits for it, so a sphere that hangs or crashes is never noticed anywhere else. Any thread.</summary>
public sealed class SphereProcess(Func<ProcessStartInfo> program, IReadOnlyList<TimeSpan>? pauses = null, TimeSpan? readyWithin = null) : IDisposable
{
    /// <summary>Before each new start after a failure. After the last one it is left alone until it is switched on again.</summary>
    private readonly IReadOnlyList<TimeSpan> pauses = pauses ?? [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1)];
    /// <summary>After this long the failures before don't count any more.</summary>
    private static readonly TimeSpan Steady = TimeSpan.FromMinutes(5), TimeToEnd = TimeSpan.FromSeconds(2);
    /// <summary>One that says nothing by then hangs. Long, for right after signing in to Windows everything is slow.</summary>
    private readonly TimeSpan readyWithin = readyWithin ?? TimeSpan.FromSeconds(20);
    private const int MostWaiting = 200;
    private readonly Lock gate = new();
    private Run? run;
    private Timer? again;
    private int failures;
    private bool wanted, disposed, givenUp, failing;
    private AvatarMessage? look, mood;

    private sealed record Run(Process Process, Channel<string> Lines, long Began) { public bool IsReady; }

    /// <summary>What he tells: that he is there, or was put somewhere else. Any thread.</summary>
    public event Action<AvatarMessage>? Received;
    public event Action<string>? Failed;
    /// <summary>He can't be shown: he ended, hangs or won't start, and hasn't come back yet. Something else must stand in for him.</summary>
    public bool IsFailing { get { lock (gate) return failing; } }
    /// <summary>IsFailing changed. Any thread.</summary>
    public event Action? FailingChanged;
    public bool IsRunning { get { lock (gate) return run is not null; } }
    public int? ProcessId { get { lock (gate) return run?.Process.Id; } }

    public static ProcessStartInfo Installed() => ProgramStart.Lowered(new(Path.Combine(AppContext.BaseDirectory, "Hyperglide.Avatar.exe"))
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        WorkingDirectory = AppContext.BaseDirectory, ArgumentList = { "--sphere" },
    });

    /// <summary>The user switched him on: failures before don't count.</summary>
    public void TryAnew()
    {
        lock (gate)
        {
            (failures, givenUp) = (0, false);
            if (!wanted || disposed || run is not null) { SetFailing(false); return; }
            again?.Dispose(); // Wanted all along: nobody else would start him. Until he says that he is there, something stands in for him.
            again = null;
            Start();
        }
    }
    /// <summary>Under the lock; told outside it.</summary>
    private void SetFailing(bool on)
    {
        if (failing == on) return;
        failing = on;
        _ = Task.Run(() => FailingChanged?.Invoke());
    }

    /// <summary>Also said when a game begins or ends, so one that was given up stays so.</summary>
    public void Want(bool on)
    {
        lock (gate)
        {
            if (disposed || on == wanted) return;
            wanted = on;
            again?.Dispose();
            again = null;
            if (!on) End(); else if (!givenUp) Start();
        }
    }

    /// <summary>How he looks and what he does are told again after a new start; anything else is lost with the old one.</summary>
    public void Send(AvatarMessage message)
    {
        lock (gate)
        {
            if (message.Kind == "look") look = message;
            else if (message.Kind == "mood") mood = message;
            run?.Lines.Writer.TryWrite(message.ToLine());
        }
    }

    private void Start()
    {
        Process process;
        try { process = Process.Start(program()) ?? throw new Win32Exception(31); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) 
        {
            Over(null, e.Message);
            _ = Task.Run(() => Failed?.Invoke("can't start: " + e.Message)); // Not under the lock.
            return;
        }
        // Should he hang, the oldest lines go: only the newest matter.
        var lines = Channel.CreateBounded<string>(new BoundedChannelOptions(MostWaiting) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        var now = run = new(process, lines, Environment.TickCount64);
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not { } line || AvatarMessage.Parse(line) is not { } m) return;
            lock (gate)
            {
                if (run != now) return;
                if (m.Kind == "ready") { now.IsReady = true; SetFailing(false); }
            }
            Received?.Invoke(m);
        };
        process.ErrorDataReceived += (_, _) => { }; // Read, so that it never fills up.
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (look is not null) lines.Writer.TryWrite(look.ToLine());
        if (mood is not null) lines.Writer.TryWrite(mood.ToLine());
        _ = WriteAsync(now);
        _ = WatchAsync(now);
        _ = EndIfSilentAsync(now);
    }

    private static async Task WriteAsync(Run run)
    {
        try
        {
            using var input = run.Process.StandardInput;
            await foreach (var line in run.Lines.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await input.WriteLineAsync(line).ConfigureAwait(false);
                await input.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { } // He is gone; WatchAsync sees to it.
    }

    private async Task EndIfSilentAsync(Run started)
    {
        await Task.Delay(readyWithin).ConfigureAwait(false);
        lock (gate) if (run != started || started.IsReady) return;
        try { started.Process.Kill(true); } // WatchAsync sees to the rest.
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    private async Task WatchAsync(Run ended)
    {
        int code = -1;
        try { await ended.Process.WaitForExitAsync().ConfigureAwait(false); code = ended.Process.ExitCode; }
        catch (InvalidOperationException) { }
        ended.Lines.Writer.TryComplete();
        ended.Process.Dispose();
        string? why = null;
        lock (gate)
            if (run == ended)
            {
                run = null;
                Over(ended, why = "exit code " + code);
            }
        if (why is not null) Failed?.Invoke(why);
    }

    /// <summary>He ended although he is wanted. Under the lock.</summary>
    private void Over(Run? ended, string why)
    {
        if (!wanted || disposed) return;
        SetFailing(true);
        if (ended is not null && Environment.TickCount64 - ended.Began > Steady.TotalMilliseconds) failures = 0;
        if (failures >= pauses.Count) { givenUp = true; return; }
        again?.Dispose();
        again = new(_ => { lock (gate) if (wanted && !disposed && run is null) Start(); }, null, pauses[failures++], Timeout.InfiniteTimeSpan);
    }

    /// <summary>His input ends, and so does he. One that doesn't is ended after a moment.</summary>
    private void End()
    {
        if (run is not { } now) return;
        run = null;
        if (Environment.TickCount64 - now.Began > Steady.TotalMilliseconds) failures = 0;
        now.Lines.Writer.TryComplete();
        _ = Task.Run(async () =>
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeToEnd);
                try { await now.Process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { now.Process.Kill(true); }
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { }
        });
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            (disposed, wanted) = (true, false);
            again?.Dispose();
            End();
        }
    }
}
