namespace Hyperglide;

/// <summary>Where an action points.</summary>
public abstract record Target
{
    /// <summary>`#12`: element 12 from the latest screen list.</summary>
    public sealed record Element(int Id) : Target;
    /// <summary>`640,412`: a point in canvas pixels.</summary>
    public sealed record Point(PointD Position) : Target;

    public string ShortDescription => this switch
    {
        Element e => $"#{e.Id}",
        Point p => $"{(int)Math.Round(p.Position.X, MidpointRounding.AwayFromZero)},{(int)Math.Round(p.Position.Y, MidpointRounding.AwayFromZero)}",
        _ => "?",
    };
}

public enum MouseButton { Left, Right, Middle }

/// <summary>Windows modifiers. The action language writes ctrl, alt, shift, win. Upstream's command key maps to Control.</summary>
[Flags]
public enum KeyModifiers { None = 0, Control = 1, Alt = 2, Shift = 4, Win = 8 }

public static class KeyModifiersText
{
    /// <summary>"Ctrl+Alt+Shift+Win" subset in Windows' usual order, without a trailing plus.</summary>
    public static string DisplayName(this KeyModifiers m)
    {
        var parts = new List<string>(4);
        if (m.HasFlag(KeyModifiers.Win)) parts.Add("Win");
        if (m.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (m.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (m.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        return string.Join("+", parts);
    }
}

/// <summary>One key press, e.g. ctrl+shift+t. Key is a lower-case normalized name ("t", "return", "left", "f5", "=").</summary>
public sealed record KeyCombo(KeyModifiers Modifiers, string Key, int RepeatCount = 1)
{
    public int RepeatCount { get; init; } = Math.Max(1, RepeatCount);
    public string DisplayName
    {
        get
        {
            var mods = Modifiers.DisplayName();
            var key = Key.Length == 1 ? Key.ToUpperInvariant() : Key.Length > 1 ? char.ToUpperInvariant(Key[0]) + Key[1..] : "";
            var s = mods.Length > 0 && key.Length > 0 ? mods + "+" + key : mods + key;
            return RepeatCount > 1 ? $"{s}×{RepeatCount}" : s;
        }
    }
}

public enum AnnotationKind { Circle, Arrow, Box, Highlight, Note, Path }

/// <summary>An on-screen drawing. Rect and Points are in canvas pixels. Color is a name or #RRGGBB.</summary>
public sealed record Annotation(AnnotationKind Kind, Target? Target = null, RectD? Rect = null,
    ValueList<PointD>? Points = null, string? Label = null, string? Color = null);

/// <summary>What an intent would do if it ran. Callers that cannot tell must say Unknown, which is always blocked.</summary>
public enum EffectKind { Control, Guidance, Effect, Unknown }
public enum EffectDecision { Allow, AllowAfterChecks, Block }

public static class EffectKinds
{
    public static EffectDecision Decision(this EffectKind k) => k switch
    {
        EffectKind.Control or EffectKind.Guidance => EffectDecision.Allow,
        EffectKind.Effect => EffectDecision.AllowAfterChecks,
        _ => EffectDecision.Block,
    };
}

/// <summary>One command from the model's reply. Descriptions (upstream shortDescription, uiActivityDescription,
/// uiDescriptionWithoutText, textEntryKind) are extension methods in Hyperglide.Core.</summary>
public abstract record AgentAction
{
    public sealed record Click(Target Target, MouseButton Button = MouseButton.Left, int Count = 1, KeyModifiers Modifiers = KeyModifiers.None) : AgentAction;
    public sealed record Move(Target Target) : AgentAction;
    public sealed record Drag(Target From, Target To) : AgentAction;
    /// <summary>Lines. Dy &gt; 0 scrolls down, Dx &gt; 0 scrolls right. No target: wherever the mouse is.</summary>
    public sealed record Scroll(Target? Target, int Dx, int Dy) : AgentAction;
    public sealed record Type(string Text) : AgentAction;
    public sealed record Set(Target Target, string Text) : AgentAction;
    public sealed record Key(ValueList<KeyCombo> Combos) : AgentAction;
    public sealed record Open(string What) : AgentAction;
    public sealed record Wait(int Milliseconds) : AgentAction;
    /// <param name="Find">Words of a control or text to look for in the whole window.</param>
    public sealed record Look(bool Screenshot, string? Find = null) : AgentAction;
    public sealed record Say(string Text) : AgentAction;
    public sealed record Annotate(Annotation Annotation) : AgentAction;
    public sealed record ClearAnnotations : AgentAction;
    public sealed record Confirm(string Question) : AgentAction;
    /// <summary>The task is over. Outcome: what the model says came of it; Note: what is missing or could not be checked.</summary>
    public sealed record Done(OutcomeKind Outcome = OutcomeKind.Done, string? Note = null) : AgentAction;
    /// <summary>From Jarvis's own mailbox. To and Cc: addresses with commas between them; "me" is the user. ReplyTo: a message's number from ListMail.</summary>
    public sealed record SendMail(string To, string Cc, string Subject, string Body, ValueList<string> Files, int? ReplyTo) : AgentAction;
    /// <summary>The newest messages of that mailbox, or what a search finds.</summary>
    public sealed record ListMail(string Query) : AgentAction;
    public sealed record ReadMail(int Number) : AgentAction;

    /// <summary>A lasting fact about the user, for the memory. Quote: the user's own words it rests on. Replaces: the entry it changes.</summary>
    public sealed record Remember(string Fact, string Quote, string? Replaces) : AgentAction;

    /// <summary>A named tool of the assistant, e.g. files.find.</summary>
    public sealed record Use(string Tool, ValueList<string> Arguments) : AgentAction;

    /// <summary>Handled by the agent loop, never reaches the input layer.</summary>
    public bool IsControl => this is Look or Done or Remember;
    public bool TouchesUI => this is Click or Move or Drag or Scroll or Type or Set or Key or Open;
    public bool IsMail => this is SendMail or ListMail or ReadMail;
    public EffectKind EffectKind => this switch
    {
        _ when TouchesUI || IsMail || this is Use => EffectKind.Effect,
        Wait or Done or ClearAnnotations or Remember => EffectKind.Control,
        Look or Say or Annotate => EffectKind.Guidance,
        Confirm => EffectKind.Effect,
        _ => EffectKind.Unknown,
    };
}

public static class DisplayText
{
    /// <summary>For a path or an address in a question: its end says what kind of file it is.</summary>
    public static string TruncatedInTheMiddle(this string s, int max)
    {
        var info = new System.Globalization.StringInfo(s);
        int length = info.LengthInTextElements, end = max * 2 / 3;
        return length <= max ? s : info.SubstringByTextElements(0, max - 1 - end) + "…" + info.SubstringByTextElements(length - end);
    }
    public static string TruncatedForDisplay(this string s, int max)
    {
        var flat = s.Replace("\r\n", "\n").Replace("\n", " ⏎ ");
        var info = new System.Globalization.StringInfo(flat);
        return info.LengthInTextElements <= max ? flat : info.SubstringByTextElements(0, max - 1) + "…";
    }
}
