namespace Hyperglide.Commands;

/// <summary>What the focused element of T3 Code says about itself. Never its text. Roles are the shared names ("AXTextArea").</summary>
public sealed record T3FieldMetadata
{
    public string? Role { get; init; }
    public string? Subrole { get; init; }
    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? Placeholder { get; init; }
    public string? DomIdentifier { get; init; }
    public IReadOnlyList<string> DomClasses { get; init; } = [];
    public bool? IsEnabled { get; init; }
    public bool? IsValueSettable { get; init; }
    public bool IsSecure { get; init; }
    /// <summary>UTF-16 length, when the field tells it.</summary>
    public int? CharacterCount { get; init; }
    /// <summary>Only whether there is something, for a field without a length.</summary>
    public bool? HasNonEmptyValue { get; init; }

    public bool Equals(T3FieldMetadata? o) => o is not null && Role == o.Role && Subrole == o.Subrole && Title == o.Title && Description == o.Description
        && Placeholder == o.Placeholder && DomIdentifier == o.DomIdentifier && DomClasses.SequenceEqual(o.DomClasses) && IsEnabled == o.IsEnabled
        && IsValueSettable == o.IsValueSettable && IsSecure == o.IsSecure && CharacterCount == o.CharacterCount && HasNonEmptyValue == o.HasNonEmptyValue;
    public override int GetHashCode() => HashCode.Combine(Role, Subrole, DomIdentifier, CharacterCount);
}

public enum T3FieldKind { EmptyPrompt, NonEmpty, Other, Uncertain }
/// <summary>Reason names the field for the user when it is another one than the message field.</summary>
public readonly record struct T3FieldAssessment(T3FieldKind Kind, string? Reason = null);

/// <summary>Recognizes the empty message field of T3 Code. Whatever isn't positively confirmed is refused.</summary>
public static class T3PromptField
{
    private static readonly HashSet<string> EditableRoles = ["AXTextArea", "AXTextField"];
    private sealed record Cues(HashSet<string> Words, params (string, string)[] Pairs)
    {
        public bool Match(List<string> tokens)
        {
            if (tokens.Any(Words.Contains)) return true;
            for (int i = 0; i + 1 < tokens.Count; i++) if (Pairs.Contains((tokens[i], tokens[i + 1]))) return true;
            return false;
        }
    }
    private static readonly Cues Security = new(["password", "passcode", "haslo", "secret", "token", "apikey", "klucz"], ("api", "key"));
    private static readonly Cues Terminal = new(["terminal", "xterm", "pty", "shell", "zsh", "bash", "console", "konsola", "powershell", "pwsh"], ("command", "line"));
    private static readonly Cues Other = new(
        ["search", "szukaj", "wyszukaj", "filter", "filtr", "find", "znajdz", "branch", "galaz", "commit", "rename", "url", "path", "sciezka", "settings", "ustawienia", "login", "email"],
        ("zmien", "nazwe"), ("model", "picker"), ("wybierz", "model"), ("select", "model"));
    // The answer fields of a question form often carry cues of the message field ("reply", "wpisz"), so these win over them.
    private static readonly Cues Answer = new(
        ["question", "questions", "questionnaire", "answer", "answers", "quiz", "survey", "pytanie", "pytania", "pytan", "pytaniu", "odpowiedzi", "ankieta", "ankiety"],
        ("twoja", "odpowiedz"), ("wpisz", "odpowiedz"), ("napisz", "odpowiedz"), ("wlasna", "odpowiedz"), ("inna", "odpowiedz"));
    private static readonly Cues Prompt = new(
        ["prompt", "message", "wiadomosc", "ask", "zapytaj", "chat", "composer", "followup", "reply", "odpowiedz", "wpisz", "napisz"], ("follow", "up"));

    /// <summary>An empty rich editor tells one line break.</summary>
    public static bool IsEmptyEditorLine(T3FieldMetadata m, Func<string?> value) =>
        m is { Role: "AXTextArea", CharacterCount: 1 } && Assess(m).Kind == T3FieldKind.NonEmpty && value() == "\n";
    public static bool IsEmptyValue(string text, string? role) => text.Length == 0 || role == "AXTextArea" && text == "\n";

    /// <summary>The value is asked for only when nothing but the emptiness of a message field is open. Other fields are never read.</summary>
    public static bool ShouldProbeValue(T3FieldMetadata m) => m is { IsSecure: false, CharacterCount: null, HasNonEmptyValue: null }
        && Assess(m with { HasNonEmptyValue = false }).Kind == T3FieldKind.EmptyPrompt;

    /// <summary>The check right before a write: anything unknown refuses.</summary>
    public static bool IsConfirmedEmptyWritable(T3FieldMetadata? m) => m is { IsValueSettable: true } && Assess(m).Kind == T3FieldKind.EmptyPrompt
        && (m.CharacterCount is { } count ? count == 0 : m.HasNonEmptyValue == false);

    /// <summary>Another role or id means that another element took the place of the pinned one.</summary>
    public static bool IsSameKind(T3FieldMetadata pinned, T3FieldMetadata current) => pinned.Role is not null && pinned.Role == current.Role
        && pinned.Subrole == current.Subrole && pinned.DomIdentifier == current.DomIdentifier && !current.IsSecure;

    public static bool IsAnswerField(T3FieldMetadata m) => Answer.Match(Tokens(m));
    /// <summary>Names a terminal, also one inside an editor.</summary>
    public static bool IsTerminal(T3FieldMetadata m) => Terminal.Match(Tokens(m));
    public static bool IsImageRemovalLabel(string label) =>
        new[] { "remove image", "usuń image", "usuń obraz", "usuń zdjęcie" }.Any(p => label.ToLowerInvariant().StartsWith(p, StringComparison.Ordinal));

    public static T3FieldAssessment Assess(T3FieldMetadata? m)
    {
        if (m is null) return new(T3FieldKind.Uncertain);
        static T3FieldAssessment No(string key) => new(T3FieldKind.Other, L10n.Tr(key));
        var tokens = Tokens(m);
        if (m.IsSecure || m.Subrole == "AXSecureTextField" || Security.Match(tokens)) return No("t3.field.confidential");
        if (Terminal.Match(tokens)) return No("t3.field.terminal");
        if (Answer.Match(tokens)) return No("t3.field.answer");
        if (m.Subrole == "AXSearchField" || Other.Match(tokens)) return No("t3.field.other");
        if (m.Role is null || !EditableRoles.Contains(m.Role) || m.IsEnabled == false || m.IsValueSettable == false || !Prompt.Match(tokens)) return new(T3FieldKind.Uncertain);
        if (m.CharacterCount is { } count) return new(count == 0 ? T3FieldKind.EmptyPrompt : T3FieldKind.NonEmpty);
        return new(m.HasNonEmptyValue switch { true => T3FieldKind.NonEmpty, false => T3FieldKind.EmptyPrompt, _ => T3FieldKind.Uncertain });
    }

    private static List<string> Tokens(T3FieldMetadata m)
    {
        var text = CommandText.Fold(string.Join(' ', new[] { m.Role, m.Subrole, m.Title, m.Description, m.Placeholder, m.DomIdentifier }.Concat(m.DomClasses)));
        return [.. new string([.. text.Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).SplitWords()];
    }

    /// <summary>Reads a field, one question after another. Once mayAsk says no, the rest stays unknown.</summary>
    public static T3FieldMetadata Read(Func<bool> mayAsk, Func<T3FieldMetadata?> attributes, Func<bool?> isValueSettable, Func<string?> value)
    {
        if (!mayAsk() || attributes() is not { } m) return new();
        if (mayAsk()) m = m with { IsValueSettable = isValueSettable() };
        if (IsEmptyEditorLine(m, () => mayAsk() ? value() : null)) m = m with { CharacterCount = 0 };
        if (ShouldProbeValue(m) && mayAsk() && value() is { } text) m = m with { HasNonEmptyValue = !IsEmptyValue(text, m.Role) };
        return m;
    }
}

/// <summary>A question to T3 that failed. It says nothing about the element.</summary>
public sealed class T3UnreadableException : Exception;

public static class T3Scan
{
    /// <summary>The remove buttons two levels under root, or null when they can't be told. A button found counts even when
    /// something else was unreadable: a known attachment must refuse a write.</summary>
    public static List<T>? RemoveButtons<T>(T root, Func<T, IReadOnlyList<T>> children, Func<T, bool> isRemoveButton)
    {
        IReadOnlyList<T> groups;
        try { groups = children(root); } catch (T3UnreadableException) { return null; }
        if (groups.Count == 0) return null;
        var found = new List<T>();
        bool unreadable = false;
        foreach (var group in groups.Take(12))
        {
            IReadOnlyList<T> nodes;
            try { nodes = children(group); } catch (T3UnreadableException) { unreadable = true; continue; }
            foreach (var node in nodes.Take(24))
                try { if (isRemoveButton(node)) found.Add(node); } catch (T3UnreadableException) { unreadable = true; }
        }
        return found.Count == 0 && unreadable ? null : found;
    }

    public const int MaxDepth = 10, MaxNodes = 80;
    /// <summary>The shallowest page under window, so that one embedded in T3's own is never taken for it. Default when there is none
    /// within the limits or something on the way was unreadable: unknown, not guessed.</summary>
    public static T? WebArea<T>(T window, Func<T, string?> role, Func<T, IReadOnlyList<T>> children)
    {
        List<T> level = [window];
        int remaining = MaxNodes;
        try
        {
            for (int depth = 0; depth < MaxDepth && level.Count > 0 && level.Count <= remaining; depth++)
            {
                remaining -= level.Count;
                foreach (var node in level) if (role(node) == "AXWebArea") return node;
                level = [.. level.SelectMany(children)];
            }
        }
        catch (T3UnreadableException) { }
        return default;
    }
}
