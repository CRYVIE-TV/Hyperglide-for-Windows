using System.IO;
using Hyperglide.Core;
using System.Windows.Media.Imaging;
using Interop.UIAutomationClient;
namespace Hyperglide.Platform.Tests;

public sealed class PerceptionTests
{
    [Fact] public void ControlTypesBecomeRoles()
    {
        (UiaTraits, string, string?)[] cases =
        [
            (new(UIA_ControlTypeIds.UIA_ButtonControlTypeId), "AXButton", null), (new(UIA_ControlTypeIds.UIA_ButtonControlTypeId, Toggle: true), "AXCheckBox", "AXToggle"), (new(UIA_ControlTypeIds.UIA_ButtonControlTypeId, "switch", Toggle: true), "AXSwitch", "AXSwitch"),
            (new(UIA_ControlTypeIds.UIA_ButtonControlTypeId, AutomationId: "Close"), "AXButton", "AXCloseButton"), (new(UIA_ControlTypeIds.UIA_ButtonControlTypeId, Expandable: true), "AXPopUpButton", null),
            (new(UIA_ControlTypeIds.UIA_EditControlTypeId, Height: 24), "AXTextField", null), (new(UIA_ControlTypeIds.UIA_EditControlTypeId, Height: 200), "AXTextArea", null), (new(UIA_ControlTypeIds.UIA_EditControlTypeId, Password: true, Height: 200), "AXSecureTextField", null),
            (new(UIA_ControlTypeIds.UIA_EditControlTypeId, "searchbox"), "AXTextField", "AXSearchField"), (new(UIA_ControlTypeIds.UIA_ComboBoxControlTypeId, Value: true), "AXComboBox", null), (new(UIA_ControlTypeIds.UIA_ComboBoxControlTypeId, Value: true, ReadOnly: true), "AXPopUpButton", null),
            (new(UIA_ControlTypeIds.UIA_DocumentControlTypeId, ReadOnly: true, Web: true), "AXWebArea", null), (new(UIA_ControlTypeIds.UIA_DocumentControlTypeId), "AXTextArea", null), (new(UIA_ControlTypeIds.UIA_CustomControlTypeId, ClassName: "TermControl"), "AXTextArea", null),
            (new(UIA_ControlTypeIds.UIA_WindowControlTypeId, IsDialog: true), "AXDialog", "AXDialog"), (new(UIA_ControlTypeIds.UIA_GroupControlTypeId, "alertdialog"), "AXGroup", "AXDialog"), (new(UIA_ControlTypeIds.UIA_GroupControlTypeId), "AXGroup", null),
            (new(UIA_ControlTypeIds.UIA_GroupControlTypeId, Invoke: true, Focusable: true, Named: true), "AXButton", null), (new(UIA_ControlTypeIds.UIA_TextControlTypeId, "heading"), "AXHeading", null),
        ];
        foreach (var (traits, role, subrole) in cases) Assert.Equal((role, subrole), UiaRoles.Map(traits));
    }

    private static int keys;
    private static UiNode N(string role, string name, double x, double y, double w, double h, params UiNode[] children) => new() { Role = role, Name = name, Frame = new(x, y, w, h), Key = $"k{keys++}", Children = () => children };
    private static readonly RectD Screen = new(0, 0, 1000, 800);
    private static List<UIElementInfo> Walk(out bool truncated, params WalkRoot[] roots)
    {
        var walk = new ElementWalk(Screen, Screen, () => false);
        var result = walk.Run(roots).Select(e => e.Info).ToList();
        truncated = walk.Truncated;
        return result;
    }
    private static List<UIElementInfo> Walk(params UiNode[] children) => Walk(out _, new WalkRoot(N("AXWindow", "Main", 0, 0, 1000, 800, children), RootKind.Window));

    [Fact] public void ElementsKnowTheirPageByItsHostOnly()
    {
        var list = Walk(N("AXButton", "Reload", 0, 0, 50, 20), N("AXWebArea", "Shop", 0, 50, 900, 700, N("AXButton", "Buy", 0, 60, 50, 20) with { AutomationId = "buy" },
            N("AXWebArea", "Frame", 0, 100, 300, 300, N("AXButton", "Inside", 0, 110, 50, 20)) with { Host = "ads.example" }) with { Host = "shop.example" },
            N("AXWebArea", "Unknown", 0, 760, 900, 40, N("AXButton", "Local", 0, 770, 50, 20)));
        Assert.Equal([("Reload", null, ""), ("Buy", "shop.example", "buy"), ("Inside", "shop.example", ""), ("Local", "", "")], list.Where(e => e.Role == "AXButton").Select(e => (e.Label, e.Page, e.AutomationId)));
        Assert.Equal("shop.example", UiaClient.HostOf("https://Shop.example/kowalski?q=secret#x"));
        foreach (var a in new[] { null, "", "about:blank", "file:///C:/Users/x/a.html", "vscode-file://vscode-app/x", "not an address" }) Assert.Null(UiaClient.HostOf(a));
    }

    [Fact] public void ElementsComeInReadingOrderWithoutRepeats()
    {
        var list = Walk(N("AXButton", "Second", 300, 104, 80, 30, N("AXStaticText", "Second", 300, 104, 80, 30)), N("AXButton", "First", 100, 100, 80, 30), N("AXButton", "", 100, 10, 80, 30, N("AXStaticText", "From child", 100, 10, 80, 30)),
            N("AXStaticText", "•", 5, 5, 10, 10));
        Assert.Equal(["From child", "First", "Second"], list.Select(e => e.Label));
        Assert.Equal([1, 2, 3], list.Select(e => e.Id));
    }

    // ---- Parts of a window

    /// <summary>A chat: a long column of rows, messages, a field under them, people on the right.</summary>
    private static UiNode[] Chat(int rows, int messages) =>
    [
        N("AXGroup", "", 0, 0, 250, 800, [.. Enumerable.Range(0, rows).Select(i => N("AXButton", $"Channel {i}", 0, i * 800.0 / rows, 240, 800.0 / rows))]),
        N("AXGroup", "", 250, 0, 550, 800,
            N("AXGroup", "", 250, 0, 550, 740, [.. Enumerable.Range(0, messages).Select(i => N("AXStaticText", $"Message {i}", 260, i * 740.0 / messages, 500, 740.0 / messages))]),
            N("AXTextArea", "Write", 260, 745, 500, 50)),
        N("AXGroup", "", 800, 0, 200, 800, [.. Enumerable.Range(0, 60).Select(i => N("AXButton", $"Person {i}", 800, i * 13, 200, 13))]),
    ];
    private static ElementWalk Read(string? find, params UiNode[] children)
    {
        var walk = new ElementWalk(Screen, Screen, () => false, find is null ? null : ElementFinder.Words(find));
        walk.Run([new(N("AXWindow", "Main", 0, 0, 1000, 800, children), RootKind.Window)]);
        return walk;
    }

    [Fact] public void ALongColumnLeavesRoomForTheContent()
    {
        var walk = Read(null, Chat(300, 200));
        var list = Walk(Chat(300, 200));
        Assert.True(list.Count <= 220);
        Assert.Contains(list, e => e.Label == "Write");
        Assert.True(list.Count(e => e.Label.StartsWith("Person")) >= 50);
        // The newest are at the end, next to the field.
        Assert.True(list.Count(e => e.Label.StartsWith("Message")) >= 40);
        Assert.Contains(list, e => e.Label == "Message 199");
        Assert.DoesNotContain(list, e => e.Label == "Message 0");
        Assert.True(walk.Truncated);
        Assert.False(walk.WasCut);
        Assert.Contains(walk.LeftOut, p => p.Place == "left" && p.Controls > 100);
        Assert.Contains(walk.LeftOut, p => p.Place == "middle" && p.Texts > 100);
        Assert.Equal(300 + 200 + 1 + 60, walk.Whole.Count);
    }

    [Fact] public void FindBringsWhatDidNotFitAndNamesWhatIsScrolledAway()
    {
        var chat = Chat(300, 200);
        Assert.DoesNotContain(Walk(chat), e => e.Label == "Channel 287");
        UiNode[] more = [.. chat, N("AXScrollArea", "", 250, 0, 500, 100, N("AXButton", "Channel 287 settings", 260, 900, 100, 30), N("AXSecureTextField", "Channel 287 password", 260, 950, 100, 30))];
        var walk = new ElementWalk(Screen, Screen, () => false, ElementFinder.Words("channel 287"));
        Assert.Contains(walk.Run([new(N("AXWindow", "Main", 0, 0, 1000, 800, more), RootKind.Window)]), e => e.Info.Label == "Channel 287");
        Assert.Equal("button \"Channel 287 settings\" (below)", Assert.Single(walk.OutOfView));
    }

    [Fact] public void ABubbleThatRepeatsAControlTakesNoRoom()
    {
        var walk = Read(null, [.. Enumerable.Range(0, 215).Select(i => N("AXButton", $"Tool {i}", i % 20 * 50, i / 20 * 40, 40, 30)), .. Enumerable.Range(0, 100).Select(i => N("AXStaticText", $"Tool {i}", i * 9, 600, 8, 10)), N("AXStaticText", "Real words", 0, 700, 100, 20)]);
        Assert.Contains(Walk([.. Enumerable.Range(0, 215).Select(i => N("AXButton", $"Tool {i}", i % 20 * 50, i / 20 * 40, 40, 30)), .. Enumerable.Range(0, 100).Select(i => N("AXStaticText", $"Tool {i}", i * 9, 600, 8, 10)), N("AXStaticText", "Real words", 0, 700, 100, 20)]), e => e.Label == "Real words");
        Assert.Empty(walk.LeftOut);
    }

    [Fact] public void ADocumentFullOfControlsIsAPartOfTheWindow()
    {
        UiNode Document(params UiNode[] inside) => N("AXTextArea", "App", 0, 0, 900, 700, inside) with { IsDocument = true };
        var app = Walk(Document([.. Enumerable.Range(0, 5).Select(i => N("AXButton", $"B{i}", 0, i * 40, 80, 30)), N("AXStaticText", "Hello", 200, 200, 100, 20)]));
        Assert.Equal(["B0", "B1", "B2", "B3", "B4", "Hello"], app.Select(e => e.Label).Order());
        // A letter with a link stays one field.
        var letter = Assert.Single(Walk(Document(N("AXStaticText", "Dear all", 0, 0, 100, 20), N("AXLink", "here", 0, 40, 30, 20))));
        Assert.Equal("AXTextArea", letter.Role);
    }

    [Fact] public void ALongDocumentIsNotLookedThroughForLongerThanThereIsTime()
    {
        int read = 0;
        UiNode Level(int depth) => N("AXGroup", "", 0, 0, 10, 10) with { Children = () => { read++; return [Level(depth + 1)]; } };
        var document = Level(0) with { Role = "AXTextArea", IsDocument = true };
        Assert.Null(DocumentArea.HoldsControls(document, () => read >= 5));
        Assert.Equal(5, read);
        Assert.False(DocumentArea.HoldsControls(document, () => false));
        Assert.Null(DocumentArea.HoldsControls(document with { Children = () => throw new UiaTimeoutException(new()) }, () => false));
        read = 0;
        var walk = new ElementWalk(Screen, Screen, () => read >= 5);
        walk.Run([new(N("AXWindow", "Main", 0, 0, 1000, 800, document), RootKind.Window)]);
        Assert.True(walk.WasCut); Assert.Equal(5, read);
    }

    [Fact] public async Task OneReadingOfAPictureAtATime()
    {
        Picture Of(byte shade) => new(1, 1, [shade, shade, shade, 255]);
        var started = new List<TaskCompletionSource<List<List<(string, RectD)>>?>>();
        var reader = new PictureReader(_ => { var t = new TaskCompletionSource<List<List<(string, RectD)>>?>(); lock (started) started.Add(t); return t.Task; }, TimeSpan.FromMilliseconds(100));
        Assert.Null(await reader.ReadAsync(Of(1)));
        Assert.Null(await reader.ReadAsync(Of(2))); Assert.Null(await reader.ReadAsync(Of(1)));
        Assert.Single(started);
        started[0].SetResult([[("Late", new(0, 0, 1, 1))]]);
        Assert.Equal("Late", Assert.Single((await reader.ReadAsync(Of(1)))!).Text); // What came late still counts for the same picture.
        Assert.Single(started);
        var failed = reader.ReadAsync(Of(3));
        while (started.Count < 2) await Task.Delay(5);
        started[1].SetException(new ArgumentException());
        Assert.Null(await failed);
        _ = reader.ReadAsync(Of(3));
        while (started.Count < 3) await Task.Delay(5); // A failed one doesn't stand in the way.
    }

    [Fact] public void WhatIsScrolledAwayIsLeftOutAndTheRestIsCut()
    {
        var list = Walk(N("AXScrollArea", "", 0, 0, 500, 300, N("AXButton", "Half", 0, 280, 100, 40), N("AXButton", "Gone", 0, 400, 100, 40)), N("AXButton", "Off screen", 1200, 0, 100, 40));
        var half = Assert.Single(list);
        Assert.Equal(new RectD(0, 280, 100, 20), half.Frame);
    }

    [Fact] public void APasswordIsNeverAValue()
    {
        var field = Walk(N("AXSecureTextField", "Password", 0, 0, 100, 30) with { Value = "hunter2" }).Single();
        Assert.True(field.IsSecure);
        Assert.Null(field.Value);
    }

    [Fact] public void ADialogKeepsItsTextAndComesFirst()
    {
        var main = new WalkRoot(N("AXWindow", "Main", 0, 0, 1000, 800, [.. Enumerable.Range(0, 400).Select(i => N("AXButton", $"B{i}", i % 20 * 50, i / 20 * 40, 40, 30))]), RootKind.Window);
        var dialog = new WalkRoot(N("AXWindow", "Delete?", 300, 300, 300, 200, N("AXStaticText", "This deletes report.docx", 310, 310, 200, 20), N("AXButton", "Delete", 320, 400, 80, 30)), RootKind.Dialog, ElementLayer.Dialog);
        var list = Walk(out bool truncated, main, dialog);
        Assert.True(truncated);
        Assert.True(list.Count <= 220);
        var delete = list.Single(e => e.Label == "Delete");
        Assert.Equal(ElementLayer.Dialog, delete.Layer);
        Assert.Contains("report.docx", delete.Dialog);
        Assert.True(delete.Id < list.First(e => e.Label.StartsWith('B')).Id);
    }

    [Fact] public void AnOpenListIsAMenuAndAMenuBarABar()
    {
        var list = Walk(out _, new WalkRoot(N("AXWindow", "Main", 0, 0, 1000, 800, N("AXMenu", "", 0, 0, 1000, 20, N("AXMenuItem", "File", 0, 0, 50, 20))), RootKind.Window), new WalkRoot(N("AXList", "", 100, 100, 100, 200, N("AXRow", "Green", 100, 100, 100, 20)), RootKind.Popup, ElementLayer.Menu));
        Assert.True(list.Single(e => e.Label == "File").IsMenuBarItem);
        Assert.Equal(("AXMenuItem", ElementLayer.Menu), (list.Single(e => e.Label == "Green").Role, list.Single(e => e.Label == "Green").Layer!.Value));
    }

    [Fact] public void AnAppThatStopsAnsweringEndsTheWalk()
    {
        int asked = 0;
        UiNode Hung(int i) => N("AXGroup", "", 0, i * 10, 100, 10) with { Children = () => { asked++; throw new UiaTimeoutException(new()); } };
        var list = Walk(out bool truncated, new WalkRoot(N("AXWindow", "Main", 0, 0, 1000, 800, [N("AXButton", "OK", 0, 700, 50, 30), .. Enumerable.Range(0, 20).Select(Hung)]), RootKind.Window));
        Assert.True(truncated);
        Assert.Equal(3, asked);
        Assert.Equal("OK", Assert.Single(list).Label);
    }

    [Fact] public void LabelsAreCleanAndCutBetweenCharacters()
    {
        Assert.Equal("Save as", Roles.Clean("  \uE74E Save\r\n\tas\u200B "));
        Assert.Equal(161, Roles.Clean(new('x', 500)).Length);
        Assert.Equal("ab", Roles.Cut("ab👍🏽", 4));
        Assert.Equal("abc", Roles.Cut("abc", 3));
    }

    // ---- Pictures

    [Fact] public unsafe void ScalingAveragesAndCrops()
    {
        var pixels = new byte[4 * 4 * 4];
        for (int i = 0; i < 16; i++) pixels[i * 4 + 2] = (byte)(i % 2 * 200); // Red stripes.
        fixed (byte* p = pixels)
        {
            var half = Picture.Scale(p, 16, 4, 4, new(0, 0, 4, 4), 2, 2);
            Assert.All(Enumerable.Range(0, 4), i => Assert.Equal((0, 0, 100, 255), (half.Bgra[i * 4], half.Bgra[i * 4 + 1], half.Bgra[i * 4 + 2], half.Bgra[i * 4 + 3])));
            Assert.Equal(200, Picture.Scale(p, 16, 4, 4, new(1, 0, 1, 1), 1, 1).Bgra[2]);
        }
    }

    [Fact] public void ACropMustLieInsideAndEncodesAsJpeg()
    {
        var picture = new Picture(40, 30, [.. Enumerable.Repeat((byte)255, 40 * 30 * 4)]);
        Assert.Null(picture.Crop(30, 0, 11, 10));
        Assert.Null(picture.Crop(-1, 0, 5, 5));
        var jpeg = picture.Crop(10, 5, 20, 25)!.Encode();
        Assert.Equal([0xFF, 0xD8], jpeg[..2]);
        var frame = BitmapFrame.Create(new MemoryStream(jpeg));
        Assert.Equal((20, 25), (frame.PixelWidth, frame.PixelHeight));
    }

    [Fact] public void ButtonsSideBySideAreTwoTexts()
    {
        var parts = PictureReader.Split([("Cancel", new(0, 0, 60, 16)), ("Delete", new(140, 0, 50, 16)), ("account", new(196, 0, 60, 16))]).ToList();
        Assert.Equal(["Cancel", "Delete account"], parts.Select(p => p.Text));
        Assert.Equal(new RectD(140, 0, 116, 16), parts[1].Frame);
    }

    [Fact] public void APlaceIsTheSameWhenOnlyItsShadeChanged()
    {
        Picture Bars(int from, int background, int ink) => new(40, 20, [.. Enumerable.Range(0, 800).SelectMany(i => { byte v = (byte)(i % 40 >= from && i % 40 < from + 12 ? ink : background); return new[] { v, v, v, (byte)255 }; })]);
        Assert.True(PictureReader.LooksSame(Bars(5, 40, 220), Bars(5, 40, 220)));
        Assert.True(PictureReader.LooksSame(Bars(5, 40, 220), Bars(5, 60, 240)));
        Assert.False(PictureReader.LooksSame(Bars(5, 40, 220), Bars(22, 40, 220)));
        Assert.False(PictureReader.LooksSame(Bars(5, 40, 220), Bars(5, 40, 40)));
        Assert.NotEqual(PictureReader.Mark(Bars(5, 40, 220)), PictureReader.Mark(Bars(22, 40, 220)));
        Assert.Equal((80, 40), (Bars(5, 40, 220).Doubled().Width, Bars(5, 40, 220).Doubled().Height));
    }

    [Theory, InlineData(1.0), InlineData(2.5)] public void HdrWhiteStaysWhiteAndHighlightsClip(double white)
    {
        var tones = DisplayColor.ToneTable(white);
        byte At(double v) => tones[BitConverter.HalfToUInt16Bits((Half)(v * white))];
        Assert.Equal((0, 255, 255), (At(0), At(1), At(4)));
        Assert.InRange(At(0.2159), 127, 129); // sRGB middle gray.
        Assert.Equal(0, tones[BitConverter.HalfToUInt16Bits(Half.NaN)]);
        Assert.Equal(0, tones[BitConverter.HalfToUInt16Bits((Half)(-0.5))]);
    }

    [Fact] public void CoordinatesReachEveryPixelOfAVirtualDesktopWithNegativeOrigin()
    {
        foreach (var desktop in new[] { new RectD(-2560, -300, 6400, 2160), new RectD(0, 0, 1920, 1080), new RectD(-1080, 0, 3000, 1921) })
            for (int i = 0; i < desktop.Width; i += 7)
            {
                var p = new PointD(desktop.X + i + 0.4, desktop.Y + i % desktop.Height);
                var (x, y) = InputController.Absolute(p, desktop);
                Assert.Equal((i, (int)(i % desktop.Height)), ((int)(x * desktop.Width / 65536), (int)(y * desktop.Height / 65536))); // Windows' own formula.
            }
    }
}
