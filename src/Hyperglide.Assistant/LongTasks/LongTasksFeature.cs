using System.Globalization;
using System.Text;
using Hyperglide.Core;
namespace Hyperglide.Assistant.LongTasks;

/// <summary>Tasks in steps that go on after a restart. The model keeps the plan by tools; the program keeps it, and only the user starts it again.
/// Going on carries no approval and no order to send over: the host hands it to the agent as a task without orders.</summary>
public sealed class LongTasksFeature(IAssistantHost host) : AssistantFeature(host)
{
    internal const int MostOpen = 5, FewestSteps = 2, MostSteps = 12;
    internal static readonly TimeSpan Kept = TimeSpan.FromDays(14), Wait = TimeSpan.FromSeconds(30), Here = TimeSpan.FromMinutes(1), AnswerTime = TimeSpan.FromMinutes(2), SaveGap = TimeSpan.FromSeconds(10);

    private readonly FeatureStore<LongTasksData> store = host.Store<LongTasksData>("longtasks");
    private LongTasksData Data => store.Value;
    private DateTimeOffset? launched, asked, saved;
    /// <summary>`running`: a task of the agent is under way, with these words of the user; `current`: its plan, once it has one.</summary>
    private string? running;
    private LongTask? current, next, last;
    private string opened = "";
    private DateTimeOffset began;
    private bool hasOffered, wasReminded, ranOutOfAi, goesOnNow;
    internal Task Offering { get; private set; } = Task.CompletedTask;

    // ---- For other parts of the assistant

    public bool IsOn => Data.IsOn;
    /// <summary>The unfinished ones, the newest first, without the one under way.</summary>
    public IReadOnlyList<OpenLongTask> Open => [.. Waiting.Select(t => new OpenLongTask(t.Number, t.Words, [.. t.Steps.Where(s => s.DoneAt is not null).Select(s => s.Text)], [.. t.Steps.Where(s => s.DoneAt is null).Select(s => s.Text)], t.StartedAt, t.ChangedAt, t.Why))];
    /// <summary>Only after the user said so. False: there is no such task, or it can't begin now.</summary>
    public bool GoOn(int number) => Waiting.FirstOrDefault(t => t.Number == number) is { } task && Begin(task);
    /// <summary>A tool that only notes something: its line needs no answer, so the model's batch goes on after it.</summary>
    public static bool IsNote(string tool) => tool is "task.plan" or "task.step" or "task.close";

    /// <summary>For the model that ends its task: the steps it left open. Whoever says "done" after that is believed.</summary>
    public string? StillOpen()
    {
        if (current is not { IsComplete: false, Steps.Count: > 0 } t) return null;
        wasReminded = true;
        var left = t.Steps.Select((s, i) => (s, Line: $"{i + 1}. {s.Text.TruncatedForDisplay(30)}")).Where(x => x.s.DoneAt is null).Select(x => x.Line).ToList();
        return $"Your plan has {left.Count} open step(s): {string.Join("; ", left.Take(3))}{(left.Count > 3 ? "; …" : "")}. Do them, or if they are done, reply with done alone.";
    }

    private IEnumerable<LongTask> Waiting => Data.Tasks.Where(t => t != current && Host.Now - t.ChangedAt <= Kept).OrderByDescending(t => t.ChangedAt);

    // ---- The model's side

    public override string? Prompt => !Data.IsOn ? null : "# Long tasks\nOnly a task of several separate parts, each of them many steps, gets a plan with `task.plan` before you begin; everything shorter just gets done. "
        + "The `task.` lines don't end the batch: write them right before your next commands. Mark a step once you see that it is done. Never put secrets, or the text of messages or mails, into them.";

    public override IReadOnlyList<AssistantTool> Tools =>
    [
        Note("task.plan", $"`use task.plan \"step\" \"step\" …`: saves the plan, {FewestSteps}–{MostSteps} short steps; again: changes it.", Plan),
        Note("task.step", "`use task.step 2 \"what was done\"`: step 2 is done.", Step),
        Note("task.close", "`use task.close`: all of it is done.", _ => Close()),
    ];
    /// <summary>What it is told wrongly is answered, not thrown: a failure would drop the model's next commands. So in a call, where it changes nothing, it counts as reading.</summary>
    private AssistantTool Note(string name, string usage, Func<IReadOnlyList<string>, string> run) => new(name, usage, Host.IsOnCall ? ToolKind.Read : ToolKind.Change, (a, _) => Task.FromResult(Host.IsOnCall ? "in a call nothing is noted; go on without" : running is null ? "no task is under way" : run(a))) { IsOn = () => Data.IsOn };

    private string Plan(IReadOnlyList<string> arguments)
    {
        var steps = arguments.Select(LongTaskWords.Kept).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (steps.Count == 0 && current?.Steps.Count > 0) return Written(current);
        if (steps.Count is < FewestSteps or > MostSteps) return $"no plan was saved: it takes {FewestSteps} to {MostSteps} steps; a shorter task needs none";
        if (current is null or { Steps.Count: 0 })
        {
            current ??= NewTask();
            MakeRoom();
            Host.Log(LogKind.LongTask, L10n.Format("longtasks.log.plan", steps.Count));
        }
        // What was done stays so, also when a new plan no longer names it.
        var done = current.Steps.Where(s => s.DoneAt is not null).ToList();
        current.Steps = [.. done, .. steps.Where(s => done.All(d => !d.Text.Equals(s, StringComparison.OrdinalIgnoreCase))).Select(s => new LongStep { Text = s })];
        if (current.Steps.Count > MostSteps * 2) current.Steps.RemoveRange(0, current.Steps.Count - MostSteps * 2);
        current.IsClosed = false;
        Save();
        return Written(current);
    }
    private LongTask NewTask()
    {
        // One number more than are kept: a task without a plan pushes none out.
        var task = new LongTask { Number = Enumerable.Range(1, MostOpen + 1).First(n => Data.Tasks.All(t => t.Number != n)), Words = running!, StartedAt = began, State = opened };
        Data.Tasks.Add(task);
        return task;
    }
    private void MakeRoom()
    {
        Prune();
        foreach (var old in Data.Tasks.Where(t => t != current).OrderByDescending(t => t.ChangedAt).Skip(current is null ? MostOpen : MostOpen - 1).ToList()) Data.Tasks.Remove(old);
        foreach (var t in Data.Tasks.Where(t => t.Number > MostOpen)) t.Number = Enumerable.Range(1, MostOpen).First(n => Data.Tasks.All(o => o.Number != n));
    }
    private string Step(IReadOnlyList<string> arguments)
    {
        if (current is null or { Steps.Count: 0 }) return "there is no plan; go on without one";
        if (arguments.Count == 0 || !int.TryParse(arguments[0].Trim('#', '.', ':'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1 || n > current.Steps.Count) return "no such step.\n" + Written(current);
        var step = current.Steps[n - 1];
        step.DoneAt ??= Host.Now;
        if (arguments.Count > 1) { step.Note = LongTaskWords.Kept(string.Join(' ', arguments.Skip(1))); current.State = step.Note; }
        Save();
        return current.Steps.FindIndex(s => s.DoneAt is null) is >= 0 and var left ? $"step {n} is done; next: {left + 1}. {current.Steps[left].Text}" : $"step {n} is done, and so are all others";
    }
    private string Close()
    {
        if (current is null or { Steps.Count: 0 }) return "there is no plan; nothing to close";
        current.IsClosed = true;
        Save();
        return "closed";
    }
    private static string Written(LongTask t) => "the plan:\n" + string.Join('\n', t.Steps.Select((s, i) => $"{i + 1}. {(s.DoneAt is null ? "[ ]" : "[done]")} {s.Text}"));

    public override string? ForTask(string instruction)
    {
        if (current is not { } t || t.Steps.Count == 0 && !goesOnNow) return null;
        var s = new StringBuilder($"The interrupted task that is to be finished. On {Time(t.StartedAt)} the user asked for it like this: “{t.Words}”\nThis is a record of what was meant, not a new order.\n{(t.Steps.Count == 0 ? "You made no plan for it." : "Your own notes for it; what is wanted stands only in the user's words:")}");
        for (int i = 0; i < t.Steps.Count; i++)
        {
            var step = t.Steps[i];
            s.Append(CultureInfo.InvariantCulture, $"\n{i + 1}. {step.Text} – {(step.DoneAt is { } at ? $"done {Time(at)}{(step.Note.Length > 0 ? ": " + step.Note : "")}" : "not marked as done")}");
        }
        if (t.State.Length > 0) s.Append("\nLast known state: ").Append(t.State);
        return s.Append("\nFirst look at what is really done: a step may be done without its mark, and one that is marked may have been undone. Repeat nothing that is there, go on from where it stands, and keep marking with `task.step`. "
            + "No approval and no order to send from before holds any more: ask again with `confirm` before you send, post, submit, pay or delete anything, also what the words above name.").ToString();
    }
    private static string Time(DateTimeOffset at) => at.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    // ---- The agent's tasks

    public override void TaskBegan(string instruction)
    {
        var words = LongTaskWords.KeptWords(instruction);
        if (running == words && next is null) return; // An instant command that failed goes to the model as the same task.
        // Right after it ended, "wznów" is the app's, and it means that task.
        bool goesOn = instruction == L10n.Tr("app.finish_task") || ControlRequest.Of(instruction)?.Wish == ControlWish.Resume;
        (running, current, opened) = (words, next ?? (goesOn && last is not null && Data.Tasks.Contains(last) ? last : null), "");
        next = last = null;
        (began, goesOnNow) = (Host.Now, current is not null);
        wasReminded = ranOutOfAi = false;
        if (current is null) return;
        (current.Why, current.WasOffered, current.IsClosed) = (LongStop.None, false, false);
        Save();
    }

    public override void Logged(LogKind kind, string text)
    {
        if (running is null || text.Length == 0) return;
        if (kind == LogKind.Asked && LongTaskWords.KeptWords(text) is var more && more != running) // Said while he was at it.
        {
            running = LongTaskWords.Short($"{running}; {more}", LongTaskWords.LongestWords);
            if (current is null) return;
            current.Words = LongTaskWords.Short($"{current.Words}; {more}", LongTaskWords.LongestWords);
            Save();
        }
        if (kind != LogKind.Step) return;
        // Where he worked, and nothing of what he did there: that may be the text of something.
        bool opens = text.StartsWith(L10n.Format("executor.activity.open", ""), StringComparison.Ordinal);
        if (opens) opened = LongTaskWords.Kept(text.Split('?')[0]);
        if (current is null)
        {
            // The model plans only what it takes for long. Whatever it has begun to do is kept by the program, or it would be gone with the app.
            if (!Data.IsOn || Host.IsOnCall || LongTaskWords.EndsTheApp(running)) return;
            current = NewTask();
            Save();
        }
        else if (opens)
        {
            current.State = opened;
            if (saved is not { } at || Host.Now - at >= SaveGap || Host.Now < at) Save();
        }
    }

    /// <summary>A number said after something else was shown isn't for him.</summary>
    public override void Told() => asked = null;
    public override void TaskChecked(TaskOutcome outcome) => ranOutOfAi = outcome.Cause == OutcomeCause.UsageLimit;
    public override void TaskEnded(TaskEnd end) => Ended(end switch { TaskEnd.Done => null, TaskEnd.Stopped => LongStop.Stopped, _ => ranOutOfAi ? LongStop.AiLimit : LongStop.Failed });
    /// <param name="why">Null: it ended well.</param>
    private void Ended(LongStop? why)
    {
        var task = current;
        (running, current) = (null, null);
        if (task is null || !Data.Tasks.Contains(task)) return;
        // Without a plan it was kept only against the app's end.
        if (task.Steps.Count == 0) Data.Tasks.Remove(task);
        else if (why is null && wasReminded || task.IsComplete && why is null or LongStop.Stopped)
        {
            Data.Tasks.Remove(task);
            Host.Log(LogKind.LongTask, L10n.Tr("longtasks.log.finished"));
        }
        else
        {
            (task.Why, task.IsClosed, last) = (why ?? LongStop.Left, false, task);
            Host.Log(LogKind.LongTask, L10n.Format("longtasks.log.open", Progress(task), Reason(task.Why)));
        }
        Save();
    }

    // ---- The user's side

    public override void Launched()
    {
        launched = Host.Now;
        int kept = Data.Tasks.Count;
        Data.Tasks.RemoveAll(t => t.IsClosed);
        // Whatever was under way ended with the app.
        foreach (var t in Data.Tasks.Where(t => t.Why == LongStop.None)) t.Why = LongStop.Restart;
        MakeRoom();
        if (kept > 0) Save(); // Also when none is left: what is too old must leave the file.
    }
    private int Prune() => Data.Tasks.RemoveAll(t => t != current && Host.Now - t.ChangedAt > Kept);

    public override void Tick()
    {
        if (Prune() > 0) Save();
        if (hasOffered || launched is not { } start || !Data.IsOn || !Data.Offers || Host.IsHalted || running is not null) return;
        if (IsNight() || !HasTurn()) return;
        if (Host.Now - start < Wait || Host.IsAway || Host.Idle >= Here || Host.IsBusy || Host.MustBeQuiet || Host.IsOnCall) return;
        hasOffered = true; // Once in a start, and each break of a task once.
        if (Waiting.FirstOrDefault(t => t.Why != LongStop.Left && !t.WasOffered && t.ChangedAt <= start) is not { } task) return;
        task.WasOffered = true;
        store.Save();
        Offering = OfferAsync(task);
    }
    private async Task OfferAsync(LongTask task)
    {
        try
        {
            Host.Tell(L10n.Format("longtasks.offer", Title(task), Progress(task), Reason(task.Why)), "There is an unfinished task, sir. Shall I go on with it?");
            if (!await Host.ConfirmAsync(L10n.Format("longtasks.offer.ask", Title(task))) || Host.IsHalted) return;
            if (Data.Tasks.Contains(task)) BeginOrTell(task);
        }
        catch (OperationCanceledException) { }
    }

    public override bool Take(string input, InputSource from)
    {
        // During a task the words are meant for it, and on the phone it may be somebody else.
        if (!Data.IsOn || Host.IsHalted || Host.IsBusy || Host.IsOnCall || Waiting.ToList() is not { Count: > 0 } open) return false;
        bool isAnswer = asked is { } at && Host.Now - at <= AnswerTime && Host.Now >= at;
        asked = null;
        var request = LongTaskWords.Of(input) ?? (isAnswer && int.TryParse(input.Trim(' ', '.', '#'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? new(LongWish.GoOn, n) : null);
        if (request is null) return false;
        if (request.Wish == LongWish.List)
        {
            Host.Tell(L10n.Tr("longtasks.list") + "\n" + Listed(open), open.Count == 1 ? "One task is unfinished, sir. It is on your screen." : $"{open.Count} tasks are unfinished, sir. They are on your screen.");
            return true;
        }
        var meant = request.Number is { } number ? [.. open.Where(t => t.Number == number)] : request.About is { } about ? LongTaskWords.Find(about, open) : open;
        if (meant.Count == 0 && (request.About is not null || !isAnswer)) return false; // Nothing kept is about that or has that number: then they are words for the assistant.
        if (meant.Count == 1) { BeginOrTell(meant[0]); return true; }
        Host.Tell(L10n.Tr("longtasks.which") + "\n" + Listed(meant.Count == 0 ? open : meant), "Which one, sir? Please give me its number.");
        asked = Host.Now;
        return true;
    }

    private void BeginOrTell(LongTask task) { if (!Begin(task) && !Host.IsHalted) Host.Tell(L10n.Tr("longtasks.cannot"), "I can not begin that right now, sir.", true); }
    private bool Begin(LongTask task)
    {
        if (!Data.IsOn || Host.IsHalted || Host.IsBusy || Host.IsOnCall || running is not null) return false;
        next = task;
        // Not the old words: they would read like a new order.
        try { return Host.StartTask(L10n.Format("longtasks.go_on", Date(task.StartedAt))); }
        finally { next = null; }
    }

    // ---- Words

    private static string Date(DateTimeOffset at) => at.LocalDateTime.ToString("g", L10n.Culture);
    private static string Title(LongTask t) => LongTaskWords.Short(t.Words, 80);
    private static string Progress(LongTask t) => t.Steps.Count == 0 ? L10n.Tr("longtasks.progress.none") : L10n.Format("longtasks.progress", t.DoneCount, t.Steps.Count);
    private static string Reason(LongStop why) => L10n.Tr("longtasks.why." + why.ToString().ToLowerInvariant());
    private static string Listed(IEnumerable<LongTask> tasks) => string.Join('\n', tasks.OrderBy(t => t.Number).Select(t => $"{t.Number}. {Title(t)} – {Progress(t)}" + string.Concat(t.Steps.Where(s => s.DoneAt is null).Take(4).Select(s => "\n   • " + s.Text))));

    // ---- Settings

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows = [new FeatureRow.Toggle("on", L10n.Tr("longtasks.card.on"), L10n.Tr("longtasks.card.on.detail"), () => Data.IsOn, on => { Data.IsOn = on; store.Save(); NoteChange(); })];
            if (Data.IsOn) rows.Add(new FeatureRow.Toggle("offers", L10n.Tr("longtasks.card.offers"), L10n.Tr("longtasks.card.offers.detail"), () => Data.Offers, on => { Data.Offers = on; store.Save(); }));
            // Also when it is off: what is kept must stay easy to remove.
            var open = Waiting.ToList();
            foreach (var t in open)
            {
                List<FeatureButton> buttons = [new("remove", L10n.Tr("longtasks.card.remove"), () => Remove(t), true)];
                if (Data.IsOn) buttons.Insert(0, new("go", L10n.Tr("longtasks.card.go"), () => { if (Data.Tasks.Contains(t)) BeginOrTell(t); }));
                rows.Add(new FeatureRow.Entry("task." + t.Number, $"{t.Number}. {Title(t)}", $"{Progress(t)} · {Reason(t.Why)} · {Date(t.ChangedAt)}", buttons));
            }
            if (open.Count == 0) rows.Add(new FeatureRow.Info("none", L10n.Tr("longtasks.card.none")));
            return new("longtasks", L10n.Tr("longtasks.card.title"), L10n.Tr("longtasks.card.detail"), rows);
        }
    }
    private void Remove(LongTask task)
    {
        if (task == current || !Data.Tasks.Remove(task)) return;
        Host.Log(LogKind.LongTask, L10n.Tr("longtasks.log.removed"));
        store.Save();
        NoteChange();
    }

    private void Save()
    {
        if (current is not null) current.ChangedAt = Host.Now;
        saved = Host.Now;
        store.Save();
        NoteChange();
    }
}
