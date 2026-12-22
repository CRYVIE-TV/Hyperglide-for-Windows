using Microsoft.Win32.SafeHandles;
namespace Hyperglide.Platform;

/// <summary>Task.Delay rounds up to the 15.6 ms system tick, far too coarse for a 120 Hz glide or 2 ms typing gaps.</summary>
internal static class Precise
{
    /// <summary>False as soon as `cancel` fires; never throws.</summary>
    public static async Task<bool> Delay(TimeSpan time, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return false;
        if (time <= TimeSpan.Zero) return true;
        if (time.TotalMilliseconds >= 40)
        {
            try { await Task.Delay(time, cancel); return true; } catch (OperationCanceledException) { return false; }
        }
        using var timer = CreateWaitableTimerEx(0, null, 2 /* high resolution */, 0x1F0003);
        long due = -Math.Max(1, time.Ticks);
        if (timer.IsInvalid || !SetWaitableTimer(timer, due, 0, 0, 0, false)) { await Task.Delay(time, CancellationToken.None); return !cancel.IsCancellationRequested; }
        using var handle = new TimerHandle(timer);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => done.TrySetResult(true), null, -1, true);
        try { using (cancel.Register(() => done.TrySetResult(false))) return await done.Task; }
        finally { wait.Unregister(null); }
    }
    public static Task<bool> Delay(double milliseconds, CancellationToken cancel) => Delay(TimeSpan.FromMilliseconds(milliseconds), cancel);

    private sealed class TimerHandle : WaitHandle { public TimerHandle(SafeWaitHandle h) => SafeWaitHandle = h; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(nint attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long due, int period, nint routine, nint arg, bool resume);
}
