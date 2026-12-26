using Hyperglide.Core;
using Windows.Win32.UI.Input.KeyboardAndMouse;
namespace Hyperglide.Platform.Tests;

/// <summary>Collects events instead of sending them to Windows.</summary>
internal sealed class FakePost
{
    public readonly List<INPUT> Events = [];
    public Action? OnPost;
    public void Post(INPUT[] events) { Events.AddRange(events); OnPost?.Invoke(); }
    private static bool IsText(INPUT e) => e.type == INPUT_TYPE.INPUT_KEYBOARD && e.Anonymous.ki.dwFlags.HasFlag(KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE);
    public string Text => string.Concat(Events.Where(e => IsText(e) && !e.Anonymous.ki.dwFlags.HasFlag(KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP)).Select(e => (char)e.Anonymous.ki.wScan));
    /// <summary>"+VK_LCONTROL +VK_A -VK_A -VK_LCONTROL"</summary>
    public string Keys => string.Join(' ', Events.Where(e => e.type == INPUT_TYPE.INPUT_KEYBOARD && !IsText(e))
        .Select(e => (e.Anonymous.ki.dwFlags.HasFlag(KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP) ? "-" : "+") + ((int)e.Anonymous.ki.wVk).ToString("X2")));
    public IEnumerable<MOUSEINPUT> Mouse => Events.Where(e => e.type == INPUT_TYPE.INPUT_MOUSE).Select(e => e.Anonymous.mi);
}

internal sealed class FakeClipboard : IClipboard
{
    public string Text = "user clipboard";
    public int Writes;
    public uint Sequence { get; private set; } = 1;
    public Task<ClipboardSnapshot?> SnapshotAsync() => Task.FromResult<ClipboardSnapshot?>(new([(13, Encoding.Unicode.GetBytes(Text))]));
    public Task<ClipboardText> TextAsync() => Task.FromResult(new ClipboardText(true, Text, Sequence));
    public void Copy(string text) { Text = text; Sequence++; }
    public Task<uint?> WriteAsync(string text, uint expected)
    {
        if (Sequence != expected) return Task.FromResult<uint?>(null);
        Writes++;
        Copy(text);
        return Task.FromResult<uint?>(Sequence);
    }
    public Task<bool> RestoreAsync(ClipboardSnapshot snapshot, uint expected)
    {
        if (Sequence != expected) return Task.FromResult(false);
        Copy(Encoding.Unicode.GetString(snapshot.Items[0].Data));
        return Task.FromResult(true);
    }
}

public sealed class InputControllerTests
{
    private static readonly CancellationToken Go = CancellationToken.None;
    private sealed class Seen : IPasteProbe { public Task<bool> WaitForInsertionAsync(int count, TimeSpan timeout) => Task.FromResult(true); }
    private static InputController Make(FakePost post, FakeClipboard? clipboard = null, params VIRTUAL_KEY[] down) =>
        new(clipboard ?? new(), () => Task.FromResult<IPasteProbe?>(new Seen()), post.Post, () => PointD.Zero, down.Contains);

    [Fact] public async Task EveryEventCarriesTheTag()
    {
        var post = new FakePost();
        var input = Make(post);
        await input.ClickAsync(new(10, 10), MouseButton.Left, 2, KeyModifiers.Shift, Go);
        await input.DragAsync(new(1, 1), new(50, 50), TimeSpan.Zero, Go);
        await input.ScrollAsync(new PointD(5, 5), 2, 7, Go);
        await input.TypeAsync("Zażółć 👍🏽\t\n", () => Task.CompletedTask, null, Go);
        await input.PressAsync([new(KeyModifiers.Control | KeyModifiers.Win, "a")], Go);
        Assert.NotEmpty(post.Events);
        Assert.All(post.Events, e => Assert.Equal((nuint)SyntheticInput.EventTag, e.type == INPUT_TYPE.INPUT_MOUSE ? e.Anonymous.mi.dwExtraInfo : e.Anonymous.ki.dwExtraInfo));
        Assert.Equal("Zażółć 👍🏽", post.Text);
        // Whatever goes down comes up.
        Assert.Equal(post.Keys.Split(' ').Count(k => k[0] == '+'), post.Keys.Split(' ').Count(k => k[0] == '-'));
        Assert.Equal(3, post.Mouse.Count(m => m.dwFlags.HasFlag(MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP)));
    }

    [Fact] public async Task ScrollDirectionsMatchTheContract()
    {
        var post = new FakePost();
        await Make(post).ScrollAsync(null, 3, 3, Go);
        Assert.True((int)post.Mouse.First(m => m.dwFlags.HasFlag(MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL)).mouseData < 0);
        Assert.True((int)post.Mouse.First(m => m.dwFlags.HasFlag(MOUSE_EVENT_FLAGS.MOUSEEVENTF_HWHEEL)).mouseData > 0);
    }

    [Fact] public void PiecesNeverSplitACharacter()
    {
        Assert.Equal(["user", "\t", "pass", "\n", "x"], InputController.Pieces("user\tpass\r\nx"));
        var text = string.Concat(Enumerable.Repeat("👨‍👩‍👧é", 9));
        var pieces = InputController.Pieces(text);
        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces, p => { Assert.True(p.Length <= 16); Assert.False(char.IsLowSurrogate(p[0]) || char.IsHighSurrogate(p[^1])); });
        Assert.Equal([16, 16, 8], InputController.Pieces(new('x', 40)).Select(p => p.Length));
    }

    [Fact] public async Task AWindowThatComesUpInTheMiddleOfAPieceIsCheckedBeforeTheNextCharacter()
    {
        var post = new FakePost();
        int checks = 0;
        var input = new InputController(new FakeClipboard(), () => Task.FromResult<IPasteProbe?>(null), post.Post, () => PointD.Zero, _ => false, null, () => post.Text.Length < 3 ? 1 : 2);
        await Assert.ThrowsAsync<InputException>(() => input.TypeAsync("abcdef", () => ++checks == 2 ? throw new InputException("changed") : Task.CompletedTask, null, Go));
        Assert.Equal("abc", post.Text);
    }

    [Fact] public async Task HeldModifiersAreReleasedBeforeText()
    {
        var post = new FakePost();
        await Make(post, null, VIRTUAL_KEY.VK_RMENU, VIRTUAL_KEY.VK_LCONTROL).TypeAsync("a", () => Task.CompletedTask, null, Go);
        Assert.Equal("+E8 -E8 -A2 -A5", post.Keys);
        Assert.Equal("a", post.Text);
        Assert.True(post.Events[^1].Anonymous.ki.dwFlags.HasFlag(KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE));
    }

    [Fact] public async Task ShortcutsPressRealKeys()
    {
        var post = new FakePost();
        await Make(post).PressAsync([new(KeyModifiers.Control | KeyModifiers.Shift, "tab"), new(0, "left", 2)], Go);
        Assert.Equal("+A2 +A0 +09 -09 -A0 -A2 +25 -25 +25 -25", post.Keys);
        Assert.True(post.Events[^1].Anonymous.ki.dwFlags.HasFlag(KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY));
    }

    [Fact] public async Task LongTextIsPastedAndTheClipboardComesBack()
    {
        var (post, clipboard) = (new FakePost(), new FakeClipboard());
        var input = Make(post, clipboard);
        string? pasted = null;
        post.OnPost = () => pasted ??= clipboard.Text;
        var text = new string('x', 401);
        Assert.False(input.WillPaste(text[1..]));
        await input.TypeAsync(text, () => Task.CompletedTask, null, Go);
        Assert.Equal(text, pasted);
        Assert.Equal("+A2 +56 -56 -A2", post.Keys);
        await input.PasteRestore!;
        Assert.Equal("user clipboard", clipboard.Text);
    }

    [Fact] public async Task ANewCopyByTheUserIsNeverOverwritten()
    {
        var (post, clipboard) = (new FakePost(), new FakeClipboard());
        var input = Make(post, clipboard);
        await input.TypeAsync(new('x', 401), () => Task.CompletedTask, null, Go);
        clipboard.Copy("mine");
        if (input.PasteRestore is { } restore) await restore;
        Assert.Equal("mine", clipboard.Text);
        // Taken by someone else between the write and Ctrl+V: nothing is pasted.
        int before = post.Events.Count, checks = 0;
        await Assert.ThrowsAsync<InputException>(() => input.TypeAsync(new('y', 401), () => { if (++checks == 3) clipboard.Copy("other"); return Task.CompletedTask; }, null, Go));
        Assert.Equal(before, post.Events.Count);
        Assert.Equal("other", clipboard.Text);
    }

    [Fact] public async Task ACancelledDragReleasesTheButton()
    {
        var post = new FakePost();
        using var stop = new CancellationTokenSource();
        post.OnPost = stop.Cancel;
        await Make(post).DragAsync(new(0, 0), new(500, 500), TimeSpan.FromSeconds(5), stop.Token);
        Assert.True(post.Mouse.Last().dwFlags.HasFlag(MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP));
        Assert.True(post.Events.Count < 6);
    }
}

public sealed class KeyboardLayoutTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, nint[] list);

    // Installed layouts are only asked, never loaded or activated.
    [Fact] public void OnThePolishLayoutAltGrLettersAreTextAndCtrlLettersAreKeys()
    {
        var layouts = new nint[32];
        var pl = new HKL(layouts.Take(GetKeyboardLayoutList(layouts.Length, layouts)).FirstOrDefault(l => (l & 0xFFFF) == 0x0415));
        if (pl.IsNull) return; // Not installed on this PC.
        Assert.Equal("ą", KeyboardLayout.AltGrText('A', false, pl));
        Assert.Equal("Ą", KeyboardLayout.AltGrText('A', true, pl));
        Assert.Null(KeyboardLayout.AltGrText('G', false, pl));
        Assert.Equal('ą', KeyboardLayout.Resolve(new(0, "ą"), pl)!.Value.Text);
        Assert.Equal('Z', KeyboardLayout.Resolve(new(KeyModifiers.Control, "z"), pl)!.Value.VirtualKey);
        Assert.Null(KeyboardLayout.Resolve(new(KeyModifiers.Control, "nokey"), pl));
    }
}
