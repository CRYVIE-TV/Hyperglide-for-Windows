using System.Runtime.InteropServices;
namespace Hyperglide.Commands;

/// <summary>The only shortcuts local commands press themselves.</summary>
public enum CommandKeys
{
    /// <summary>ctrl+c, only to read a selection the app doesn't tell otherwise.</summary>
    Copy,
    /// <summary>ctrl+v</summary>
    Paste,
    /// <summary>ctrl+shift+n, a new thread in T3 Code.</summary>
    NewThread,
}

/// <summary>Keyboard output and the count of the user's own input. SystemCommandInput is complete; the app may adapt its own
/// input controller and monitor instead.</summary>
public interface ICommandInput
{
    /// <summary>Real clicks, key presses and wheel turns so far. What Hyperglide sends itself never counts. Only a change between
    /// two readings means something.</summary>
    uint UserInputs { get; }
    /// <summary>The user holds ctrl, alt, shift or win: a shortcut sent now would mean something else.</summary>
    bool ModifiersDown { get; }
    /// <summary>Synchronous, to the window that has the keyboard. False when nothing was sent.</summary>
    bool Send(CommandKeys keys);
}

public sealed class SystemCommandInput : ICommandInput, IDisposable
{
    private delegate nint Hook(int code, nint message, nint data);
    private readonly Hook onKey, onMouse;
    private readonly Thread thread;
    private readonly HashSet<uint> held = [];
    private uint count, threadId;

    public SystemCommandInput()
    {
        onKey = Key;
        onMouse = Mouse;
        // Windows drops a hook that answers late, so it never waits for the UI thread.
        thread = new Thread(Pump) { IsBackground = true, Name = "Hyperglide input count", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public uint UserInputs => Volatile.Read(ref count);
    public bool ModifiersDown => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(k => GetAsyncKeyState(k) < 0);

    private void Pump()
    {
        threadId = GetCurrentThreadId();
        nint module = GetModuleHandleW(null), keys = SetWindowsHookExW(13, onKey, module, 0), mouse = SetWindowsHookExW(14, onMouse, module, 0);
        while (GetMessageW(out _, 0, 0, 0) > 0) { }
        UnhookWindowsHookEx(keys);
        UnhookWindowsHookEx(mouse);
    }

    private nint Key(int code, nint message, nint data)
    {
        if (code >= 0 && Marshal.ReadIntPtr(data, 16) != SyntheticInput.EventTag)
        {
            uint key = (uint)Marshal.ReadInt32(data);
            if (message is 0x100 or 0x104) { if (held.Add(key)) Interlocked.Increment(ref count); } // Not the repeats of a held key.
            else held.Remove(key);
        }
        return CallNextHookEx(0, code, message, data);
    }
    private nint Mouse(int code, nint message, nint data)
    {
        if (code >= 0 && message is 0x201 or 0x204 or 0x207 or 0x20A or 0x20B or 0x20E && Marshal.ReadIntPtr(data, 24) != SyntheticInput.EventTag) Interlocked.Increment(ref count);
        return CallNextHookEx(0, code, message, data);
    }

    public bool Send(CommandKeys keys)
    {
        if (ModifiersDown) return false;
        ushort[] chord = keys switch { CommandKeys.Copy => [0x11, 0x43], CommandKeys.Paste => [0x11, 0x56], _ => [0x11, 0x10, 0x4E] };
        var events = chord.Select(k => new Input(k, false)).Concat(chord.Reverse().Select(k => new Input(k, true))).ToArray();
        return SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) == events.Length;
    }

    public void Dispose() { if (threadId != 0) PostThreadMessageW(threadId, 0x12, 0, 0); }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private readonly struct Input
    {
        [FieldOffset(0)] private readonly uint type;
        [FieldOffset(8)] private readonly ushort key;
        [FieldOffset(10)] private readonly ushort scan;
        [FieldOffset(12)] private readonly uint flags;
        [FieldOffset(24)] private readonly nint tag;
        public Input(ushort key, bool up)
        {
            type = 1;
            this.key = key;
            scan = (ushort)MapVirtualKeyW(key, 0);
            flags = up ? 2u : 0;
            tag = SyntheticInput.EventTag;
        }
    }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] events, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int id, Hook hook, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint message, nint w, nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; }
}
