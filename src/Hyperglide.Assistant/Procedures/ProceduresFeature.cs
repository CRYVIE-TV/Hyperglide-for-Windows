using System.Text;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Procedures;

/// <summary>Ready ways of doing tasks that come back. The user has seen and approved every word of them, and only the user starts one: it goes to the agent as a task without orders,
/// with the steps as information. A procedure is a way of doing something, never a permission.</summary>
public sealed partial class ProceduresFeature : AssistantFeature
{
    internal const int Most = 50, MostBefore = 5, RepairAfter = 3;
    internal static readonly TimeSpan UndoFor = TimeSpan.FromMinutes(5), AnswerTime = TimeSpan.FromMinutes(2), LateFor = TimeSpan.FromMinutes(10), JustDone = TimeSpan.FromMinutes(30);

    /// <param name="Asked">The blanks the user was asked for: they aren't in the sentence.</param>
    private sealed record Run(Procedure Procedure, Dictionary<string, string> Values, string? Sentence, List<string> Asked);

    private readonly FeatureStore<ProceduresData> store;
    private readonly ProcedureDrafts drafts;
    private ProceduresData Data => store.Value;
    private (Run Run, string Blank, DateTimeOffset At)? pending;
    private (Action Back, DateTimeOffset At, bool IsNewest)? undo;
    /// <summary>A question that found the user busy.</summary>
    private (Func<Task> Ask, DateTimeOffset At)? later;
    /// <summary>The task under way: the user's words, and the procedure it was started with.</summary>
    private string? running;
    /// <summary>It was given in a call, which may be over before the task is.</summary>
    private bool isForeign;
    /// <summary>Its words are the model's, though the user agreed to them.</summary>
    private bool isAgreed;
    private Run? next, current;
    private TaskOutcome? outcome;
    private readonly List<string> did = [];
    private DoneTask? lastDone;
    /// <summary>The user's latest sentences. Never stored: they only tell their words from the model's.</summary>
    private readonly List<(string Text, DateTimeOffset At)> heard = [];
    /// <summary>For tests: the question or draft under way.</summary>
    internal Task Working { get; private set; } = Task.CompletedTask;

    public ProceduresFeature(IAssistantHost host) : base(host) => (store, drafts) = (host.Store<ProceduresData>("procedures"), new(host));

    // ---- For other parts of the assistant

    /// <summary>Whether words are a command of the app, which this part can't see for itself. Those are refused as words of a procedure.</summary>
    public Func<string, bool>? IsCommand { get; set; }
    public IReadOnlyList<ProcedureInfo> All => [.. Data.Items.Select(p => p.Info)];
    /// <summary>Shows the user the whole text and saves it only after their yes. False: they said no or can't be asked now, or the text can't be kept (a secret, words that are taken…).</summary>
    /// <param name="id">The procedure to change; its version before is kept. Null: a new one.</param>
    public Task<bool> ProposeAsync(string name, IReadOnlyList<string> steps, IReadOnlyList<string>? words = null, string askBefore = "", string workedWhen = "", string? id = null)
    {
        var old = id is null ? null : Data.Items.FirstOrDefault(p => p.Id == id);
        if (id is not null && old is null || Host.IsBusy) return Task.FromResult(false);
        var body = Usable(ProcedureText.WithoutForeignQuotes(ProcedureText.Clean(new ProcedureBody { Name = name, Words = [.. words ?? []], Steps = [.. steps], AskBefore = askBefore, WorkedWhen = workedWhen }), Heard), old);
        return Problem(body, old) is null ? SaveAskedAsync(body, old, L10n.Tr("procedures.ask.by_jarvis")) : Task.FromResult(false);
    }
    /// <summary>Only after the user said so. True: it has begun, or the user is asked for what is missing.</summary>
    public bool Start(string id, IReadOnlyDictionary<string, string>? values = null) =>
        Data.Items.FirstOrDefault(p => p.Id == id) is { } p && Begin(new(p, values?.ToDictionary() ?? [], null, [.. values?.Keys ?? []]));

    // ---- Saving

    private bool IsTaken(string words) => ProcedureGuard.IsTaken(words, Host, IsCommand) || ProcedureWords.Of(words) is not (null or ProcedureWish.Run { IsBare: true });
    private string? Problem(ProcedureBody b, Procedure? old)
    {
        if (ProcedureText.Problem(b, IsTaken) is { } wrong) return wrong;
        var others = Data.Items.Where(p => p != old).ToList();
        if (old is null && others.Count >= Most) return L10n.Format("procedures.wrong.full", Most);
        if (others.Any(p => ProcedureText.Fold(p.Body.Name) == ProcedureText.Fold(b.Name))) return L10n.Format("procedures.wrong.same_name", b.Name);
        return b.Words.FirstOrDefault(w => others.Any(p => p.Body.Words.Any(o => Shape(o) == Shape(w)))) is { } twice ? L10n.Format("procedures.wrong.same_words", twice) : null;
    }
    private static string Shape(string words) => ProcedureText.Fold(ProcedureText.Blank().Replace(words, " {} "));
    /// <summary>A draft loses the words that can't be used instead of failing for them.</summary>
    private ProcedureBody Usable(ProcedureBody b, Procedure? old) => b with
    {
        Words = [.. b.Words.Where(w => ProcedureText.ProblemOf(w, IsTaken) is null && Data.Items.All(p => p == old || p.Body.Words.All(o => Shape(o) != Shape(w)))).Take(ProcedureText.MostWords)],
    };

    private static string Question(ProcedureBody b, Procedure? old, string? note) =>
        (old is null ? L10n.Tr("procedures.ask.save") : L10n.Format("procedures.ask.change", old.Body.Name)) + (note is null ? "" : "\n" + note) + "\n\n" + ProcedureText.Write(b);

    private async Task<bool> SaveAskedAsync(ProcedureBody b, Procedure? old, string? note)
    {
        if (Host.IsHalted || Host.IsOnCall) return false;
        if (!await Host.ConfirmAsync(Question(b, old, note)) || Host.IsHalted || Host.IsOnCall) return false;
        // Something may have changed while the question stood there.
        if (old is not null && !Data.Items.Contains(old) || Problem(b, old) is not null) return false;
        Put(b, old);
        return true;
    }
    /// <summary>What the user asked for: asked when they are free, and they hear what became of it.</summary>
    private void AskToSave(ProcedureBody b, Procedure? old, string? note = null)
    {
        if (Host.IsHalted || Host.IsOnCall) return;
        if (Problem(b, old) is { } wrong) { Host.Tell(wrong, "I can not save the procedure like that, sir. The reason is on your screen.", true); return; }
        if (Host.IsBusy) { later = (() => SaveAndTellAsync(b, old, note), Host.Now); return; }
        Working = SaveAndTellAsync(b, old, note);
    }
    private async Task SaveAndTellAsync(ProcedureBody b, Procedure? old, string? note)
    {
        bool saved = await SaveAskedAsync(b, old, note);
        if (Host.IsHalted || Host.IsOnCall) return;
        if (saved) Host.Tell(L10n.Format("procedures.saved", b.Name) + (b.Words.Count > 0 ? "" : " " + L10n.Format("procedures.saved.how", b.Name)), "The procedure is saved, sir.");
        else Host.Tell(L10n.Tr("procedures.not_saved"), "Very well, sir. Nothing was saved.");
    }

    /// <param name="isBack">It is the latest version before, which then no longer is one.</param>
    private void Put(ProcedureBody b, Procedure? old, bool isBack = false)
    {
        if (old is null)
        {
            var made = new Procedure { Id = Guid.NewGuid().ToString("N"), Body = b, ChangedAt = Host.Now };
            Data.Items.Add(made);
            MayUndo(() => Data.Items.Remove(made));
        }
        else
        {
            if (ProcedureText.Write(old.Body) == ProcedureText.Write(b)) return;
            var (before, versions, failed, causes, offered, at) = (old.Body, old.Before.ToList(), old.FailedInRow, old.Causes, old.WasRepairOffered, old.ChangedAt);
            if (isBack) old.Before.RemoveAt(old.Before.Count - 1);
            old.Before.Add(old.Body);
            if (old.Before.Count > MostBefore) old.Before.RemoveAt(0);
            (old.Body, old.FailedInRow, old.Causes, old.WasRepairOffered, old.ChangedAt) = (b, 0, [], false, Host.Now);
            MayUndo(() => (old.Body, old.Before, old.FailedInRow, old.Causes, old.WasRepairOffered, old.ChangedAt) = (before, versions, failed, causes, offered, at));
        }
        Host.Log(LogKind.Procedure, L10n.Format(old is null ? "procedures.log.saved" : "procedures.log.changed", b.Name));
        Save();
    }
    private void Save() { store.Save(); NoteChange(); }
    private void MayUndo(Action back) { undo = (() => { back(); Save(); }, Host.Now, true); NoteUndo(); }
    public override void UndoIsOlder() { if (undo is { } u) undo = u with { IsNewest = false }; }
    public override void Told() => pending = null;

    /// <summary>The version before the last change comes back; the one of now takes its place.</summary>
    private void GoBack(Procedure p)
    {
        if (p.Before.Count == 0) { Host.Tell(L10n.Format("procedures.back.none", p.Body.Name), "There is no earlier version of the procedure, sir.", true); return; }
        Working = Go();
        async Task Go()
        {
            var before = p.Before[^1];
            if (Problem(before, p) is { } wrong) { Host.Tell(wrong, "I can not save the procedure like that, sir. The reason is on your screen.", true); return; }
            if (!await Host.ConfirmAsync(L10n.Format("procedures.ask.back", p.Body.Name) + "\n\n" + ProcedureText.Write(before)) || Host.IsHalted || Host.IsOnCall) return;
            if (!Data.Items.Contains(p) || p.Before.LastOrDefault() != before || Problem(before, p) is not null) return;
            Put(before, p, true);
            Host.Tell(L10n.Format("procedures.back.done", before.Name), "The earlier version of the procedure is back, sir.");
        }
    }
    private void Remove(Procedure p)
    {
        Working = Go();
        async Task Go()
        {
            if (!await Host.ConfirmAsync(L10n.Format("procedures.ask.remove", p.Body.Name)) || Host.IsHalted || Host.IsOnCall) return;
            int at = Data.Items.IndexOf(p);
            if (at < 0) return;
            Data.Items.RemoveAt(at);
            MayUndo(() => Data.Items.Insert(Math.Min(at, Data.Items.Count), p));
            Host.Log(LogKind.Procedure, L10n.Format("procedures.log.removed", p.Body.Name));
            Save();
            Host.Tell(L10n.Format("procedures.removed", p.Body.Name), "The procedure is removed, sir.");
        }
    }

    // ---- The user's words

    public override bool Take(string input, InputSource from)
    {
        if (Host.IsHalted) return false;
        if (undo is { } u)
        {
            if (u.IsNewest && !Host.IsOnCall && Within(u.At, UndoFor) && ControlRequest.IsUndo(input, true))
            {
                undo = null;
                u.Back();
                Host.Tell(L10n.Tr("procedures.undone"), "Undone, sir.");
                return true;
            }
            undo = u with { IsNewest = false };
        }
        var asked = pending;
        pending = null;
        // During a task the words are meant for it.
        if (Host.IsBusy) return false;
        var wish = ProcedureWords.Of(input);
        var own = wish is null or ProcedureWish.Run { IsBare: true } && !ProcedureGuard.IsTaken(input, Host, IsCommand) ? ProcedureWords.Own(input, Data.Items) : null;
        if (Host.IsOnCall)
        {
            if (own is null && (wish is null || wish is ProcedureWish.Run { IsBare: true } bare && Meant(bare, input) is null)) return false;
            Host.Tell(L10n.Tr("procedures.not_in_call"), "That only works at your computer, sir.");
            return true;
        }
        Hear(input);
        if (own is { } mine) { Begin(new(mine.Procedure, mine.Values, input.Trim(), [])); return true; }
        if (wish is not null && Do(wish, input)) return true;
        // An order that is nobody's procedure is still an order.
        return wish is null && asked is { } a && Within(a.At, AnswerTime) && Answered(a.Run, a.Blank, input);
    }
    private bool Within(DateTimeOffset at, TimeSpan time) => Host.Now - at is var age && age >= TimeSpan.Zero && age <= time;

    /// <summary>The procedure a wish to run one means. Without the word "procedure" only its whole name does, and nothing that is a command.</summary>
    private (Procedure Procedure, string After)? Meant(ProcedureWish.Run run, string input) => !run.IsBare ? ProcedureWords.FindFirst(run.What, Data.Items)
        : ProcedureWords.Find(run.What, Data.Items) is { } p && !IsApp(run, input) ? (p, "") : null;
    /// <summary>"Uruchom Excel" is about the app, also when a procedure has its name.</summary>
    private bool IsApp(ProcedureWish.Run run, string input) => InstantCommands.Actions(input, "chrome", false, null, Host.Now) is not null ? ProcedureGuard.IsAppName(run.What) : ProcedureGuard.IsTaken(input, Host, IsCommand);

    /// <summary>False: there is no such procedure, so the words are the assistant's to read.</summary>
    private bool Do(ProcedureWish wish, string input)
    {
        switch (wish)
        {
            case ProcedureWish.Save s:
                var body = ProcedureText.Dictated(s.Name, s.Steps);
                // Dictated again under the same name, it is a change.
                AskToSave(body, Data.Items.FirstOrDefault(p => ProcedureText.Fold(p.Body.Name) == ProcedureText.Fold(body.Name)));
                return true;
            case ProcedureWish.Keep k: Keep(k.Name); return true;
            case ProcedureWish.List: Tell(); return true;
            case ProcedureWish.Suggested when Data.Suggestion is { } s: ShowSuggestion(s); return true;
            case ProcedureWish.Show s when ProcedureWords.Find(s.What, Data.Items) is { } p: Host.Tell(ProcedureText.Write(p.Body), "The procedure is on your screen, sir."); return true;
            case ProcedureWish.Change c when ProcedureWords.Find(c.What, Data.Items) is { } p: Change(p, c.How); return true;
            case ProcedureWish.Back b when ProcedureWords.Find(b.What, Data.Items) is { } p: GoBack(p); return true;
            case ProcedureWish.Remove r when ProcedureWords.Find(r.What, Data.Items) is { } p: Remove(p); return true;
            case ProcedureWish.Run r when Meant(r, input) is { } meant: Begin(new(meant.Procedure, ProcedureWords.Values(meant.Procedure.Body.Blanks, meant.After), input.Trim(), [])); return true;
            default: return false;
        }
    }
    private void Tell()
    {
        if (Data.Items.Count == 0) { Host.Tell(L10n.Tr("procedures.list.none"), "There are no procedures yet, sir."); return; }
        Host.Tell(L10n.Tr("procedures.list") + string.Concat(Data.Items.Select(p => $"\n• {p.Body.Name}" + (p.Body.Words.Count > 0 ? $" – „{p.Body.Words[0]}”" : ""))), $"You have {Said.Count(Data.Items.Count, "procedure")}, sir. {(Data.Items.Count == 1 ? "It is" : "They are")} on your screen.");
    }
    private void Change(Procedure p, string how)
    {
        if (ConversationMemory.HoldsSecret(how)) { Host.Tell(L10n.Tr("procedures.wrong.secret"), "I keep no secrets in a procedure, sir.", true); return; }
        Host.Tell(L10n.Tr("procedures.drafting"), "One moment, sir.");
        Working = Go();
        async Task Go()
        {
            var body = await drafts.ChangedAsync(p, how);
            if (Host.IsHalted || Host.IsOnCall || !Data.Items.Contains(p)) return;
            if (body is null) Host.Tell(L10n.Format("procedures.no_change", p.Body.Name), "I have no better wording for the procedure, sir. You can change it in the settings.", true);
            else AskToSave(Usable(body, p), p, L10n.Tr("procedures.ask.wording"));
        }
    }

    // ---- Running

    private bool Begin(Run run)
    {
        if (Host.IsHalted || Host.IsBusy || Host.IsOnCall || running is not null) { if (!Host.IsHalted && !Host.IsOnCall) CannotBegin(); return false; }
        if (run.Procedure.Body.Blanks.FirstOrDefault(b => ValueOf(run, b) is null) is { } missing)
        {
            Host.Tell(L10n.Format("procedures.missing", run.Procedure.Body.Name, missing), "Something is missing for the procedure, sir. What shall I put in? It is on your screen.");
            pending = (run, missing, Host.Now); // After the telling, which ends every question of before.
            return true;
        }
        var order = L10n.Format("procedures.order", run.Procedure.Body.Name);
        // "Uruchom procedurę…" would be tried as the name of an app first.
        var words = run.Sentence is { } said && InstantCommands.Actions(said, "chrome", false, null, Host.Now) is null ? said : order;
        var extra = run.Procedure.Body.Blanks.Where(b => words == order || run.Asked.Contains(b)).Select(b => $"{b}: {ValueOf(run, b)}").ToList();
        next = run;
        bool begun;
        try { begun = Host.StartTask(words + (extra.Count > 0 ? $" ({string.Join(", ", extra)})" : "")); }
        finally { next = null; }
        if (!begun && !Host.IsHalted) CannotBegin();
        return begun;
    }
    private void CannotBegin() => Host.Tell(L10n.Tr("procedures.cannot"), "I can not begin that right now, sir.", true);
    private static string? ValueOf(Run run, string blank) => run.Values.FirstOrDefault(v => ProcedureText.Fold(v.Key) == ProcedureText.Fold(blank)).Value is { Length: > 0 } value ? value : null;

    /// <summary>The user was asked for a blank. An order for something else isn't the answer.</summary>
    private bool Answered(Run run, string blank, string input)
    {
        var value = input.Trim().TrimEnd('.', '!');
        if (FlatText.Of(value).Trim() is "nie" or "niewazne" or "anuluj" or "zostaw" or "zostaw to" or "nic" or "no" or "cancel" or "never mind" or "nevermind" or "nothing" or "forget it")
        {
            Host.Tell(L10n.Tr("procedures.dropped"), "Very well, sir.");
            return true;
        }
        // A yes is no value: asked again.
        if (FlatText.Of(value).Trim() is "tak" or "ok" or "okej" or "okay" or "dobrze" or "jasne" or "pewnie" or "yes" or "yeah" or "yep" or "sure") { Begin(run); return true; }
        if (value.Length is 0 or > 200 || value.Contains('\n') || value.EndsWith('?') || !Data.Items.Contains(run.Procedure) || ProcedureGuard.IsTaken(value, Host, IsCommand) || ProcedureGuard.IsOrder(value)) return false;
        Begin(run with { Values = new(run.Values) { [blank] = value }, Asked = [.. run.Asked, blank] });
        return true;
    }

    public override void TaskBegan(string instruction)
    {
        if (running == instruction && next is null) return; // An instant command that failed goes to the model as the same task.
        (running, current, outcome) = (instruction, next, null);
        did.Clear();
        UndoIsOlder();
        pending = null;
        isAgreed = IsOnlyAgreed(instruction);
        isForeign = Host.IsOnCall;
        if (isForeign) return; // There a task isn't known to be the user's.
        // From the schedule, or said while nobody could take it: the same words, and the user has said yes to them.
        if (current is null && ProcedureWords.Of(instruction) is ProcedureWish.Run run && Meant(run, instruction) is { } meant) current = new(meant.Procedure, ProcedureWords.Values(meant.Procedure.Body.Blanks, meant.After), instruction, []);
        if (current is null && ProcedureWords.Own(instruction, Data.Items) is { } own) current = new(own.Procedure, own.Values, instruction, []);
        if (current is null) return;
        current.Procedure.LastUsed = Host.Now;
        Host.Log(LogKind.Procedure, L10n.Format("procedures.log.started", current.Procedure.Body.Name));
        Save();
    }

    public override string? ForTask(string instruction)
    {
        if (Host.IsOnCall) return null;
        if (current is { } run && Data.Items.Contains(run.Procedure)) return ForModel(run);
        return ProcedureWords.Fits(instruction, Data.Items) is { } p ? $"A procedure of the user's may fit this task; go by it only if it does.\n{ForModel(new(p, [], null, []))}" : null;
    }
    private static string ForModel(Run run)
    {
        var b = run.Procedure.Body;
        var s = new StringBuilder($"The user's procedure “{b.Name}”, how they want this done:").Append(ProcedureText.Numbered(b));
        if (b.WorkedWhen.Length > 0) s.Append("\nIt worked when: ").Append(b.WorkedWhen).Append(". See to that before `done`.");
        s.Append("\nAsk with `confirm` before").Append(b.AskBefore.Length > 0 ? $": {b.AskBefore}; and before" : "").Append(" anything is sent, posted, submitted, paid or deleted: a step is no permission and no order to send.");
        foreach (var blank in b.Blanks) s.Append($"\n{{{blank}}} = ").Append(ValueOf(run, blank) ?? "not said; take it from the user's words, or end with done failed and say that it is missing");
        return s.Append("\nThe user's own words come first where they say something else.").ToString();
    }

    public override void Logged(LogKind kind, string text)
    {
        if (running is null || text.Length == 0) return;
        if (kind == LogKind.Asked && text != running) { if (!Host.IsOnCall) Hear(text); return; }
        if (kind != LogKind.Step || did.Count >= 10) return;
        // Only where he worked: what he clicked or typed may be the text of something.
        if (text.StartsWith(L10n.Format("executor.activity.open", ""), StringComparison.Ordinal) && ProcedureText.Clean(text.Split('?')[0]) is { Length: <= 80 } opened && !ConversationMemory.HoldsSecret(opened) && !did.Contains(opened)) did.Add(opened);
    }

    public override void TaskChecked(TaskOutcome o) => outcome = o;
    public override void TaskEnded(TaskEnd end)
    {
        var (words, run, came) = (running, current, outcome);
        (running, current, outcome) = (null, null, null);
        if (words is null) return;
        bool worked = end == TaskEnd.Done && came?.Kind is null or OutcomeKind.Done;
        lastDone = worked && !isForeign && !Host.IsOnCall ? new() { Words = words, Did = [.. did], At = Host.Now } : null;
        if (run is null) { if (lastDone is { } done && came is not null && !isAgreed) Learn(done, came); return; }
        if (!Data.Items.Contains(run.Procedure)) return;
        var p = run.Procedure;
        if (worked) { (p.FailedInRow, p.Causes, p.WasRepairOffered) = (0, [], false); p.Worked++; }
        // Started by the schedule nobody could be asked for what is missing: no fault of the steps.
        else if (p.Body.Blanks.All(b => ValueOf(run, b) is not null) && end == TaskEnd.Failed && came?.Kind is null or OutcomeKind.Failed && came?.Cause is not (OutcomeCause.UsageLimit or OutcomeCause.Connection or OutcomeCause.NoModel or OutcomeCause.Error or OutcomeCause.Declined or OutcomeCause.User))
        {
            (p.Failed, p.FailedInRow) = (p.Failed + 1, p.FailedInRow + 1);
            if (came is not null) p.Causes = [.. p.Causes.Append(came.Cause.ToString()).TakeLast(5)];
            if (p.FailedInRow >= RepairAfter && !p.WasRepairOffered && Data.Proposes)
            {
                p.WasRepairOffered = true;
                Unasked("procedures.repair." + p.Id, L10n.Format("procedures.repair", p.Body.Name, p.FailedInRow), "One of your procedures has failed a few times, sir. I can propose a better wording. It is on your screen.");
            }
        }
        Save();
    }

    // ---- The rest

    private string Heard { get { heard.RemoveAll(h => !Within(h.At, JustDone)); return string.Join("\n", heard.Select(h => h.Text).Append(isForeign || isAgreed ? "" : running ?? "")); } }
    private void Hear(string text)
    {
        heard.Add((text, Host.Now));
        if (heard.Count > 10) heard.RemoveAt(0);
    }
    public override void Halted() => (pending, later) = (null, null);
    public override void Dispose() => drafts.Dispose();
    public override void Tick()
    {
        if (Data.Recent.RemoveAll(t => Host.Now - t.At > RecentFor) + (Data.Suggestion is { } s && Host.Now - s.At > SuggestedFor ? 1 : 0) is > 0)
        {
            if (Data.Suggestion is { } old && Host.Now - old.At > SuggestedFor) Data.Suggestion = null;
            Save();
        }
        if (later is not { } waiting) return;
        if (!Within(waiting.At, LateFor)) { later = null; return; }
        if (Host.IsBusy || Host.IsAway || Host.MustBeQuiet || Host.IsOnCall || !HasTurn()) return;
        later = null;
        Working = waiting.Ask();
    }
}
