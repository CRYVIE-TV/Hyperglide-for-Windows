using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using static Hyperglide.Platform.ActivityRules;
namespace Hyperglide.Platform.Tests;

public sealed class GlobalHotKeysTests
{
    private sealed class FakeHotKeys : IHotKeySystem
    {
        public readonly ConcurrentDictionary<int, HotKeyCombo> Registered = [];
        public readonly HashSet<HotKeyCombo> Taken = [];
        private volatile HashSet<int> down = [];
        public string? Letter;
        public string Typed = "";
        public bool Agent;
        public bool Register(int id, HotKeyCombo combo) => !Taken.Contains(combo) && !Registered.Values.Contains(combo) && Registered.TryAdd(id, combo);
        public void Unregister(int id) => Registered.TryRemove(id, out _);
        public bool IsDown(int virtualKey) => down.Contains(virtualKey);
        public string? AltGrText(HotKeyCombo combo) => Letter;
        public void TypeText(string text) => Typed += text;
        public bool AgentPressed(int virtualKey) => Agent;
        public void Hold(params int[] keys) => down = [.. keys];
    }
    private const int Ctrl = 0x11, Alt = 0x12, AltGr = 0xA5, Space = 0x20;
    private readonly FakeHotKeys system = new();
    private readonly List<string> calls = [];
    /// <summary>xunit gives every test method a context that posts to the thread pool, set after the constructor ran; without one
    /// callbacks come at once.</summary>
    private GlobalHotKeys Create()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        return new(system);
    }
    private static void Press(GlobalHotKeys keys, int id) => keys.Invoke(() => { keys.Pressed(id); return true; }); // On the thread Windows would call.
    private string? Set(GlobalHotKeys keys, ShortcutRole role, HotKeyCombo? combo, string name = "") => keys.Set(role, combo, () => calls.Add(name + "down"), () => calls.Add(name + "up"));

    [Fact] public void APressAndItsReleaseAreReportedOnce()
    {
        using var keys = Create();
        Assert.Null(Set(keys, ShortcutRole.Glide, HotKeyCombo.ControlAltSpace));
        system.Hold(Ctrl, Alt, Space);
        Press(keys, 1);
        Press(keys, 1);
        keys.Invoke(() => { keys.CheckReleased(); return true; });
        Assert.Equal(["down"], calls);
        system.Hold(Ctrl, Space); // Letting go of any part of it ends the hold.
        keys.Invoke(() => { keys.CheckReleased(); return true; });
        keys.Invoke(() => { keys.CheckReleased(); return true; });
        Assert.Equal(["down", "up"], calls);
    }

    [Fact] public void ATakenCombinationKeepsTheOldOne()
    {
        using var keys = Create();
        Set(keys, ShortcutRole.Glide, HotKeyCombo.ControlAltSpace);
        var taken = new HotKeyCombo('G', KeyModifiers.Control | KeyModifiers.Alt);
        system.Taken.Add(taken);
        Assert.Equal(L10n.Format("shortcut.error.taken_kept", taken.DisplayName, HotKeyCombo.ControlAltSpace.DisplayName), Set(keys, ShortcutRole.Glide, taken));
        Assert.Equal(HotKeyCombo.ControlAltSpace, Assert.Single(system.Registered).Value);
        Assert.Equal(L10n.Format("shortcut.error.taken_pick", taken.DisplayName), Set(keys, ShortcutRole.Conversation, taken));
        Assert.Equal(L10n.Format("shortcut.error.clash", HotKeyCombo.ControlAltSpace.DisplayName, ProductName.Display), Set(keys, ShortcutRole.AstraClip, HotKeyCombo.ControlAltSpace));
        Assert.NotNull(Set(keys, ShortcutRole.Glide, null));
        Assert.Single(system.Registered);
    }

    [Fact] public void ClearingAndSuspendingFreeTheKeys()
    {
        using var keys = Create();
        Set(keys, ShortcutRole.Glide, HotKeyCombo.ControlAltSpace);
        Set(keys, ShortcutRole.Conversation, HotKeyCombo.ControlAltD);
        Assert.Null(Set(keys, ShortcutRole.Conversation, null));
        Assert.Single(system.Registered);
        keys.Suspended = true;
        Assert.Empty(system.Registered);
        Assert.Null(Set(keys, ShortcutRole.AstraClip, HotKeyCombo.ControlAltV)); // Recorded in settings meanwhile.
        Assert.Empty(system.Registered);
        keys.Suspended = false;
        Assert.Equal(2, system.Registered.Count);
        keys.Dispose();
        Assert.Empty(system.Registered);
    }

    [Fact] public void AltGrTypesItsLetterInsteadOfTheShortcut()
    {
        using var keys = Create();
        Set(keys, ShortcutRole.AstraClip, new('A', KeyModifiers.Control | KeyModifiers.Alt));
        system.Letter = "ą";
        system.Hold(Ctrl, Alt, AltGr, 'A');
        Press(keys, 3);
        Assert.Empty(calls);
        Assert.Equal("ą", system.Typed);
        system.Hold(Ctrl, Alt, 'A'); // The left Alt with Ctrl is the shortcut.
        Press(keys, 3);
        Assert.Equal(["down"], calls);
    }

    [Fact] public void TheAgentsOwnKeysAreNotTheUsersShortcut()
    {
        using var keys = Create();
        Set(keys, ShortcutRole.Glide, HotKeyCombo.ControlAltSpace);
        system.Agent = true;
        Press(keys, 1);
        Assert.Empty(calls);
    }
}

public sealed class UserActivityTests
{
    private static UserInput E(UserInputKind kind, double at, double x = 0, int key = 0, bool own = false) => new(kind, new(x, 0), key, own, at);
    private const int Esc = (int)VIRTUAL_KEY.VK_ESCAPE;

    [Fact] public void SmallMovesAreNoTakeover()
    {
        var rules = new ActivityRules();
        Assert.Equal(Signal.None, rules.Handle(E(UserInputKind.Move, 0, 100)));
        Assert.Equal(Signal.None, rules.Handle(E(UserInputKind.Move, 0.1, 103)));
        Assert.Equal(Signal.None, rules.Handle(E(UserInputKind.Move, 1, 106))); // The first one is forgotten by now.
        Assert.Equal(Signal.Activity, rules.Handle(E(UserInputKind.Move, 1.1, 109)));
        rules.AgentMoved(new(500, 0));
        Assert.Equal(Signal.None, rules.Handle(E(UserInputKind.Move, 5, 502))); // A nudge after the agent's own glide.
    }

    [Fact] public void ClicksWheelAndKeysTakeOverExceptInOwnWindows()
    {
        var rules = new ActivityRules();
        foreach (var kind in new[] { UserInputKind.Button, UserInputKind.Wheel, UserInputKind.KeyDown })
        {
            Assert.Equal(Signal.Activity, rules.Handle(E(kind, 1, key: 'A')));
            Assert.Equal(Signal.None, rules.Handle(E(kind, 1, key: 'A', own: true)));
        }
        Assert.Equal(Signal.None, rules.Handle(E(UserInputKind.KeyUp, 1, key: 'A')));
    }

    [Fact] public void TwoQuickEscapesStopEverything()
    {
        var rules = new ActivityRules();
        Signal Press(double at) { var s = rules.Handle(E(UserInputKind.KeyDown, at, key: Esc, own: true)); rules.Handle(E(UserInputKind.KeyUp, at + 0.05, key: Esc)); return s; }
        Assert.Equal(Signal.Escape, Press(1));
        Assert.Equal(Signal.Escape | Signal.DoubleEscape, Press(1.8));
        Assert.Equal(Signal.Escape, Press(2.2)); // A third one starts over.
        Assert.Equal(Signal.Escape, Press(4));
        rules.Handle(E(UserInputKind.KeyDown, 10, key: Esc));
        Assert.Equal(Signal.None, rules.Handle(E(UserInputKind.KeyDown, 10.5, key: Esc))); // Autorepeat.
    }

    [Fact] public void ATakeoverIsReportedOnlyWhileTheAgentWorks()
    {
        using var monitor = new UserActivityMonitor();
        int takeovers = 0, pointers = 0;
        monitor.OnUserTakeover = () => takeovers++;
        monitor.OnPointerMoved = _ => pointers++;
        monitor.Received(E(UserInputKind.Button, 1));
        Assert.Equal(0, takeovers);
        monitor.AgentActive = true;
        monitor.Received(E(UserInputKind.Button, 2));
        monitor.Received(E(UserInputKind.Button, 2.1));
        Assert.Equal(1, takeovers);
        for (int i = 0; i < 100; i++) monitor.Received(E(UserInputKind.Move, 3 + i / 1000.0, i)); // 1000 Hz mouse, 100 ms.
        Assert.InRange(pointers, 2, 5);
    }
}

public sealed class StorageTests : IDisposable
{
    private readonly string key = $@"Software\HyperglideTest-{Guid.NewGuid():N}";
    private readonly string secret = $"test-{Guid.NewGuid():N}";
    public void Dispose() { Registry.CurrentUser.DeleteSubKeyTree(key, false); new CredentialStore().Delete(secret); }

    // A key of the test's own, never Windows' Run key.
    [Fact] public void StartWithWindowsFollowsTheRunKeyAndTaskManager()
    {
        using var root = Registry.CurrentUser.CreateSubKey(key);
        using var approved = root.CreateSubKey(@"x\Explorer\StartupApproved\Run");
        var item = new LoginItem(root, @"x\", "\"C:\\h.exe\" --login");
        Assert.False(item.IsEnabled);
        item.IsEnabled = true;
        Assert.True(item.IsEnabled);
        approved.SetValue(ProductName.Display, new byte[] { 3, 0, 0, 0 }); // Switched off in Task Manager.
        Assert.False(item.IsEnabled);
        item.IsEnabled = true;
        Assert.True(item.IsEnabled);
        Assert.False(new LoginItem(root, @"x\", "\"C:\\old.exe\" --login").IsEnabled);
        item.IsEnabled = false;
        item.IsEnabled = false;
        Assert.False(item.IsEnabled);
    }

    [Fact] public void ASecretIsKeptReplacedAndDeleted()
    {
        var store = new CredentialStore();
        Assert.Null(store.Read(secret));
        store.Write(secret, "zażółć");
        store.Write(secret, "gęślą");
        Assert.Equal("gęślą", store.Read(secret));
        var error = Assert.Throws<ArgumentException>(() => store.Write(secret, new('x', 2561)));
        Assert.DoesNotContain("xxx", error.Message);
        store.Delete(secret);
        store.Delete(secret);
        Assert.Null(store.Read(secret));
    }

    [Fact] public void BothLanguagesHaveTheSameStrings()
    {
        string folder = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(folder, "src", "Hyperglide.Platform"))) folder = Path.GetDirectoryName(folder)!;
        Dictionary<string, string> Read(string l) => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(folder, "src", "Hyperglide.Platform", "Strings", $"platform.{l}.json")))!;
        var (en, pl) = (Read("en"), Read("pl"));
        Assert.Equal(en.Keys.Order(), pl.Keys.Order());
        foreach (var k in en.Keys) Assert.Equal(en[k].Contains("{0}"), pl[k].Contains("{0}"));
    }

    /// <summary>The time in events starts again at 0 after 49.7 days without a restart.</summary>
    [Theory, InlineData(5000u, 5010, 5.0), InlineData(5000u, 4_294_967_296L + 5010, 4_294_972.296), InlineData(4_294_967_290u, 4_294_967_296L + 10, 4_294_967.29), InlineData(5020u, 5010, 5.02)]
    public void EventTimesGoOnAfterFortyNineDays(uint time, long now, double seconds) => Assert.Equal(seconds, UserActivityMonitor.Seconds(time, now), 6);
}
