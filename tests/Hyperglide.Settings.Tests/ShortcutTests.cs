using System.Windows.Input;
using Hyperglide.Settings.Sections;
using Hyperglide.Settings.Testing;
namespace Hyperglide.Settings.Tests;

public class ShortcutTests
{
    private const KeyModifiers CA = KeyModifiers.Control | KeyModifiers.Alt;
    private static readonly HotKeyCombo G = new('G', CA);

    [Fact] public void TheClipShortcutIsHeldOnlyWhileClipsAreUsed() => Ui.Run(b =>
    {
        Assert.Empty(b.Shortcuts.Start());
        Assert.Equal([ShortcutRole.Glide, ShortcutRole.Conversation, ShortcutRole.Mute, ShortcutRole.Halt], b.HotKeys.Held.Keys);
        b.Settings.AstraClipConsent = true; b.Settings.Model = AppSettings.AstraClipModelId;
        Assert.Equal(HotKeyCombo.ControlAltV, b.HotKeys.Held[ShortcutRole.AstraClip]);
        b.Settings.Model = "sonnet";
        Assert.False(b.HotKeys.Held.ContainsKey(ShortcutRole.AstraClip));
    });
    [Fact] public void ATakenShortcutKeepsTheWorkingOneAndSaysWhy() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        b.HotKeys.Taken.Add(G);
        var problem = b.Shortcuts.Change(ShortcutRole.Glide, G);
        Assert.Contains(HotKeyCombo.ControlAltSpace.DisplayName, problem);
        Assert.Equal(problem, b.Shortcuts.Problems[ShortcutRole.Glide]);
        Assert.Equal((HotKeyCombo.ControlAltSpace, HotKeyCombo.ControlAltSpace), (b.HotKeys.Held[ShortcutRole.Glide], b.Settings.HotKey(ShortcutRole.Glide)));
        b.HotKeys.Taken.Clear();
        Assert.Null(b.Shortcuts.Change(ShortcutRole.Glide, G));
        Assert.Empty(b.Shortcuts.Problems);
        Assert.Equal((G, G), (b.HotKeys.Held[ShortcutRole.Glide], b.Settings.HotKey(ShortcutRole.Glide)));
    });
    [Fact] public void TwoShortcutsAreNeverTheSame() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        Assert.NotNull(b.Shortcuts.Change(ShortcutRole.Conversation, HotKeyCombo.ControlAltSpace));
        Assert.NotNull(b.Shortcuts.Change(ShortcutRole.AstraClip, HotKeyCombo.ControlAltD)); // Also while the clip one isn't held.
        Assert.Equal(HotKeyCombo.ControlAltD, b.Settings.HotKey(ShortcutRole.Conversation));
    });
    [Fact] public void AClashSavedByHandLeavesTheFirstOneWorking() => Ui.Run(b =>
    {
        b.Settings.ConversationHotKeyText = b.Settings.HotKeyText;
        Assert.Contains(ShortcutRole.Conversation, b.Shortcuts.Start());
        Assert.NotNull(b.Shortcuts.Problems[ShortcutRole.Conversation]);
    });
    [Fact] public void AStartWithATakenShortcutReportsIt() => Ui.Run(b =>
    {
        b.HotKeys.Taken.Add(HotKeyCombo.ControlAltSpace);
        Assert.Equal([ShortcutRole.Glide], b.Shortcuts.Start());
        Assert.True(b.HotKeys.Held.ContainsKey(ShortcutRole.Conversation));
    });
    [Fact] public void AnInvalidShortcutIsRefusedWithoutAskingWindows() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        int calls = b.HotKeys.Calls.Count;
        Assert.NotNull(b.Shortcuts.Change(ShortcutRole.Glide, new('G', 0)));
        Assert.NotNull(b.Shortcuts.Change(ShortcutRole.Glide, new('C', KeyModifiers.Control)));
        Assert.Equal(calls, b.HotKeys.Calls.Count);
    });
    [Fact] public void OnlyTheMainShortcutCannotBeSwitchedOff() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        Assert.NotNull(b.Shortcuts.Change(ShortcutRole.Glide, null));
        Assert.Null(b.Shortcuts.Change(ShortcutRole.Conversation, null));
        Assert.Null(b.Settings.HotKey(ShortcutRole.Conversation));
        Assert.Equal([ShortcutRole.Glide, ShortcutRole.Mute, ShortcutRole.Halt], b.HotKeys.Held.Keys);
    });
    [Fact] public void AClipShortcutChangedWhileUnusedIsTakenLater() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        Assert.Null(b.Shortcuts.Change(ShortcutRole.AstraClip, G));
        Assert.False(b.HotKeys.Held.ContainsKey(ShortcutRole.AstraClip));
        b.Settings.AstraClipConsent = true; b.Settings.Model = AppSettings.AstraClipModelId;
        Assert.Equal(G, b.HotKeys.Held[ShortcutRole.AstraClip]);
    });
    [Fact] public void PressesReachTheirHandlers() => Ui.Run(b =>
    {
        int down = 0; ShortcutRole? pressed = null;
        b.Shortcuts.SetHandlers(ShortcutRole.Glide, () => down++, () => { });
        b.Shortcuts.Pressed += r => pressed = r;
        b.Shortcuts.Start();
        b.HotKeys.Down[ShortcutRole.Glide]();
        Assert.Equal((1, (ShortcutRole?)ShortcutRole.Glide), (down, pressed));
    });

    // ---- The recorder

    [Fact] public void ShortcutsAreSuspendedOnlyWhileOneIsRecorded() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        b.Shortcuts.BeginRecording(ShortcutRole.Glide);
        Assert.True(b.HotKeys.Suspended);
        b.Shortcuts.BeginRecording(ShortcutRole.Conversation); // Another row takes over.
        Assert.Equal((ShortcutRole?)ShortcutRole.Conversation, b.Shortcuts.RecordingRole);
        ShortcutRow.Handle(b.Shortcuts, Key.LeftCtrl, KeyModifiers.Control);
        Assert.Equal(KeyModifiers.Control, b.Shortcuts.HeldModifiers);
        ShortcutRow.Handle(b.Shortcuts, Key.Escape, default);
        Assert.False(b.HotKeys.Suspended || b.Shortcuts.IsRecording);
        Assert.Equal(HotKeyCombo.ControlAltD, b.Settings.HotKey(ShortcutRole.Conversation));
    });
    [Fact] public void ARecordedCombinationIsSaved() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        b.Shortcuts.BeginRecording(ShortcutRole.Glide);
        ShortcutRow.Handle(b.Shortcuts, Key.G, KeyModifiers.Control | KeyModifiers.Alt);
        Assert.Equal(G, b.Settings.HotKey(ShortcutRole.Glide));
        Assert.False(b.HotKeys.Suspended);
    });
    [Fact] public void DeleteClearsTheOthersButNotTheMainOne() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        b.Shortcuts.BeginRecording(ShortcutRole.Conversation);
        ShortcutRow.Handle(b.Shortcuts, Key.Delete, default);
        Assert.Null(b.Settings.HotKey(ShortcutRole.Conversation));
        b.Shortcuts.BeginRecording(ShortcutRole.Glide);
        ShortcutRow.Handle(b.Shortcuts, Key.Delete, default);
        Assert.Equal(HotKeyCombo.ControlAltSpace, b.Settings.HotKey(ShortcutRole.Glide));
    });

    // ---- Astra's summary

    [Fact] public void TheClipSummaryNamesTheOneStepThatHelps() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        var s = b.Settings;
        AstraClipSummary Now() => AstraClipSummary.Evaluate(s, b.Shortcuts);
        Assert.Equal((ClipTone.Off, (ClipFix?)ClipFix.SwitchToAstra), (Now().Tone, Now().Fix));
        s.AstraClipConsent = true;
        Assert.Equal((ClipTone.NeedsSwitch, (ClipFix?)ClipFix.SwitchToAstra), (Now().Tone, Now().Fix));
        s.Model = AppSettings.AstraClipModelId; s.ScreenshotPolicy = ScreenshotPolicy.Never;
        Assert.Equal((ClipTone.Blocked, (ClipFix?)ClipFix.EnableScreenshots), (Now().Tone, Now().Fix));
        s.ScreenshotPolicy = ScreenshotPolicy.Auto; s.SetImageMode(ProviderImageMode.Never, Backends.ModelPreset.Codex);
        Assert.Equal((ClipFix?)ClipFix.EnableCodexImages, Now().Fix);
        s.SetImageMode(ProviderImageMode.Automatic, Backends.ModelPreset.Codex); s.SetHotKey(ShortcutRole.AstraClip, null);
        Assert.Equal((ClipFix?)ClipFix.OpenShortcuts, Now().Fix);
        s.SetHotKey(ShortcutRole.AstraClip, HotKeyCombo.ControlAltV);
        Assert.Equal((ClipTone.Ready, null), (Now().Tone, Now().Fix));
        Assert.Contains("10 s", Now().Detail);
        Assert.All(AstraClipCheck.Evaluate(s, b.Shortcuts), c => Assert.True(c.IsMet));
    });
    [Fact] public void AChosenClipShortcutIsNoProblemBeforeClipsAreUsed() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        bool Met() => AstraClipCheck.Evaluate(b.Settings, b.Shortcuts).Single(c => c.Kind == ClipCheckKind.Shortcut).IsMet;
        Assert.True(Met());
        b.HotKeys.Taken.Add(HotKeyCombo.ControlAltV);
        b.Settings.AstraClipConsent = true; b.Settings.Model = AppSettings.AstraClipModelId;
        Assert.False(Met());
    });
}
