namespace Hyperglide.Core;

/// <summary>Buttons and links named like sending that usually open the place to write first ("Send message to Ala" on a profile, "Reply" under a letter). There is
/// no text yet that an approval could name, so it names the button itself and says that no text was found. With a text anywhere on the page, or one that can't be
/// read, the click is judged as sending, as before.</summary>
public static class SendStart
{
    // Alone these words are the button at the end of a form.
    private static readonly HashSet<string> Bare = ["send", "submit", "wyslij", "wyslac", "przeslij", "przeslac", "nadaj"];
    private static readonly HashSet<string> Adding = ["dodaj", "wstaw"];

    /// <summary>Whether the click may be one that starts something: a named "send …", a reply or forward, or adding a post or comment.</summary>
    public static bool Could(ConsentOperation operation, string? role, string? label)
    {
        if (operation is not (ConsentOperation.Send or ConsentOperation.Publish) || role is null || !RiskGate.CommittingRoles.Contains(role) || label is null) return false;
        var words = RiskGate.Words(label);
        if (words.Count == 0 || RiskGate.ClassifyOperation(label) != operation) return false;
        return operation == ConsentOperation.Publish ? Adding.Contains(words[0]) : !Bare.Contains(words[0]) || RiskGate.WaiverWords(label).Any(w => !Bare.Contains(w));
    }

    private static readonly HashSet<string> Replying = ["reply", "odpowiedz", "odpisz", "forward"], Messages = ["message", "messages", "wiadomosc", "wiadomosci"];

    /// <summary>Whether a start with no text anywhere only opens the place to write a message. "Send invitation" or "Add comment" may do more than that.</summary>
    public static bool OnlyOpens(string? label) => label is not null && RiskGate.Words(label) is { Count: > 0 and <= 6 } words && (Replying.Contains(words[0]) || words.Any(Messages.Contains));

    /// <summary>Whether a field holds, or may hold, something that the click would send.</summary>
    /// <param name="value">Null when it can't be read.</param>
    public static bool IsDraft(string role, string? subrole, string label, string? value, bool isLink)
    {
        if (subrole == "AXSearchField") return false;
        var (kind, sensitive) = ConsentGuard.ClassifyField(label, role, subrole);
        if (sensitive) return true;
        // An address is not a text. A link doesn't hand in a form, so one that can't be read says nothing about it.
        if (kind == ConsentFieldKind.Recipient && role != "AXTextArea") return value is null && !isLink;
        if (role == "AXComboBox" && kind == ConsentFieldKind.Other) return false; // A search field with suggestions, or a choice.
        return value is null || ChatField.HasText(value) && value.Trim() != label.Trim(); // Some editors report their placeholder as text.
    }
}
