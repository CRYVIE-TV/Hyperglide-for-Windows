using static Hyperglide.Core.RiskTerms;
namespace Hyperglide.Core;

/// <summary>A question for the user, and the words a model-written `confirm` must contain to stand in for it (every one of them;
/// empty: no confirm can stand in for it).</summary>
public sealed record RiskQuestion(string Text, IReadOnlySet<string> WaiverWords)
{
    /// <summary>What names the step itself: the button, the warning it accepts, the command. Only to tell whether a `confirm` is about it, never to waive the question.</summary>
    public string Step { get; init; } = "";
}

/// <summary>A safety net that doesn't depend on the model: the prompt asks for `confirm` right before anything outward-facing or
/// destructive, and when that line is missing the agent loop asks the user itself. Covers clicking a Send / Delete / Publish /
/// Buy-style button (English and Polish) or a button that accepts a warning dialog, Ctrl+Enter (send or submit in most apps), Alt+S
/// in Outlook, and Return or a `\n` in a messaging app, where Return sends. Right before a key, click, drag, type, set or open, the
/// executor checks the live target and significant fields again (LiveKeyCheck, ConsentGuard).
/// A model-written `confirm` right before a risky command may waive the static question only when the screen carries no significant
/// form context and every word of the label matches (Covers). The executor never lets it waive live consent.</summary>
public static partial class RiskGate
{
    private static readonly IReadOnlySet<string> NoWaiver = new HashSet<string>();
    private static readonly IReadOnlySet<string> SendWaiver = new HashSet<string> { "send" };

    /// <summary>The question to ask before `action`, or null when it needs no approval.</summary>
    public static string? Question(AgentAction action, ScreenObservation? screen, string? openedApp) => Assess(action, screen, openedApp)?.Text;

    /// <summary>The question to ask before `action`, with what a model-written `confirm` must say to cover it.</summary>
    /// <param name="screen">The observation the model is acting on (element ids refer to it).</param>
    /// <param name="openedApp">The target of an `open` earlier in the same batch: later keys and typing probably go to that app.</param>
    public static RiskQuestion? Assess(AgentAction action, ScreenObservation? screen, string? openedApp)
    {
        var appName = openedApp ?? screen?.AppName ?? L10n.Tr("risk.app_fallback");
        bool hasContext = screen is not null && ConsentGuard.HasSignificantContext(screen);
        IReadOnlySet<string> Waiver(IReadOnlySet<string> words) => hasContext ? NoWaiver : words;
        static string Clean(string s) => ObservationFormatter.Clean(s, 40);

        switch (action)
        {
            case AgentAction.Click { Button: MouseButton.Left } click when screen is not null && ElementAt(click.Target, screen) is { } element:
            {
                if (RiskyLabel(element) is { } label) return new(L10n.Format("risk.click_label", label, screen.AppName), Waiver(WaiverWords(label))) { Step = label };
                if (ConfirmsWarning(element, screen) is not { } warning) return null;
                var source = L10n.Tr(element.Dialog is null ? "risk.source.screen" : "risk.source.dialog");
                return new(L10n.Format("risk.click_warning", Clean(element.Label), screen.AppName, source, warning), NoWaiver) { Step = $"{element.Label} {warning}" };
            }

            case AgentAction.Drag drag when screen is not null && ElementAt(drag.To, screen, anyRole: true) is { } element && IsTrash(element.Label):
                return new(L10n.Format("risk.drag_trash", Clean(element.Label), screen.AppName), NoWaiver) { Step = "delete " + element.Label };

            case AgentAction.Type or AgentAction.Set:
            {
                var text = action is AgentAction.Type t ? t.Text : ((AgentAction.Set)action).Text;
                if (DangerousShellText(text) is { } command) return new(L10n.Format("risk.type_shell", command.TruncatedForDisplay(40), appName), NoWaiver) { Step = command };
                return null; // User-commissioned typing (including newlines in messaging apps) never asks.
            }

            case AgentAction.Key key:
            {
                // Return or Space on a focused risky button (payment, security, delete, system) presses it. This judges the screen the model saw; the executor
                // checks the live focus and the default button again right before the key.
                if (screen is not null && openedApp is null && key.Combos.Any(LiveKeyCheck.IsGuarded) && screen.FocusedElement is { } focused)
                {
                    if (RiskyLabel(focused) is { } label) return new(L10n.Format("risk.key_focused", label, screen.AppName), Waiver(WaiverWords(label))) { Step = label };
                    if (focused.Dialog is not null && ConfirmsWarning(focused, null) is { } warning)
                        return new(L10n.Format("risk.key_focused_warning", Clean(focused.Label), screen.AppName, warning), NoWaiver) { Step = $"{focused.Label} {warning}" };
                }
                // Send shortcuts: Ctrl+Enter, Return in messaging apps, Alt+S in mail. Check them; executor auto-approves if user ordered the message.
                foreach (var combo in key.Combos.Where(c => c.IsReturn()))
                {
                    if (combo.Modifiers.HasFlag(KeyModifiers.Control))
                        return new(L10n.Format("risk.key_cmd_return", (combo with { Key = "return", RepeatCount = 1 }).WindowsName(), appName), Waiver(SendWaiver)) { Step = "send" };
                    if (ReturnSends(combo.Modifiers) && IsMessagingApp(screen, openedApp)) return new(L10n.Format("risk.key_return_sends", appName), Waiver(SendWaiver)) { Step = "send" };
                }
                bool inMail = IsMailApp(openedApp is null ? screen?.AppId : null, openedApp ?? screen?.AppName);
                return inMail && key.Combos.Any(IsMailSend) ? new(L10n.Tr("risk.key_mail_send"), Waiver(SendWaiver)) { Step = "send" } : null;
            }

            default: return null;
        }
    }

    /// <summary>Shift+Return adds a line break and Alt+Return does nothing or opens properties.</summary>
    private static bool ReturnSends(KeyModifiers m) => (m & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0;
    /// <summary>Alt+S sends in Outlook.</summary>
    private static bool IsMailSend(KeyCombo c) => c is { Key: "s", Modifiers: KeyModifiers.Alt };

    /// <summary>Classifies the semantic operation behind a risky button/link/menu label.</summary>
    public static ConsentOperation ClassifyOperation(string label)
    {
        var w = Words(label);
        return PaymentPhrases.Any(w.StartsWithWords) || Pays(label) ? ConsentOperation.Pay
            : SecurityPhrases.Any(w.StartsWithWords) ? ConsentOperation.Submit // Passwords, accounts, security
            : PermanentDeletePhrases.Any(w.StartsWithWords) ? ConsentOperation.Delete
            : InstallPhrases.Any(w.StartsWithWords) ? ConsentOperation.Submit // Installation, setup, update
            : SendPhrases.Any(w.StartsWithWords) ? ConsentOperation.Send
            : PublishPhrases.Any(w.StartsWithWords) ? ConsentOperation.Publish
            : RunPhrases.Any(w.StartsWithWords) ? ConsentOperation.Shortcut : ConsentOperation.Submit;
    }

    /// <summary>Classifies a shortcut that deletes, may shut down, or changes system state, regardless of focus. Closing a tab, a window or an app
    /// is not among them (an app asks about unsaved work itself, and throwing that away is a risky button), nor is locking the PC, the Task
    /// Manager, or a search or Run box (Win+R: what is typed there is checked by DangerousShellText). Send shortcuts (Ctrl+Enter, Return in messaging apps, Alt+S) are checked but the executor auto-approves when the user ordered the message.</summary>
    /// <param name="focused">The focused element when known: Delete and Ctrl+D edit text in a text field.</param>
    public static ConsentOperation? RiskyShortcut(KeyCombo combo, string? appId, string? appName, UIElementInfo? focused = null)
    {
        const KeyModifiers ctrl = KeyModifiers.Control, shift = KeyModifiers.Shift, alt = KeyModifiers.Alt;
        var m = combo.Modifiers;
        if (combo.IsReturn() && (m.HasFlag(ctrl) || (ReturnSends(m) && IsMessagingApp(appId, appName)))) return ConsentOperation.Send;
        if (IsMailSend(combo) && IsMailApp(appId, appName)) return ConsentOperation.Send;
        switch (combo.Key, m)
        {
            case ("f4", alt) or ("f4", alt | shift) when KnownApps.Canonical(appId) is null or "" or "explorer": // On the desktop it offers to shut down.
            case ("delete", ctrl | alt): // The security screen.
                return ConsentOperation.Shortcut;
        }
        if (KnownApps.Canonical(appId) == "explorer" && focused?.IsTextInput != true
            && (combo.Key is "delete" && (m & ~(shift | ctrl)) == 0 || combo is { Key: "d", Modifiers: ctrl })) return ConsentOperation.Delete;
        return null;
    }

    // ---- Model-written confirms

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")] private static partial Regex Bracketed();
    [GeneratedRegex(@"[⌘⌥⇧⌃⏎↵]|\b(?:ctrl|control|alt|shift|win)\s*\+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex ShortcutHint();

    /// <summary>The words of a risky label a confirm must repeat: all but the stopwords. Hints that apps put in a button's accessible
    /// name are left out: a bracketed part and anything from a shortcut on ("Send (Ctrl+Enter)" needs only "send").</summary>
    internal static HashSet<string> WaiverWords(string label)
    {
        var core = string.Concat(label.EnumerateRunes().Where(r => Rune.GetUnicodeCategory(r) != UnicodeCategory.Format).Select(r => r.ToString()));
        core = Bracketed().Replace(core, " ");
        if (ShortcutHint().Match(core) is { Success: true } hint) core = core[..hint.Index];
        var needed = Words(core).Except(WaiverStopwords).ToHashSet();
        return needed.Count > 0 ? needed : Words(label).Except(WaiverStopwords).ToHashSet();
    }

    /// <summary>Whether a model-written `confirm` names the same step as the gate's question, so asking again would be redundant. A
    /// wrong "no" costs one extra prompt; a wrong "yes" skips a safety question, so this matches the target's own words, not synonyms.</summary>
    public static bool Covers(string confirmText, RiskQuestion question) => question.WaiverWords.Count > 0 && question.WaiverWords.IsSubsetOf(Words(confirmText));

    /// <summary>Whether a `confirm` right before the step is about it, though in words of its own: it names the same kind of operation, or, naming none, a word of the step. Then the two
    /// questions become one, which says all that both say; nothing is waived. A `confirm` of another kind stays a question of its own.</summary>
    public static bool IsSameStep(string confirmText, RiskQuestion question)
    {
        List<string> said = Words(confirmText), step = Words(question.Step);
        string[][][] kinds = [[.. SendPhrases, .. PublishPhrases], [.. PaymentPhrases, .. PaymentParts], [.. InstallPhrases], DeletePhrases, RunPhrases];
        static bool Names(List<string> words, string[][] kind) => Enumerable.Range(0, words.Count).Any(i => kind.Any(words[i..].StartsWithWords));
        var named = kinds.Where(k => Names(said, k)).ToList();
        return named.Count > 0 ? named.Any(k => Names(step, k)) : step.Except(WaiverStopwords).Any(w => w.Length > 2 && said.Contains(w));
    }

    // ---- Buttons

    /// <summary>Roles that commit something when clicked. Text fields are left out on purpose: a chat field's placeholder ("Send a
    /// message") is not a send button.</summary>
    public static readonly IReadOnlySet<string> CommittingRoles = new HashSet<string> { "AXButton", "AXMenuItem", "AXMenuButton", "AXLink" };

    private static readonly string[][] RiskyPhrases = [.. PaymentPhrases, .. SecurityPhrases, .. PermanentDeletePhrases, .. InstallPhrases, .. SendPhrases, .. PublishPhrases, .. RunPhrases];

    /// <summary>The element a click lands on: by id, or the smallest committing element (any element with anyRole) under a point.</summary>
    public static UIElementInfo? ElementAt(Target target, ScreenObservation screen, bool anyRole = false)
    {
        if (target is Target.Element e) return screen.Elements.FirstOrDefault(x => x.Id == e.Id);
        var point = screen.Canvas.ToScreen(((Target.Point)target).Position);
        return screen.Elements.Where(x => (anyRole || CommittingRoles.Contains(x.Role)) && x.Frame.Contains(point)).MinBy(x => x.Frame.Area);
    }

    private static readonly IReadOnlySet<string> Containers = new HashSet<string> { "AXWindow", "AXDialog", "AXSheet", "AXWebArea", "AXScrollArea", "AXList", "AXTable", "AXOutline", "AXTabGroup", "AXToolbar", "AXMenu", "AXMenuBar", "AXPopover", "AXUnknown" };
    private static readonly IReadOnlySet<string> HarmlessUnnamed = new HashSet<string> { "AXScrollBar", "AXSplitter", "AXSlider", "AXIncrementor", "AXProgressIndicator" };
    /// <summary>Larger than any button, in square pixels: a named group of this size is a part of the window.</summary>
    private const double LargestButton = 60_000;

    /// <summary>Whether what is under a point tells enough of itself to be judged. The name of a window, a page or a list says nothing about what is drawn at one place of it.</summary>
    public static bool SaysWhatItIs(UIElementInfo e) => e.IsTextInput || HarmlessUnnamed.Contains(e.Role)
        || Words(e.Label).Count > 0 && !Containers.Contains(e.Role) && !(e.Role is "AXGroup" or "AXImage" && e.Frame.Area > LargestButton);

    /// <summary>The words of a label, diacritic-folded and lower case, with invisible characters removed ("Wyślij" is "wyslij").</summary>
    public static List<string> Words(string label)
    {
        // Remove zero-width spaces and other invisible format characters before folding
        var cleaned = new string(label.Where(c => c != '\u200B' && c != '\u200C' && c != '\u200D' && c != '\u200E' && c != '\u200F' && c != '\u2060' && c != '\uFEFF').ToArray());
        return TextTools.Words(ConsentGuard.FoldPolishAndLower(cleaned), char.IsLetter);
    }

    /// <summary>The element's label (cleaned for display) when clicking it looks outward-facing or destructive.</summary>
    public static string? RiskyLabel(UIElementInfo element)
    {
        if (!CommittingRoles.Contains(element.Role) || element.IsTextInput) return null;
        // The reader of pictures takes some letters for digits.
        if (element.IsFromPicture && element.Label.Any(char.IsAsciiDigit) && RiskyLabel(element with { Subrole = null, Label = element.Label.Replace('0', 'o').Replace('1', 'l').Replace('5', 's').Replace('8', 'b') }) is not null) return ObservationFormatter.Clean(element.Label, 40);
        var words = Words(element.Label);
        // Short labels only: a long link text that merely mentions "delete" is not a Delete button.
        return words.Count is > 0 and <= 5 && (RiskyPhrases.Any(words.StartsWithWords) || Pays(element.Label)) ? ObservationFormatter.Clean(element.Label, 40) : null;
    }

    /// <summary>Pages draw buttons that say of themselves only that they are text or a picture. Shorter labels than on a real button: most text isn't one.</summary>
    public static bool LooksLikeRiskyButton(UIElementInfo element) =>
        element.Role is "AXStaticText" or "AXGroup" or "AXImage" && !element.IsTextInput && Words(element.Label) is { Count: > 0 and <= 3 } words && (RiskyPhrases.Any(words.StartsWithWords) || Pays(element.Label));

    /// <summary>A payment that the label names only after another word. "&amp;" counts as "and" and as "i".</summary>
    private static bool Pays(string label) => new[] { " and ", " i " }.Select(joint => Words(label.Replace("&", joint)))
        .Any(words => !BackOutPhrases.Any(words.StartsWithWords) && Enumerable.Range(0, words.Count).Any(i => PaymentParts.Any(words[i..].StartsWithWords)));

    /// <summary>The name of a file that runs when it is opened in File Explorer or on the desktop.</summary>
    public static bool IsProgramFile(string? appId, string label) => KnownApps.Canonical(appId) == "explorer" && ProgramFile().IsMatch(label);
    [GeneratedRegex(@"\.(?:exe|msi|msix|appx|appinstaller|bat|cmd|com|ps1|vbs|vbe|js|jse|wsf|hta|scr|reg|lnk|url|jar|cpl|msc)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex ProgramFile();

    // ---- Confirmation dialogs

    /// <summary>Whether a button with this label in a warning dialog accepts the warning: a generic confirm label, a label starting with
    /// a confirm word, or a short label with a destructive or outward verb.</summary>
    public static bool AcceptsDialogWarning(string label)
    {
        var words = Words(label);
        if (words.Count == 0) return false;
        
        // Check for back-out phrases, but exclude destructive "don't X" phrases like "don't save", "don't keep"
        bool isBackOut = BackOutPhrases.Any(words.StartsWithWords);
        bool isDestructiveDont = false;
        if (isBackOut && words.Count >= 3 && words[0] == "don" && words[1] == "t")
        {
            // "don't save", "don't keep", "don't store" are destructive confirmations, not back-outs
            var destructiveAfterDont = new HashSet<string> { "save", "keep", "store", "retain", "write" };
            if (destructiveAfterDont.Contains(words[2])) 
            {
                isBackOut = false;
                isDestructiveDont = true;
            }
        }
        if (isBackOut) return false;
        
        // Destructive "don't X" buttons accept the warning
        if (isDestructiveDont) return true;
        
        return ConfirmLabels.Contains(string.Join(' ', words)) || ConfirmWords.Contains(words[0]) || (words.Count <= 5 && words.Any(CommittingVerbs.Contains));
    }

    private static readonly Regex WarningPattern =
        new(@"\b(?:" + string.Join('|', WarningPhrases.Select(Regex.Escape)) + @")\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>`text` (cleaned and shortened for a question) when it warns of deleting, sending, publishing or paying.</summary>
    public static string? Warning(string text)
    {
        var cleaned = ObservationFormatter.Clean(text, 200);
        return WarningPattern.IsMatch(ConsentGuard.FoldPolishAndLower(cleaned).Replace('’', '\'')) ? cleaned.TruncatedForDisplay(60) : null;
    }

    /// <summary>The warning a click on `element` would accept, or null.</summary>
    public static string? ConfirmsWarning(UIElementInfo element, ScreenObservation? screen)
    {
        if (!CommittingRoles.Contains(element.Role) || element.IsTextInput) return null;
        if (element.Dialog is { } dialog) return AcceptsDialogWarning(element.Label) ? Warning(dialog) : null;
        if (screen is null || !ConfirmLabels.Contains(string.Join(' ', Words(element.Label)))) return null;
        return screen.Elements.Where(e => e.Role is "AXStaticText" or "AXHeading").Select(e => $"{e.Label} {e.Value}").Append(screen.WindowTitle ?? "")
            .Select(Warning).FirstOrDefault(w => w is not null);
    }

    /// <summary>Recycle Bin / Kosz, or another place that deletes what is dropped.</summary>
    public static bool IsTrash(string label) =>
        Words(label).Any(w => w is "trash" or "bin" or "recycle" or "delete" or "kosz" or "kosza" or "koszu" or "koszem" or "usun");

    // ---- Shell commands

    // Where a command can begin: a line, after an operator, an opening quote or bracket (`cmd /c "del …"`), or a path (`C:\Windows\System32\shutdown`).
    private const string Begin = @"(?:^|[\s;&|({""'`\\/=])";

    private static readonly Regex DangerousCommands = new(string.Join('|',
    [
        // Unix shells, also in WSL and Git Bash
        Begin + @"(?:g?sudo|doas)\s", Begin + @"rm\s+(?:-\S+\s+)*-(?:[a-z]*[rf]|-recursive|-force)", @"\b(?:curl|wget)\b[^\n|]*\|\s*(?:sudo\s+)?(?:ba|z|da)?sh\b",
        Begin + @"mkfs", @"diskutil\s+(?:erase|partition|zero)", Begin + @"dd\s+if=", @"\bch(?:mod|own)\s+-R\s", @":\(\)\s*\{", Begin + @"shred\s",
        @"\bgit\s+push\b[^\n;&|]*\s(?:-f\b|--force)", @"\bgit\s+reset\s+--hard", @"\bgit\s+clean\s+-\S*f",
        // PowerShell (parameters may be shortened)
        Begin + @"(?:remove-item|ri|rm|rmdir|rd|del|erase)\b[^\n;|]*\s-(?:r(?:e|ec|ecu|ecur|ecurs|ecurse)?|fo(?:r|rc|rce)?)\b", Begin + @"remove-item(?:property)?\s",
        Begin + @"(?:clear-disk|format-volume|initialize-disk|remove-partition|clear-recyclebin|clear-content|remove-localuser|disable-computerrestore)\b",
        Begin + @"(?:stop-computer|restart-computer|invoke-expression|iex)(?![\w-])", @"\|\s*(?:remove-item|ri|rm|del)\b",
        @"\b(?:powershell|pwsh)(?:\.exe)?\b[^\n]*\s-e(?:c|n|nc|nco|ncodedcommand)?\s+[a-z0-9+/=]{8,}", @"-verb\s+runas\b", Begin + @"runas\s+/",
        // cmd and system tools
        Begin + @"(?:del|erase)\s+(?:[^\n&|]*\s)?/[sqf]\b", Begin + @"(?:rd|rmdir)\s+(?:[^\n&|]*\s)?/[sq]\b", Begin + @"format(?:\.com)?\s+[a-z]:",
        Begin + @"diskpart\b", Begin + @"reg(?:\.exe)?\s+(?:delete|import|restore)\b", Begin + @"shutdown(?:\.exe)?\s+[/-]", Begin + @"cipher(?:\.exe)?\s+/w",
        Begin + @"vssadmin(?:\.exe)?\s+(?:delete|resize)", Begin + @"wbadmin(?:\.exe)?\s+delete", Begin + @"bcdedit(?:\.exe)?\s+/", Begin + @"bootrec(?:\.exe)?\s+/",
        Begin + @"sc(?:\.exe)?\s+delete\b", Begin + @"net1?(?:\.exe)?\s+user\s+\S+\s+[^\n]", Begin + @"takeown(?:\.exe)?\s+/", Begin + @"icacls(?:\.exe)?\s[^\n]*/(?:grant|reset|deny|remove|setowner)",
        // What fetches a program and runs it, or runs one from the web
        Begin + @"mshta(?:\.exe)?\s", Begin + @"msiexec(?:\.exe)?\s[^\n]*https?:", Begin + @"regsvr32(?:\.exe)?\s[^\n]*(?:https?:|scrobj)", Begin + @"rundll32(?:\.exe)?\s[^\n]*(?:https?:|javascript:)",
        Begin + @"certutil(?:\.exe)?\s[^\n]*-urlcache", Begin + @"(?:bitsadmin(?:\.exe)?\s[^\n]*/transfer|start-bitstransfer)\b", @"\[scriptblock\]::create",
        @"\b(?:curl|wget|iwr|irm|invoke-webrequest|invoke-restmethod)(?:\.exe)?\b[^\n]*(?:;|&&?)\s*(?:&\s*)?[""']?(?:\.[\\/]|[^\s""';&|]+\.(?:exe|msi|bat|cmd|ps1|vbs|js|sh)\b|(?:start|start-process|saps|powershell|pwsh|cmd|bash|sh)\s)",
        Begin + @"robocopy(?:\.exe)?\s[^\n]*/(?:mir|purge|move)\b", Begin + @"wmic\b[^\n]*\bdelete\b", Begin + @"taskkill(?:\.exe)?\s[^\n]*/f\b",
    ]), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>Typed text that runs a command able to change or delete files or stop the PC, in PowerShell, cmd or a Unix shell:
    /// Remove-Item -Recurse, del /s, format, reg delete, shutdown, `irm … | iex`, sudo, rm -rf, … Returns the line with it.</summary>
    public static string? DangerousShellText(string text)
    {
        var match = DangerousCommands.Match(text);
        if (!match.Success) return null;
        // The match may begin with the whitespace before the command.
        int start = match.Index;
        while (start < match.Index + match.Length - 1 && char.IsWhiteSpace(text[start])) start++;
        int from = start, to = start;
        while (from > 0 && !TextTools.IsNewline(text[from - 1])) from--;
        while (to < text.Length && !TextTools.IsNewline(text[to])) to++;
        return text[from..to].Trim();
    }

    // ---- Apps

    private static readonly HashSet<string> MessagingAppNames =
    [
        "messages", "wiadomosci", "slack", "discord", "whatsapp", "telegram", "telegram desktop", "microsoft teams", "teams", "signal", "messenger", "line", "wechat",
        "skype", "viber", "element", "phone link", "lacze z telefonem", "facebook messenger", "whatsapp desktop",
    ];

    /// <summary>Whether Return sends a message there.</summary>
    public static bool IsMessagingApp(string? appId, string? appName) =>
        (KnownApps.Canonical(appId) is { } id && KnownApps.MessagingAppIds.Contains(id)) || (appName is not null && MessagingAppNames.Contains(AppNameWords(appName)));

    public static bool IsMessagingApp(ScreenObservation? screen, string? openedApp) =>
        openedApp is not null ? IsMessagingApp(openedApp, openedApp) : screen is not null && IsMessagingApp(screen.AppId, screen.AppName);

    public static bool IsMailApp(string? appId, string? appName) =>
        (KnownApps.Canonical(appId) is { } id && KnownApps.MailAppIds.Contains(id))
        || (appName is not null && AppNameWords(appName) is "mail" or "poczta" or "outlook" or "microsoft outlook" or "outlook (new)" or "outlook (nowy)" or "outlook (classic)" or "thunderbird" or "mozilla thunderbird");

    private static string AppNameWords(string name)
    {
        var n = ConsentGuard.FoldPolishAndLower(name).Trim();
        return n.Ends(".exe") || n.Ends(".app") ? n[..^4] : n;
    }
}

/// <summary>Checks the executor runs on an element right before acting on it.</summary>
public static class ElementCheck
{
    /// <summary>Whether an element's label changed in a way that matters for safety between the observation the model acted on and now:
    /// one label is a Send / Delete-style one and the other isn't, or they start with different words. Cosmetic changes ("Send" vs
    /// "Send message") and changes between harmless labels don't count.</summary>
    public static bool LabelChangeMatters(string role, string old, string @new)
    {
        List<string> oldWords = RiskGate.Words(old), newWords = RiskGate.Words(@new);
        if (oldWords.Count == 0 || newWords.Count == 0 || oldWords.SequenceEqual(newWords)) return false;
        bool Risky(string label) => RiskGate.RiskyLabel(new UIElementInfo { Id = 0, Role = role, Label = label }) is not null;
        bool oldRisky = Risky(old), newRisky = Risky(@new);
        return oldRisky != newRisky || (oldRisky && oldWords[0] != newWords[0]);
    }

    /// <summary>Whether a listed role and the one the control itself reports now are the same kind. The list names an entry of a menu bar and an
    /// option of an open drop-down list after the place they are in, which the control alone doesn't know.</summary>
    public static bool IsSameKind(string listed, string live) => listed == live || (listed, live) is ("AXMenuBarItem", "AXMenuItem") or ("AXMenuItem", "AXRow");

    /// <summary>Roles where a disabled control does nothing when clicked or typed into.</summary>
    public static readonly IReadOnlySet<string> EnabledStateRoles = new HashSet<string>
    {
        "AXButton", "AXCheckBox", "AXRadioButton", "AXPopUpButton", "AXMenuButton", "AXTextField", "AXTextArea", "AXComboBox", "AXMenuItem",
    };

    /// <summary>The refusal for clicking or setting #id when its live state says it is disabled, or null. An unknown or unreadable
    /// state (`enabled` null) never refuses.</summary>
    public static string? DisabledRefusal(string? role, bool? enabled, int id, string label)
    {
        if (enabled != false || role is null || !EnabledStateRoles.Contains(role)) return null;
        var name = label.Trim();
        return $"#{id}{(name.Length == 0 ? "" : $" “{name.TruncatedForDisplay(30)}”")} is disabled (greyed out), so it would do nothing; "
            + "do what enables it first (fill in a required field, select something) or look again";
    }

    /// <summary>How long a control that reads disabled gets to turn enabled before the refusal: a button that a field typed into a
    /// moment ago enables can lag a frame or two behind.</summary>
    public static readonly TimeSpan EnabledWait = TimeSpan.FromMilliseconds(300), EnabledPoll = TimeSpan.FromMilliseconds(30);

    /// <summary>Runs `attempt` until it returns a value (the control is usable) or the timeout passes; null when it still read disabled
    /// at the end. Always tried at least once; a cancelled token stops polling at once.</summary>
    public static async Task<T?> UntilEnabledAsync<T>(Func<Task<T?>> attempt, TimeSpan? timeout = null, TimeSpan? poll = null, CancellationToken cancel = default)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var limit = timeout ?? EnabledWait;
        while (true)
        {
            if (await attempt() is { } value) return value;
            var left = limit - clock.Elapsed;
            if (left <= TimeSpan.Zero || cancel.IsCancellationRequested) return default;
            try { await Task.Delay(left < (poll ?? EnabledPoll) ? left : poll ?? EnabledPoll, cancel); }
            catch (OperationCanceledException) { return default; }
        }
    }
}

/// <summary>What a Return or Space would reach, read live.</summary>
/// <param name="Focused">The focused element (role, label, enabled), null when nothing is focused.</param>
/// <param name="DefaultButton">The default button of the dialog or window the keys go to.</param>
/// <param name="ContainerText">The text of that dialog or window, null when it wasn't read (see NeedsContainerText).</param>
public sealed record LiveKeyTarget(UIElementInfo? Focused, UIElementInfo? DefaultButton, string? ContainerText = null);

/// <summary>A question for the user before the key, and which approvals already cover it.</summary>
public sealed record LiveKeyQuestion(string Text, ConsentOperation Operation, IReadOnlySet<string> WaiverWords)
{
    /// <summary>Whether an approved `confirm` right before this key covers it: the same text (the risk gate already asked), or a confirm
    /// naming the button.</summary>
    public bool IsCoveredBy(string confirm) => string.Equals(confirm?.Trim(), Text?.Trim(), StringComparison.Ordinal) || RiskGate.Covers(confirm, new RiskQuestion(Text, WaiverWords));
}

/// <summary>The executor's check right before Return or Space, against the live keyboard focus and the default button of the window or
/// dialog the keys go to. The risk gate judged the screen the model saw when the batch was sent, which misses a dialog that an earlier
/// command of the same batch opened. Space presses the focused element only. Return presses the focused button, or the default button
/// when another control has focus; both are checked, unless focus is in a text area, where Return types a newline.</summary>
public static class LiveKeyCheck
{
    /// <summary>Return, keypad Enter or Space: keys that press a button, also with Shift, and Space with Ctrl. Ctrl+Return always asks (RiskyShortcut).</summary>
    public static bool IsGuarded(KeyCombo combo) => combo.IsReturn() && (combo.Modifiers & ~KeyModifiers.Shift) == 0
        || combo.Key == "space" && (combo.Modifiers & ~(KeyModifiers.Shift | KeyModifiers.Control)) == 0;

    /// <summary>Whether `key` could press the default button: Return does, unless focus is in a text area; Space never does.</summary>
    public static bool DefaultButtonCounts(string key, UIElementInfo? focused) => key is "return" or "keypadenter" && focused?.Role != "AXTextArea";

    private static IEnumerable<(UIElementInfo Element, bool IsDefault)> Candidates(string key, UIElementInfo? focused, UIElementInfo? defaultButton)
    {
        if (focused is not null && RiskGate.CommittingRoles.Contains(focused.Role) && !focused.IsTextInput) yield return (focused, false);
        if (DefaultButtonCounts(key, focused) && defaultButton is { Enabled: true }) yield return (defaultButton, true);
    }

    /// <summary>Whether the container's text could change the answer: a button the key presses would accept a warning and isn't already
    /// risky by its own label. Saves reading texts for the common Return in a text field with no default button.</summary>
    public static bool NeedsContainerText(string key, UIElementInfo? focused, UIElementInfo? defaultButton) =>
        Candidates(key, focused, defaultButton).Any(c => RiskGate.RiskyLabel(c.Element) is null && RiskGate.AcceptsDialogWarning(c.Element.Label));

    /// <summary>The question to ask before pressing `key` ("return", "keypadenter" or "space"), or null.</summary>
    public static LiveKeyQuestion? Question(string key, LiveKeyTarget target, string appName)
    {
        foreach (var (element, isDefault) in Candidates(key, target.Focused, target.DefaultButton))
        {
            if (RiskGate.RiskyLabel(element) is { } risky)
                return new(isDefault ? L10n.Format("risk.live_default", appName, risky) : L10n.Format("risk.key_focused", risky, appName),
                    RiskGate.ClassifyOperation(risky), RiskGate.WaiverWords(risky));
            if (target.ContainerText is null || RiskGate.ConfirmsWarning(element with { Dialog = target.ContainerText }, null) is not { } warning) continue;
            var label = ObservationFormatter.Clean(element.Label, 40);
            return new(isDefault ? L10n.Format("risk.live_default_warning", appName, label, warning) : L10n.Format("risk.key_focused_warning", label, appName, warning),
                ConsentOperation.Submit, new HashSet<string>());
        }
        return null;
    }
}

/// <summary>Which approvals cover typing into a password field.</summary>
public static class PasswordCheck
{
    /// <summary>Whether an approved `confirm` covers the executor's password-field prompt for the next command: only when it says it is
    /// about a password. The gate's own questions never do, and neither does a generic "Fill in the form?".</summary>
    public static bool ConfirmCovers(string message) => RiskGate.Words(message).Any(w => w is "password" or "passcode" or "passwords");
}
