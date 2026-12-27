using static Hyperglide.AgentAction;
namespace Hyperglide.Core;

public static class ActionDescriptions
{
    /// <summary>The combo as a Windows keyboard names it: "Ctrl+Enter", "Esc".</summary>
    public static string WindowsName(this KeyCombo combo) => (combo.Key switch
    {
        "return" => combo with { Key = "enter" },
        "keypadenter" => combo with { Key = "num enter" },
        "escape" => combo with { Key = "esc" },
        "pageup" => combo with { Key = "page up" },
        "pagedown" => combo with { Key = "page down" },
        _ => combo,
    }).DisplayName;

    private static string Mods(KeyModifiers m) => m.DisplayName();
    private static string Combos(Key k) => string.Join(' ', k.Combos.Select(WindowsName));
    private static string Name(this AnnotationKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>A short English description, for feedback to the model and for logs.</summary>
    public static string ShortDescription(this AgentAction action)
    {
        switch (action)
        {
            case Click c:
                var verb = c.Button == MouseButton.Right ? "Right-click" : c.Count == 2 ? "Double-click" : c.Count >= 3 ? "Triple-click" : "Click";
                return $"{verb} {c.Target.ShortDescription}" + (c.Modifiers == 0 ? "" : " with " + Mods(c.Modifiers));
            case Move m: return "Move to " + m.Target.ShortDescription;
            case Drag d: return $"Drag {d.From.ShortDescription} → {d.To.ShortDescription}";
            case Scroll s:
                var dir = s.Dy > 0 ? "down" : s.Dy < 0 ? "up" : s.Dx > 0 ? "right" : "left";
                return $"Scroll {dir} {Math.Max(Math.Abs(s.Dx), Math.Abs(s.Dy))}" + (s.Target is { } at ? " at " + at.ShortDescription : "");
            case AgentAction.Type t: return $"Type “{t.Text.TruncatedForDisplay(40)}”";
            case Set s: return $"Set {s.Target.ShortDescription} to “{s.Text.TruncatedForDisplay(32)}”";
            case Key k: return "Press " + Combos(k);
            case Open o: return "Open " + o.What.TruncatedForDisplay(48);
            case Wait w: return $"Wait {w.Milliseconds} ms";
            case Look l: return l.Screenshot ? "Take a screenshot" : "Look at the screen";
            case Say s: return s.Text.TruncatedForDisplay(60);
            case Annotate a: return "Draw " + a.Annotation.Kind.Name() + (a.Annotation.Label is { } label ? $" “{label.TruncatedForDisplay(30)}”" : "");
            case ClearAnnotations: return "Clear drawings";
            case Confirm c: return "Confirm: " + c.Question.TruncatedForDisplay(60);
            case Done d: return d.Outcome switch { OutcomeKind.Failed => "Done, failed", OutcomeKind.Unsure => "Done, unsure", _ => "Done" }; // Without what is in it.
            case SendMail: return "mail to …"; // Without what is in it.
            case Remember: return "remember …"; // Without what is in it.
            case Use u: return "use " + u.Tool; // Without what it is used on.
            case ListMail: return "mail list";
            case ReadMail r: return $"mail read {r.Number}";
            default: return "Unknown command";
        }
    }

    /// <summary>"type", "set" or "key": the actions whose own descriptions show what is entered. Null for the rest.</summary>
    public static string? TextEntryKind(this AgentAction action) => action switch
    {
        AgentAction.Type => "type", Set => "set", Key => "key", _ => null,
    };

    /// <summary>UiActivityDescription without the text that was to be entered, for a command that failed: the
    /// executor may have hidden that text.</summary>
    public static string UiDescriptionWithoutText(this AgentAction action) => action switch
    {
        AgentAction.Type => L10n.Tr("executor.activity.type_unknown"),
        Set s => L10n.Format("executor.activity.set_hidden", s.Target.ShortDescription),
        Key k when k.Combos.Any(c => c.TypesCharacter()) => L10n.Tr("executor.activity.type_unknown"),
        _ => action.UiActivityDescription(),
    };

    /// <summary>A short localized description for the bar's activity line.</summary>
    public static string UiActivityDescription(this AgentAction action)
    {
        const string p = "executor.activity.";
        switch (action)
        {
            case Click c:
                var verb = L10n.Tr(p + (c.Button switch
                {
                    MouseButton.Right => "right_click",
                    MouseButton.Middle => "middle_click",
                    _ => c.Count == 2 ? "double_click" : c.Count >= 3 ? "triple_click" : "click",
                }));
                return L10n.Format(p + "click_format", verb, c.Target.ShortDescription,
                    c.Modifiers == 0 ? "" : L10n.Format(p + "with_mods", Mods(c.Modifiers)));
            case Move m: return L10n.Format(p + "move", m.Target.ShortDescription);
            case Drag d: return L10n.Format(p + "drag", d.From.ShortDescription, d.To.ShortDescription);
            case Scroll s:
                var dir = s.Dy > 0 ? "down" : s.Dy < 0 ? "up" : s.Dx > 0 ? "right" : "left";
                var text = L10n.Format(p + "scroll_" + dir, Math.Max(Math.Abs(s.Dx), Math.Abs(s.Dy)));
                return s.Target is { } at ? L10n.Format(p + "scroll_in", text, at.ShortDescription) : text;
            case AgentAction.Type t: return L10n.Format(p + "type_text", t.Text.TruncatedForDisplay(40));
            case Set s: return L10n.Format(p + "set_text", s.Target.ShortDescription, s.Text.TruncatedForDisplay(32));
            case Key k: return L10n.Format(p + "key", Combos(k));
            case Open o: return L10n.Format(p + "open", o.What.TruncatedForDisplay(48));
            case Wait w: return L10n.Format(p + "wait", w.Milliseconds.ToString(CultureInfo.InvariantCulture));
            case Look l: return L10n.Tr(p + (l.Screenshot ? "look_shot" : "look"));
            case Say s: return s.Text.TruncatedForDisplay(60);
            case Annotate a:
                return a.Annotation.Label is { } label
                    ? L10n.Format(p + "draw_labeled", a.Annotation.Kind.Name(), label.TruncatedForDisplay(30))
                    : L10n.Format(p + "draw", a.Annotation.Kind.Name());
            case ClearAnnotations: return L10n.Tr(p + "clear_drawings");
            case Confirm c: return L10n.Format(p + "confirm", c.Question.TruncatedForDisplay(60));
            case Done: return L10n.Tr(p + "done");
            case SendMail m: return L10n.Format(p + "mail_send", m.Subject.TruncatedForDisplay(48));
            case Use u: return L10n.Format(p + "use", u.Tool);
            case ListMail: return L10n.Tr(p + "mail_list");
            case ReadMail r: return L10n.Format(p + "mail_read", r.Number.ToString(CultureInfo.InvariantCulture));
            default: return action.ShortDescription();
        }
    }

    /// <summary>True for actions that can change another app or trigger side effects (used when every change is
    /// confirmed). Hovering, drawings, `say`, `wait`, `look`, `done` and `confirm` itself are not.</summary>
    public static bool IsExternalChange(this AgentAction action) => action.TouchesUI && action is not Move;

    /// <summary>The decision right before this action takes effect.</summary>
    public static EffectDecision EffectDecision(this AgentAction action) => action.EffectKind.Decision();
}
