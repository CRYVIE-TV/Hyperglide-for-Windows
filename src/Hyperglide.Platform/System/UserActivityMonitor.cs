using System.Threading.Channels;
using Windows.Win32.UI.Input.KeyboardAndMouse;
namespace Hyperglide.Platform;

public enum UserInputKind { Move, Button, Wheel, KeyDown, KeyUp }
/// <summary>One event of the user's own mouse or keyboard. Seconds is the event's own clock.</summary>
public readonly record struct UserInput(UserInputKind Kind, PointD Point, int VirtualKey, bool ToOwnWindow, double Seconds);

/// <summary>The rules of a takeover, without hooks or timers. Synthetic events never get here: they are told apart by their tag, never by timing.</summary>
internal sealed class ActivityRules
{
    public const double MovementThreshold = 6, MovementMemory = 0.5, IdleSeconds = 1.2, DoubleEscapeSeconds = 1.0;
    private PointD? last;
    private double moved, lastMove = double.NegativeInfinity, lastEscape = double.NegativeInfinity;
    private bool escapeDown;

    [Flags] public enum Signal { None = 0, Activity = 1, Escape = 2, DoubleEscape = 4 }

    public Signal Handle(UserInput e)
    {
        switch (e.Kind)
        {
            case UserInputKind.Move:
                if (e.Seconds - lastMove > MovementMemory) moved = 0;
                if (last is { } p) moved += p.DistanceTo(e.Point);
                (last, lastMove) = (e.Point, e.Seconds);
                return moved >= MovementThreshold && !e.ToOwnWindow ? Signal.Activity : Signal.None;
            case UserInputKind.KeyUp:
                if (e.VirtualKey == (int)VIRTUAL_KEY.VK_ESCAPE) escapeDown = false;
                return Signal.None;
            case UserInputKind.KeyDown when e.VirtualKey == (int)VIRTUAL_KEY.VK_ESCAPE:
                if (escapeDown) return Signal.None; // Autorepeat.
                escapeDown = true;
                bool twice = e.Seconds - lastEscape <= DoubleEscapeSeconds;
                lastEscape = twice ? double.NegativeInfinity : e.Seconds;
                return Signal.Escape | (twice ? Signal.DoubleEscape : 0) | (e.ToOwnWindow ? 0 : Signal.Activity);
            default:
                return e.ToOwnWindow ? Signal.None : Signal.Activity;
        }
    }
    /// <summary>More than the nudge of a table.</summary>
    public bool HasMoved => moved >= MovementThreshold;
    /// <summary>The agent moved the pointer: the next real move is measured from there.</summary>
    public void AgentMoved(PointD to) => last = to;
}

/// <summary>Watches the user's real input with low-level hooks on a thread of their own. The hook only copies the event and passes it on, so
/// it never delays or changes input. Callbacks come on the thread that called Start.</summary>
public sealed class UserActivityMonitor : IUserActivityMonitoring, IDisposable
{
    private const double PointerInterval = 1.0 / 30;
    private readonly ActivityRules rules = new();
    private SynchronizationContext? context;
    private Hooks? hooks;
    private Timer? idle;
    private bool active;
    private double lastPointer = double.NegativeInfinity;

    public bool AgentActive { get; set; }
    private long lastInput = Environment.TickCount64;
    /// <summary>Since the user's own mouse or keyboard last did anything, in this program's windows as well. The agent's clicks don't count.</summary>
    public TimeSpan Idle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref lastInput));
    public Action? OnUserTakeover { get; set; }
    public Action? OnUserIdle { get; set; }
    public Action? OnEscape { get; set; }
    public Action? OnDoubleEscape { get; set; }
    public Action<PointD>? OnPointerMoved { get; set; }

    public void Start()
    {
        if (hooks is not null) return;
        context = SynchronizationContext.Current;
        idle = new(_ => Post(() => { if (active) { active = false; OnUserIdle?.Invoke(); } }));
        hooks = new(Received, p => { lock (rules) rules.AgentMoved(p); });
    }

    public void Stop()
    {
        hooks?.Dispose();
        hooks = null;
        idle?.Dispose();
        idle = null;
        active = false;
    }
    public void Dispose() => Stop();

    // Reader task of the hooks' queue.
    internal void Received(UserInput e)
    {
        ActivityRules.Signal signal;
        bool present;
        lock (rules) { signal = rules.Handle(e); present = e.Kind != UserInputKind.Move || rules.HasMoved; }
        if (present) Volatile.Write(ref lastInput, Environment.TickCount64);
        bool pointer = e.Kind == UserInputKind.Move && e.Seconds - lastPointer >= PointerInterval;
        if (pointer) lastPointer = e.Seconds;
        if (signal != 0 || pointer) Post(() => Deliver(signal, pointer ? e.Point : null));
    }

    private void Deliver(ActivityRules.Signal signal, PointD? pointer)
    {
        if (pointer is { } p) OnPointerMoved?.Invoke(p);
        if (signal.HasFlag(ActivityRules.Signal.Activity))
        {
            idle?.Change(TimeSpan.FromSeconds(ActivityRules.IdleSeconds), Timeout.InfiniteTimeSpan);
            if (AgentActive && !active) { active = true; OnUserTakeover?.Invoke(); }
        }
        if (signal.HasFlag(ActivityRules.Signal.Escape)) OnEscape?.Invoke();
        if (signal.HasFlag(ActivityRules.Signal.DoubleEscape)) OnDoubleEscape?.Invoke();
    }
    private void Post(Action action) { if (context is null) action(); else context.Post(_ => action(), null); }

    /// <summary>The time of an event, which Windows counts from 0 again after 49.7 days, on the clock that doesn't.</summary>
    internal static double Seconds(uint time, long? now = null)
    {
        long clock = now ?? Environment.TickCount64;
        return (clock - unchecked((int)((uint)clock - time))) / 1000.0;
    }

    private sealed class Hooks : IDisposable
    {
        private readonly Channel<(UserInput Input, bool Agent)> queue = Channel.CreateUnbounded<(UserInput, bool)>(new() { SingleReader = true, SingleWriter = true });
        private readonly Thread thread;
        private readonly ManualResetEventSlim ready = new();
        private readonly HOOKPROC mouse, keyboard; // Kept alive for as long as Windows calls them.
        private uint threadId;

        public Hooks(Action<UserInput> received, Action<PointD> agentMoved)
        {
            (mouse, keyboard) = (OnMouse, OnKeyboard);
            thread = new(Pump) { IsBackground = true, Name = "Hyperglide input monitor", Priority = ThreadPriority.Highest };
            thread.Start();
            ready.Wait();
            _ = Task.Run(async () =>
            {
                await foreach (var (input, agent) in queue.Reader.ReadAllAsync())
                {
                    if (agent) { agentMoved(input.Point); continue; }
                    // Looking up windows is too slow for the hook itself.
                    bool own = input.Kind is UserInputKind.KeyDown or UserInputKind.KeyUp ? Win.Pid(Win.Foreground) == Win.OwnPid
                        : Win.Pid(PInvoke.WindowFromPoint(new((int)input.Point.X, (int)input.Point.Y))) == Win.OwnPid;
                    received(input with { ToOwnWindow = own });
                }
            });
        }

        private void Pump()
        {
            PInvoke.PeekMessage(out _, default, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE);
            threadId = PInvoke.GetCurrentThreadId();
            ready.Set();
            var module = new HINSTANCE(NativeLibrary.GetMainProgramHandle());
            var m = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, mouse, module, 0);
            var k = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, keyboard, module, 0);
            while (PInvoke.GetMessage(out var message, default, 0, 0) > 0) PInvoke.DispatchMessage(message);
            PInvoke.UnhookWindowsHookEx(m);
            PInvoke.UnhookWindowsHookEx(k);
            queue.Writer.TryComplete();
        }

        private unsafe LRESULT OnMouse(int code, WPARAM w, LPARAM l)
        {
            if (code >= 0)
            {
                var e = (MSLLHOOKSTRUCT*)l.Value;
                bool agent = e->dwExtraInfo == (nuint)SyntheticInput.EventTag;
                var kind = (uint)w.Value switch
                {
                    PInvoke.WM_MOUSEMOVE => UserInputKind.Move,
                    PInvoke.WM_MOUSEWHEEL or PInvoke.WM_MOUSEHWHEEL => UserInputKind.Wheel,
                    _ => UserInputKind.Button,
                };
                queue.Writer.TryWrite((new(kind, new(e->pt.X, e->pt.Y), 0, false, Seconds(e->time)), agent));
            }
            return PInvoke.CallNextHookEx(default(HHOOK), code, w, l);
        }

        private unsafe LRESULT OnKeyboard(int code, WPARAM w, LPARAM l)
        {
            if (code >= 0)
            {
                var e = (KBDLLHOOKSTRUCT*)l.Value;
                if (e->dwExtraInfo != (nuint)SyntheticInput.EventTag)
                    queue.Writer.TryWrite((new((uint)w.Value is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN ? UserInputKind.KeyDown : UserInputKind.KeyUp, default, (int)e->vkCode, false, Seconds(e->time)), false));
            }
            return PInvoke.CallNextHookEx(default(HHOOK), code, w, l);
        }

        public void Dispose() => PInvoke.PostThreadMessage(threadId, PInvoke.WM_QUIT, 0, 0);
    }
}
