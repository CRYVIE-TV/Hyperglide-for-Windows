namespace Hyperglide.Core;

/// <summary>Result of parsing one line of the model's reply.</summary>
public abstract record ParseResult
{
    public sealed record Command(AgentAction Action) : ParseResult;
    /// <summary>Not a command: natural language the model wrote anyway. Shown to the user as text.</summary>
    public sealed record Prose(string Text) : ParseResult;
    /// <summary>Looked like a command but could not be parsed. Reported back to the model.</summary>
    public sealed record Invalid(string Line, string Reason) : ParseResult;
}

/// <summary>Parses the action language, one command per line. Lenient on purpose: list markers, backticks, curly quotes
/// and unquoted strings still parse. See SystemPrompt for the grammar the model is taught.</summary>
public static partial class ActionParser
{
    /// <summary>Why a `type` or `set` line whose quote never closes is not run. Typing the part before the line break and
    /// pressing a later `key enter` would send a half-written message.</summary>
    public const string UnterminatedQuoteReason = "unterminated quote: nothing was typed; close the quote and use \\n for line breaks";
    /// <summary>Why a line of the Shelf's own language is refused in a task: it belongs to the separate interpretation
    /// turn, where it is checked against the user's words.</summary>
    public const string ShelfCommandReason = "shelf is not a command in a task: nothing was done";

    /// <summary>DeepSeek models sometimes wrap commands in their own tool-call markup ("DSML"). Returns the command inside
    /// `invoke name="…"`, "" for the markup around it (skipped), null for any other line.</summary>
    internal static string? ToolCallMarkup(string line)
    {
        if (!line.Has("DSML") || !line.Has("<")) return null;
        const string marker = "invoke name=\"";
        int start = line.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return "";
        var payload = line[(start + marker.Length)..];
        int close = payload.IndexOf("</", StringComparison.Ordinal);
        if (close >= 0) payload = payload[..close];
        payload = payload.Trim().TrimEnd('>', '/');
        // The attribute's own closing quote: drop it when it leaves the quotes unbalanced.
        if (payload.Ends("\"") && payload.Count(c => c == '"') % 2 == 1) payload = payload[..^1];
        payload = payload.Trim();
        return payload.Has("DSML") ? "" : payload; // Never recurse into more markup.
    }

    [GeneratedRegex(@"^(?:[-*•]\s+|[0-9]{1,2}[.)]\s+)")] private static partial Regex ListMarker();

    private static ParseResult Do(AgentAction a) => new ParseResult.Command(a);

    /// <summary>Parses one line. Null for blank lines, comments and code fences.</summary>
    public static ParseResult? Parse(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0 || line.Begins("```") || line.Begins("//") || line == "#" || line.Begins("# ")) return null;
        line = ListMarker().Replace(line, "", 1);
        if (line.Length >= 2 && line[0] == '`' && line[^1] == '`') line = line[1..^1].Trim();
        if (line.Length == 0) return null;
        if (ToolCallMarkup(line) is { } markup) return markup.Length == 0 ? null : Parse(markup);

        var tokens = Tokenize(line);
        if (tokens.Count == 0) return null;
        var first = tokens[0];
        var command = first.Text.ToLowerInvariant();
        // "click:", "done." and "Done!" are still commands.
        while (command.Length > 1 && command[^1] is ':' or '.' or '!') command = command[..^1];
        var c = new ArgCursor(line, tokens.GetRange(1, tokens.Count - 1));
        ParseResult Bad(string reason) => new ParseResult.Invalid(line, reason);

        switch (command)
        {
            case "click" or "tap" or "leftclick" or "left-click" or "left_click": return ParseClick(c, line, 1, MouseButton.Left);
            case "doubleclick" or "double-click" or "double_click" or "dblclick": return ParseClick(c, line, 2, MouseButton.Left);
            case "tripleclick" or "triple-click" or "triple_click": return ParseClick(c, line, 3, MouseButton.Left);
            case "rightclick" or "right-click" or "right_click" or "contextclick": return ParseClick(c, line, 1, MouseButton.Right);
            case "middleclick" or "middle-click": return ParseClick(c, line, 1, MouseButton.Middle);

            case "move" or "hover" or "mouse" or "moveto" or "mouseto":
                return c.Target() is { } moveTo ? Do(new AgentAction.Move(moveTo)) : Bad("move needs a target like #12 or 640,400");

            case "drag" or "dragto":
                if (c.Target() is not { } from) return Bad("drag needs two targets: drag #3 #9");
                c.Skip("to", "->", "→");
                return c.Target() is { } to ? Do(new AgentAction.Drag(from, to)) : Bad("drag needs two targets: drag #3 #9");

            case "scroll" or "swipe": return ParseScroll(c);

            case "type" or "write" or "input" or "enter_text" or "typetext":
            {
                if (LooksLikeSentence(first, c, line)) return new ParseResult.Prose(line);
                // It would be typed as it stands, number and all.
                if (Regex.IsMatch(line, @"^\W*\w+:?\s+#\d+[:,]?\s+""")) return Bad("type has no target: write set #7 \"hello\", or click #7 first and then type \"hello\"");
                bool open = c.Peek() is { Quoted: true, Unterminated: true };
                if (c.TypedText() is not { Length: > 0 } text) return Bad("type needs text: type \"hello\"");
                return open ? Bad(UnterminatedQuoteReason) : Do(new AgentAction.Type(text));
            }

            case "set" or "fill" or "replace" or "settext":
            {
                if (c.Target() is not { } target) return Bad("set needs a target and text: set #7 \"hello\"");
                c.Skip("to", "=");
                bool open = c.Peek() is { Quoted: true, Unterminated: true };
                var text = c.TypedText() ?? "";
                return open ? Bad(UnterminatedQuoteReason) : Do(new AgentAction.Set(target, text));
            }

            case "key" or "keys" or "press" or "hotkey" or "shortcut" or "keypress" or "keystroke": return ParseKeys(c, line);

            case "open" or "launch" or "goto" or "go" or "navigate" or "visit" or "activate":
                c.Skip("to", "app");
                if (char.IsUpper(first.Text[0]) && c.Peek() is { Quoted: false } next && SentenceStarters.Contains(next.Text.ToLowerInvariant()))
                    return new ParseResult.Prose(line); // "Open the settings app to change it."
                return c.RestAsString() is { Length: > 0 } what ? Do(new AgentAction.Open(what))
                    : Bad("open needs an app name or URL: open \"Notepad\"");

            case "wait" or "sleep" or "pause" or "delay": return Do(new AgentAction.Wait(Math.Clamp(c.Duration() ?? 500, 0, 15_000)));

            case "find" or "search" or "locate" when c.Peek() is { Quoted: true, Unterminated: false }:
                return c.RestAsString()?.Trim() is { Length: > 0 } sought ? Do(new AgentAction.Look(false, sought.TruncatedForDisplay(80))) : null;

            case "look" or "observe" or "refresh" or "inspect":
                var rest = (c.RestAsString() ?? "").ToLowerInvariant();
                return Do(new AgentAction.Look(rest.Has("image") || rest.Has("shot") || rest.Has("screen")));
            case "screenshot" or "snap" or "capture": return Do(new AgentAction.Look(true));

            case "say" or "tell" or "reply" or "answer" or "respond" or "speak":
                return c.RestAsString() is { Length: > 0 } said ? Do(new AgentAction.Say(said)) : null;

            case "circle" or "ring" or "mark": return ParseAnnotation(AnnotationKind.Circle, c, line);
            case "arrow" or "point" or "pointer" or "pointto" or "point-to" or "point_to" or "indicate": return ParseAnnotation(AnnotationKind.Arrow, c, line);
            case "box" or "rect" or "rectangle" or "outline" or "frame": return ParseAnnotation(AnnotationKind.Box, c, line);
            case "highlight" or "hl" or "emphasize": return ParseAnnotation(AnnotationKind.Highlight, c, line);
            case "note" or "label" or "caption" or "bubble" or "annotate" or "text": return ParseNote(c, line);
            case "draw" or "path" or "line" or "scribble" or "sketch" or "polyline": return ParseDraw(c, line);
            case "clear" or "erase" or "cleanup" or "clearall" or "clear-annotations" or "clear_annotations": return Do(new AgentAction.ClearAnnotations());

            case "remember" or "memorize":
            {
                if (c.Peek() is not { Quoted: true }) return new ParseResult.Prose(line);
                var fact = c.Next()!;
                string? quote = null, replaces = null;
                bool open = fact.Unterminated;
                while (c.Next() is { } part)
                    switch (part.Quoted ? "" : part.Text.ToLowerInvariant().TrimEnd(':', '='))
                    {
                        case "from" when c.Next() is { Quoted: true } words: quote = words.Text; open |= words.Unterminated; break;
                        case "replaces" when c.Next() is { } id: replaces = id.Text; break;
                        default: return Bad(RememberUsage);
                    }
                return open ? Bad(UnterminatedQuoteReason) : fact.Text.Length == 0 || string.IsNullOrEmpty(quote) ? Bad(RememberUsage) : Do(new AgentAction.Remember(fact.Text, quote, replaces));
            }

            case "use":
            {
                // A name with a dot; "Use the menu…" is prose.
                if (c.Peek() is not { Quoted: false } tool || !Regex.IsMatch(tool.Text, @"^[A-Za-z]+(?:\.[A-Za-z_]+)+$")) return new ParseResult.Prose(line);
                c.Next();
                var arguments = new List<string>();
                while (c.Next() is { } argument)
                {
                    if (argument.Unterminated) return Bad(UnterminatedQuoteReason);
                    arguments.Add(argument.Text);
                }
                return Do(new AgentAction.Use(tool.Text.ToLowerInvariant(), arguments.ToValueList()));
            }

            case "mail" or "email" or "e-mail": return ParseMail(first, c, line);

            case "confirm" or "ask" or "approve" or "askuser" or "ask_user":
                return Do(new AgentAction.Confirm(c.RestAsString() is { Length: > 0 } question ? question : "Continue?"));
            case "done" or "finish" or "finished" or "complete" or "completed" or "end" or "stop" or "exit": return Do(ParseDone(c));

            default:
                // A line of the Shelf's own language, also behind a quote or other markup: never shown as text.
                if (IsShelfCommandLine(line)) return Bad(ShelfCommandReason);
                // Natural language slipped in ("Sure! Opening Notepad."). Show it rather than fail.
                if (first.Text.Length > 0 && char.IsLetter(first.Text[0]) && (line.Has(" ") || line[^1] is '.' or '!' or '?'))
                    return new ParseResult.Prose(line);
                return Bad($"unknown command \"{first.Text}\"");
        }
    }

    /// <summary>`done`, `done failed "what is missing"`, `done unsure "what could not be checked"`. Whatever else follows is still a plain `done`.</summary>
    private static AgentAction.Done ParseDone(ArgCursor c)
    {
        static string Word(Token? t) => t is { Quoted: false } ? t.Text.ToLowerInvariant().Trim(':', ',', '.', ';', '!', '-', '–', '—', '(', ')') : "";
        while (c.Peek() is { Quoted: false } filler && Word(filler).Length == 0) c.Next(); // "done - failed"
        bool isNot = Word(c.Peek()) == "not";
        if (isNot) c.Next();
        OutcomeKind? kind = Word(c.Peek()) switch
        {
            "unsure" or "uncertain" or "unverified" or "unclear" => OutcomeKind.Unsure,
            "sure" or "certain" or "verified" when isNot => OutcomeKind.Unsure,
            "failed" or "fail" or "failure" or "unfinished" or "incomplete" or "partial" or "partially" or "partly" => isNot ? null : OutcomeKind.Failed,
            _ => null,
        };
        if (kind is null) return isNot ? new(OutcomeKind.Failed, Note(c)) : new();
        c.Next();
        return new(kind.Value, Note(c));
        static string? Note(ArgCursor c)
        {
            while (c.Peek() is { Quoted: false } filler && Word(filler).Length == 0) c.Next();
            return c.RestAsString()?.Trim() is { Length: > 0 } note ? note : null;
        }
    }

    // The characters of a Shelf reference (upstream ShelfListEntry.refCharacters): no vowels and no look-alikes.
    private const string ShelfRefCharacters = "bcdfghjkmnpqrstvwxz23456789";

    /// <summary>`line` is, as a whole, a command of the Shelf's language, also with a bullet, quotes or other markup around
    /// it. A sentence that starts with "Shelf copy" is none.</summary>
    public static bool IsShelfCommandLine(string line)
    {
        var words = line.ToLowerInvariant().Trim([.. "\"'“”„‘’«»`*_~>-•.,:;! \t"]).SplitWords();
        if (words.Length < 2) return false;
        if (words[0] is not ("shelf" or "shelf:") || words[1] is not ("paste" or "copy" or "show")) return false;
        if (words.Length == 2) return words[1] == "show";
        var r = words[2];
        bool looksLikeRef = r == "ref" || (r.Length <= 8 && r.Any(char.IsNumber)) || (r.Length == 5 && r.All(ShelfRefCharacters.Contains));
        return looksLikeRef && words.Skip(3).All(w => w is "here" or "t3" or "t3-new" or "with-caption");
    }

    /// <summary>Words that start a sentence rather than an app name after a capitalized "Open".</summary>
    private static readonly HashSet<string> SentenceStarters = ["the", "a", "an", "it", "this", "that", "your", "my", "up", "into"];

    /// <summary>A capitalized `Type` followed by unquoted words is a sentence the model wrote ("Type the name of the file"),
    /// not a command: two or more words, or a line ending like a sentence.</summary>
    private static bool LooksLikeSentence(Token verb, ArgCursor rest, string line) =>
        char.IsUpper(verb.Text[0]) && rest.Peek() is { Quoted: false } && (rest.Remaining >= 2 || line[^1] is '.' or '!' or '?' or ':');

    private static ParseResult ParseClick(ArgCursor c, string line, int count, MouseButton button)
    {
        if (c.Target() is not { } target) return new ParseResult.Invalid(line, "click needs a target like #12 or 640,400");
        KeyModifiers mods = 0;
        while (c.Next() is { } token)
        {
            var w = token.Text.ToLowerInvariant().Trim(',', ';');
            switch (w)
            {
                case "double" or "twice" or "x2" or "2x" or "dbl": count = 2; break;
                case "triple" or "thrice" or "x3" or "3x": count = 3; break;
                case "right" or "secondary" or "context": button = MouseButton.Right; break;
                case "middle": button = MouseButton.Middle; break;
                case "left" or "primary" or "once" or "with" or "holding" or "and": break;
                default:
                    var parsed = w.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(KeyCodes.Modifier).ToList();
                    if (parsed.All(m => m is not null)) foreach (var m in parsed) mods |= m!.Value;
                    break;
            }
        }
        return Do(new AgentAction.Click(target, button, count, mods));
    }

    private const string RememberUsage = "remember needs the fact and the user's exact words: remember \"…\" from \"…\"";
    private const string MailUsage = "mail needs e.g. mail to \"a@b.com\" subject \"…\" text \"…\", mail list \"search\" or mail read 3";

    /// <summary>Strict, unlike the rest: a part that isn't understood must not be left out of a message.</summary>
    private static ParseResult ParseMail(Token verb, ArgCursor c, string line)
    {
        ParseResult Bad(string reason) => new ParseResult.Invalid(line, reason);
        if (c.Peek() is not { } start) return Bad(MailUsage);
        static bool IsNumber(string s, out int n) => int.TryParse(s.TrimStart('#').TrimEnd(',', '.', ':'), NumberStyles.None, CultureInfo.InvariantCulture, out n);
        if (!start.Quoted)
            switch (start.Text.ToLowerInvariant())
            {
                case "list" or "inbox" or "search" or "find": c.Next(); return Do(new AgentAction.ListMail(c.RestAsString() ?? ""));
                case "read" or "open" or "show": c.Next(); return c.Next() is { } which && IsNumber(which.Text, out var read) && c.IsAtEnd ? Do(new AgentAction.ReadMail(read)) : Bad("mail read needs a number from mail list: mail read 3");
                case "send" or "new": c.Next(); break;
            }
        List<string> to = [], cc = [], files = [];
        string? subject = null, body = null;
        int? reply = null;
        while (c.Next() is { } field)
        {
            var name = field.Quoted ? "" : field.Text.ToLowerInvariant().TrimEnd(':', '=');
            if (name is not ("to" or "cc" or "subject" or "text" or "body" or "file" or "attach" or "reply"))
                return char.IsUpper(verb.Text[0]) && to.Count + cc.Count + files.Count == 0 && subject is null && body is null && reply is null ? new ParseResult.Prose(line)
                    : Bad($"mail doesn't know “{field.Text.TruncatedForDisplay(30)}”: nothing was sent; its parts are to, cc, subject, text, file and reply, each with \"…\" after it; write \\\" for a quote inside a text");
            if (c.Next() is not { } value) return Bad(MailUsage);
            if (value.Unterminated) return Bad(UnterminatedQuoteReason);
            switch (name)
            {
                case "to": to.Add(value.Text); break;
                case "cc": cc.Add(value.Text); break;
                case "file" or "attach": files.Add(value.Text); break;
                case "subject" when subject is null: subject = value.Text; break;
                case "text" or "body" when body is null: body = value.Text; break;
                case "reply" when reply is null && IsNumber(value.Text, out var n): reply = n; break;
                default: return Bad(MailUsage);
            }
        }
        if (to.Count == 0 && reply is null || body is null && files.Count == 0) return Bad(MailUsage);
        return Do(new AgentAction.SendMail(string.Join(", ", to), string.Join(", ", cc), subject ?? "", body ?? "", files.ToValueList(), reply));
    }

    private static ParseResult ParseScroll(ArgCursor c)
    {
        var target = c.Target();
        string? direction = null;
        var numbers = new List<int>();
        while (!c.IsAtEnd)
        {
            // The target may also come last: "scroll down 3 at #5".
            if (target is null && c.Target() is { } late) { target = late; continue; }
            var w = c.Next()!.Text.ToLowerInvariant().Trim(',', ';');
            if (w is "up" or "down" or "left" or "right") direction = w;
            else if (int.TryParse(w, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) numbers.Add(n);
        }
        int dx = 0, dy = 0;
        static int Limit(int v) => Math.Clamp(v, -100, 100);
        if (direction is not null)
        {
            int amount = numbers.Count > 0 ? Math.Abs(Limit(numbers[0])) : 5;
            (dx, dy) = direction switch { "up" => (0, -amount), "down" => (0, amount), "left" => (-amount, 0), _ => (amount, 0) };
        }
        else if (numbers.Count >= 2) (dx, dy) = (Limit(numbers[0]), Limit(numbers[1]));
        else dy = numbers.Count == 1 ? Limit(numbers[0]) : 5;
        return Do(new AgentAction.Scroll(target, dx, dy));
    }

    private static ParseResult ParseKeys(ArgCursor c, string line)
    {
        var combos = new List<KeyCombo>();
        while (c.Next() is { } token)
        {
            var t = token.Text;
            if (!token.Quoted)
            {
                // Separators ("ctrl+s, enter") are dropped, but a comma that is the key itself ("ctrl+,") is kept.
                t = t.TrimStart(',');
                while (t.Ends(",") && !t.Ends("+,")) t = t[..^1];
                if (t.Length == 0 || t.ToLowerInvariant() is "then" or "and") continue;
            }
            if (KeyCodes.ParseCombo(t) is not { } combo)
                return new ParseResult.Invalid(line, $"unknown key \"{token.Text}\" (use names like ctrl+shift+t, enter, tab, esc, up, f5)");
            combos.Add(combo);
        }
        return combos.Count == 0 ? new ParseResult.Invalid(line, "key needs at least one key, e.g. key ctrl+s")
            : Do(new AgentAction.Key(combos.ToValueList()));
    }

    private static ParseResult ParseAnnotation(AnnotationKind kind, ArgCursor c, string line)
    {
        RectD? rect = kind is AnnotationKind.Box or AnnotationKind.Highlight or AnnotationKind.Circle ? c.RectLiteral() : null;
        var target = rect is null ? c.Target() : null;
        if (target is null && rect is null)
            return new ParseResult.Invalid(line, $"{kind.ToString().ToLowerInvariant()} needs a target like #12, 640,400 or x,y,w,h");
        var (label, color) = c.LabelAndColor();
        return Do(new AgentAction.Annotate(new Annotation(kind, target, rect, null, label, color)));
    }

    private static ParseResult ParseNote(ArgCursor c, string line)
    {
        // note "text" | note #12 "text" | note "text" #12 | note 640,400 "text"
        var target = c.Target();
        string? label, color;
        if (target is null && c.Peek() is { Quoted: true } quoted)
        {
            c.Next();
            label = quoted.Text;
            target = c.Target();
            color = c.LabelAndColor().Color;
        }
        else (label, color) = c.LabelAndColor();
        return string.IsNullOrEmpty(label) ? new ParseResult.Invalid(line, "note needs text: note \"Click here\" #12")
            : Do(new AgentAction.Annotate(new Annotation(AnnotationKind.Note, target, null, null, label, color)));
    }

    private static ParseResult ParseDraw(ArgCursor c, string line)
    {
        var points = new List<PointD>();
        while (c.PointLiteral() is { } p) { points.Add(p); c.Skip("->", "→", "to", "-"); }
        if (points.Count < 2) return new ParseResult.Invalid(line, "draw needs at least two points: draw 100,100 200,150 300,100");
        var (label, color) = c.LabelAndColor();
        return Do(new AgentAction.Annotate(new Annotation(AnnotationKind.Path, null, null, points.ToValueList(), label, color)));
    }

    /// <summary>Offset: the token's first character in the line. Unterminated: a quote that never closed took the rest.</summary>
    internal sealed record Token(string Text, bool Quoted, int Offset, bool Unterminated = false);

    internal static List<Token> Tokenize(string line)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < line.Length)
        {
            char ch = line[i];
            if (char.IsWhiteSpace(ch)) { i++; continue; }
            int start = i;
            char close = ch switch { '"' => '"', '“' => '”', '„' => '“', '«' => '»', _ => '\0' };
            var s = new StringBuilder();
            if (close == '\0')
            {
                while (i < line.Length && !char.IsWhiteSpace(line[i])) s.Append(line[i++]);
                tokens.Add(new(s.ToString(), false, start));
                continue;
            }
            i++;
            bool closed = false;
            // A Windows path, written as it is: \n in C:\new is no line break. One right before the closing quote still is Enter.
            bool isPath = tokens.Count > 0 && tokens[0].Text.TrimEnd(':').ToLowerInvariant() != "say" && i + 3 < line.Length && char.IsAsciiLetter(line[i]) && line[i + 1] == ':' && line[i + 2] == '\\' && line[i + 3] != '\\';
            while (i < line.Length)
            {
                char c = line[i];
                if (c == '\\' && i + 1 < line.Length)
                {
                    char n = line[i + 1];
                    bool ends = i + 2 < line.Length && (line[i + 2] == close || line[i + 2] == '"');
                    if (isPath && n != '\\' && !(n is 'n' or 'r' or 't' && ends))
                    {
                        s.Append('\\');
                        i++;
                        continue;
                    }
                    s.Append(n switch
                    {
                        'n' => "\n", 't' => "\t", 'r' => "\r", '\\' => "\\", '"' or '”' or '“' => n.ToString(), _ => "\\" + n,
                    });
                    i += 2;
                    continue;
                }
                i++;
                // Polish text closes „ with ”, and a curly quote may be closed with a straight one.
                if (c == close || c == '"' || (ch == '„' && c == '”')) { closed = true; break; }
                s.Append(c);
            }
            tokens.Add(new(s.ToString(), true, start, !closed));
        }
        return tokens;
    }

    /// <summary>The text so far of a `say "…` line that may still be growing, or null when `line` isn't one (yet). Read by the
    /// same tokenizer as the complete line, so what is shown early is what Parse returns in the end.</summary>
    internal static string? OpenSayText(string line)
    {
        line = line.Trim(); // Whitespace at the end counts once something follows it.
        if (!line.StartsWith("say", StringComparison.OrdinalIgnoreCase)) return null;
        var tokens = Tokenize(line);
        if (tokens.Count < 2 || !tokens[1].Quoted || tokens[0].Text.ToLowerInvariant() is not ("say" or "say:")) return null;
        var text = tokens[1].Text;
        // The first half of an escape: what it stands for isn't known before the next character.
        if (tokens[1].Unterminated && line.Reverse().TakeWhile(c => c == '\\').Count() % 2 == 1) text = text[..^1];
        return text;
    }

    internal sealed class ArgCursor(string line, List<Token> tokens)
    {
        private int index;
        public bool IsAtEnd => index >= tokens.Count;
        public int Remaining => tokens.Count - index;
        public Token? Peek(int offset = 0) => index + offset < tokens.Count ? tokens[index + offset] : null;
        public Token? Next() => IsAtEnd ? null : tokens[index++];
        public void Skip(params string[] words)
        {
            while (Peek() is { Quoted: false } t && words.Contains(t.Text.ToLowerInvariant())) index++;
        }

        private static bool TryId(string s, out int id) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out id);

        /// <summary>`#12`, `[12]` or a point literal.</summary>
        public Target? Target()
        {
            if (Peek() is not { Quoted: false } t) return null;
            if (t.Text.Begins("#"))
            {
                var text = t.Text[1..].Trim(',', ';', ':', '.', ')', ']');
                if (text.Length > 5 || !TryId(text, out var id)) return null;
                index++;
                return new Target.Element(id);
            }
            if (t.Text.Begins("[") && t.Text.Ends("]") && t.Text.Length > 2 && TryId(t.Text[1..^1], out var bracketed))
            {
                index++;
                return new Target.Element(bracketed);
            }
            return PointLiteral() is { } p ? new Target.Point(p) : null;
        }

        /// <summary>`640,412` / `@640,412` / `(640,412)` / `640, 412`.</summary>
        public PointD? PointLiteral()
        {
            if (Peek() is not { Quoted: false } t) return null;
            var nums = Numbers(t.Text);
            if (nums.Count == 2 && t.Text.Has(",")) { index++; return new(nums[0], nums[1]); }
            if (nums.Count == 1 && t.Text.Ends(",") && Peek(1) is { Quoted: false } n && Numbers(n.Text) is [var y])
            {
                index += 2;
                return new(nums[0], y);
            }
            return null;
        }

        /// <summary>`x,y,w,h` in one token (or split by spaces after commas).</summary>
        public RectD? RectLiteral()
        {
            if (Peek() is not { Quoted: false } t) return null;
            var nums = Numbers(t.Text);
            int consumed = 1;
            while (nums.Count < 4 && Peek(consumed) is { Quoted: false } n && Peek(consumed - 1)!.Text.Ends(","))
            {
                var more = Numbers(n.Text);
                if (more.Count == 0) break;
                nums.AddRange(more);
                consumed++;
            }
            if (nums.Count != 4 || !t.Text.Has(",")) return null;
            index += consumed;
            return new(nums[0], nums[1], nums[2], nums[3]);
        }

        private static double? Number(string s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

        /// <summary>Milliseconds from `500`, `500ms`, `0.5s`, `2s`, `1.5 s`.</summary>
        public int? Duration()
        {
            if (Peek() is not { Quoted: false } t) return null;
            var w = t.Text.ToLowerInvariant();
            double? value;
            bool seconds = false;
            if (w.Ends("ms")) value = Number(w[..^2]);
            else if (w.Ends("s") && Number(w[..^1]) is { } v) (value, seconds) = (v, true);
            else if ((value = Number(w)) is not null)
            {
                var unit = Peek(1)?.Text.ToLowerInvariant();
                if (unit is "s" or "sec" or "secs" or "second" or "seconds") { seconds = true; index++; }
                else if (unit == "ms") index++;
            }
            if (value is not { } ms) return null;
            index++;
            return TextTools.R(Math.Clamp(seconds ? ms * 1000 : ms, 0, 3_600_000));
        }

        /// <summary>The remaining text: the first quoted token if it comes next, otherwise the raw rest of the line (with single
        /// quotes or backticks around it removed and the same escapes as quoted strings).</summary>
        public string? RestAsString()
        {
            if (Peek() is not { } t) return null;
            if (t.Quoted) { index++; return t.Text; }
            index = tokens.Count;
            var rest = line[t.Offset..].Trim();
            return rest.Length == 0 ? null : Unescape(StripEnclosingQuotes(rest));
        }

        /// <summary>The same for text that goes into the user's app: quotes inside it that weren't escaped must not cut it off without a word.</summary>
        public string? TypedText()
        {
            if (Peek() is not { Quoted: true, Unterminated: false } t || Peek(1) is null || line.TrimEnd() is not [.., '"' or '”' or '“' or '»'] whole) return RestAsString();
            index = tokens.Count;
            return Unescape(whole[(t.Offset + 1)..^1]);
        }

        internal static string StripEnclosingQuotes(string s) =>
            s.Length >= 2 && (s[0], s[^1]) is ('\'', '\'') or ('‘', '’') or ('`', '`') ? s[1..^1] : s;

        internal static string Unescape(string s)
        {
            if (!s.Has("\\")) return s;
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '\\' || i + 1 == s.Length) { sb.Append(s[i]); continue; }
                char n = s[++i];
                sb.Append(n switch { 'n' => "\n", 't' => "\t", 'r' => "\r", '\\' => "\\", '"' => "\"", _ => "\\" + n });
            }
            return sb.ToString();
        }

        /// <summary>Remaining tokens split into a label (quoted or loose words) and an optional color.</summary>
        public (string? Label, string? Color) LabelAndColor()
        {
            string? label = null, color = null;
            var words = new List<string>();
            while (Next() is { } t)
            {
                if (t.Quoted) { if (label is null) label = t.Text; else words.Add(t.Text); }
                else if (color is null && IsColor(t.Text)) color = t.Text.ToLowerInvariant();
                else if (t.Text.ToLowerInvariant() is not ("in" or "with" or "color" or "colour" or "labeled" or "labelled" or "saying")) words.Add(t.Text);
            }
            return (label ?? (words.Count > 0 ? string.Join(' ', words) : null), color);
        }

        private static readonly HashSet<string> ColorNames =
            ["red", "orange", "yellow", "green", "blue", "purple", "pink", "white", "black", "gray", "grey", "cyan", "teal", "indigo", "brown", "mint"];

        internal static bool IsColor(string s)
        {
            var w = s.ToLowerInvariant();
            return ColorNames.Contains(w) || (w.Length == 7 && w[0] == '#' && w.Skip(1).All(char.IsAsciiHexDigit) && w.Skip(1).Any(char.IsAsciiLetter));
        }

        /// <summary>The numbers of a coordinate token; empty when one of them is infinite, NaN or absurdly large.</summary>
        internal static List<double> Numbers(string s)
        {
            var result = new List<double>();
            foreach (var part in s.Trim('@', '(', ')', '[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!double.TryParse(part.Trim(' ', ';', ')', '('), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                if (!(Math.Abs(v) <= 1_000_000)) return [];
                result.Add(v);
            }
            return result;
        }
    }
}

public abstract record ParserEvent
{
    /// <summary>More text of the `say "…"` line being written. A line's deltas add up to the text of the Say that follows
    /// as its Result, which is the one that counts.</summary>
    public sealed record SayDelta(string Text) : ParserEvent;
    /// <summary>The line whose deltas came out is complete and is not a `say` after all: forget them.</summary>
    public sealed record SayDropped : ParserEvent;
    public sealed record Result(ParseResult Value) : ParserEvent;
}

/// <summary>Splits a streaming reply into lines and parses each complete line as soon as it arrives, so actions can run while
/// the model is still writing. The text of a `say "…"` comes out even sooner, piece by piece.</summary>
public sealed class StreamingActionParser
{
    private string buffer = "";
    private string streamed = ""; // The text of the unfinished `say` line that already came out as deltas.

    /// <summary>Text received but not yet terminated by a newline.</summary>
    public string Pending => buffer;

    public List<ParseResult> Feed(string chunk) => Results(Stream(chunk));
    /// <summary>Parses whatever is left (the last line usually has no trailing newline).</summary>
    public List<ParseResult> Finish() => Results(FinishStream());

    /// <summary>Feed, with the text of an unfinished `say` as it grows.</summary>
    public List<ParserEvent> Stream(string chunk)
    {
        buffer += chunk;
        var events = new List<ParserEvent>();
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (!TextTools.IsNewline(buffer[i])) continue;
            Complete(buffer[start..i], events);
            start = i + 1;
        }
        buffer = buffer[start..];
        if (ActionParser.OpenSayText(buffer) is { } text) StreamSay(text, events);
        return events;
    }

    public List<ParserEvent> FinishStream()
    {
        var events = new List<ParserEvent>();
        Complete(buffer, events);
        buffer = "";
        return events;
    }

    public void Reset() => buffer = streamed = "";

    private void Complete(string line, List<ParserEvent> events)
    {
        var result = ActionParser.Parse(line);
        if (result is ParseResult.Command { Action: AgentAction.Say say })
        {
            if (streamed.Length > 0 || ActionParser.OpenSayText(line) is not null) StreamSay(say.Text, events);
        }
        else if (streamed.Length > 0) events.Add(new ParserEvent.SayDropped());
        streamed = "";
        if (result is not null) events.Add(new ParserEvent.Result(result));
    }

    private void StreamSay(string text, List<ParserEvent> events)
    {
        // Half a surrogate pair waits for its other half.
        if (text.Length > 0 && char.IsHighSurrogate(text[^1])) text = text[..^1];
        if (text.Length <= streamed.Length || !text.Begins(streamed)) return;
        events.Add(new ParserEvent.SayDelta(text[streamed.Length..]));
        streamed = text;
    }

    private static List<ParseResult> Results(List<ParserEvent> events) => events.OfType<ParserEvent.Result>().Select(r => r.Value).ToList();
}
