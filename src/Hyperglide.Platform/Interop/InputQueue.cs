namespace Hyperglide.Platform;

/// <summary>Waits until the app with the keyboard has handled the character sent to it. Windows keeps the character of a Unicode key event per thread, not
/// in the message: when a UI Automation call (ours, a screen reader's, the release of an element) reaches the app while several are queued, one of them
/// turns into the last ("Zażółć" → "Zażźłć"). With one character in the queue at a time nothing can be mixed up. Windows has no call that tells whether
/// a queue is empty; a thread that sleeps has nothing left to do.</summary>
internal static partial class InputQueue
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(400), Poll = TimeSpan.FromMilliseconds(1);

    public static Task HandledAsync() => Focus() is var (pid, thread) && thread != 0 ? Task.Run(async () =>
    {
        long start = Stopwatch.GetTimestamp();
        do await Precise.Delay(Poll, CancellationToken.None);
        while (!Sleeps(pid, thread) && Stopwatch.GetElapsedTime(start) < Limit);
    }) : Task.CompletedTask;

    private static unsafe (int Pid, int Thread) Focus()
    {
        var info = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        var window = PInvoke.GetGUIThreadInfo(0, ref info) && !info.hwndFocus.IsNull ? info.hwndFocus : Win.Foreground;
        uint pid = 0;
        uint thread = window.IsNull ? 0 : PInvoke.GetWindowThreadProcessId(window, &pid);
        return ((int)pid, (int)thread);
    }

    [LibraryImport("ntdll.dll")] private static unsafe partial int NtQuerySystemInformation(int kind, byte* buffer, int length, out int needed);
    [ThreadStatic] private static byte[]? buffer;

    /// <summary>False while the thread runs or is about to.</summary>
    private static unsafe bool Sleeps(int pid, int thread)
    {
        const int processInformation = 5, mismatch = unchecked((int)0xC0000004), threadsAt = 0x100, threadSize = 0x50, waiting = 5;
        while (true)
        {
            buffer ??= new byte[1 << 20];
            fixed (byte* start = buffer)
            {
                int status = NtQuerySystemInformation(processInformation, start, buffer.Length, out int needed);
                if (status == mismatch) { buffer = new byte[needed + (needed >> 2)]; continue; }
                if (status != 0) return true;
                for (byte* p = start; ; p += *(uint*)p)
                {
                    if (*(nint*)(p + 0x50) == pid)
                        for (byte* t = p + threadsAt, end = t + *(uint*)(p + 4) * threadSize; t < end; t += threadSize)
                            if (*(nint*)(t + 0x30) == thread) return *(uint*)(t + 0x44) == waiting;
                    if (*(uint*)p == 0) return true; // The app is gone.
                }
            }
        }
    }
}
