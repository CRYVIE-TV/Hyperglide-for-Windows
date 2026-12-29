using System.Security.Cryptography;
using static Hyperglide.Core.ConsentTerms;
namespace Hyperglide.Core;

/// <summary>What kind of operation a user consent covers.</summary>
public enum ConsentOperation { Click, Drag, Scroll, Type, Set, Key, Open, Send, Publish, Pay, Delete, Submit, Password, Shortcut }

/// <summary>Category of a significant field captured for exact-effect consent, in display order.</summary>
public enum ConsentFieldKind { Recipient, Amount, Subject, Content, File, Other }

/// <summary>Why a consent-protected action stopped without retrying. Password: the text would have gone into a password field; no
/// approval allows that.</summary>
public enum ConsentStopReason { Changed, Unverifiable, Expired, Password }

public static class ConsentText
{
    public static string LocalizedTitle(this ConsentOperation o) => L10n.Tr("risk.consent.op." + o.ToString().ToLowerInvariant());
    public static string LocalizedLabel(this ConsentFieldKind k) => L10n.Tr("risk.consent.field." + k.ToString().ToLowerInvariant());
    public static string LocalizationKey(this ConsentStopReason r) => "risk.consent.stopped_" + r.ToString().ToLowerInvariant();
}

/// <summary>One significant field (or summary line) bound to a one-shot consent. Raw values are never stored for sensitive fields (only
/// a salted digest), and ToString never contains values, so logs and crash dumps cannot leak them.</summary>
public sealed record ConsentField
{
    public ConsentFieldKind Kind { get; }
    /// <summary>Cleaned for display, max 60 characters.</summary>
    public string Label { get; }
    /// <summary>Password, PIN, CVV, one-time code, card number, token…</summary>
    public bool IsSensitive { get; }
    /// <summary>False when the value couldn't be read reliably: verification then fails closed.</summary>
    public bool IsReadable { get; }
    /// <summary>Salted SHA-256 (hex) of the exact raw value; empty only when unreadable.</summary>
    public string ValueDigest { get; }
    /// <summary>Safe text for the confirmation card; null when sensitive or unreadable.</summary>
    public string? DisplayValue { get; }

    public ConsentField(ConsentFieldKind kind, string label, string? rawValue, bool isSensitive, bool isReadable, byte[] salt)
    {
        Kind = kind;
        Label = ObservationFormatter.Clean(label, 60);
        IsSensitive = isSensitive;
        IsReadable = isReadable && rawValue is not null;
        ValueDigest = IsReadable ? ConsentGuard.Digest(rawValue!, salt) : "";
        DisplayValue = IsReadable && !isSensitive ? rawValue : null;
    }

    public bool Matches(ConsentField o) => IsReadable && o.IsReadable && Kind == o.Kind && Label == o.Label && IsSensitive == o.IsSensitive && ValueDigest == o.ValueDigest;
    public override string ToString() => $"ConsentField(kind: {Kind}, sensitive: {IsSensitive}, readable: {IsReadable})";
}

/// <summary>Live identity of the target application, window/dialog, and UI element. Every part must match.</summary>
public sealed record ConsentTargetIdentity
{
    private readonly string appName = "";
    private readonly string? appId, windowTitle, elementLabel;
    public required string AppName { get => appName; init => appName = ObservationFormatter.Clean(value, 60); }
    public string? AppId { get => appId; init => appId = value?.ToLowerInvariant(); }
    public required int Pid { get; init; }
    public string? WindowTitle { get => windowTitle; init => windowTitle = value is null ? null : ObservationFormatter.Clean(value, 80); }
    /// <summary>Opaque token distinguishing windows/dialogs that share a title (e.g. the HWND).</summary>
    public string? WindowIdentity { get; init; }
    public string? ElementRole { get; init; }
    public int? ElementId { get; init; }
    public string? ElementLabel { get => elementLabel; init => elementLabel = value is null ? null : ObservationFormatter.Clean(value, 60); }
    /// <summary>AutomationId, distinguishing identical buttons in different rows or cards.</summary>
    public string? ElementIdentifier { get; init; }
    /// <summary>Opaque token distinguishing two identical elements on screen (e.g. the runtime id).</summary>
    public string? ElementIdentityKey { get; init; }

    public bool Matches(ConsentTargetIdentity other) => this == other;
    public override string ToString() =>
        $"ConsentTargetIdentity(app: {AppId ?? "?"}, pid: {Pid}, role: {ElementRole ?? "?"}, hasWindowID: {WindowIdentity is not null}, hasElementID: {ElementIdentityKey is not null})";
}

/// <summary>Complete live snapshot bound to a single user approval. Any change in operation, app/window/element identity, warning text,
/// or any significant field invalidates the approval, even if the button label is identical.</summary>
public sealed class ConsentSnapshot
{
    public ConsentOperation Operation { get; }
    /// <summary>Safe display detail for the user (never sensitive content; null when redacted).</summary>
    public string? OperationDetail { get; }
    /// <summary>Salted digest of the exact payload (URL, path, shortcut, typed text…).</summary>
    public string OperationDigest { get; }
    public ConsentTargetIdentity Target { get; }
    /// <summary>Sorted by kind; the order of identically labelled fields is kept, so swapping their values invalidates consent.</summary>
    public IReadOnlyList<ConsentField> Fields { get; }
    public string? DialogWarning { get; }
    public string? DialogDigest { get; }
    /// <summary>Per-approval random salt, reused only when re-reading the same action for verification.</summary>
    public byte[] Salt { get; }
    /// <summary>False if a bounded read timed out or was cut short before capturing all fields.</summary>
    public bool IsComplete { get; }
    /// <summary>Triggered by a risky action (send, publish, pay, delete, shell, password, guarded shortcut).</summary>
    public bool IsRisky { get; }

    public ConsentSnapshot(ConsentOperation operation, ConsentTargetIdentity target, byte[] salt, string? operationDetail = null, string rawOperationPayload = "",
        IEnumerable<ConsentField>? fields = null, string? dialogWarning = null, string? rawDialogWarning = null, bool isComplete = true, bool isRisky = true)
    {
        Operation = operation;
        Target = target;
        Salt = salt;
        OperationDetail = operationDetail is null ? null : ObservationFormatter.Clean(operationDetail.TruncatedInTheMiddle(120), 120);
        OperationDigest = ConsentGuard.Digest($"{operation}|{rawOperationPayload}", salt);
        Fields = [.. (fields ?? []).OrderBy(f => f.Kind)];
        DialogWarning = dialogWarning is null ? null : ObservationFormatter.Clean(dialogWarning, 120);
        DialogDigest = (rawDialogWarning ?? dialogWarning) is { Length: > 0 } raw ? ConsentGuard.Digest(raw, salt) : null;
        IsComplete = isComplete;
        IsRisky = isRisky;
    }

    /// <summary>True when verification cannot rely on this snapshot: an incomplete read, an unreadable field, or a send, publication or
    /// payment without the fields that say what and to whom.</summary>
    public bool IsUnverifiable
    {
        get
        {
            if (!IsComplete || Fields.Any(f => !f.IsReadable)) return true;
            bool Has(ConsentFieldKind kind) => Fields.Any(f => f.Kind == kind && !string.IsNullOrEmpty(f.DisplayValue));
            return Operation switch
            {
                ConsentOperation.Pay => !Has(ConsentFieldKind.Amount) || !Has(ConsentFieldKind.Recipient),
                ConsentOperation.Send => !Has(ConsentFieldKind.Recipient) || !Has(ConsentFieldKind.Content),
                ConsentOperation.Publish => !Has(ConsentFieldKind.Content),
                _ => false,
            };
        }
    }

    public bool Matches(ConsentSnapshot o) =>
        !IsUnverifiable && !o.IsUnverifiable && Operation == o.Operation && OperationDigest == o.OperationDigest && Target.Matches(o.Target)
        && DialogDigest == o.DialogDigest && Fields.Count == o.Fields.Count && Fields.Zip(o.Fields).All(p => p.First.Matches(p.Second));

    /// <summary>For the log: which parts differ, by name only, never what they contain.</summary>
    public string Differences(ConsentSnapshot o)
    {
        var (a, b) = (Target, o.Target);
        var parts = new List<string>();
        void Add(bool differs, string name) { if (differs) parts.Add(name); }
        Add(Operation != o.Operation, "operation");
        Add(Operation == o.Operation && OperationDigest != o.OperationDigest, "payload");
        Add(a.AppName != b.AppName || a.AppId != b.AppId || a.Pid != b.Pid, "app");
        Add(a.WindowTitle != b.WindowTitle, "window title");
        Add(a.WindowIdentity != b.WindowIdentity, "window");
        Add(a.ElementRole != b.ElementRole, "element role");
        Add(a.ElementId != b.ElementId, "element number");
        Add(a.ElementLabel != b.ElementLabel, "element label");
        Add(a.ElementIdentifier != b.ElementIdentifier, "element name");
        Add(a.ElementIdentityKey != b.ElementIdentityKey, "element");
        Add(DialogDigest != o.DialogDigest, "text around it");
        if (Fields.Count != o.Fields.Count) parts.Add($"fields {Fields.Count}->{o.Fields.Count}");
        else foreach (var kind in Fields.Zip(o.Fields).Where(p => !p.First.Matches(p.Second)).Select(p => p.First.Kind).Distinct()) parts.Add($"field {kind}");
        return string.Join(", ", parts);
    }

    public override string ToString() => $"ConsentSnapshot(op: {Operation}, risky: {IsRisky}, complete: {IsComplete}, fields: {Fields.Count})";
}

/// <summary>Outcome of reading the live target and significant fields: a snapshot, or why it can't be verified.</summary>
public sealed record ConsentRead(ConsentSnapshot? Snapshot, ConsentStopReason? Problem)
{
    public static ConsentRead Verified(ConsentSnapshot snapshot) => new(snapshot, null);
    public static ConsentRead Unverifiable(ConsentStopReason reason) => new(null, reason);
}

/// <summary>Pure helpers for building, verifying, formatting, and redacting exact-effect consents.</summary>
public static partial class ConsentGuard
{
    /// <summary>A fresh 32-byte salt for one consent attempt.</summary>
    public static byte[] NewSalt() => RandomNumberGenerator.GetBytes(32);

    /// <summary>Salted SHA-256 (hex) of a string's UTF-8 bytes, length included.</summary>
    public static string Digest(string value, byte[] salt)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var length = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(length, bytes.Length);
        return Convert.ToHexString(SHA256.HashData([.. salt, .. length, .. bytes]));
    }

    /// <summary>Removes invisible format characters, folds diacritics, and lowercases.</summary>
    public static string FoldPolishAndLower(string text) => TextTools.Fold(text);

    /// <summary>Whether an action requires confirmation under the current risk and "confirm every change" setting.</summary>
    public static bool ShouldConfirm(AgentAction action, bool isRisky, bool confirmEveryChange) => isRisky || (confirmEveryChange && action.IsExternalChange());

    /// <summary>Verifies a live re-read against an approved snapshot before the side effect happens. Null when safe to execute, else the
    /// stop reason. Times are system uptime in seconds.</summary>
    public static ConsentStopReason? Verify(ConsentSnapshot approved, ConsentRead live, double approvedAt, double now, double window = 15)
    {
        if (!(now >= approvedAt && now - approvedAt < window)) return ConsentStopReason.Expired;
        if (live.Snapshot is not { } current) return live.Problem ?? ConsentStopReason.Unverifiable;
        if (approved.IsUnverifiable || current.IsUnverifiable) return ConsentStopReason.Unverifiable;
        return approved.Matches(current) ? null : ConsentStopReason.Changed;
    }

    /// <summary>Safe, localized stop message for both the user and the controller.</summary>
    public static string StopMessage(ConsentStopReason reason) => L10n.Tr(reason.LocalizationKey());

    /// <summary>Recognizes a consent stop message in either language so the agent loop never retries it. A second line may say how much
    /// text had already gone in.</summary>
    public static bool IsConsentStop(string message)
    {
        var first = string.Concat(message.Trim().TakeWhile(c => !TextTools.IsNewline(c)));
        return first.Length > 0 && Enum.GetValues<ConsentStopReason>().Any(r => first == L10n.Tr(r.LocalizationKey(), "en") || first == L10n.Tr(r.LocalizationKey(), "pl"));
    }

    // ---- Field classification

    private static bool MatchesAnyTerm(string foldedLabel, string[] terms)
    {
        var words = TextTools.Words(foldedLabel, c => char.IsLetterOrDigit(c) || c == '-');
        if (words.Count == 0) return false;
        var joined = $" {string.Join(' ', words)} ";
        return terms.Any(term => joined.Has($" {term} "));
    }

    // What may stand around the name of a one-time code: an instruction before it and its length after it. Nothing else.
    [GeneratedRegex("^(?:wpisz|podaj|wprowadz|enter|type|provide) (?:(?:your|the|swoj|swoje) )?")] private static partial Regex CodeInstruction();
    [GeneratedRegex(@" (?:\([0-9]{1,2}[ -](?:cyfry?|digits?)\)|[0-9]{1,2}[ -](?:cyfry?|digits?))$")] private static partial Regex CodeLength();
    // As written, and with "loginPassword" and "password2" split into words.
    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})|(?<=\p{L})(?=\p{N})|(?<=\p{N})(?=\p{L})")] private static partial Regex Compound();

    /// <summary>Whether a field's label names a password. The model may never enter text there, with or without approval. Only a label
    /// that is nothing but the name of a one-time code is exempt; any other mention of a password counts.</summary>
    public static bool IsPasswordLabel(string label)
    {
        if (IsOneTimeCodeLabel(label)) return false;
        foreach (var form in new[] { label, Compound().Replace(label, " ") })
        {
            var words = TextTools.Words(FoldPolishAndLower(form), char.IsLetterOrDigit);
            var padded = $" {string.Join(' ', words)} ";
            if (PasswordTerms.Any(t => padded.Has($" {t} ")) || words.Any(w => PasswordEndings.Any(w.Ends))) return true;
        }
        return false;
    }

    /// <summary>Whether the whole label is the name of a one-time code that has a password word in it ("one-time password", "Wpisz hasło
    /// SMS (6 cyfr):"). Other punctuation, a line break or any further word makes it something else.</summary>
    private static bool IsOneTimeCodeLabel(string label)
    {
        var name = FoldPolishAndLower(label).Trim().TrimEnd(':', '*', ' ');
        name = CodeLength().Replace(CodeInstruction().Replace(name, ""), "");
        if (!name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_') || name.Has(" -") || name.Has("- ")) return false;
        return OneTimeCodeNames.Contains(string.Join(' ', TextTools.Words(name, char.IsLetterOrDigit)));
    }

    /// <summary>Whether a field with this label follows the rules for PINs, cards and codes.</summary>
    public static bool HasCodeRules(string label) => IsSensitiveLabel(label) || IsOneTimeCodeLabel(label);

    public static bool IsSensitiveLabel(string label) => MatchesAnyTerm(FoldPolishAndLower(label), SensitiveTerms);

    public static (ConsentFieldKind Kind, bool IsSensitive) ClassifyField(string label, string role, string? subrole)
    {
        var folded = FoldPolishAndLower(label);
        bool sensitive = role == "AXSecureTextField" || subrole == "AXSecureTextField" || MatchesAnyTerm(folded, SensitiveTerms);
        var kind = MatchesAnyTerm(folded, RecipientTerms) ? ConsentFieldKind.Recipient
            : MatchesAnyTerm(folded, AmountTerms) ? ConsentFieldKind.Amount
            : MatchesAnyTerm(folded, SubjectTerms) ? ConsentFieldKind.Subject
            : MatchesAnyTerm(folded, ContentTerms) ? ConsentFieldKind.Content : ConsentFieldKind.Other;
        return (kind, sensitive);
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")] private static partial Regex Email();
    [GeneratedRegex(@"(?:[$€£]\s*[0-9]{1,3}(?:[ ,.\u00A0\u202F]?[0-9]{3})*(?:[.,][0-9]{1,2})?|[0-9]{1,3}(?:[ ,.\u00A0\u202F]?[0-9]{3})*(?:[.,][0-9]{1,2})?\s*(?:PLN|EUR|USD|GBP|CHF|zł|zl|€|\$|£))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Currency();

    /// <summary>Significant fields in static texts: key-value lines ("Kwota: 50 PLN"), all emails, all currency amounts. Sensitive
    /// key-value lines are redacted.</summary>
    public static List<ConsentField> ExtractStaticFields(IEnumerable<string> texts, byte[] salt)
    {
        var fields = new List<ConsentField>();
        var seen = new HashSet<string>();
        void Add(ConsentField field, string prefix) { if (seen.Add(prefix + field.ValueDigest)) fields.Add(field); }

        foreach (var text in texts.Select(t => t.Trim()).Where(t => t.Length > 0))
        {
            int colon = text.IndexOf(':');
            if (colon > 0)
            {
                string key = text[..colon].Trim(), value = text[(colon + 1)..].Trim();
                if (key.Length is > 0 and <= 40 && value.Length > 0)
                {
                    var (kind, sensitive) = ClassifyField(key, "AXStaticText", null);
                    if (kind != ConsentFieldKind.Other || sensitive) Add(new(kind, key, value, sensitive, true, salt), $"kv:{kind}:{FoldPolishAndLower(key)}:");
                    if (sensitive) continue;
                }
            }
            foreach (Match m in Email().Matches(text)) Add(new(ConsentFieldKind.Recipient, "", m.Value, false, true, salt), "email:");
            foreach (Match m in Currency().Matches(text)) Add(new(ConsentFieldKind.Amount, "", m.Value.Trim(), false, true, salt), "amount:");
        }
        return fields;
    }

    /// <summary>True when the screen carries concrete form data (recipient, amount, subject, content, warning dialog) that a model-written
    /// `confirm` must never gloss over.</summary>
    public static bool HasSignificantContext(ScreenObservation screen)
    {
        foreach (var e in screen.Elements)
        {
            if (e.Dialog is not null) return true;
            if (e.IsTextInput)
            {
                var (kind, sensitive) = ClassifyField(e.Label, e.Role, e.Subrole);
                if (e.IsSecure || sensitive) return true;
                if (!string.IsNullOrWhiteSpace(e.Value) && (kind != ConsentFieldKind.Other || e.Role is "AXTextArea" or "AXTextField")) return true;
            }
            if (e.Role is "AXStaticText" or "AXHeading" && ExtractStaticFields([$"{e.Label} {e.Value}"], []).Count > 0) return true;
        }
        return false;
    }

    /// <summary>A structured confirmation prompt: operation, app/window/element identity, significant fields (sensitive values redacted)
    /// and warning text.</summary>
    public static string FormatPrompt(ConsentSnapshot s)
    {
        const string line = "risk.consent.line.";
        var lines = new List<string> { L10n.Format("risk.consent.header", s.Operation.LocalizedTitle()) };
        if (!string.IsNullOrEmpty(s.OperationDetail)) lines.Add(L10n.Format(line + "detail", s.OperationDetail));
        lines.Add(L10n.Format(line + "app", s.Target.AppName));
        if (!string.IsNullOrEmpty(s.Target.WindowTitle)) lines.Add(L10n.Format(line + "window", s.Target.WindowTitle));
        else if (s.Target.WindowIdentity is not null) lines.Add(L10n.Format(line + "window", L10n.Tr("risk.consent.unnamed_window")));
        if (!string.IsNullOrEmpty(s.Target.ElementLabel)) lines.Add(L10n.Format(line + "element", $"“{s.Target.ElementLabel}”"));
        else if (s.Target.ElementRole is not null) lines.Add(L10n.Format(line + "element", L10n.Tr("risk.consent.unnamed_element")));
        foreach (var f in s.Fields)
        {
            var value = f.DisplayValue ?? L10n.Tr("risk.consent.redacted");
            lines.Add(f.Label.Length == 0 ? L10n.Format(line + "field", f.Kind.LocalizedLabel(), value) : L10n.Format(line + "field_labeled", f.Kind.LocalizedLabel(), f.Label, value));
        }
        if (!string.IsNullOrEmpty(s.DialogWarning)) lines.Add(L10n.Format(line + "warning", s.DialogWarning));
        return string.Join('\n', lines);
    }
}
