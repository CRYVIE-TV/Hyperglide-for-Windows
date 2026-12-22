namespace Hyperglide.Core.Tests;

public class KeyCodesTests
{
    [Theory]
    [InlineData("enter", "return"), InlineData("Return", "return"), InlineData("esc", "escape"), InlineData("backspace", "backspace"), InlineData("del", "delete")]
    [InlineData("pgdn", "pagedown"), InlineData("plus", "="), InlineData("F12", "f12"), InlineData("hyper", null), InlineData("apps", "contextmenu")]
    public void CanonicalKeys(string raw, string? canonical) => Assert.Equal(canonical, KeyCodes.CanonicalKey(raw));

    [Theory]
    [InlineData("a", 0x41), InlineData("7", 0x37), InlineData("return", 0x0D), InlineData("tab", 0x09), InlineData("space", 0x20), InlineData("escape", 0x1B), InlineData("left", 0x25)]
    [InlineData("f1", 0x70), InlineData("f24", 0x87), InlineData("delete", 0x2E), InlineData("backspace", 0x08), InlineData("win", 0x5B)]
    public void VirtualKeys(string key, int code) => Assert.Equal((ushort)code, KeyCodes.KeyCode(key));

    [Fact]
    public void EveryAliasAndShiftedKeyHasACode()
    {
        Assert.All(KeyCodes.Aliases.Values.Concat(KeyCodes.Shifted.Values).Concat(KeyCodes.ExtendedKeys), k => Assert.NotNull(KeyCodes.KeyCode(k)));
        Assert.Null(KeyCodes.KeyCode("nope"));
    }

    [Fact]
    public void Modifiers()
    {
        (string, KeyModifiers?)[] cases = [("Ctrl", Ctrl), ("ctl", Ctrl), ("Cmd", Ctrl), ("⌘", Ctrl), ("alt", Alt), ("option", Alt), ("win", Win), ("super", Win), ("altgr", Ctrl | Alt), ("a", null), ("fn", null)];
        foreach (var (raw, m) in cases) Assert.Equal(m, KeyCodes.Modifier(raw));
    }

    [Fact]
    public void ParseCombo()
    {
        (string, KeyCombo?)[] cases =
        [
            ("ctrl+shift+t", new(Ctrl | Shift, "t")), ("ctrl+ctrl+t", new(Ctrl, "t")), ("tab*3", new(0, "tab", 3)), ("down*500", new(0, "down", 100)), ("ctrl++", new(Ctrl | Shift, "=")),
            ("+", new(Shift, "=")), ("ctrl+?", new(Ctrl | Shift, "/")), ("*", new(Shift, "8")), ("ctrl+alt+delete", new(Ctrl | Alt, "delete")), ("Z", new(Shift, "z")), ("ctrl+C", new(Ctrl, "c")),
            ("shift+A", new(Shift, "a")), ("win", new(0, "win")), ("win+shift+s", new(Win | Shift, "s")), ("", null), ("shift", null), ("ctrl+win", null), ("ctrl+bogus", null), ("tab*0", null), ("é", null),
        ];
        foreach (var (token, expected) in cases) Assert.Equal(expected, KeyCodes.ParseCombo(token));
    }

    [Fact]
    public void KeysThatEnterText()
    {
        foreach (var token in new[] { "a", "A", "7", "?", "space", "altgr+a", "ctrl+v", "ctrl+shift+v", "win+v", "shift+insert" }) Assert.True(KeyCodes.ParseCombo(token)!.EntersText(), token);
        foreach (var token in new[] { "tab", "shift+tab", "enter", "esc", "delete", "left", "f5", "ctrl+a", "ctrl+c", "alt+a", "win+e", "insert" }) Assert.False(KeyCodes.ParseCombo(token)!.EntersText(), token);
        Assert.True(KeyCodes.ParseCombo("shift+tab")!.TabsToAnotherField());
        Assert.False(KeyCodes.ParseCombo("alt+tab")!.TabsToAnotherField());
        Assert.Equal("\n", KeyCodes.ParseCombo("enter")!.FocusMovingKey());
        Assert.Equal("\t", KeyCodes.ParseCombo("shift+tab")!.FocusMovingKey());
        Assert.Null(KeyCodes.ParseCombo("ctrl+tab")!.FocusMovingKey());
    }

    [Fact]
    public void AFailedCommandIsDescribedWithoutItsText()
    {
        foreach (var action in new[] { TypeText("synthetic"), new Set(El(4), "synthetic"), Press("s") })
        {
            Assert.DoesNotContain("synthetic", action.UiDescriptionWithoutText());
            Assert.NotEqual(action.UiActivityDescription(), action.UiDescriptionWithoutText());
        }
        foreach (var action in new[] { Click(4), Press("tab"), Press("c", Ctrl) }) Assert.Equal(action.UiActivityDescription(), action.UiDescriptionWithoutText());
        Assert.Equal("Press Ctrl+Enter", Press("return", Ctrl).UiActivityDescription());
    }
}
