namespace Hyperglide.Core.Tests;

/// <summary>BatchDrop, ElementTargetCheck, DoneCheck and the prompt rules that go with them.</summary>
public class LoopChecksTests
{
    private static ScreenObservation Mail(int count = 20, string app = "Mail", string title = "Inbox") => new()
    {
        AppName = app, WindowTitle = title, Canvas = Plain,
        Elements = [.. Enumerable.Range(1, count).Select(i => Element(i, $"Button {i}", frame: new(0, 30 * i, 40, 20)))],
    };

    [Fact]
    public void AFailureDropsTheRestAndNamesIt()
    {
        var drop = new BatchDrop();
        Assert.False(drop.IsDropping);
        Assert.Null(drop.TakeNote());
        drop.StartFailed("Click #1", [TypeText("x"), Press("return")]);
        Assert.True(drop.IsDropping);
        drop.Drop(new Done()); // Control commands aren't counted.
        drop.Drop(new Say("Sent!"));
        drop.StartDeclined([]); // The first reason is kept.
        Assert.Equal("skipped 3 later command(s) because “Click #1” failed; don't repeat a step that may have worked. Skipped: Type “x”; Press Enter; Sent!", drop.TakeNote());
        Assert.False(drop.IsDropping);
        Assert.Null(drop.TakeNote());
    }

    [Fact]
    public void NotesAboutDroppedCommands()
    {
        var drop = new BatchDrop();
        drop.StartFailed("Click #12", Enumerable.Repeat(TypeText(string.Concat(Enumerable.Repeat("word ", 30))), 6));
        Assert.Contains("don't repeat a step that may have worked", ObservationFormatter.Format(Mail(), [drop.TakeNote()!])); // Survives the 200-character cut.
        drop.StartFailed("Click #1", [new Confirm("Click “Send” in Mail?"), Click(9)]);
        Assert.Equal("skipped 1 later command(s) because “Click #1” failed; don't repeat a step that may have worked. Skipped: Click #9", drop.TakeNote());
        drop.StartDeclined([Click(1)]);
        Assert.Equal("skipped 1 later command(s) after the user declined", drop.TakeNote());
        drop.StartFailed("Open Mail", Enumerable.Range(1, 7).Select(Click));
        Assert.Contains("skipped 7 later command(s)", drop.TakeNote());
        drop.StartFailed("Click #1", []);
        Assert.Null(drop.TakeNote());
        drop.StartFailed("Click #1", [Click(2)]);
        drop.Reset();
        Assert.False(drop.IsDropping);
        Assert.Empty(drop.Dropped);
    }

    [Fact]
    public void OnlyUIFailuresDropTheRest()
    {
        Assert.True(BatchDrop.FailureDropsRest(Click(1)));
        Assert.True(BatchDrop.FailureDropsRest(new Open("Mail")));
        foreach (var a in new AgentAction[] { new Annotate(new(AnnotationKind.Circle, El(3), null, null, null, null)), new Say("hi"), new Wait(100) }) Assert.False(BatchDrop.FailureDropsRest(a));
    }

    [Fact]
    public void MissingIdsAreRefused()
    {
        var s = Mail(5);
        Assert.Equal("no #99 in the latest screen; use only listed ids", ElementTargetCheck.Problem(Click(99), s));
        foreach (var a in new AgentAction[] { new Drag(El(2), El(42)), Scrolled(5, at: El(8)), new Set(El(6), "hi"), new Move(El(6)) }) Assert.NotNull(ElementTargetCheck.Problem(a, s));
        foreach (var a in new AgentAction[] { Click(3), Click(At(5, 5)), new Drag(El(2), At(0, 0)), Scrolled(5), new Annotate(new(AnnotationKind.Circle, El(99), null, null, null, null)) })
            Assert.Null(ElementTargetCheck.Problem(a, s));
        Assert.Null(ElementTargetCheck.Problem(Click(99), null)); // No screen yet.
        Assert.Null(ElementTargetCheck.Problem(Click(1), Screen("Mail", null, Element(1, "Send") with { Enabled = false }))); // May turn on once text is typed.
    }

    [Fact]
    public void AnUnchangedScreenAfterACommitRefusesDone()
    {
        var screen = Mail();
        string? Refusal(AgentAction? action, ScreenObservation? after = null, bool known = true) => DoneCheck.Refusal(action, known ? ScreenFingerprint.Of(screen) : null, after ?? screen, null);
        Assert.Equal("the screen didn't change after “Click #9”", Refusal(Click(9)));
        foreach (var a in new[] { Click(El(9), MouseButton.Right), Press("return"), Press("return", Ctrl) }) Assert.NotNull(Refusal(a));
        foreach (var a in new[] { Click(At(5, 5)), new Set(El(4), "hi"), TypeText("hi"), Press("tab") }) Assert.Null(Refusal(a));
        Assert.Null(Refusal(Click(9), known: false));
        Assert.Null(Refusal(Click(9), Mail(title: "Sent")));
        Assert.Null(Refusal(Click(9), screen with { Truncated = true }));
        Assert.Null(DoneCheck.Refusal(Click(2), ScreenFingerprint.Of(Mail(5)), Mail(5), null)); // Too few elements to tell.
    }

    [Theory]
    [InlineData("Chrome", "Google Chrome", null, true), InlineData("notepad.exe", "Notepad", null, true), InlineData("Mail", "File Explorer", "explorer", true), InlineData("Mail", "Eksplorator plików", null, true)]
    [InlineData("https://x.com", "Edge", null, true), InlineData("~/a.pdf", "Edge", null, true), InlineData("github.com", "Edge", null, true), InlineData("C:\\Temp", "Edge", null, true)]
    [InlineData("Calculator", "Kalkulator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe", true), InlineData("Settings", "Ustawienia", "systemsettings", true), InlineData("Paint", "Obraz", "mspaint", true)]
    [InlineData("Mail", "Edge", "msedge", false), InlineData("Notepad", "Edge", "msedge", false), InlineData("Notepad", "Kalkulator", null, false)]
    public void AnOpenedAppMustBeInFront(string opened, string front, string? appId, bool accepted) =>
        Assert.Equal(accepted ? null : $"“{opened}” is not in front ({front} is)", DoneCheck.Refusal(new Open(opened), null, Mail(app: front) with { AppId = appId }, opened));

    [Fact]
    public void AnOpenedAppMatchesByPid()
    {
        var after = Mail(app: "Nachrichten") with { AppId = "nachrichten", Pid = 42 };
        Assert.Null(DoneCheck.Refusal(new Open("Messages"), null, after, "Messages", 42));
        Assert.NotNull(DoneCheck.Refusal(new Open("Messages"), null, after, "Messages", 7));
        Assert.NotNull(DoneCheck.Refusal(new Open("Messages"), null, after, "Messages"));
    }

    [Fact]
    public void WhatNeedsACheck()
    {
        UIElementInfo area = Element(1, "", "AXTextArea") with { Focused = true }, field = Element(1, "", "AXTextField") with { Focused = true };
        Assert.False(DoneCheck.NeedsCheck(Press("return"), null, area)); // It types a newline.
        Assert.False(DoneCheck.NeedsCheck(Press("return", Shift), null, area));
        Assert.True(DoneCheck.NeedsCheck(Press("return", Ctrl), null, area));
        Assert.True(DoneCheck.NeedsCheck(Press("return"), null, field));
        Assert.True(DoneCheck.NeedsCheck(Press("return"), null));
        Assert.True(DoneCheck.NeedsCheck(Click(1), null));
        Assert.True(DoneCheck.NeedsCheck(TypeText("x"), "Mail"));
        Assert.False(DoneCheck.NeedsCheck(TypeText("x"), "https://apple.com"));
        Assert.False(DoneCheck.NeedsCheck(Scrolled(5), null));
        Assert.False(DoneCheck.NeedsCheck(null, null));
    }

    [Fact]
    public void PromptRules()
    {
        var prompt = SystemPrompt.Base;
        foreach (var rule in new[]
        {
            "Never enter a password with any command (`type`, `set`, `key`, pasting), even if the user dictates it", "typing the password and submitting the form is the user's step, then `done`",
            "Never type payment card numbers or other secrets unless the user dictated them", "Use only ids from the latest <screen>; never guess one", "(disabled)",
            "you may still click one right after the command that enables it", "If a command fails, the rest of that reply, `done` included, is skipped", "lines after it are not run", "follows the user's language",
        }) Assert.Contains(rule, prompt);
        foreach (var mac in new[] { "macOS", "⌘", "Finder", "Safari", "Spotlight", "cmd+" }) Assert.DoesNotContain(mac, prompt);
        Assert.Contains("ALWAYS-SHORT", SystemPrompt.Build("ALWAYS-SHORT"));
        Assert.Equal(SystemPrompt.Base, SystemPrompt.Build());
        Assert.Contains("run as administrator work like any other. User Account Control prompts can't be read", SystemPrompt.Build(administratorWindows: true));
        Assert.StartsWith(SystemPrompt.Base, SystemPrompt.Build("ALWAYS-SHORT", true)); // Jarvis changes no rule, and the user's words come last.
        Assert.Contains("# Manner: Jarvis", SystemPrompt.Build("ALWAYS-SHORT", true));
        Assert.EndsWith("ALWAYS-SHORT", SystemPrompt.Build("ALWAYS-SHORT", true));
        // The example reply must be what the parser accepts.
        Assert.All(SystemPrompt.ExampleReply.Split('\n').Select(ActionParser.Parse).Where(r => r is not null), r => Assert.IsType<ParseResult.Command>(r));
    }
}
