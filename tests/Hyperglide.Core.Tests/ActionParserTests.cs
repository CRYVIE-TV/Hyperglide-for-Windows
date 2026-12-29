namespace Hyperglide.Core.Tests;

public class ActionParserTests
{
    private static AgentAction Act(string line) => Assert.IsType<ParseResult.Command>(ActionParser.Parse(line)).Action;
    private static void Invalid(string line, string fragment = "") => Assert.Contains(fragment, Assert.IsType<ParseResult.Invalid>(ActionParser.Parse(line)).Reason);
    private static ParseResult Cmd(AgentAction a) => new ParseResult.Command(a);
    private static ParseResult Prose(string s) => new ParseResult.Prose(s);
    private static AgentAction Mark(AnnotationKind kind, Target? target = null, RectD? rect = null, ValueList<PointD>? points = null, string? label = null, string? color = null) =>
        new Annotate(new(kind, target, rect, points, label, color));

    [Theory]
    [InlineData("nan,nan"), InlineData("inf,5"), InlineData("5,-inf"), InlineData("1e20,5"), InlineData("5, 1e20"), InlineData("@nan,5")]
    public void ImpossibleCoordinatesAreInvalid(string point) => Invalid("click " + point);

    [Theory]
    [InlineData("click #3"), InlineData("tap #3"), InlineData("leftclick #3"), InlineData("left-click #3"), InlineData("left_click #3"), InlineData("CLICK #3")]
    [InlineData("Click: #3"), InlineData("click #3."), InlineData("click [3]"), InlineData("click #3 \"Send\"")]
    [InlineData("- click #3"), InlineData("* click #3"), InlineData("• click #3"), InlineData("1. click #3"), InlineData("12) click #3"), InlineData("`click #3`"), InlineData("  - `click #3`")]
    public void ClickForms(string line) => Assert.Equal(Click(3), Act(line));

    [Fact]
    public void ClickPoints()
    {
        foreach (var line in new[] { "click 640,400", "click @640,400", "click (640, 400)", "click 640, 400" }) Assert.Equal(Click(At(640, 400)), Act(line));
        Assert.Equal(Click(At(-20, 640.4)), Act("click -20,640.4")); // Displays left of the main one.
    }

    [Fact]
    public void ClickVariantsAndModifiers()
    {
        foreach (var line in new[] { "double-click #3", "doubleclick #3", "dblclick #3", "click #3 double", "click #3 twice" }) Assert.Equal(Click(El(3), count: 2), Act(line));
        foreach (var line in new[] { "triple-click #3", "click #3 triple" }) Assert.Equal(Click(El(3), count: 3), Act(line));
        foreach (var line in new[] { "right-click #3", "rightclick #3", "click #3 right" }) Assert.Equal(Click(El(3), MouseButton.Right), Act(line));
        Assert.Equal(Click(El(3), MouseButton.Middle), Act("middleclick #3"));
        Assert.Equal(Click(El(3), mods: Ctrl), Act("click #3 ctrl"));
        Assert.Equal(Click(El(3), mods: Ctrl), Act("click #3 cmd"));
        Assert.Equal(Click(El(3), mods: Shift), Act("click #3 with shift"));
        Assert.Equal(Click(El(3), mods: Ctrl | Shift), Act("click #3 ctrl+shift"));
        Assert.Equal(Click(El(3), count: 2, mods: Alt), Act("click #3 double alt"));
        foreach (var line in new[] { "click", "click nowhere", "click #-1" }) Invalid(line, "target");
    }

    [Fact]
    public void MoveAndDrag()
    {
        Assert.Equal(new Move(El(4)), Act("move #4"));
        Assert.Equal(new Move(At(10, 20)), Act("hover 10,20"));
        Assert.Equal(new Drag(El(3), El(9)), Act("drag #3 #9"));
        Assert.Equal(new Drag(El(3), El(9)), Act("drag #3 to #9"));
        Assert.Equal(new Drag(At(10, 10), At(20, 20)), Act("drag 10,10 -> 20,20"));
        Invalid("move", "target");
        Invalid("drag #3", "two targets");
    }

    [Fact]
    public void ScrollForms()
    {
        (string, AgentAction)[] cases =
        [
            ("scroll down", Scrolled(5)), ("scroll down 10", Scrolled(10)), ("scroll up 3", Scrolled(-3)), ("scroll left 2", Scrolled(0, -2)), ("scroll right", Scrolled(0, 5)),
            ("scroll #5 up 3", Scrolled(-3, at: El(5))), ("scroll 640,400 down 2", Scrolled(2, at: At(640, 400))), ("scroll down by 4 lines", Scrolled(4)),
            ("scroll down 3 at #5", Scrolled(3, at: El(5))), ("scroll 7", Scrolled(7)), ("scroll -4", Scrolled(-4)), ("scroll 2 -6", Scrolled(-6, 2)),
            ("scroll up 500", Scrolled(-100)), ("swipe down 1", Scrolled(1)),
        ];
        foreach (var (line, expected) in cases) Assert.Equal(expected, Act(line));
    }

    [Theory]
    [InlineData("type \"hello\"", "hello"), InlineData("type \"apple.com\\n\"", "apple.com\n"), InlineData("type \"a\\tb\"", "a\tb")]
    [InlineData("type \"He said \\\"hi\\\"\"", "He said \"hi\""), InlineData("type \"back\\\\slash\"", "back\\slash")]
    [InlineData("type “curly quotes”", "curly quotes"), InlineData("type „low quotes“", "low quotes"), InlineData("write \"x\"", "x"), InlineData("input \"don't stop\"", "don't stop")]
    [InlineData("type hello world", "hello world"), InlineData("type   spaced   out  ", "spaced   out"), InlineData("type apple.com\\n", "apple.com\n")]
    [InlineData("type 'single quoted'", "single quoted"), InlineData("type `npm test`", "npm test"), InlineData("type it's fine", "it's fine"), InlineData("type C:\\path", "C:\\path")]
    [InlineData("Type \"hello\"", "hello"), InlineData("Type hello", "hello"), InlineData("type “Hi”", "Hi"), InlineData("type \"Hi\"\n", "Hi")]
    [InlineData("type \"C:\\new\\table\"", "C:\\new\\table"), InlineData("type \"C:\\new\\n\"", "C:\\new\n"), InlineData("type \"C:\\\\new\"", "C:\\new"), InlineData("type \"C:\\temp\\\"", "C:\\temp\\")]
    [InlineData("type \"echo \"hi\" there\"", "echo \"hi\" there")]
    public void Typing(string line, string text) => Assert.Equal(TypeText(text), Act(line));

    [Fact]
    public void UnterminatedQuoteTypesNothing()
    {
        // A half-written message must not be typed (a later `key enter` would send it).
        Invalid("type \"unterminated rest", "unterminated quote: nothing was typed");
        Invalid("type \"Hi Sam,", "use \\n for line breaks");
        Invalid("set #7 \"abc", "unterminated quote");
        Invalid("type", "needs text");
        // Messages and questions stay lenient: a cut-off one does no harm.
        Assert.Equal(new Say("hello"), Act("say \"hello"));
        Assert.Equal(new Confirm("Send it?"), Act("confirm \"Send it?"));
        Assert.Equal(new Open("Notepad"), Act("open \"Notepad"));
    }

    [Fact]
    public void CapitalizedSentencesAreProse()
    {
        foreach (var line in new[] { "Type the query into search", "Write a haiku.", "Open the settings app", "Go to the Downloads folder.", "Sure! Opening Edge now.", "Okay." })
            Assert.Equal(Prose(line), ActionParser.Parse(line));
        Assert.Equal(new Open("Task Manager"), Act("Open Task Manager"));
        Assert.Equal(new Open("the settings"), Act("open the settings")); // Lowercase is still a command.
    }

    [Fact]
    public void SetForms()
    {
        Assert.Equal(new Set(El(7), "hello"), Act("set #7 \"hello\""));
        Assert.Equal(new Set(El(7), "hello"), Act("set #7 to \"hello\""));
        Assert.Equal(new Set(El(7), "hello world"), Act("set #7 = hello world"));
        Assert.Equal(new Set(El(2), "a"), Act("fill #2 \"a\""));
        Assert.Equal(new Set(El(7), ""), Act("set #7"));
        Invalid("set \"hello\"", "target");
    }

    [Fact]
    public void KeyForms()
    {
        (string, AgentAction)[] cases =
        [
            ("key ctrl+shift+t", Press("t", Ctrl | Shift)), ("key Ctrl+Shift+T", Press("t", Ctrl | Shift)), ("key tab*3", Keys(new KeyCombo(0, "tab", 3))),
            ("key ctrl++", Press("=", Ctrl | Shift)), ("key ctrl+?", Press("/", Ctrl | Shift)), ("key ctrl+,", Press(",", Ctrl)), ("key A", Press("a", Shift)),
            ("key ctrl+A", Press("a", Ctrl)), ("key enter", Press("return")), ("press esc", Press("escape")), ("key win", Press("win")), ("key win+e", Press("e", Win)),
            ("key ctrl+l, enter", Keys(new(Ctrl, "l"), new(0, "return"))), ("key tab then tab and enter", Keys(new(0, "tab"), new(0, "tab"), new(0, "return"))),
            ("key \"ctrl+s\"", Press("s", Ctrl)), ("hotkey ctrl+alt+f5", Press("f5", Ctrl | Alt)), ("key down*10", Keys(new KeyCombo(0, "down", 10))), ("key alt+f4", Press("f4", Alt)),
        ];
        foreach (var (line, expected) in cases) Assert.Equal(expected, Act(line));
        foreach (var line in new[] { "key blah", "key ctrl+shift", "key hyper+t" }) Invalid(line, "unknown key");
        Invalid("key", "at least one key");
    }

    [Fact]
    public void OpenAndWait()
    {
        Assert.Equal(new Open("Notepad"), Act("open \"Notepad\""));
        Assert.Equal(new Open("Notepad"), Act("launch app Notepad"));
        Assert.Equal(new Open("https://apple.com/mac"), Act("open https://apple.com/mac"));
        Assert.Equal(new Open("apple.com"), Act("go to apple.com"));
        Invalid("open", "app name");
        (string, int)[] waits =
        [
            ("wait 500", 500), ("wait 300ms", 300), ("wait 2s", 2000), ("wait 1.5 s", 1500), ("wait", 500), ("sleep 60s", 15_000), ("wait 1e30", 15_000), ("wait 1e30s", 15_000),
            ("wait 99999999999999999999", 15_000), ("wait 1e308s", 15_000), ("wait inf", 500), ("wait nan", 500), ("wait -inf", 500), ("wait infinity", 500),
        ];
        foreach (var (line, ms) in waits) Assert.Equal(new Wait(ms), Act(line));
    }

    [Fact]
    public void LookSayConfirmDone()
    {
        Assert.Equal(new Look(false), Act("look"));
        Assert.Equal(new Look(true), Act("look screenshot"));
        Assert.Equal(new Look(false, "mute microphone"), Act("find \"mute microphone\""));
        Assert.Equal(new Look(true), Act("screenshot"));
        Assert.Equal(new Say("Hi there"), Act("say \"Hi there\""));
        Assert.Equal(new Say("hello there"), Act("say hello there"));
        Assert.Null(ActionParser.Parse("say"));
        Assert.Equal(new Confirm("Send the email?"), Act("confirm \"Send the email?\""));
        Assert.Equal(new Confirm("Continue?"), Act("confirm"));
        foreach (var line in new[] { "done", "Done.", "DONE!", "finish", "completed" }) Assert.Equal(new Done(), Act(line));
        Assert.Equal(new ClearAnnotations(), Act("clear"));
    }

    [Fact]
    public void Annotations()
    {
        var rect = new RectD(10, 20, 300, 200);
        ValueList<PointD> points = [new(100, 100), new(200, 150), new(300, 100)];
        (string, AgentAction)[] cases =
        [
            ("circle #4 \"here\" red", Mark(AnnotationKind.Circle, El(4), label: "here", color: "red")), ("arrow #4 \"Click\"", Mark(AnnotationKind.Arrow, El(4), label: "Click")),
            ("point-to 100,200", Mark(AnnotationKind.Arrow, At(100, 200))), ("highlight #3 #FF8800", Mark(AnnotationKind.Highlight, El(3), color: "#ff8800")),
            ("circle #2 in blue labeled Save", Mark(AnnotationKind.Circle, El(2), label: "Save", color: "blue")),
            ("box 10,20,300,200", Mark(AnnotationKind.Box, rect: rect)), ("box 10, 20, 300, 200 \"Area\"", Mark(AnnotationKind.Box, rect: rect, label: "Area")),
            ("box (10,20,300,200) green", Mark(AnnotationKind.Box, rect: rect, color: "green")), ("highlight 10,20,300,200", Mark(AnnotationKind.Highlight, rect: rect)),
            ("box #3", Mark(AnnotationKind.Box, El(3))), ("circle 100,100", Mark(AnnotationKind.Circle, At(100, 100))), // Two numbers are a point.
            ("note \"Click here\" #12", Mark(AnnotationKind.Note, El(12), label: "Click here")), ("note #12 \"Click here\"", Mark(AnnotationKind.Note, El(12), label: "Click here")),
            ("note 640,400 \"Text\" blue", Mark(AnnotationKind.Note, At(640, 400), label: "Text", color: "blue")), ("note \"Free floating\"", Mark(AnnotationKind.Note, label: "Free floating")),
            ("note #3 loose words here", Mark(AnnotationKind.Note, El(3), label: "loose words here")),
            ("draw 100,100 200,150 300,100", Mark(AnnotationKind.Path, points: points)), ("draw 100,100 -> 200,150 -> 300,100 red", Mark(AnnotationKind.Path, points: points, color: "red")),
        ];
        foreach (var (line, expected) in cases) Assert.Equal(expected, Act(line));
        Invalid("circle", "target");
        Invalid("note", "needs text");
        Invalid("draw 100,100", "two points");
    }

    [Theory]
    [InlineData("```"), InlineData("```text"), InlineData(""), InlineData("   "), InlineData("// comment"), InlineData("#"), InlineData("# Heading")]
    public void SkippedLines(string line) => Assert.Null(ActionParser.Parse(line));

    [Fact]
    public void UnknownCommands() { foreach (var line in new[] { "frobnicate", "#12", "42" }) Invalid(line, "unknown command"); }

    [Fact]
    public void ToolCallMarkupIsUnwrapped()
    {
        Assert.Null(ActionParser.Parse("<｜DSML｜function_calls>"));
        Assert.Equal(Click(3), Act("<｜DSML｜invoke name=\"click #3\">"));
    }

    // ---- Streaming

    private static List<string> Chunks(string text, int size) => [.. Enumerable.Range(0, (text.Length + size - 1) / size).Select(i => text.Substring(i * size, Math.Min(size, text.Length - i * size)))];

    [Fact]
    public void StreamingInAnyChunks()
    {
        const string reply = "- click #1\n```\nscroll down 3\r\nsay \"Done with that\"\n\ndone\n";
        ParseResult[] expected = [Cmd(Click(1)), Cmd(Scrolled(3)), Cmd(new Say("Done with that")), Cmd(new Done())];
        foreach (int size in new[] { 1, 2, 3, 5, 7, 11, 64 })
        {
            var parser = new StreamingActionParser();
            Assert.Equal(expected, Chunks(reply, size).SelectMany(parser.Feed).Concat(parser.Finish()).ToArray());
        }
    }

    [Fact]
    public void TheLastLineWaitsForItsEnd()
    {
        var parser = new StreamingActionParser();
        Assert.Equal(2, "key ctrl+s\nlook\ndone".SelectMany(c => parser.Feed(c.ToString())).Count());
        Assert.Equal("done", parser.Pending);
        Assert.Equal([Cmd(new Done())], parser.Finish());
        Assert.Equal("", parser.Pending);
        Assert.Empty(parser.Finish());
        Assert.Empty(parser.Feed("click #"));
        parser.Reset();
        Assert.Equal([Cmd(new Done())], parser.Feed("done\n"));
    }

    [Fact]
    public void CrlfSplitAcrossDeltas()
    {
        var parser = new StreamingActionParser();
        Assert.Equal([Cmd(Click(1))], parser.Feed("click #1\r"));
        Assert.Equal([Cmd(Click(2))], parser.Feed("\nclick #2\r\n"));
        Assert.Empty(parser.Finish());
    }

    private static List<ParserEvent> Stream(IEnumerable<string> chunks, bool finish = true)
    {
        var parser = new StreamingActionParser();
        var events = chunks.SelectMany(parser.Stream).ToList();
        if (finish) events.AddRange(parser.FinishStream());
        return events;
    }

    /// <summary>The deltas before each result, joined.</summary>
    private static List<string> Said(IEnumerable<ParserEvent> events)
    {
        var texts = new List<string>();
        var open = "";
        foreach (var e in events)
            switch (e)
            {
                case ParserEvent.SayDelta d: open += d.Text; break;
                case ParserEvent.SayDropped: open = ""; break;
                default: if (open.Length > 0) texts.Add(open); open = ""; break;
            }
        if (open.Length > 0) texts.Add(open);
        return texts;
    }

    private static ParserEvent Delta(string s) => new ParserEvent.SayDelta(s);
    private static ParserEvent Result(AgentAction a) => new ParserEvent.Result(Cmd(a));

    [Fact]
    public void ASayComesOutCharacterByCharacter()
    {
        var chunks = "say \"Ala ma kota\"".Select(c => c.ToString()).ToList();
        ParserEvent[] deltas = [.. new[] { "A", "l", "a", " m", "a", " k", "o", "t", "a" }.Select(Delta)]; // A space comes with the character after it.
        Assert.Equal(deltas, Stream(chunks, false));
        Assert.Equal([.. deltas, Result(new Say("Ala ma kota"))], Stream([.. chunks, "\n"]));
    }

    [Fact]
    public void AnEscapeSplitBetweenChunksComesOutDecoded()
    {
        Assert.Equal([Delta("a"), Delta("\"b"), Delta("\\c"), Delta("\nd"), Result(new Say("a\"b\\c\nd"))], Stream(["say \"a\\", "\"b\\", "\\c\\", "nd", "\"\n"]));
        Assert.Equal([Delta("a"), Delta("\\"), Result(new Say("a\\"))], Stream(["say \"a\\"])); // A lone backslash is text.
    }

    [Fact]
    public void PolishLettersAndEmojiComeOutWhole()
    {
        const string text = "Zażółć gęślą jaźń 👩‍💻!";
        foreach (var spelled in new[] { text, text.Normalize(System.Text.NormalizationForm.FormD) })
        {
            var events = Stream($"say \"{spelled}\"\n".Select(c => c.ToString()));
            Assert.Equal([spelled], Said(events));
            Assert.Equal(Result(new Say(spelled)), events[^1]);
        }
    }

    [Fact]
    public void SaysAndOtherCommandsAreKeptApart()
    {
        Assert.Equal([Delta("Raz."), Result(new Say("Raz.")), Delta("Dw"), Delta("a."), Result(new Say("Dwa."))], Stream(["say \"Raz.\"\nsay \"Dw", "a.\"\n"]));
        Assert.Equal([Result(Click(3)), Delta("Klik"), Delta("am"), Result(new Say("Klikam")), Result(new Done())], Stream(["click #3\nsa", "y \"Klik", "am\"\ndo", "ne"]));
        foreach (var other in new[] { "type \"say hi\"\n", "sayonara \"x\"\n", "say hello there\n", "note \"say\" #1\n" }) Assert.Empty(Said(Stream(other.Select(c => c.ToString()))));
    }

    [Fact]
    public void ASayCutOffHalfway()
    {
        Assert.Equal([Delta("Bez zam"), Delta("knięcia"), Result(new Say("Bez zamknięcia"))], Stream(["say \"Bez zam", "knięcia "]));
        var parser = new StreamingActionParser();
        Assert.Equal([Delta("Uci")], parser.Stream("say \"Uci"));
        parser.Reset();
        Assert.Equal([Delta("Od nowa")], parser.Stream("say \"Od nowa"));
        // A line that turns out to be something else takes its text back.
        Assert.Equal([Delta("a <"), Delta("DSML> b"), new ParserEvent.SayDropped()], Stream(["say \"a <", "DSML> b", "\"\n"]));
    }

    [Fact]
    public void DeltasAlwaysAddUpToTheCompleteText()
    {
        const string reply = "say \"Cześć, „Ala” \\\"ma\\\" C:\\\\kota \\q\\n\\nkoniec\"\nSay: “Dwa słowa”\r\nclick #1\nsay „Trzy“ reszta\nsay \"\"\nsay \"ogon\\";
        var whole = new StreamingActionParser();
        ParseResult[] expected = [.. whole.Feed(reply), .. whole.Finish()];
        var texts = expected.OfType<ParseResult.Command>().Select(c => c.Action).OfType<Say>().Select(s => s.Text).ToList();
        Assert.Equal(4, texts.Count);
        foreach (int size in new[] { 1, 2, 3, 4, 7, 13, 200 })
        {
            var events = Stream(Chunks(reply, size));
            Assert.Equal(texts, Said(events));
            Assert.Equal(expected, events.OfType<ParserEvent.Result>().Select(r => r.Value));
        }
    }
}
