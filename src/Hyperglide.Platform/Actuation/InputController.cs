using System.Globalization;
using System.Runtime.InteropServices;
using Hyperglide.Core;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
namespace Hyperglide.Platform;

/// <summary>The field a paste goes to, read before Ctrl+V.</summary>
public interface IPasteProbe
{
    /// <summary>True once the field shows at least half of `count` new characters. False after `timeout`.</summary>
    Task<bool> WaitForInsertionAsync(int count, TimeSpan timeout);
}

/// <summary>What the executor does with the mouse and keyboard. A cancelled token ends a call early and silently, except TypeAsync's.</summary>
internal interface IAgentInput
{
    PointD MouseLocation { get; }
    Task MoveAsync(PointD to, TimeSpan duration, CancellationToken cancel);
    Task ClickAsync(PointD at, MouseButton button, int count, KeyModifiers modifiers, CancellationToken cancel);
    Task DragAsync(PointD from, PointD to, TimeSpan duration, CancellationToken cancel);
    Task ScrollAsync(PointD? at, int dx, int dy, CancellationToken cancel);
    bool WillPaste(string text);
    Task TypeAsync(string text, Func<Task> validate, Action? entered, CancellationToken cancel);
    Task PressAsync(IReadOnlyList<KeyCombo> combos, CancellationToken cancel);
    IReadOnlyList<string> UnknownKeys(IEnumerable<KeyCombo> combos);
    /// <summary>What a paste shortcut would insert now.</summary>
    Task<ClipboardText> ClipboardTextAsync();
    /// <summary>Changes with every change of the clipboard.</summary>
    uint ClipboardStamp { get; }
}

/// <summary>A user-visible reason why text could not be entered.</summary>
public sealed class InputException(string message) : Exception(message);

/// <summary>Posts the agent's mouse and keyboard events with SendInput, all tagged with SyntheticInput.EventTag. A press and its release go
/// out in one SendInput call and a drag always releases its button, so a cancelled call leaves nothing stuck. Runs on the UI thread.</summary>
public sealed class InputController : IAgentInput
{
    private const int PasteThreshold = 400, UnicodeChunk = 16, ScrollChunk = 3;
    private static readonly TimeSpan GlideFrame = TimeSpan.FromMicroseconds(8333), ClickPairGap = TimeSpan.FromMilliseconds(25), KeyGap = TimeSpan.FromMilliseconds(12),
        TypingGap = TimeSpan.FromMilliseconds(2), ScrollGap = TimeSpan.FromMilliseconds(8), DragPause = TimeSpan.FromMilliseconds(50),
        PasteLandTimeout = TimeSpan.FromSeconds(2), PasteGrace = TimeSpan.FromMilliseconds(100);
    private static readonly VIRTUAL_KEY[] ModifierKeys =
        [VIRTUAL_KEY.VK_LCONTROL, VIRTUAL_KEY.VK_RCONTROL, VIRTUAL_KEY.VK_LMENU, VIRTUAL_KEY.VK_RMENU, VIRTUAL_KEY.VK_LSHIFT, VIRTUAL_KEY.VK_RSHIFT, VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_RWIN];

    private readonly IClipboard clipboard;
    private readonly Func<Task<IPasteProbe?>> probe;
    private readonly bool live;
    private readonly Action<INPUT[]> post;
    private readonly Func<PointD> cursor;
    private readonly Func<VIRTUAL_KEY, bool> isDown;
    private readonly Func<Task> handled;
    private readonly Func<nint> front;
    private PendingRestore? pending;
    private (PointD Point, MouseButton Button, long Time)? lastClick;

    private sealed record PendingRestore(ClipboardSnapshot Original, uint Sequence, CancellationTokenSource Cancel) { public Task? Task { get; set; } }

    public InputController(IClipboard clipboard, Func<Task<IPasteProbe?>> probe) : this(clipboard, probe, null, null, null) { }

    /// <summary>With `post` nothing reaches Windows.</summary>
    internal InputController(IClipboard clipboard, Func<Task<IPasteProbe?>> probe, Action<INPUT[]>? post, Func<PointD>? cursor, Func<VIRTUAL_KEY, bool>? isDown, Func<Task>? handled = null, Func<nint>? front = null)
    {
        this.front = front ?? (() => post is null ? Win.Foreground : default);
        this.handled = handled ?? (post is null ? InputQueue.HandledAsync : () => Task.CompletedTask);
        (this.clipboard, this.probe, live) = (clipboard, probe, post is null);
        this.post = post ?? Send;
        this.cursor = cursor ?? (() => Win.Cursor);
        this.isDown = isDown ?? (k => post is null && (PInvoke.GetAsyncKeyState((int)k) & 0x8000) != 0);
    }

    public PointD MouseLocation => cursor();
    public Task<ClipboardText> ClipboardTextAsync() => clipboard.TextAsync();
    public uint ClipboardStamp => clipboard.Sequence;
    internal Task? PasteRestore => pending?.Task;

    // ---- Mouse

    /// <summary>Glides with an ease-out curve at about 120 Hz. A zero duration is a single move.</summary>
    public async Task MoveAsync(PointD to, TimeSpan duration, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return;
        var start = MouseLocation;
        if (duration <= TimeSpan.Zero || start.DistanceTo(to) < 1) { post([MoveTo(to)]); return; }
        await GlideAsync(start, to, duration, cancel);
    }

    public async Task ClickAsync(PointD at, MouseButton button, int count, KeyModifiers modifiers, CancellationToken cancel)
    {
        // Windows joins two quick clicks on one spot into a double click, whoever meant them as separate.
        if (live && lastClick is { } last && last.Button == button && last.Point.DistanceTo(at) < 6
            && PInvoke.GetDoubleClickTime() - (Environment.TickCount64 - last.Time) is > 0 and var left
            && !await Precise.Delay(left + 10, cancel)) return;
        var (down, up) = Flags(button);
        for (int n = 1, clicks = Math.Clamp(count, 1, 5); n <= clicks; n++)
        {
            if (n > 1 ? !await Precise.Delay(ClickPairGap, cancel) : cancel.IsCancellationRequested) return;
            var keys = Held(modifiers);
            var events = new List<INPUT>();
            events.AddRange(ReleaseStuck());
            events.Add(MoveTo(at));
            events.AddRange(keys.Select(k => Key(k, true)));
            events.Add(Mouse(down));
            events.Add(Mouse(up));
            events.AddRange(keys.Reverse().Select(k => Key(k, false)));
            System.Diagnostics.Debug.WriteLine($"[InputController.ClickAsync] Click #{n}/{clicks} at {at}, button={button}, modifiers={modifiers}, events={events.Count}");
            post(events.ToArray());
        }
        lastClick = (at, button, Environment.TickCount64);
    }

    public async Task DragAsync(PointD from, PointD to, TimeSpan duration, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return;
        var (down, up) = Flags(MouseButton.Left);
        post([.. ReleaseStuck(), MoveTo(from), Mouse(down)]);
        var at = from;
        try
        {
            // The app needs a moment to notice the press, and a drop target one to react.
            if (await Precise.Delay(DragPause, cancel)
                && await GlideAsync(from, to, duration < TimeSpan.FromMilliseconds(150) ? TimeSpan.FromMilliseconds(150) : duration, cancel, p => at = p)
                && await Precise.Delay(DragPause, cancel)) at = to;
        }
        finally { post([MoveTo(at), Mouse(up)]); }
    }

    /// <summary>Lines; dy &gt; 0 scrolls down, dx &gt; 0 right.</summary>
    public async Task ScrollAsync(PointD? at, int dx, int dy, CancellationToken cancel)
    {
        dx = Math.Clamp(dx, -1000, 1000);
        dy = Math.Clamp(dy, -1000, 1000);
        if (cancel.IsCancellationRequested || (dx == 0 && dy == 0)) return;
        if (at is { } point && point.DistanceTo(MouseLocation) >= 1)
        {
            post([.. ReleaseStuck(), MoveTo(point)]);
            if (!await Precise.Delay(ScrollGap, cancel)) return;
        }
        else if (ReleaseStuck() is { Length: > 0 } stuck) post(stuck);
        int perNotch = WheelLines();
        for (bool first = true; dx != 0 || dy != 0; first = false)
        {
            if (!first && !await Precise.Delay(ScrollGap, cancel)) return;
            int x = Math.Clamp(dx, -ScrollChunk, ScrollChunk), y = Math.Clamp(dy, -ScrollChunk, ScrollChunk);
            (dx, dy) = (dx - x, dy - y);
            var events = new List<INPUT>(2);
            if (y != 0) events.Add(Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL, -y * 120 / perNotch));
            if (x != 0) events.Add(Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_HWHEEL, x * 120 / perNotch));
            post([.. events]);
        }
    }

    private async Task<bool> GlideAsync(PointD from, PointD to, TimeSpan duration, CancellationToken cancel, Action<PointD>? moved = null)
    {
        for (long begin = Stopwatch.GetTimestamp(); !cancel.IsCancellationRequested;)
        {
            double progress = Math.Min(1, Stopwatch.GetElapsedTime(begin) / duration), eased = 1 - Math.Pow(1 - progress, 3);
            var p = progress >= 1 ? to : new PointD(from.X + (to.X - from.X) * eased, from.Y + (to.Y - from.Y) * eased);
            post([MoveTo(p)]);
            moved?.Invoke(p);
            if (progress >= 1) return true;
            if (!await Precise.Delay(GlideFrame, cancel)) return false;
        }
        return false;
    }

    // ---- Keyboard

    /// <summary>A paste inserts Tabs and Returns as characters, so it never moves the focus.</summary>
    public bool WillPaste(string text) => new StringInfo(text).LengthInTextElements > PasteThreshold;

    /// <summary>Types into the focused element: "\n" presses Enter, "\t" Tab, the rest goes as Unicode text; long text is pasted. `validate`
    /// runs right before each piece and stops the rest by throwing; `entered` runs after each piece that was sent.</summary>
    public async Task TypeAsync(string text, Func<Task> validate, Action? entered, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (text.Length == 0) return;
        if (WillPaste(text))
        {
            await PasteAsync(text, validate, cancel);
            entered?.Invoke();
            return;
        }
        bool first = true, previousWasKey = false;
        foreach (var piece in Pieces(text))
        {
            bool isKey = piece is "\n" or "\t";
            if (!first && !await Precise.Delay(isKey || previousWasKey ? KeyGap : TypingGap, cancel)) throw new OperationCanceledException(cancel);
            first = false;
            if (isKey) PressOnce(new(0, piece == "\n" ? "return" : "tab"));
            else
            {
                await validate();
                cancel.ThrowIfCancellationRequested();
                if (ReleaseStuck() is { Length: > 0 } stuck) post(stuck);
                nint window = front();
                foreach (char c in piece) // One at a time: see InputQueue.
                {
                    if (!char.IsLowSurrogate(c)) cancel.ThrowIfCancellationRequested();
                    if (front() is var now && now != window) // The user went to another window in the middle.
                    {
                        await validate();
                        window = now;
                    }
                    post(Text(c.ToString()));
                    entered?.Invoke();
                    await handled();
                }
            }
            previousWasKey = isKey;
        }
    }

    public async Task PressAsync(IReadOnlyList<KeyCombo> combos, CancellationToken cancel)
    {
        bool first = true;
        foreach (var combo in combos)
            for (int i = 0; i < combo.RepeatCount; i++)
            {
                if (first ? cancel.IsCancellationRequested : !await Precise.Delay(KeyGap, cancel)) return;
                first = false;
                PressOnce(combo);
            }
    }

    public IReadOnlyList<string> UnknownKeys(IEnumerable<KeyCombo> combos)
    {
        var layout = KeyboardLayout.Active;
        return [.. combos.Where(c => KeyboardLayout.Resolve(c, layout) is null).Select(c => c.Key)];
    }

    private void PressOnce(KeyCombo combo)
    {
        if (KeyboardLayout.Resolve(combo, KeyboardLayout.Active) is not { } key) return;
        if (key.Text is { } c) { post([.. ReleaseStuck(), .. Text(c.ToString())]); return; }
        var modifiers = key.AddShift ? combo.Modifiers | KeyModifiers.Shift : key.DropShift ? combo.Modifiers & ~KeyModifiers.Shift : combo.Modifiers;
        var held = Held(modifiers);
        bool extended = KeyCodes.ExtendedKeys.Contains(combo.Key);
        if (live) AgentKeys.Note(key.VirtualKey);
        post([.. ReleaseStuck(), .. held.Select(k => Key(k, true)), Key((VIRTUAL_KEY)key.VirtualKey, true, extended), Key((VIRTUAL_KEY)key.VirtualKey, false, extended),
            .. held.Reverse().Select(k => Key(k, false))]);
    }

    private static VIRTUAL_KEY[] Held(KeyModifiers m) =>
    [
        .. m.HasFlag(KeyModifiers.Control) ? [VIRTUAL_KEY.VK_LCONTROL] : Array.Empty<VIRTUAL_KEY>(),
        .. m.HasFlag(KeyModifiers.Alt) ? [VIRTUAL_KEY.VK_LMENU] : Array.Empty<VIRTUAL_KEY>(),
        .. m.HasFlag(KeyModifiers.Shift) ? [VIRTUAL_KEY.VK_LSHIFT] : Array.Empty<VIRTUAL_KEY>(),
        .. m.HasFlag(KeyModifiers.Win) ? [VIRTUAL_KEY.VK_LWIN] : Array.Empty<VIRTUAL_KEY>(),
    ];

    /// <summary>Modifiers the user still holds (the hotkey's) would turn text into shortcuts. The unassigned key in front keeps the release of
    /// Alt or Win from opening a menu.</summary>
    private INPUT[] ReleaseStuck()
    {
        var down = ModifierKeys.Where(isDown).ToArray();
        if (down.Length == 0) return [];
        const VIRTUAL_KEY mask = (VIRTUAL_KEY)0xE8;
        return [Key(mask, true), Key(mask, false), .. down.Select(k => Key(k, false))];
    }

    /// <summary>"\n", "\t", or text of at most 16 UTF-16 units that never splits a character.</summary>
    internal static List<string> Pieces(string text)
    {
        var result = new List<string>();
        var chunk = new StringBuilder();
        void Flush() { if (chunk.Length > 0) { result.Add(chunk.ToString()); chunk.Clear(); } }
        for (var e = StringInfo.GetTextElementEnumerator(text); e.MoveNext();)
        {
            var c = e.GetTextElement();
            if (c is "\n" or "\r" or "\r\n") { Flush(); result.Add("\n"); }
            else if (c == "\t") { Flush(); result.Add("\t"); }
            else if (c.Length > UnicodeChunk) { Flush(); result.AddRange(c.EnumerateRunes().Select(r => r.ToString())); }
            else
            {
                if (chunk.Length + c.Length > UnicodeChunk) Flush();
                chunk.Append(c);
            }
        }
        Flush();
        return result;
    }

    // ---- Paste

    /// <summary>The user's clipboard comes back once the field shows the text (plus a short grace), or after 2 s when that can't be seen: earlier,
    /// a busy app would paste the user's own content. Nothing is restored over something newer.</summary>
    private async Task PasteAsync(string text, Func<Task> validate, CancellationToken cancel)
    {
        var field = await probe();
        cancel.ThrowIfCancellationRequested();
        await validate();
        uint version = clipboard.Sequence;
        var earlier = pending;
        var original = earlier is not null && earlier.Sequence == version ? earlier.Original
            : await clipboard.SnapshotAsync() ?? throw new InputException(L10n.Tr("notes.error.restricted"));
        await validate();
        cancel.ThrowIfCancellationRequested();
        if (await clipboard.WriteAsync(text, version) is not { } written)
        {
            // Emptied but not written: give the content back. An untouched clipboard is not in the state this checks.
            if (clipboard.Sequence != version && earlier is null) await clipboard.RestoreAsync(original, clipboard.Sequence);
            throw new InputException(L10n.Tr("notes.error.copy"));
        }
        earlier?.Cancel.Cancel();
        pending = null;
        try
        {
            await validate();
            cancel.ThrowIfCancellationRequested();
            if (clipboard.Sequence != written) throw new InputException(L10n.Tr("notes.error.copy"));
        }
        catch { await clipboard.RestoreAsync(original, written); throw; }
        PressOnce(new(KeyModifiers.Control, "v"));
        var restore = new PendingRestore(original, written, new());
        pending = restore;
        restore.Task = RestoreLater(restore, field, text.Length);
    }

    private async Task RestoreLater(PendingRestore restore, IPasteProbe? field, int count)
    {
        if (field is null) await Precise.Delay(PasteLandTimeout, restore.Cancel.Token);
        else if (await field.WaitForInsertionAsync(count, PasteLandTimeout)) await Precise.Delay(PasteGrace, restore.Cancel.Token);
        if (restore.Cancel.IsCancellationRequested) return;
        await clipboard.RestoreAsync(restore.Original, restore.Sequence);
        if (pending == restore) pending = null;
    }

    // ---- Events

    internal static unsafe void Send(INPUT[] events)
    {
        if (events.Length == 0) return;
        uint sent = PInvoke.SendInput(events, sizeof(INPUT));
        if (sent != events.Length)
        {
            // Diagnostic: log what window was under cursor and which events failed
            var cursor = PInvoke.GetCursorPos(out var p) ? new PointD(p.X, p.Y) : PointD.Zero;
            var hwnd = PInvoke.WindowFromPoint(new((int)cursor.X, (int)cursor.Y));
            uint pid = 0;
            if (!hwnd.IsNull) PInvoke.GetWindowThreadProcessId(hwnd, &pid);
            string className = "";
            if (!hwnd.IsNull)
            {
                Span<char> buffer = stackalloc char[256];
                int n = PInvoke.GetClassName(hwnd, buffer);
                if (n > 0) className = new(buffer[..n]);
            }
            string title = "";
            if (!hwnd.IsNull)
            {
                Span<char> buffer = stackalloc char[512];
                int n = PInvoke.GetWindowText(hwnd, buffer);
                if (n > 0) title = new(buffer[..n]);
            }
            System.Diagnostics.Debug.WriteLine($"[InputController.Send] SendInput sent {sent}/{events.Length} events. Cursor: {cursor}, HWND: {hwnd}, PID: {(int)pid}, Class: {className}, Title: {title}");
            throw new InputException(L10n.Tr("platform.input.blocked"));
        }
        else
        {
            System.Diagnostics.Debug.WriteLine($"[InputController.Send] SendInput OK: {sent} events");
        }
    }

    private static int WheelLines()
    {
        uint lines = 3;
        unsafe { PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETWHEELSCROLLLINES, 0, &lines, 0); }
        return lines is > 0 and <= 100 ? (int)lines : 3;
    }

    private static (MOUSE_EVENT_FLAGS Down, MOUSE_EVENT_FLAGS Up) Flags(MouseButton button)
    {
        // SendInput presses the physical button, which Windows then swaps for left-handed users.
        if (button != MouseButton.Middle && PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_SWAPBUTTON) != 0) button = button == MouseButton.Left ? MouseButton.Right : MouseButton.Left;
        return button switch
        {
            MouseButton.Left => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP),
            MouseButton.Right => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP),
            _ => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEUP),
        };
    }

    private static INPUT Mouse(MOUSE_EVENT_FLAGS flags, int data = 0, int x = 0, int y = 0)
    {
        INPUT i = default;
        i.type = INPUT_TYPE.INPUT_MOUSE;
        i.Anonymous.mi = new() { dx = x, dy = y, dwFlags = flags, mouseData = (uint)data, dwExtraInfo = (nuint)SyntheticInput.EventTag };
        return i;
    }
    private static INPUT MoveTo(PointD p)
    {
        var (x, y) = Absolute(p, Win.VirtualScreen);
        return Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK, 0, x, y);
    }
    /// <summary>Windows turns the result back into exactly the pixel that contains `p`.</summary>
    internal static (int X, int Y) Absolute(PointD p, RectD desktop)
    {
        double x = Math.Clamp(Math.Floor(p.X), desktop.MinX, desktop.MaxX - 1) - desktop.MinX, y = Math.Clamp(Math.Floor(p.Y), desktop.MinY, desktop.MaxY - 1) - desktop.MinY;
        return ((int)Math.Ceiling(x * 65536 / desktop.Width), (int)Math.Ceiling(y * 65536 / desktop.Height));
    }
    private static INPUT Key(VIRTUAL_KEY key, bool down, bool extended = false)
    {
        extended |= key is VIRTUAL_KEY.VK_RCONTROL or VIRTUAL_KEY.VK_RMENU or VIRTUAL_KEY.VK_LWIN or VIRTUAL_KEY.VK_RWIN;
        INPUT i = default;
        i.type = INPUT_TYPE.INPUT_KEYBOARD;
        i.Anonymous.ki = new()
        {
            wVk = key, wScan = (ushort)PInvoke.MapVirtualKeyEx((uint)key, MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC, KeyboardLayout.Active), dwExtraInfo = (nuint)SyntheticInput.EventTag,
            dwFlags = (extended ? KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY : 0) | (down ? 0 : KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP),
        };
        return i;
    }
    internal static INPUT[] Text(string text)
    {
        var events = new INPUT[text.Length * 2];
        for (int i = 0; i < text.Length; i++)
            for (int up = 0; up < 2; up++)
            {
                ref var e = ref events[i * 2 + up];
                e.type = INPUT_TYPE.INPUT_KEYBOARD;
                e.Anonymous.ki = new() { wScan = text[i], dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | (up == 1 ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0), dwExtraInfo = (nuint)SyntheticInput.EventTag };
            }
        return events;
    }
}

/// <summary>The last key the agent pressed, so the agent's own Ctrl+Alt+Space doesn't count as the user's global shortcut.</summary>
internal static class AgentKeys
{
    private static long last;
    public static void Note(ushort key) => Interlocked.Exchange(ref last, (Environment.TickCount64 << 16) | key);
    public static bool JustPressed(int key)
    {
        long v = Interlocked.Read(ref last);
        return (v & 0xFFFF) == key && Environment.TickCount64 - (v >> 16) < 250;
    }
}
