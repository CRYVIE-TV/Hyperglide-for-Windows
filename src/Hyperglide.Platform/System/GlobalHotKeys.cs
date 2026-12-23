using System.Collections.Concurrent;
using Windows.Win32.UI.Input.KeyboardAndMouse;
namespace Hyperglide.Platform;

/// <summary>What GlobalHotKeys needs from Windows. All calls except Post come on the hotkey thread.</summary>
internal interface IHotKeySystem
{
    /// <summary>False when another app or Windows has the combination.</summary>
    bool Register(int id, HotKeyCombo combo);
    void Unregister(int id);
    bool IsDown(int virtualKey);
    /// <summary>Text AltGr with this key types on the layout in front, or null.</summary>
    string? AltGrText(HotKeyCombo combo);
    void TypeText(string text);
    bool AgentPressed(int virtualKey);
}

/// <summary>Global shortcuts through RegisterHotKey: it swallows the key, reports combinations that are taken, and also works while an
/// elevated window is in front, where a keyboard hook gets nothing. The release, which hold-to-talk needs, is seen by polling the keys.
/// Callbacks come on the thread that created the object.</summary>
public sealed class GlobalHotKeys : IGlobalHotKeys
{
    private const int ReleasePollMs = 15;
    private sealed record Entry(HotKeyCombo Combo, Action OnDown, Action OnUp);

    private readonly ConcurrentDictionary<ShortcutRole, Entry> entries = []; // Written on the owner's thread, read on the hotkey thread.
    private readonly IHotKeySystem system;
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private readonly ConcurrentQueue<Action> jobs = new();
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private uint threadId;
    private bool suspended, disposed;
    // Hotkey thread only.
    private readonly Dictionary<int, ShortcutRole> held = [];

    public GlobalHotKeys() : this(new WindowsHotKeys()) { }
    internal GlobalHotKeys(IHotKeySystem system)
    {
        this.system = system;
        thread = new(Pump) { IsBackground = true, Name = "Hyperglide hotkeys", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        ready.Wait();
    }

    public string? Set(ShortcutRole role, HotKeyCombo? combo, Action onDown, Action onUp)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var previous = entries.GetValueOrDefault(role);
        if (combo is null)
        {
            if (!HotKeyCombo.CanBeCleared(role)) return L10n.Format("shortcut.error.cannot_disable", HotKeyCombo.RoleName(role));
            entries.TryRemove(role, out _);
            Invoke(() => { Drop(role); return true; });
            return null;
        }
        if (combo.ValidationProblem is { } problem) return problem;
        if (entries.FirstOrDefault(e => e.Key != role && e.Value.Combo == combo) is { Value: not null } clash)
            return L10n.Format("shortcut.error.clash", combo.DisplayName, HotKeyCombo.RoleName(clash.Key));

        if (previous?.Combo != combo)
        {
            bool taken = !Invoke(() =>
            {
                if (suspended)
                {
                    // Only a check: the key itself is registered when recording ends.
                    if (!system.Register(99, combo)) return false;
                    system.Unregister(99);
                    return true;
                }
                if (!system.Register(Id(role) + 50, combo)) return false; // The old one stays until the new one is certain.
                system.Unregister(Id(role) + 50);
                Drop(role);
                return system.Register(Id(role), combo) || (previous is not null && system.Register(Id(role), previous.Combo) && false);
            });
            if (taken) return previous is null ? L10n.Format("shortcut.error.taken_pick", combo.DisplayName) : L10n.Format("shortcut.error.taken_kept", combo.DisplayName, previous.Combo.DisplayName);
        }
        entries[role] = new(combo, onDown, onUp);
        return null;
    }

    public bool Suspended
    {
        get => suspended;
        set
        {
            if (suspended == value || disposed) return;
            suspended = value;
            var all = entries.ToArray();
            Invoke(() =>
            {
                foreach (var (role, entry) in all) { if (value) Drop(role); else system.Register(Id(role), entry.Combo); }
                return true;
            });
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Invoke(() => { foreach (var role in Enum.GetValues<ShortcutRole>()) system.Unregister(Id(role)); return true; });
        PInvoke.PostThreadMessage(threadId, PInvoke.WM_QUIT, 0, 0);
    }

    private static int Id(ShortcutRole role) => 1 + (int)role;
    private void Drop(ShortcutRole role)
    {
        system.Unregister(Id(role));
        if (held.Remove(Id(role))) Raise(role, false);
    }

    internal bool Invoke(Func<bool> job)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        jobs.Enqueue(() => { try { done.SetResult(job()); } catch (Exception e) { done.SetException(e); } });
        PInvoke.PostThreadMessage(threadId, PInvoke.WM_APP, 0, 0);
        return done.Task.GetAwaiter().GetResult();
    }

    private void Raise(ShortcutRole role, bool down)
    {
        void Call()
        {
            // The callbacks of a shortcut that was just replaced still get their "up".
            if (entries.GetValueOrDefault(role) is { } entry) (down ? entry.OnDown : entry.OnUp)();
        }
        if (context is null) Call(); else context.Post(_ => Call(), null);
    }

    private void Pump()
    {
        PInvoke.PeekMessage(out _, default, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE); // Creates the message queue.
        threadId = PInvoke.GetCurrentThreadId();
        ready.Set();
        nuint timer = 0;
        while (PInvoke.GetMessage(out var m, default, 0, 0) > 0)
        {
            if (m.message == PInvoke.WM_APP) while (jobs.TryDequeue(out var job)) job();
            else if (m.message == PInvoke.WM_HOTKEY) Pressed((int)m.wParam.Value);
            else if (m.message == PInvoke.WM_TIMER) CheckReleased();
            if (held.Count > 0 && timer == 0) timer = PInvoke.SetTimer(default, 0, ReleasePollMs, null);
            else if (held.Count == 0 && timer != 0) { PInvoke.KillTimer(default, timer); timer = 0; }
        }
    }

    internal void Pressed(int id)
    {
        var role = (ShortcutRole)(id - 1);
        if (held.ContainsKey(id) || entries.GetValueOrDefault(role) is not { } entry || system.AgentPressed(entry.Combo.VirtualKey)) return;
        const KeyModifiers altGr = KeyModifiers.Control | KeyModifiers.Alt;
        // Windows reports AltGr as Ctrl+Alt. Someone typing "ą" gets the letter, not the shortcut.
        if ((entry.Combo.Modifiers & ~KeyModifiers.Shift) == altGr && system.IsDown((int)VIRTUAL_KEY.VK_RMENU) && system.AltGrText(entry.Combo) is { } letter)
        {
            system.TypeText(letter);
            return;
        }
        held[id] = role;
        Raise(role, true);
    }

    internal void CheckReleased()
    {
        foreach (var (id, role) in held.ToArray())
        {
            if (entries.GetValueOrDefault(role) is { } entry && StillDown(entry.Combo)) continue;
            held.Remove(id);
            Raise(role, false);
        }
    }

    private bool StillDown(HotKeyCombo c) => system.IsDown(c.VirtualKey)
        && (!c.Modifiers.HasFlag(KeyModifiers.Control) || system.IsDown((int)VIRTUAL_KEY.VK_CONTROL))
        && (!c.Modifiers.HasFlag(KeyModifiers.Alt) || system.IsDown((int)VIRTUAL_KEY.VK_MENU))
        && (!c.Modifiers.HasFlag(KeyModifiers.Shift) || system.IsDown((int)VIRTUAL_KEY.VK_SHIFT))
        && (!c.Modifiers.HasFlag(KeyModifiers.Win) || system.IsDown((int)VIRTUAL_KEY.VK_LWIN) || system.IsDown((int)VIRTUAL_KEY.VK_RWIN));

    private sealed class WindowsHotKeys : IHotKeySystem
    {
        public bool Register(int id, HotKeyCombo c)
        {
            var m = HOT_KEY_MODIFIERS.MOD_NOREPEAT;
            if (c.Modifiers.HasFlag(KeyModifiers.Control)) m |= HOT_KEY_MODIFIERS.MOD_CONTROL;
            if (c.Modifiers.HasFlag(KeyModifiers.Alt)) m |= HOT_KEY_MODIFIERS.MOD_ALT;
            if (c.Modifiers.HasFlag(KeyModifiers.Shift)) m |= HOT_KEY_MODIFIERS.MOD_SHIFT;
            if (c.Modifiers.HasFlag(KeyModifiers.Win)) m |= HOT_KEY_MODIFIERS.MOD_WIN;
            return PInvoke.RegisterHotKey(default, id, m, (uint)c.VirtualKey);
        }
        public void Unregister(int id) => PInvoke.UnregisterHotKey(default, id);
        public bool IsDown(int virtualKey) => (PInvoke.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
        public string? AltGrText(HotKeyCombo combo) => KeyboardLayout.AltGrText(combo.VirtualKey, combo.Modifiers.HasFlag(KeyModifiers.Shift), KeyboardLayout.Active);
        // AltGr is still down: an app reads a Unicode event as plain text all the same.
        public unsafe void TypeText(string text) => PInvoke.SendInput(InputController.Text(text), sizeof(INPUT));
        public bool AgentPressed(int virtualKey) => AgentKeys.JustPressed(virtualKey);
    }
}
