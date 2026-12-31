using Hyperglide.Core;
namespace Hyperglide.Platform;

public sealed partial class ActionExecutor
{
    // ---- Where keys go

    /// <summary>Hands the keyboard back when one of our windows has it, then makes sure keys would reach the right app: not a system dialog the model
    /// hasn't seen, not an app that runs as administrator, and not the previous app while an opened one is still coming up. In that case it waits a moment, but
    /// never activates the app itself: that could take the focus from a dialog the app just opened.</summary>
    private async Task PrepareKeyboardAsync(CancellationToken cancel)
    {
        var release = access.ReleaseKeyboardAsync();
        bool atOnce = release.IsCompleted;
        if (!await Now(release, cancel)) throw new FailedException("keys not sent: Hyperglide's own window kept the keyboard; click into the app first, or look again");
        if (!atOnce) await SettleAsync(FocusSettle, cancel);

        CheckInstantTarget();
        var front = access.Front;
        if (KeyboardTarget.IsUnseenSystemPrompt(front?.AppId, resolver.LastObservation?.AppId)) throw new FailedException(KeyboardTarget.SystemPromptMessage(front?.Name));
        RefuseBlocked(null);
        if (ActiveHold() is not { } held) return;
        // After one refusal in this batch, later keys are refused at once.
        for (double deadline = access.Uptime + (held.Refused ? 0 : KeyboardTimeout); ; await SettleAsync(KeyboardPoll, cancel))
        {
            front = access.Front;
            switch (KeyboardTarget.Check(held.Pid, front?.Pid, access.OwnPid, access.Uptime >= deadline))
            {
                case KeyboardTarget.Verdict.Proceed: hold = null; return;
                case KeyboardTarget.Verdict.Refuse:
                    hold = held with { Refused = true };
                    throw new FailedException(KeyboardTarget.RefusalMessage(front?.Name, held.Name));
            }
        }
    }

    private KeyboardHold? ActiveHold()
    {
        if (hold?.IsStale(resolver.LastObservation?.Timestamp, generation, access.Uptime) == true) hold = null;
        return hold;
    }

    private void CheckInstantTarget()
    {
        if (instantTarget is { } t) ThrowUnlessMatch(KeyboardTarget.MatchLiveApp(t.Pid, t.AppId, access.Front?.Pid, access.Front?.AppId, access.OwnPid));
    }

    // ---- Password fields

    private static StoppedException Password => new(ConsentStopReason.Password);

    private static void RefusePassword(FocusedField field) { if (field.IsPassword) throw Password; }
    private static void RefusePassword(UIElementInfo target) { if (target.IsSecure || ConsentGuard.IsPasswordLabel(target.Label)) throw Password; }
    private static void RefusePassword(HitElement hit)
    {
        RefusePassword(hit.Info);
        if (hit.Field is { } field) RefuseLabelled(field);
    }
    /// <summary>For the target of `set`: its label counts whatever its role is.</summary>
    private static void RefuseLabelled(FocusedField target) { if (target.Security == FieldSecurity.Secure || target.Labels.Any(ConsentGuard.IsPasswordLabel)) throw Password; }

    /// <summary>Reads what `set` is about to focus and refuses a password field. True when the target is certainly an ordinary field; until then its text is
    /// shown nowhere.</summary>
    /// <param name="beforeClick">What the click would land on must be fully known, or the action stops.</param>
    private async Task<bool> RefusePasswordTargetAsync(Resolved target, bool beforeClick, CancellationToken cancel)
    {
        if (target.Native is not { } native)
        {
            if (target.Element is not null || await Now(access.HitAsync(target.Point), cancel) is not { } under) return false;
            RefusePassword(under);
            return under.Info.IsTextInput && under.Field?.Security is null or FieldSecurity.NotSecure;
        }
        var live = await Now(access.DescribeAsync(native), cancel);
        RefuseLabelled(live);
        // The click lands on what is at the point: maybe a protected field inside a combo box or container.
        HitElement? hit = null;
        bool known = false;
        for (int attempt = 0; attempt < (beforeClick ? 2 : 1) && !known; attempt++) // A slow app gets one more try.
        {
            if ((hit = await Now(access.HitAsync(target.Point), cancel)) is not null) RefusePassword(hit);
            known = hit is not null && hit.Field?.Security != FieldSecurity.Unknown;
        }
        if (beforeClick && !known) throw Unverifiable;
        return live.Security == FieldSecurity.NotSecure && (hit is null || known);
    }

    /// <summary>A PIN, card or code field, or one of unknown kind.</summary>
    private static bool IsSensitive(FocusedField f) => f.Security != FieldSecurity.NotSecure || f.Labels.Any(ConsentGuard.HasCodeRules);

    /// <summary>The last look right before text goes in, also between two pieces of it: the focus may have moved, or the field changed its kind.</summary>
    /// <param name="isBound">`set`, or anything the user approved: it must land in `field` itself. So must a paste and text for a sensitive field.</param>
    private async Task ValidateTextAsync(FocusedField field, bool isBound, bool pastes, int? app, CancellationToken cancel)
    {
        var live = await Now(access.FocusedFieldAsync(), cancel);
        RefusePassword(live);
        if (live.Security == FieldSecurity.Unknown && field.Security != FieldSecurity.Unknown) throw Unverifiable;
        if (access.Front?.Pid != app) throw Changed;
        if (isBound || pastes || IsSensitive(field))
        {
            if (field.Element is null || live.Element is null) throw Unverifiable; // Nothing to compare with; that is not a change.
            if (!field.IsSameElement(live)) throw Changed;
        }
        if (pastes && field.Element?.Pid != app) throw Changed;
        focusBeforeKey = null;
    }

    private async Task RequireSameFocusAsync(FocusedField expected, CancellationToken cancel)
    {
        var live = await Now(access.FocusedFieldAsync(), cancel);
        RefusePassword(live);
        // A kind that settled meanwhile (unknown, now an ordinary field) is fine.
        if (!expected.IsSameElement(live) || (expected.Security != live.Security && (expected.Security, live.Security) != (FieldSecurity.Unknown, FieldSecurity.NotSecure))) throw Changed;
    }

    // ---- The focus after Tab and Return

    /// <summary>The focus text is about to go to. After a Tab or Return, also one from an earlier batch, it waits for the focus to move: apps report it a little
    /// later, and the old field would hide a password field.</summary>
    private async Task<FocusedField> FocusForTextAsync(CancellationToken cancel)
    {
        if (focusBeforeKey is not { } note) return await Now(access.FocusedFieldAsync(), cancel);
        var field = await Now(FocusAfterAsync(note, cancel), cancel);
        focusBeforeKey = field.Security == FieldSecurity.Unknown ? note with { HasWaited = true } : null;
        return field;
    }

    /// <summary>When the key probably moved the focus (a Tab, or Return in a single-line field), polls until it changes: web views report it a few frames later. In a
    /// text area Return stays, so that takes one reading. When nothing new shows in time the last reading counts, unless Rules asks for a question: then the kind
    /// is unknown.</summary>
    private async Task<FocusedField> FocusAfterAsync(FocusNote note, CancellationToken cancel)
    {
        var previous = note.Field;
        bool tab = note.Key == "\t", mayMove = tab || previous.Role is "AXTextField" or "AXComboBox";
        // A key before this one that never seemed to land stays open, whatever this one is.
        bool open = mayMove || previous.Security == FieldSecurity.Unknown, polls = mayMove && !note.HasWaited;
        double deadline = access.Uptime + FocusMoveTimeout;
        FocusedField field;
        do
        {
            if (polls) await SettleAsync(FocusPoll, cancel);
            field = await Now(access.FocusedFieldAsync(), cancel);
            if (!field.IsSameElement(previous) && (!open || field.Element is not null || previous.Element is null)) return field;
            if (await ShowsInsertedTabAsync(field, note, cancel)) return field;
        } while (polls && access.Uptime < deadline);
        bool asks = tab ? Rules.AsksAfterTabThatKeptFocus : mayMove && Rules.AsksAfterReturnThatKeptFocus;
        bool staysOpen = previous.Security == FieldSecurity.Unknown && (Rules.AsksAfterTabThatKeptFocus || Rules.AsksAfterReturnThatKeptFocus);
        return (asks || staysOpen) && field.Security == FieldSecurity.NotSecure ? field with { Security = FieldSecurity.Unknown } : field;
    }

    private async Task NoteFocusAsync(IReadOnlyList<KeyCombo> combos, CancellationToken cancel)
    {
        if (combos.LastOrDefault(c => c.FocusMovingKey() is not null)?.FocusMovingKey() is not { } key) return;
        var field = await FocusForTextAsync(cancel);
        focusBeforeKey = new(field, key, key == "\t" && combos.Count == 1 ? await TextBeforeTabAsync(field, cancel) : null);
    }

    private bool TakesTab(FocusedField f) => Rules is { InsertedTabNeedsNoQuestion: true } and ({ AsksAfterTabThatKeptFocus: true } or { AsksAfterReturnThatKeptFocus: true })
        && f is { Role: "AXTextArea", Element: not null, IsPassword: false };
    private async Task<TextState?> TextBeforeTabAsync(FocusedField field, CancellationToken cancel) => TakesTab(field) ? await Now(access.TextStateAsync(field.Element!), cancel) : null;
    private async Task<bool> ShowsInsertedTabAsync(FocusedField field, FocusNote note, CancellationToken cancel) =>
        note is { Key: "\t", Text: { } before } && TakesTab(field) && field.Security == FieldSecurity.NotSecure && field.IsSameElement(note.Field)
        && await Now(access.TextStateAsync(field.Element!), cancel) is { } now && now.Shows(note.Inserted, before);

    // ---- set

    /// <summary>Focuses the target, checks that the focus landed on it, selects all, then types (or deletes when the text is empty). A target that takes no text, or a
    /// focus that stays elsewhere, is refused before Ctrl+A: otherwise the document around the field would be selected and replaced.</summary>
    private async Task SetAsync(AgentAction.Set action, CancellationToken cancel)
    {
        var (target, text) = (action.Target, action.Text);
        var info = target is Target.Element e ? resolver.Resolve(e.Id)?.Info : null;
        if (target is Target.Element { Id: var id } && SetFocusCheck.Preflight(info?.Role, id) is { } refusal) throw new FailedException(refusal);
        if (info is not null) RefusePassword(info);
        bool codeField = info is not null && ConsentGuard.HasCodeRules(info.Label); // PIN, CVV, card number: these ask.
        var resolved = await ResolveEnabledAsync(target, cancel);
        // Before the text is shown, any question or a click: what the target is now, or what is under the point.
        bool kindKnown = await RefusePasswordTargetAsync(resolved, false, cancel);
        Announce(action, codeField ? L10n.Format("executor.activity.set_secure", Phrase(target))
            : kindKnown ? L10n.Format("executor.activity.set_text", Phrase(target), FirstPart(text).TruncatedForDisplay(32)) : L10n.Format("executor.activity.set_hidden", Phrase(target)), cancel);

        bool isShell = RiskGate.DangerousShellText(text) is not null;
        bool sends = text.Any(IsNewline) && access.Front is { } front && RiskGate.IsMessagingApp(front.AppId, front.Name);
        // Text after a Tab or Return goes to another field and asks for itself when every change does. A shell command is always shown whole.
        var own = FirstPart(text);
        bool moreFollows = settings.ConfirmEveryChange && !isShell && !input.WillPaste(text) && HasText(text[own.Length..]);
        Approval? approved = null;
        bool risky = codeField || isShell || sends;
        if (ShouldConfirm(action, risky))
            approved = await RequestAsync(new(codeField ? ConsentOperation.Password : sends ? ConsentOperation.Send : ConsentOperation.Set, $"set:{target.ShortDescription}|{text}", risky)
            {
                Detail = L10n.Format("risk.consent.set_value", Phrase(target)), ElementId = IdOf(target), Element = resolved.Native, Point = resolved.Native is null ? resolved.Point : null,
                TypedText = moreFollows ? string.Concat(own.Where(c => c != '\t' && !IsNewline(c))) + " …" : text, TypedTextIsSensitive = codeField || !kindKnown,
            }, cancel);

        var field = codeField ? null : await FocusWithoutClickingAsync(resolved, cancel);
        if (field is null)
        {
            await PassThroughAsync([resolved.Point], async () =>
            {
                RefuseBlocked(resolved.Point);
                await GlideAsync(resolved.Point, cancel);
                if (approved is not null) await VerifyAsync(approved, cancel);
                // It may have become a password field while the question was up or the pointer moved.
                if (resolved.Native is not null) await RefusePasswordTargetAsync(resolved, true, cancel);
                await VerifyClickPointAsync(target, resolved, true, cancel);
                if (resolved.Native is null)
                {
                    if (target is not Target.Point || await Now(access.HitAsync(resolved.Point), cancel) is not { Info: { IsTextInput: true, Enabled: true } } hit || hit.Element.Pid != access.Front?.Pid) throw Unverifiable;
                    RefusePassword(hit);
                }
                await input.ClickAsync(resolved.Point, MouseButton.Left, 1, 0, cancel);
                cancel.ThrowIfCancellationRequested();
                overlay.ShowClickRipple(resolved.Point);
                await SettleAsync(ClickSettle, cancel);
            }, cancel);
            await PrepareKeyboardAsync(cancel);
            field = await FocusAfterClickAsync(resolved, target, cancel);
        }
        focusBeforeKey = null; // This target has the focus now.
        await PrepareKeyboardAsync(cancel);
        RefusePassword(field); // The element list may not have known, as with a point target.
        if (!codeField && field.Security != FieldSecurity.NotSecure)
            approved = await RequestAsync(new(ConsentOperation.Password, $"set-secure:{target.ShortDescription}|{text}", true)
            {
                Detail = L10n.Format("risk.consent.set_value", Phrase(target)), ElementId = IdOf(target), Element = field.Element ?? resolved.Native, TypedText = text, TypedTextIsSensitive = true,
            }, cancel);

        await PrepareKeyboardAsync(cancel);
        if (approved is not null) await VerifyAsync(approved, cancel);
        await RequireSameFocusAsync(field, cancel);
        await input.PressAsync([new(KeyModifiers.Control, "a")], cancel);
        await SettleAsync(KeySettle, cancel);
        if (text.Length > 0) { await TypeGuardedAsync(text, field, action, approved, cancel); return; }
        if (approved is not null) await VerifyAsync(approved, cancel);
        await RequireSameFocusAsync(field, cancel);
        await input.PressAsync([new(0, "backspace")], cancel);
        await SettleAsync(KeySettle, cancel);
    }

    /// <summary>The fast way into a field: the app focuses it through accessibility, without glide and click. Only in the app in front, and only when reading the
    /// focus back shows the target has it. Null: click it instead.</summary>
    private async Task<FocusedField?> FocusWithoutClickingAsync(Resolved target, CancellationToken cancel)
    {
        if (target.Native is not { } native || target.Element!.Pid != access.Front?.Pid) return null;
        await PrepareKeyboardAsync(cancel);
        await RefusePasswordTargetAsync(target, false, cancel);
        if (!await Now(access.SetFocusAsync(native), cancel)) return null;
        var field = await access.FocusedFieldAsync();
        return SetFocusCheck.FocusLanded(field.Role, await Now(access.RelationAsync(field.Element, native), cancel)) ? field : null;
    }

    private async Task<FocusedField> FocusAfterClickAsync(Resolved resolved, Target target, CancellationToken cancel)
    {
        for (double deadline = access.Uptime + LandTimeout; ; await SettleAsync(LandPoll, cancel))
        {
            bool late = access.Uptime >= deadline;
            var field = await Now(access.FocusedFieldAsync(), cancel);
            var relation = resolved.Native is { } native ? await Now(access.RelationAsync(field.Element, native), cancel) : FocusRelation.Unknown;
            var decision = SetFocusCheck.Decide(resolved.Native is not null, field.Role, relation, late, target.ShortDescription);
            if (decision.Kind == FocusDecisionKind.Proceed) return field;
            if (decision.Kind == FocusDecisionKind.Refuse) throw new FailedException(decision.Message!);
        }
    }

    // ---- Typing

    private const int MostOfLine = 2000;
    /// <summary>What was typed into an app since the last Return.</summary>
    private (int? Pid, string? Text) typedLine;

    private async Task TypeInputAsync(string text, FocusedField field, bool isBound, int? app, CancellationToken cancel)
    {
        bool pastes = input.WillPaste(text);
        await input.TypeAsync(text, () => ValidateTextAsync(field, isBound, pastes, app, cancel), () => hasSentText |= HasText(text), cancel);
        cancel.ThrowIfCancellationRequested();
    }

    /// <summary>Types in parts that end after each Tab or Return, because those can move the focus, from a user name to a password field for example. The focus is read
    /// after each of them, and every part gets its own checks and questions.</summary>
    private async Task TypeGuardedAsync(string text, FocusedField field, AgentAction action, Approval? approvedSet, CancellationToken cancel)
    {
        bool pastes = input.WillPaste(text), isSet = action is AgentAction.Set;
        FocusNote? note = null;
        int index = 0;
        bool approvedWhole = false;
        // A Tab cuts a command into parts that look harmless one by one.
        if (!pastes && approvedSet is null && !settings.ConfirmEveryChange && RiskGate.DangerousShellText(text) is not null && !FocusParts(text).Any(p => RiskGate.DangerousShellText(p) is not null))
        {
            var app = access.Front;
            await VerifyForKeysAsync(await RequestAsync(new(ConsentOperation.Type, "type:" + text, true)
            {
                Detail = L10n.Format("risk.consent.type_into", app?.Name ?? L10n.Tr("risk.app_fallback")), Element = field.Element, TypedText = text, TypedTextIsSensitive = field.Security != FieldSecurity.NotSecure, IsKeyAction = true,
            }, cancel), cancel);
            approvedWhole = true;
        }
        foreach (var part in pastes ? [text] : FocusParts(text))
        {
            bool first = index++ == 0;
            if (!first && note is not null)
            {
                field = await Now(FocusAfterAsync(note, cancel), cancel);
                RefusePassword(field);
                if (HasText(part)) Announce(action, TypeDescription(part, field), cancel);
            }
            var front = access.Front;
            var textBefore = !pastes && part.EndsWith('\t') ? await TextBeforeTabAsync(field, cancel) : null;
            // A further Tab or Return on its own puts nothing into a field of unknown kind.
            bool sensitive = field.Security != FieldSecurity.NotSecure && (first || HasText(part));
            int newline = pastes ? -1 : part.AsSpan().IndexOfAny('\n', '\r');
            var body = newline < 0 ? part : part[..newline];
            bool sends = pastes && part.Any(IsNewline) && RiskGate.IsMessagingApp(front?.AppId, front?.Name);
            bool isBound = isSet;
            if (body.Length > 0)
            {
                // With what is already on the line: a command may be typed in several steps.
                var line = typedLine.Pid == front?.Pid ? typedLine.Text + body : body;
                bool addsUp = !approvedWhole && typedLine.Pid == front?.Pid && RiskGate.DangerousShellText(line) is not null, risky = sensitive || sends || addsUp || RiskGate.DangerousShellText(body) is not null;
                if (first && approvedSet is not null && !(sensitive && approvedSet.Snapshot.Operation != ConsentOperation.Password)) await VerifyForKeysAsync(approvedSet, cancel);
                else if (ShouldConfirm(action, risky))
                {
                    var approved = await RequestAsync(new(sensitive ? ConsentOperation.Password : sends ? ConsentOperation.Send : ConsentOperation.Type, (pastes ? "paste:" : "type:") + body, risky)
                    {
                        Detail = L10n.Format("risk.consent.type_into", front?.Name ?? L10n.Tr("risk.app_fallback")), Element = field.Element, TypedText = addsUp ? line : body, TypedTextIsSensitive = sensitive, IsKeyAction = true,
                    }, cancel);
                    isBound = true;
                    if (addsUp) line = "";
                    await VerifyForKeysAsync(approved, cancel);
                }
                else
                {
                    // A paste brings its Returns along; typed text asks at its Return.
                    if (pastes) await AskOwedAsync(cancel);
                    await PrepareKeyboardAsync(cancel);
                }
                if (isSet && first) await RequireSameFocusAsync(field, cancel);
                await TypeInputAsync(body, field, isBound, front?.Pid, cancel);
                typedLine = (front?.Pid, line.Length > MostOfLine ? line[^MostOfLine..] : line);
            }
            if (newline >= 0)
            {
                // Checked right before the key: the text just typed may have enabled a default button, or a dialog may have come up.
                if (body.Length > 0) await SettleAsync(KeySettle, cancel);
                await PrepareKeyboardAsync(cancel);
                await CheckReturnAsync(sensitive, cancel);
                await TypeInputAsync("\n", field, isBound, front?.Pid, cancel);
                typedLine = default;
                await SettleAsync(KeySettle, cancel);
            }
            // Text went in with the user's yes: that field needs no further question about an earlier Tab.
            if (HasText(part) && field.Security == FieldSecurity.Unknown) field = field with { Security = FieldSecurity.NotSecure };
            if (pastes) continue;
            note = part.EndsWith('\t') ? new(field, "\t", textBefore, part.Length) : newline >= 0 ? new(field, "\n", null, part.Length) : null;
            focusBeforeKey = note ?? focusBeforeKey; // Now, because a "no" to the next part ends this action.
        }
        await SettleAsync(TypeSettle, cancel);
    }

    /// <summary>Asks before a Return in typed text that would press a risky button, accept a warning or send a message.</summary>
    private async Task CheckReturnAsync(bool sensitiveField, CancellationToken cancel)
    {
        const string key = "return";
        var target = await Now(access.KeyTargetAsync(key), cancel) ?? throw Unverifiable;
        var front = access.Front;
        var question = LiveKeyCheck.Question(key, target, front?.Name ?? L10n.Tr("risk.app_fallback"));
        bool sends = RiskGate.IsMessagingApp(front?.AppId, front?.Name), risky = question is not null || sends;
        var combo = new KeyCombo(0, key);
        if (!ShouldConfirm(new AgentAction.Key([combo]), risky))
        {
            if (!await AskOwedAsync(cancel)) return;
            await PrepareKeyboardAsync(cancel);
            if (access.Front?.Pid != front?.Pid) throw Changed;
            await CheckReturnAsync(sensitiveField, cancel);
            return;
        }
        await VerifyForKeysAsync(await RequestAsync(new(question?.Operation ?? (sends ? ConsentOperation.Send : ConsentOperation.Shortcut), $"key:{key}|\n", risky)
        {
            Detail = L10n.Format("risk.consent.shortcut_key", combo.WindowsName()), TypedText = "\n", TypedTextIsSensitive = sensitiveField, IsKeyAction = true, KeyName = key, IsPlainReturn = true,
        }, cancel), cancel);
    }

    // ---- key

    /// <summary>Presses `combos` in order. Return, Space, risky shortcuts, Tabs and keys that enter text are checked one by one, right before the key, each repeat too;
    /// the others go out together. Keys of the user's own instant command (`byUser`, "paste") aren't the model's text.</summary>
    private async Task PressCheckedAsync(IReadOnlyList<KeyCombo> combos, bool byUser, CancellationToken cancel)
    {
        var pending = new List<KeyCombo>();
        async Task Flush()
        {
            if (pending.Count == 0) return;
            await NoteFocusAsync(pending, cancel);
            CheckInstantTarget();
            await input.PressAsync([.. pending], cancel);
            cancel.ThrowIfCancellationRequested();
            pending.Clear();
        }
        foreach (var combo in combos)
        {
            bool entersText = combo.EntersText() && !byUser, tabs = combo.TabsToAnotherField() && !byUser;
            var front = access.Front;
            if (!LiveKeyCheck.IsGuarded(combo) && RiskGate.RiskyShortcut(combo, front?.AppId, front?.Name) is null && !settings.ConfirmEveryChange && owedQuestion is null && !entersText && !tabs) { pending.Add(combo); continue; }
            if (pending.Count > 0)
            {
                await Flush();
                await SettleAsync(KeySettle, cancel); // The focus must follow those keys before it is read.
            }
            for (int i = 0; i < combo.RepeatCount; i++)
            {
                if (i > 0) await SettleAsync(KeySettle, cancel);
                await PressOneAsync(combo with { RepeatCount = 1 }, entersText, cancel);
            }
        }
        await Flush();
    }

    private async Task PressOneAsync(KeyCombo combo, bool entersText, CancellationToken cancel)
    {
        await PrepareKeyboardAsync(cancel);
        await NoteFocusAsync([combo], cancel); // Before the checks, so nothing comes between them and the key.
        FocusedField? field = null;
        if (entersText) RefusePassword(field = await FocusForTextAsync(cancel));
        bool kindUnknown = field?.Security == FieldSecurity.Unknown;
        var pasted = entersText && combo.Pastes() ? await Now(PastedAsync(combo), cancel) : null;
        var front = access.Front;
        var app = front?.Name ?? L10n.Tr("risk.app_fallback");
        var operation = RiskGate.RiskyShortcut(combo, front?.AppId, front?.Name);
        // In a text field of File Explorer (a rename, the search box) Delete removes a letter, not a file.
        if (operation == ConsentOperation.Delete && await Now(access.FocusedFieldAsync(), cancel) is { Role: { } role })
            operation = RiskGate.RiskyShortcut(combo, front?.AppId, front?.Name, new() { Id = 0, Role = role });
        LiveKeyQuestion? question = null;
        if (LiveKeyCheck.IsGuarded(combo))
        {
            var target = await Now(access.KeyTargetAsync(combo.Key), cancel) ?? throw Unverifiable;
            question = LiveKeyCheck.Question(combo.Key, target, app);
            if (combo.IsReturn() && target.Focused is { IsTextInput: false } file && (RiskGate.IsProgramFile(front?.AppId, file.Label) || await Now(access.StartsProgramAsync(null), cancel) is not false)) operation ??= ConsentOperation.Open;
        }
        // What is pasted counts as if it were typed, together with what is already on the line.
        var line = typedLine.Pid == front?.Pid ? typedLine.Text + pasted?.Text : pasted?.Text;
        bool pastesDanger = pasted is { IsKnown: false } || pasted?.Text is { } clip && (RiskGate.DangerousShellText(clip) is not null || RiskGate.DangerousShellText(line!) is not null);
        bool risky = operation is not null || question is not null || kindUnknown || pastesDanger, isBound = false;
        if (ShouldConfirm(new AgentAction.Key([combo]), risky))
        {
            // If a model confirm was left for this step (owesGates), check if the live app
            // has a risk gate question. If yes, use live consent flow (asks live question).
            // If no, ask the owed confirm directly.
            if (owesGates && owedQuestion is not null)
            {
                owesGates = false; // Consume it
                var frontApp = access.Front;
                var liveRisk = RiskGate.RiskyShortcut(combo, frontApp?.AppId, frontApp?.Name);
                if (liveRisk is not null)
                {
                    // Live app has a risk gate question: use live consent flow.
                    var approved = await RequestAsync(new(liveRisk.Value, $"key:{combo.Modifiers}+{combo.Key}", true)
                    {
                        Detail = kindUnknown && combo.TypesCharacter() ? L10n.Format("risk.consent.type_into", app) : L10n.Format("risk.consent.shortcut_key", combo.WindowsName()), IsKeyAction = true, KeyName = combo.Key,
                        IsPlainReturn = combo.Modifiers == 0 && combo.IsReturn(), TypedText = pastesDanger ? line : null, TypedTextIsSensitive = kindUnknown,
                    }, cancel);
                    isBound = true;
                    await VerifyForKeysAsync(approved, cancel);
                }
                else
                {
                    // Live app has no risk gate question: ask the owed confirm.
                    await AskAsync(owedQuestion, cancel);
                    isBound = true;
                }
            }
            else if (!combo.TabsToAnotherField() && await AskOwedAsync(cancel))
            {
                isBound = true;
            }
            else
            {
                var approved = await RequestAsync(new(question?.Operation ?? operation ?? (kindUnknown ? ConsentOperation.Password : pastesDanger ? ConsentOperation.Type : ConsentOperation.Shortcut), $"key:{combo.Modifiers}+{combo.Key}", risky)
                {
                    // The character itself may be part of a secret: then the question names only the app.
                    Detail = kindUnknown && combo.TypesCharacter() ? L10n.Format("risk.consent.type_into", app) : L10n.Format("risk.consent.shortcut_key", combo.WindowsName()), IsKeyAction = true, KeyName = combo.Key,
                    IsPlainReturn = combo.Modifiers == 0 && combo.IsReturn(), TypedText = pastesDanger ? line : null, TypedTextIsSensitive = kindUnknown,
                }, cancel);
                isBound = true;
                await VerifyForKeysAsync(approved, cancel);
            }
        }
        else if (!combo.TabsToAnotherField() && await AskOwedAsync(cancel))
        {
            await PressOneAsync(combo, entersText, cancel);
            return;
        }
        if (field is not null) await ValidateTextAsync(field, isBound, combo.Pastes(), front?.Pid, cancel);
        CheckInstantTarget();
        cancel.ThrowIfCancellationRequested();
        if (pasted is not null && pasted.Stamp != input.ClipboardStamp) throw Changed; // Something else was copied since it was read.
        await input.PressAsync([combo], cancel);
        if (combo.IsReturn()) typedLine = default;
        if (pasted?.Text is { } went)
        {
            var rest = pastesDanger ? "" : (line ?? went)[((line ?? went).LastIndexOfAny(['\n', '\r']) + 1)..];
            typedLine = (front?.Pid, rest.Length > MostOfLine ? rest[^MostOfLine..] : rest);
        }
        if (entersText && combo.TypesCharacter()) hasSentText = true;
    }

    /// <summary>What the shortcut would paste. Win+V offers earlier copies, which nobody can read in advance.</summary>
    private Task<ClipboardText> PastedAsync(KeyCombo combo) =>
        combo.Modifiers.HasFlag(KeyModifiers.Win) ? Task.FromResult(new ClipboardText(false, null, input.ClipboardStamp)) : input.ClipboardTextAsync();

    /// <summary>Characters that go (or, after a Tab or Return, may go) into a password field or one of unknown kind are never shown.</summary>
    private async Task<string> KeyDescriptionAsync(IReadOnlyList<KeyCombo> combos, bool areKnown, CancellationToken cancel)
    {
        var names = L10n.Format("executor.activity.key", string.Join(' ', combos.Select(c => c.WindowsName())));
        if (!areKnown || !combos.Any(c => c.TypesCharacter() && c.Key != "space")) return names;
        await PrepareKeyboardAsync(cancel);
        var field = await FocusForTextAsync(cancel);
        return field.IsPassword || field.Security == FieldSecurity.Unknown || combos.Any(c => c.FocusMovingKey() is not null) ? L10n.Tr("executor.activity.type_unknown") : names;
    }

    // ---- Text

    private static bool IsNewline(char c) => c is '\n' or '\r';
    /// <summary>Anything besides Tabs and Returns.</summary>
    private static bool HasText(string text) => text.Any(c => c != '\t' && !IsNewline(c));

    /// <summary>"user\t\tcity\n" → "user\t", "\t", "city\n".</summary>
    internal static List<string> FocusParts(string text)
    {
        var parts = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') continue;
            if (text[i] != '\t' && !IsNewline(text[i])) continue;
            parts.Add(text[start..(i + 1)]);
            start = i + 1;
        }
        if (start < text.Length) parts.Add(text[start..]);
        return parts;
    }
    /// <summary>What a description may show: later parts may go into a password field and are described when they are typed.</summary>
    private static string FirstPart(string text) => FocusParts(text) is [var first, ..] ? first : text;

    private static string TypeDescription(string text, FocusedField field) => field.Security switch
    {
        FieldSecurity.Secure => L10n.Tr("executor.activity.type_secure"),
        FieldSecurity.Unknown => L10n.Tr("executor.activity.type_unknown"),
        _ => L10n.Format("executor.activity.type_text", text.TruncatedForDisplay(40)),
    };
}
