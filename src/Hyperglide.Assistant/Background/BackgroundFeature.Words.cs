using System.Text;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.LongTasks;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Background;

// What the user says about jobs, what the main agent may do with them, and the card.
public sealed partial class BackgroundFeature
{
    public override bool Take(string input, InputSource from)
    {
        if (!Data.IsOn || Host.IsHalted || JobRequest.Of(input) is not { } wish) return false;
        if (wish.Wish == JobWish.Status && wish.IsLoose && !IsRunning) return false;
        // On the phone it may be anybody; stopping does no harm.
        if (Host.IsOnCall && wish.Wish != JobWish.Stop) { if (wish.Wish is JobWish.Accept or JobWish.Again && wish.IsLoose) return false; TellNotInCalls(); return true; }
        switch (wish.Wish)
        {
            case JobWish.Start:
                var (job, no) = Begin(wish.Text, input, false);
                if (no is { } why) Host.Tell(why.Shown, why.Aloud, true); else TellBegun(job!);
                return true;
            case JobWish.Status:
                if (wish.Number is { } asked && Data.Results.FirstOrDefault(r => r.Number == asked) is { } over) TellAgain(over); else TellStatus();
                return true;
            case JobWish.Result: TellResult(wish); return true;
            case JobWish.Stop: TellStopped(wish); return true;
            case JobWish.Again:
                var able = Named(wish, Data.Results.Where(r => r.MayRunAgain && (wish.Number is not null || r.End is JobEnd.BrokenOff or JobEnd.Stopped or JobEnd.NotDone)), r => r.Number, r => r.Words);
                if (able.Count == 1) RunAgain(able[0]); else if (able.Count == 0) Host.Tell(L10n.Tr("background.again.none"), "There is no such task, sir.", true); else TellWhich(able.Select(r => (r.Number, r.Words)));
                return true;
            case JobWish.Accept:
                bool isFresh = offered is { } o && Host.Now - o.At is { Ticks: >= 0 } age && age <= ProposalFresh && Data.Results.Any(r => r.Id == o.Id && r.Proposal is not null);
                if (wish.IsLoose && (!isFresh || Host.IsBusy)) return false; // Said into a task, it is about what the assistant proposes there.
                var open = Named(wish, Data.Results.Where(r => r.Proposal is not null), r => r.Number, r => r.Words);
                if (wish.Number is null && isFresh) open = [.. open.Where(r => r.Id == offered!.Value.Id)];
                if (open.Count == 1) Accepting = AcceptAsync(open[0], true); else if (open.Count == 0) Host.Tell(L10n.Tr("background.proposal.none"), "There is no such proposal, sir.", true); else TellWhich(open.Select(r => (r.Number, r.Words)));
                return true;
            default: return false;
        }
    }

    /// <summary>With a number only that one; with words those that fit them; otherwise all.</summary>
    private static List<T> Named<T>(JobRequest wish, IEnumerable<T> all, Func<T, int> number, Func<T, string> words)
    {
        if (wish.Number is { } n) return [.. all.Where(x => number(x) == n)];
        var said = Stems(wish.Text);
        if (said.Count == 0) return [.. all.Where(x => $" {LongTaskWords.Fold(words(x))} ".Contains(wish.Text.Length == 0 ? "" : $" {LongTaskWords.Fold(wish.Text)} "))]; // "The one about AI" is not just any.
        var hits = all.Select(x => (Item: x, Hits: Stems(words(x)).Intersect(said).Count())).Where(x => x.Hits * 2 >= said.Count).ToList();
        return [.. hits.Where(h => h.Hits == hits.Max(x => x.Hits)).Select(h => h.Item)];
    }
    private static HashSet<string> Stems(string text) => [.. LongTaskWords.Fold(text).Split(' ').Where(w => w.Length > 2).Select(w => w.Length > 5 ? w[..5] : w)]; // The endings change with the sentence.

    private void TellNotInCalls() => Host.Tell(L10n.Tr("background.not_in_calls"), "That works only at the computer, sir.");
    private void TellWhich(IEnumerable<(int Number, string Words)> some) => Host.Tell(L10n.Tr("background.which") + "\n" + string.Join('\n', some.Select(s => $"{s.Number}. {Title(s.Words)}")), "Which one, sir? Please say it again with its number.");
    private void TellBegun(Job job)
    {
        if (job.StartedAt is null) Host.Tell(L10n.Format("background.queued", job.Number, job.Words), "It is the next in line, sir.");
        else Host.Tell(L10n.Format("background.began", job.Number, job.Words), "I am on it in the background, sir.");
    }
    private void TellStatus()
    {
        var active = Active.ToList();
        var s = new StringBuilder(L10n.Tr(active.Count == 0 ? "background.status.none" : "background.status"));
        foreach (var j in active) s.Append("\n").Append(j.Number).Append(". ").Append(Title(j.Words)).Append(" – ").Append(j.StartedAt is { } at ? L10n.Format("background.status.runs", Math.Max(0, (int)(Host.Now - at).TotalMinutes), j.Steps) : L10n.Tr("background.status.waits"));
        var broken = Data.Results.Where(r => r.End == JobEnd.BrokenOff).ToList();
        if (broken.Count > 0) s.Append("\n\n").Append(L10n.Tr("background.status.broken"));
        foreach (var r in broken) s.Append("\n").Append(r.Number).Append(". ").Append(Title(r.Words));
        if (broken.Find(r => r.MayRunAgain) is { } first) s.Append("\n").Append(L10n.Format("background.again.how", first.Number));
        int runs = active.Count(j => j.StartedAt is not null), waits = active.Count - runs;
        Host.Tell(s.ToString(), active.Count == 0 ? "Nothing is running in the background, sir." : $"{Capital(Said.Count(runs, "task"))} {(runs == 1 ? "is" : "are")} running in the background, sir{(waits > 0 ? $", and {Said.Count(waits)} {(waits == 1 ? "is" : "are")} waiting" : "")}.");
    }
    private void TellResult(JobRequest wish)
    {
        var found = Named(wish, Data.Results.Where(r => wish.Number is not null || r.End is not (JobEnd.Stopped or JobEnd.BrokenOff)), r => r.Number, r => r.Words);
        // Asked for in general, it is the last one.
        if (found.Count > 0) TellAgain(found[0]);
        else if (Named(wish, Active, j => j.Number, j => j.Words).Count > 0) TellStatus();
        else Host.Tell(L10n.Tr("background.result.none"), "There is no result from the background, sir.");
    }
    private void TellAgain(JobResult r)
    {
        // Not told yet, it may be here more whole than it is kept.
        if (untold.Find(u => u.Id == r.Id) is { } whole) { untold.Remove(whole); Save(); r = whole; }
        Offer(r);
        Host.Tell(Shown(r), Aloud([r]));
    }
    private void TellStopped(JobRequest wish)
    {
        var active = Active.ToList();
        var meant = wish.All && wish.Number is null && wish.Text.Length == 0 ? active : Named(wish, active, j => j.Number, j => j.Words);
        if (meant.Count == 0) { Host.Tell(L10n.Tr(active.Count == 0 ? "background.status.none" : "background.stop.none"), active.Count == 0 ? "Nothing is running in the background, sir." : "There is no such task, sir."); return; }
        if (meant.Count > 1 && !wish.All) { if (Host.IsOnCall) TellNotInCalls(); else TellWhich(meant.Select(j => (j.Number, j.Words))); return; }
        // Backwards, so that none that waits begins in between.
        foreach (var j in Enumerable.Reverse(meant)) StopOne(j);
        Host.Tell(Host.IsOnCall || meant.Count > 1 ? L10n.Format("background.stopped.all", meant.Count) : L10n.Format("background.stopped", Title(meant[0].Words)), meant.Count == 1 ? "I stopped that task, sir." : "I stopped the tasks in the background, sir.");
    }

    /// <summary>Only the user does it. What the model once wrote opens nothing of theirs, also now.</summary>
    private void RunAgain(JobResult r)
    {
        if (!Data.Results.Any(x => x.Id == r.Id)) return;
        var (job, no) = Begin(r.Words, r.ByAssistant ? "" : r.Words, r.ByAssistant);
        if (no is { } why) { Host.Tell(why.Shown, why.Aloud, true); return; }
        Remove(r.Id);
        TellBegun(job!);
    }
    private void Remove(string id)
    {
        Data.Results.RemoveAll(x => x.Id == id);
        untold.RemoveAll(x => x.Id == id);
        Save();
        NoteChange();
    }

    /// <summary>The user agreed to exactly these words. The main agent still asks before everything that needs it: it is no order to send, delete or pay without a question.</summary>
    /// <param name="asks">False: the user pressed the button beside the words.</param>
    private async Task AcceptAsync(JobResult r, bool asks)
    {
        try
        {
            if (Host.IsHalted) return;
            if (Host.IsOnCall) { TellNotInCalls(); return; }
            if (Host.IsBusy) { Cannot(); return; }
            if (r.Proposal is not { } words || asks && !await Host.ConfirmAsync(L10n.Format("background.proposal.ask", words))) return;
            if (disposed || Host.IsHalted || Host.IsOnCall || Data.Results.FindIndex(x => x.Id == r.Id && x.Proposal == words) < 0) return;
            bool began;
            (isProposal, accepted) = (true, (words, r.Number));
            try { began = Host.StartTask(words); } finally { isProposal = false; }
            if (!began) { Cannot(); return; }
            if (Data.Results.FindIndex(x => x.Id == r.Id) is >= 0 and var at) Data.Results[at] = Data.Results[at] with { Proposal = null };
            Host.Log(LogKind.Background, L10n.Format("background.log.accepted", ConversationMemory.WithoutSecrets(r.Words)));
            Save();
            NoteChange();
        }
        catch (OperationCanceledException) { }
        void Cannot() => Host.Tell(L10n.Tr("background.proposal.cannot"), "I can not begin that right now, sir.", true);
    }

    // ---- For the main agent

    public override string? Prompt => !Data.IsOn ? null : """
        # Background
        When the user wants something done in the background, or it is a longer piece of reading, comparing or drafting that needs no screen, hand it over with job.start and say that the result will come. A job sees neither the screen nor this conversation: write in it all it needs. It only reads; you do the changing. Then end the task or go on with the rest of it.
        """;

    private IReadOnlyList<AssistantTool>? tools;
    public override IReadOnlyList<AssistantTool> Tools => tools ??=
    [
        // Not a reading tool: work in the background must not start more of it. No question, for a job changes nothing.
        new("job.start", "`use job.start \"what to find out, compare or draft\"`: does it in the background; the user is told the result.", ToolKind.Change, (a, _) => Task.FromResult(StartByTool(string.Join(' ', a)))) { IsOn = () => Data.IsOn },
        new("job.list", "`use job.list`: the jobs in the background and their numbers.", ToolKind.Read, (_, _) => Task.FromResult(ForModel())) { IsOn = () => Data.IsOn },
        new("job.result", "`use job.result 2`: the result of job 2.", ToolKind.Read, (a, _) =>
        {
            if (Host.IsOnCall) throw new ToolException("results are only told at the computer, not in a call");
            int n = Number(a);
            return Task.FromResult(Data.Results.FirstOrDefault(r => r.Number == n) is { } r ? Shown(r) : Active.Any(j => j.Number == n) ? "it is still under way" : throw new ToolException("there is no such job; job.list gives the numbers"));
        }) { IsOn = () => Data.IsOn },
        new("job.stop", "`use job.stop 2`: stops job 2.", ToolKind.Change, (a, _) => { StopOne(ByNumber(a)); return Task.FromResult("stopped"); })
            { IsOn = () => Data.IsOn, Question = a => ByNumber(a) is var job && startedByTask.Contains(job.Id) ? null : L10n.Format("background.stop.ask", job.Number, Title(job.Words)) },
    ];
    private static int Number(IReadOnlyList<string> a) => a.Count == 1 && int.TryParse(a[0].Trim(' ', '[', ']', '#', '.'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : throw new ToolException("name the job by its number; job.list gives the numbers");
    private Job ByNumber(IReadOnlyList<string> a) { int n = Number(a); return Active.FirstOrDefault(j => j.Number == n) ?? throw new ToolException("there is no such job under way; job.list gives the numbers"); }

    private string StartByTool(string words)
    {
        if (startedByTask.Count >= MostPerTask) throw new ToolException($"this task has started {MostPerTask} jobs already, no more");
        // The words are the model's, who has the screen before it: what the job may read is up to the user's own.
        var (job, no) = Begin(words, taskWords ?? "", true);
        if (no is { } why) throw new ToolException(why.Shown);
        startedByTask.Add(job!.Id);
        return $"begun as job {job.Number}{(job.StartedAt is null ? ", it waits for its turn" : "")}; the user will be told the result when it is ready";
    }
    private string ForModel()
    {
        if (Host.IsOnCall) return $"{Active.Count()} under way. What they are is only told at the computer.";
        var lines = Active.Select(j => $"[{j.Number}] {(j.StartedAt is null ? "waiting" : "running")}: {Title(j.Words)}").Concat(Data.Results.Select(r => $"[{r.Number}] {r.End switch { JobEnd.Done => "done", JobEnd.Partly => "partly done", JobEnd.NotDone => "not done", JobEnd.Stopped => "stopped", _ => "broken off by a restart" }}: {Title(r.Words)}")).ToList();
        return lines.Count == 0 ? "no jobs" : string.Join('\n', lines);
    }
    public override string? ForTask(string instruction) => Data.IsOn && !Host.IsOnCall && accepted is { } yes && yes.Words == instruction ? $"The user agreed to this proposal of job {yes.Number} in the background. If it speaks of a result or a text, that is what `use job.result {yes.Number}` gives. It is no approval for sending, deleting, paying or anything else that needs one: ask for that as always."
        : !Data.IsOn || Host.IsOnCall || Data.Results.FirstOrDefault(r => r.Text.Length > 0) is not { } r || Host.Now - r.At is not { Ticks: >= 0 } age || age > ProposalFresh ? null
        : $"A job in the background ended {(int)age.TotalMinutes} minutes ago: “{Title(r.Words)}”. If the user means it, `use job.result {r.Number}` gives its text.";

    // ---- Settings

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows = [new FeatureRow.Toggle("on", L10n.Tr("background.card.on"), L10n.Tr("background.card.on.detail"), () => Data.IsOn, on => { Data.IsOn = on; if (!on) { StopAll(); untold.Clear(); } Save(); NoteChange(); })];
            var active = Active.ToList();
            foreach (var j in active)
                rows.Add(new FeatureRow.Entry("job." + j.Id, $"{j.Number}. {Title(j.Words)}", L10n.Tr(j.StartedAt is null ? "background.status.waits" : "background.card.runs") + (j.ByAssistant ? " · " + L10n.Tr("background.card.by_assistant") : ""), [new("stop", L10n.Tr("background.card.stop"), () => Stop(j.Id))]));
            if (active.Count > 1) rows.Add(new FeatureRow.Entry("stop", L10n.Tr("background.card.all_running"), null, [new("all", L10n.Tr("background.card.stop_all"), StopAll)]));
            // Also when it is off: what is kept must stay easy to delete.
            foreach (var r in Data.Results)
            {
                List<FeatureButton> buttons = [];
                if (r.Text.Length > 0) buttons.Add(new("show", L10n.Tr("background.card.show"), () => { if (Host.IsHalted) return; if (Host.IsOnCall) TellNotInCalls(); else TellAgain(r); }));
                if (Data.IsOn && r.Proposal is not null) buttons.Add(new("accept", L10n.Tr("background.card.accept"), () => Accepting = AcceptAsync(r, false)));
                if (Data.IsOn && r.MayRunAgain && r.End is not (JobEnd.Done or JobEnd.Partly)) buttons.Add(new("again", L10n.Tr("background.card.again"), () => RunAgain(r)));
                buttons.Add(new("delete", L10n.Tr("background.card.delete"), () => Remove(r.Id), true));
                rows.Add(new FeatureRow.Entry("result." + r.Id, $"{r.Number}. {Title(r.Words)}", $"{L10n.Tr("background.card.end." + Key(r.End))} · {r.At.ToLocalTime().ToString("g", L10n.Culture)}{(r.ByAssistant ? " · " + L10n.Tr("background.card.by_assistant") : "")}"
                    + (r.Why is { } why ? "\n" + L10n.Format("background.why", why) : "") + (r.Text.Length > 0 ? "\n" + LongTaskWords.Short(r.Text, 300) : "") + (r.Proposal is { } p ? "\n" + L10n.Format("background.proposal", p) : ""), buttons));
            }
            if (Data.Results.Count > 1) rows.Add(new FeatureRow.Entry("all", L10n.Tr("background.card.all"), null, [new("delete", L10n.Tr("background.card.delete_all"), () => { Data.Results.Clear(); untold.Clear(); Save(); NoteChange(); }, true)]));
            if (active.Count == 0 && Data.Results.Count == 0) rows.Add(new FeatureRow.Info("none", L10n.Tr("background.status.none")));
            return new("background", L10n.Tr("background.card.title"), L10n.Tr("background.card.detail"), rows);
        }
    }
}
