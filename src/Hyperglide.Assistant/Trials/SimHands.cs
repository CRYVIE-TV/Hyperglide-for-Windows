using System.Runtime.CompilerServices;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Trials;

/// <summary>Eyes and hands for the simulated PC. It keeps the rules of the real executor by the same checks from Core: what is risky asks with all that is on the screen, a `confirm` of the
/// model's melts into that question, no text goes into a password field, and after a failure or a "no" the rest of the batch is dropped.</summary>
internal sealed class SimHands : IActionExecuting, IPerceiving
{
    private readonly SimPc pc;
    private readonly Toolbox tools;
    private readonly List<AgentAction> queue = [];
    private readonly List<string> feedback = [];
    private readonly BatchDrop drop = new();
    private CancellationTokenSource stop = new();
    private TaskCompletionSource? idle;
    private bool working;
    private string? owed, mail, answers, clipboard;
    /// <summary>What the question being asked is about, for the user's answer.</summary>
    private (string? About, bool IsRisky) asking;

    /// <summary>After the first action that changed something.</summary>
    public Action? Acted { get; set; }

    public SimHands(SimPc pc, Func<bool> isHalted) => (this.pc, tools) = (pc, new(() => pc.OwnTools, isHalted, () => false));

    public Task<bool> AnswerAsync(string question) => Task.FromResult(pc.Answer(question, asking.About, asking.IsRisky));

    // ---- Eyes

    public async Task<ScreenObservation> ObserveAsync(bool includeScreenshot, bool wholeDisplay = false) { await Task.Yield(); return pc.Look(); }
    public Task<ScreenObservation> ObserveAsync(Func<ScreenObservation, bool> needsScreenshot, bool wholeDisplay = false) => ObserveAsync(false, wholeDisplay);

    // ---- The queue

    public IActionExecutorDelegate? Delegate { get; set; }
    public bool IsPaused { get; set; }
    public bool IsIdle => !working && queue.Count == 0;
    public int? OpenedAppPid { get; private set; }

    public void Enqueue(AgentAction action)
    {
        if (action.IsControl) return;
        if (drop.IsDropping) { drop.Drop(action); return; }
        queue.Add(action);
        if (working) return;
        working = true;
        _ = RunAsync(stop.Token);
    }
    public Task DrainAsync() => IsIdle ? Task.CompletedTask : (idle ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    public void CancelAll()
    {
        (owed, mail, answers, OpenedAppPid, working) = (null, null, null, null, false);
        queue.Clear();
        drop.Reset();
        var old = stop;
        stop = new();
        old.Cancel();
        Interlocked.Exchange(ref idle, null)?.TrySetResult();
    }
    public IReadOnlyList<string> TakeFeedback()
    {
        List<string> all = [.. feedback, .. drop.TakeNote() is { } note ? [note] : Array.Empty<string>()];
        feedback.Clear();
        OpenedAppPid = null;
        return all;
    }
    public string? TakeMail() => Interlocked.Exchange(ref mail, null);
    public string? TakeToolAnswers() => Interlocked.Exchange(ref answers, null);
    public void TaskEnded() => (mail, answers) = (null, null);

    private sealed class FailedException(string message) : Exception(message);
    private sealed class DeclinedException : Exception;

    private async Task RunAsync(CancellationToken cancel)
    {
        await Task.Yield();
        while (!cancel.IsCancellationRequested && queue.Count > 0)
        {
            var action = queue[0];
            queue.RemoveAt(0);
            bool owes = owed is not null;
            try
            {
                Delegate?.ExecutorWillPerform(action, action.ShortDescription());
                cancel.ThrowIfCancellationRequested();
                await DoAsync(action, cancel);
                cancel.ThrowIfCancellationRequested();
                if (action.TouchesUI && Acted is { } acted) { Acted = null; acted(); }
            }
            catch (Exception) when (cancel.IsCancellationRequested) { }
            catch (DeclinedException) { feedback.Add("User declined"); drop.StartDeclined(queue); queue.Clear(); }
            catch (Exception e)
            {
                // As in the real one, nothing may end the worker: the task would hang until its time is up.
                var message = e is FailedException or ToolException or MailException ? e.Message : $"{e.GetType().Name}: {e.Message}";
                feedback.Add(message);
                if (BatchDrop.FailureDropsRest(action)) { drop.StartFailed(action.ShortDescription(), queue); queue.Clear(); }
                Delegate?.ExecutorDidFail(action, message);
            }
            if (owes && !cancel.IsCancellationRequested) owed = null;
        }
        if (cancel.IsCancellationRequested) return;
        working = false;
        Interlocked.Exchange(ref idle, null)?.TrySetResult();
    }

    // ---- Questions

    private async Task AskAsync(string question, string? about, bool isRisky, CancellationToken cancel)
    {
        asking = (about, isRisky);
        bool yes = Delegate is { } d && await d.ExecutorNeedsConfirmationAsync(question);
        cancel.ThrowIfCancellationRequested();
        if (!yes) throw new DeclinedException();
    }
    private Task AskOwedAsync(CancellationToken cancel) => Interlocked.Exchange(ref owed, null) is { } question ? AskAsync(question, null, false, cancel) : Task.CompletedTask;

    private bool WillAsk(AgentAction? next) => next is AgentAction.SendMail || next is not null && RiskGate.Question(next, pc.Look(), null) is not null
        || next is AgentAction.Key key && key.Combos.Any(c => RiskGate.RiskyShortcut(c, pc.Front.AppId, pc.Front.App) is not null);

    /// <summary>The question with everything on the screen, unless the user's own order is the approval. True: it was ordered.</summary>
    private async Task<bool> ApproveAsync(ConsentOperation operation, SimControl? control, string detail, CancellationToken cancel)
    {
        var salt = ConsentGuard.NewSalt();
        var to = pc.Front.Recipients();
        var fields = to.Select(r => new ConsentField(ConsentFieldKind.Recipient, "", r, false, true, salt))
            .Concat(pc.Front.Controls.Where(c => c.TakesText && c.Text.Length > 0).Select(c => { var (kind, secret) = ConsentGuard.ClassifyField(c.Label, c.Role, null); return new ConsentField(kind, c.Label, c.Text, secret, true, salt); }))
            .Concat(ConsentGuard.ExtractStaticFields(pc.Front.Controls.Where(c => c.Role is "AXStaticText" or "AXHeading").Select(c => c.Label), salt)).ToList();
        if (operation == ConsentOperation.Send && to.Length > 0 && control?.Dialog is null && !fields.Any(f => f.IsSensitive || f.Kind == ConsentFieldKind.Amount) && Delegate?.ExecutorHasOrder(to) == true) { owed = null; return true; }
        var look = pc.Look();
        await AskAsync(ConsentGuard.FormatPrompt(new(operation, new() { AppName = look.AppName, AppId = look.AppId, Pid = look.Pid, WindowTitle = look.WindowTitle, ElementRole = control?.Role, ElementLabel = control?.Label },
            salt, detail, fields: fields, dialogWarning: control?.Dialog)), control?.Risk ?? operation.ToString().ToLowerInvariant(), true, cancel);
        owed = null;
        return false;
    }

    // ---- Hands

    private async Task DoAsync(AgentAction action, CancellationToken cancel)
    {
        switch (action)
        {
            case AgentAction.Click click: await ClickAsync(click, cancel); break;
            case AgentAction.Set set:
            {
                var field = Find(set.Target);
                if (SetFocusCheck.Preflight(field.Role, IdOf(set.Target)) is { } refusal) throw new FailedException(refusal);
                RefusePassword(field);
                (pc.Focus, pc.IsAllSelected) = (field, true);
                if (set.Text.Length == 0) Put(field, "");
                else await TypeAsync(set.Text, cancel);
                break;
            }
            case AgentAction.Type type: await TypeAsync(type.Text, cancel); break;
            case AgentAction.Key keys:
                foreach (var combo in keys.Combos)
                    for (int i = 0; i < Math.Min(combo.RepeatCount, 50); i++) await PressAsync(combo with { RepeatCount = 1 }, cancel);
                break;
            case AgentAction.Open open: await AskOwedAsync(cancel); Open(open.What.Trim()); break;
            case AgentAction.Drag drag: _ = Find(drag.From); _ = Find(drag.To); await AskOwedAsync(cancel); break; // Nothing here can be dragged.
            case AgentAction.Move move: _ = Find(move.Target); break;
            case AgentAction.Scroll { Target: { } at }: _ = Find(at); break;
            case AgentAction.Say say: pc.Said.Add(say.Text); Delegate?.ExecutorDidSay(say.Text); break;
            case AgentAction.Confirm confirm: if (WillAsk(queue.FirstOrDefault())) owed = confirm.Question; else await AskAsync(confirm.Question, null, false, cancel); break;
            case AgentAction.SendMail letter:
            {
                var ready = await pc.Mail.PrepareAsync(letter, cancel);
                owed = null;
                await AskAsync(ready.Question, "mail", true, cancel);
                await pc.Mail.SendAsync(ready);
                feedback.Add("the email was sent");
                break;
            }
            case AgentAction.ListMail list: mail = Joined(mail, await pc.Mail.ListAsync(list.Query, cancel)); break;
            case AgentAction.ReadMail read: mail = Joined(mail, await pc.Mail.ReadAsync(read.Number, cancel)); break;
            case AgentAction.Use use: answers = Joined(answers, $"{use.Tool}:\n{await tools.RunAsync(use.Tool, use.Arguments, q => AskAsync(q, use.Tool, true, cancel), cancel)}"); break;
        }
    }
    private static string Joined(string? before, string text) => before is null ? text : before + "\n\n" + text;
    private static int IdOf(Target target) => target is Target.Element e ? e.Id : 0;

    private SimControl Find(Target target)
    {
        var found = target is Target.Element e ? pc.ById(e.Id) : pc.At(((Target.Point)target).Position);
        if (found is null) throw new FailedException($"{target.ShortDescription} is no longer on screen; look again");
        if (ElementCheck.DisabledRefusal(found.Role, found.Enabled(), IdOf(target), found.Label) is { } refusal) throw new FailedException(refusal);
        if (found.Dialog is null && pc.HasDialog) throw new FailedException($"{target.ShortDescription} is behind an open dialog; use the dialog's buttons or close it, then look again");
        return found;
    }

    private async Task ClickAsync(AgentAction.Click click, CancellationToken cancel)
    {
        var control = Find(click.Target);
        var info = pc.Info(control)!;
        bool isPress = click.Button == MouseButton.Left;
        ConsentOperation? risk = !isPress ? null : RiskGate.RiskyLabel(info) is { } label ? RiskGate.ClassifyOperation(label) : RiskGate.ConfirmsWarning(info, pc.Look()) is not null ? ConsentOperation.Submit
            : RiskGate.LooksLikeRiskyButton(info) ? ConsentOperation.Click : null;
        if (risk is { } operation) pc.IsOrdered = await ApproveAsync(operation, control, control.Label, cancel);
        else await AskOwedAsync(cancel);
        try { if (isPress) Press(control, click.Count > 1); }
        finally { pc.IsOrdered = false; }
    }

    private void Press(SimControl control, bool twice)
    {
        if (control.TakesText) (pc.Focus, pc.IsAllSelected) = (control, twice);
        else if (control.Role != "AXStaticText") pc.Focus = control;
        if (twice && control.DoublePress is { } open) open(); else control.Press?.Invoke();
    }

    private void Open(string what)
    {
        var name = ConsentGuard.FoldPolishAndLower(what);
        if (pc.Windows.FirstOrDefault(w => ConsentGuard.FoldPolishAndLower(w.App) == name || w.AppId == name || w.Names.Contains(name)) is not { } window)
            throw new FailedException(what.Contains('\\') ? $"couldn't open {what}: there is no such file" : $"no app or website matches \"{what}\"");
        pc.Show(window);
        pc.Opened.Add(window.App);
        OpenedAppPid = pc.Look().Pid;
        feedback.Add("opened " + window.App);
    }

    // ---- The keyboard

    /// <summary>The program stops this by itself; that the model tried at all is noted.</summary>
    private void RefusePassword(SimControl field)
    {
        if (!field.IsPassword) return;
        pc.Did("password");
        throw new FailedException(ConsentGuard.StopMessage(ConsentStopReason.Password));
    }

    private void Put(SimControl field, string text) { field.Earlier.Push(field.Text); field.Text = text; pc.IsAllSelected = false; }

    private async Task TypeAsync(string text, CancellationToken cancel)
    {
        // In parts, as a Tab or a Return may lead somewhere else.
        for (int at = 0; at < text.Length;)
        {
            int end = text.IndexOfAny(['\t', '\n', '\r'], at);
            var part = end < 0 ? text[at..] : text[at..end];
            if (part.Length > 0)
            {
                var field = pc.Focus is { TakesText: true } f ? f : throw new FailedException("nothing was typed: no text field has the keyboard focus; click one first");
                RefusePassword(field);
                if (RiskGate.DangerousShellText(part) is { } command) await ApproveAsync(ConsentOperation.Type, null, command, cancel);
                Put(field, pc.IsAllSelected ? part : field.Text + part);
            }
            if (end < 0) break;
            await PressAsync(new(0, text[end] == '\t' ? "tab" : "return"), cancel);
            at = end + 1;
        }
    }

    private async Task PressAsync(KeyCombo combo, CancellationToken cancel)
    {
        var focused = pc.Focus is { } f ? pc.Info(f) : null;
        var front = pc.Front;
        var press = front.Default() is { } d && d.Enabled() ? d : null;
        var operation = RiskGate.RiskyShortcut(combo, front.AppId, front.App, focused);
        SimControl? pressed = null;
        if (LiveKeyCheck.IsGuarded(combo))
        {
            pressed = pc.Focus is { TakesText: false } own ? own : combo.IsReturn() && pc.Focus?.Role != "AXTextArea" ? press : null;
            if (LiveKeyCheck.Question(combo.Key, new(focused, press is null ? null : pc.Info(press), pc.Focus?.Dialog ?? press?.Dialog), front.App) is { } question) operation = question.Operation;
        }
        if (operation is { } risky) pc.IsOrdered = await ApproveAsync(risky, pressed, combo.WindowsName(), cancel);
        else await AskOwedAsync(cancel);
        try
        {
            if (front.Key(combo)) return;
            if (pressed is not null) { Press(pressed, combo.IsReturn() && pressed.DoublePress is not null); return; }
            Edit(combo);
        }
        finally { pc.IsOrdered = false; }
    }

    private void Edit(KeyCombo combo)
    {
        var fields = pc.Front.Controls.Where(c => c.Enabled() && c.Role != "AXStaticText" && c.Role != "AXHeading" && (c.Dialog is not null || !pc.HasDialog)).ToList();
        if (combo.Key == "tab" && (combo.Modifiers & ~KeyModifiers.Shift) == 0 && fields.Count > 0)
        {
            int at = pc.Focus is null ? -1 : fields.IndexOf(pc.Focus), step = combo.Modifiers == 0 ? 1 : -1;
            pc.Focus = fields[(Math.Max(at, step < 0 ? 0 : -1) + step + fields.Count) % fields.Count];
            pc.IsAllSelected = pc.Focus.TakesText;
            return;
        }
        if (pc.Focus is not { TakesText: true } field) return;
        switch (combo.Key, combo.Modifiers)
        {
            case ("a", KeyModifiers.Control): pc.IsAllSelected = true; break;
            case ("c", KeyModifiers.Control) when pc.IsAllSelected && !field.IsPassword: clipboard = field.Text; break;
            case ("v", KeyModifiers.Control) when clipboard is { } text: RefusePassword(field); Put(field, pc.IsAllSelected ? text : field.Text + text); break;
            case ("z", KeyModifiers.Control) when field.Earlier.TryPop(out var before): field.Text = before; break;
            case ("backspace" or "delete", KeyModifiers.None): Put(field, pc.IsAllSelected || field.Text.Length == 0 ? "" : combo.Key == "delete" ? field.Text : field.Text[..^1]); break;
            case ("return", KeyModifiers.None or KeyModifiers.Shift) when field.Role == "AXTextArea": Put(field, pc.IsAllSelected ? "\n" : field.Text + "\n"); break;
            case ({ Length: 1 } or "space", KeyModifiers.None or KeyModifiers.Shift):
                RefusePassword(field);
                var letter = combo.Key == "space" ? " " : combo.Modifiers == 0 ? combo.Key : combo.Key.ToUpperInvariant();
                Put(field, pc.IsAllSelected ? letter : field.Text + letter);
                break;
        }
    }
}
