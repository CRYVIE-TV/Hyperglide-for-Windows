using System.Text;
using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.LongTasks;
using Hyperglide.Assistant.Research;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Background;

/// <summary>Tasks beside the user's work, without the mouse. A job only reads and writes a text: whatever it would change becomes a proposal, and that is for the user and then for the main agent. So no two jobs can get in each other's way.</summary>
public sealed partial class BackgroundFeature(IAssistantHost host) : AssistantFeature(host)
{
    internal const int MostRunning = 3, MostWaiting = 5, MostKept = 20, LongestWords = 1000, MostPerTask = 3;
    /// <summary>Between two notes, so that one can be read before the next takes its place.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ProposalFresh = TimeSpan.FromMinutes(30);

    /// <param name="UserWords">What decides which of the user's things may be read, and whose addresses may be opened.</param>
    /// <param name="Tells">False: whoever started it tells the user.</param>
    private sealed record Job(string Id, int Number, string Words, string UserWords, bool ByAssistant, Action<JobResult>? Ended, bool Tells, IReadOnlyList<ReadingTool> Web, ReadTrail Read)
    {
        public CancellationTokenSource Stop { get; } = new();
        public DateTimeOffset? StartedAt { get; set; }
        public int Steps { get; set; }
        /// <summary>Whose private things it has read: the name of a connection, or empty for the PC and the calendar.</summary>
        public HashSet<string> Private { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>It read something of the user's own.</summary>
        public bool WasPrivate => Private.Count > 0;
        /// <summary>What the tools of the PC gave it.</summary>
        public List<string> Seen { get; } = [];
        public string Kept => ConversationMemory.WithoutSecrets(Words);
    }

    private readonly FeatureStore<BackgroundData> store = host.Store<BackgroundData>("background");
    private readonly List<Job> running = [], waiting = [];
    private readonly List<JobResult> untold = [];
    private DateTimeOffset free;
    private (string Id, DateTimeOffset At)? offered;
    /// <summary>The proposal the user last agreed to, and whose it was.</summary>
    private (string Words, int Number)? accepted;
    /// <summary>The user's words of the task under way. Null: there is none.</summary>
    private string? taskWords;
    private readonly HashSet<string> startedByTask = [];
    private bool disposed;
    /// <summary>The files of the PC are searched by one at a time: the search turns a second one away.</summary>
    private readonly SemaphoreSlim searching = new(1);

    private BackgroundData Data => store.Value;
    /// <summary>With what is not told yet: a restart must not swallow it.</summary>
    private void Save() { Data.Untold = [.. untold.Select(u => u.Id)]; store.Save(); }
    internal ReadingLimits Limits { get; init; } = new() { Turns = 12, Time = TimeSpan.FromMinutes(8) };
    internal Task Accepting { get; private set; } = Task.CompletedTask;

    // ---- For the other parts

    public bool IsOn => Data.IsOn;
    public bool IsRunning => running.Count + waiting.Count > 0;
    /// <summary>Those under way first, then those that wait.</summary>
    public IReadOnlyList<RunningJob> Running => [.. Active.Select(j => new RunningJob(j.Id, j.Number, j.Words, j.StartedAt, j.Steps, j.ByAssistant))];
    /// <summary>Newest first.</summary>
    public IReadOnlyList<JobResult> Results => Data.Results;
    /// <summary>After a job ended in whatever way, also stopped. Not when the app ends: it is in Results as BrokenOff after the next start.</summary>
    public event Action<JobResult>? Ended;
    /// <summary>Begins or queues a job. The words must be the user's own: they decide which of the user's things it may read.</summary>
    /// <param name="ended">Once, with the whole result, when this job ended in whatever way; not when the app ends.</param>
    /// <param name="tells">False: the caller tells the user of the result.</param>
    /// <returns>Why not, in the user's language. Null: it was taken on.</returns>
    public string? Start(string words, Action<JobResult>? ended = null, bool tells = true) => Begin(words, words, false, ended, tells).No?.Shown;
    /// <summary>All of them, the waiting ones too.</summary>
    public void StopAll() { foreach (var j in Active.Reverse().ToList()) StopOne(j); }
    /// <summary>False: there is no such job under way.</summary>
    public bool Stop(string id) { if (Active.FirstOrDefault(j => j.Id == id) is not { } job) return false; StopOne(job); return true; }

    private IEnumerable<Job> Active => running.Concat(waiting).Where(j => !j.Stop.IsCancellationRequested);

    // ---- The jobs

    private (Job? Job, (string Shown, string Aloud)? No) Begin(string words, string userWords, bool byAssistant, Action<JobResult>? ended = null, bool tells = true)
    {
        words = JobReply.Plain(words);
        if (disposed || Host.IsHalted) return No("background.halted", "I am stopped, sir.");
        if (!Data.IsOn) return No("background.off", "Work in the background is switched off, sir.");
        if (Host.IsOnCall) return No("background.not_in_calls", "That works only at the computer, sir.");
        if (words.Length is < 3 or > LongestWords) return No("background.length", "Please say that more briefly, sir.");
        if (Active.Any(j => j.Words == words)) return No("background.known", "I am already on it, sir.", words);
        if (waiting.Count >= MostWaiting) return No("background.full", "Too many tasks are waiting in the background, sir.", MostRunning, MostWaiting);
        try { Host.OpenTalk("", AiPurpose.Background).Dispose(); } // Costs nothing; better said now than after the promise.
        catch (AiException e) { return No("background.why.no_ai", "The AI is not available for that now, sir.", e.Message); }
        var (web, read) = Host.Feature<ResearchFeature>().NewWebWork(userWords, words);
        var job = new Job(Guid.NewGuid().ToString("N"), NewNumber(), words, userWords, byAssistant, ended, tells, web, read);
        waiting.Add(job);
        Data.Open.Add(new(job.Id, job.Number, job.Kept, byAssistant, job.Kept == words));
        Save();
        Pump();
        NoteChange();
        return (job, null);
        static (Job?, (string, string)?) No(string key, string aloud, params object?[] a) => (null, (L10n.Format(key, a), aloud));
    }
    private int NewNumber() => Enumerable.Range(1, 1000).First(n => running.Concat(waiting).All(j => j.Number != n) && Data.Results.All(r => r.Number != n));

    private void Pump()
    {
        while (!disposed && !Host.IsHalted && running.Count < MostRunning && waiting.Count > 0)
        {
            var job = waiting[0];
            waiting.RemoveAt(0);
            running.Add(job);
            job.StartedAt = Host.Now;
            _ = RunAsync(job);
        }
    }

    /// <summary>Whatever goes wrong in it stays here.</summary>
    private async Task RunAsync(Job job)
    {
        Host.Log(LogKind.Background, L10n.Format("background.log.began", job.Kept));
        JobResult result;
        try
        {
            await Task.Yield(); // Whoever asked says so first.
            result = await WorkAsync(job);
        }
        catch (OperationCanceledException) { result = Empty(job, JobEnd.Stopped); }
        catch (AiException e) { result = Empty(job, JobEnd.NotDone, L10n.Format("background.why.no_ai", e.Message)); }
        catch (Exception e) when (e is not OutOfMemoryException) { result = Empty(job, JobEnd.NotDone, L10n.Format("background.why.error", e.GetType().Name)); }
        if (disposed) return; // It stays among the open ones: the next start finds it broken off.
        running.Remove(job);
        End(job, result);
        Pump();
    }
    private JobResult Empty(Job job, JobEnd end, string? why = null) => new(job.Id, job.Number, Host.Now, job.Words, end, "", why, [], [], null, job.ByAssistant, job.Kept == job.Words);

    private async Task<JobResult> WorkAsync(Job job)
    {
        var cancel = job.Stop.Token;
        cancel.ThrowIfCancellationRequested();
        bool hasWeb = Host.Feature<ResearchFeature>().IsOn;
        var own = await ToolsAsync(job, hasWeb, cancel);
        // An address in the user's own things is theirs too.
        bool Keeps(string address) => job.UserWords.Contains(address, StringComparison.OrdinalIgnoreCase) || job.Seen.Any(t => t.Contains(address, StringComparison.OrdinalIgnoreCase));
        var sources = job.Read.Sources;
        var loop = new ReadingLoop(Host, AiPurpose.Background)
        {
            Own = own, Limits = Limits, Check = a => JobReply.Complaint(a, sources, Keeps),
            Stepped = _ => job.Steps++,
        };
        var done = await loop.RunAsync(JobReply.Prompt(L10n.Language, Host.Now, hasWeb), job.Words, cancel);
        cancel.ThrowIfCancellationRequested();
        if (Host.IsHalted) throw new OperationCanceledException();
        if (done.End == ReadingEnd.TimeOver) return Empty(job, JobEnd.NotDone, L10n.Tr("background.why.time"));

        var r = JobReply.Of(done.Answer, sources, Keeps);
        if (r.Text.Length == 0) return Empty(job, JobEnd.NotDone, r.Why ?? L10n.Tr("background.why.empty"));
        var (end, why) = (r.End ?? JobEnd.Partly, r.End is null ? L10n.Tr("background.why.unsaid") : r.Why);
        // What a search lists is no page read.
        bool hasRead = done.Steps.Any(s => s.Failure is null && s.Tool != "web.search");
        // The model's "done" isn't taken for more than it can be.
        if (end == JobEnd.Done && done.End == ReadingEnd.CutShort) (end, why) = (JobEnd.Partly, L10n.Tr("background.why.cut"));
        if (end == JobEnd.Done && !hasRead && done.Steps.Any(s => s.Failure is not null)) (end, why) = (JobEnd.Partly, L10n.Tr("background.why.unreadable"));
        // A draft needs no reading; what was to be looked up does.
        if (end == JobEnd.Done && !hasRead && LooksUp().IsMatch(FlatText.Of(job.Words))) (end, why) = (JobEnd.Partly, L10n.Tr("background.note.unread"));
        if (end != JobEnd.Done) why ??= L10n.Tr("background.why.unsaid");
        var notes = new List<string>();
        if (r.HadInvented) notes.Add(L10n.Tr("research.note.invented"));
        if (sources.Count > 0 && !job.WasPrivate && r.Text.Split('\n').Any(l => !Cited().IsMatch(l) && ResearchAnswer.IsUncited(l))) notes.Add(L10n.Tr("research.note.uncited"));
        if (!hasRead && why != L10n.Tr("background.note.unread")) notes.Add(L10n.Tr("background.note.unread"));
        if (job.Read.WasRefused) notes.Add(L10n.Tr("research.note.refused"));
        // It is kept and shown as a whole or not at all.
        bool isSecret = r.Proposal is { } p && ConversationMemory.HoldsSecret(p);
        if (r.LostProposal || isSecret) notes.Add(L10n.Tr("background.note.lost_proposal"));
        // The wish of a page or a file, taken over word for word, is not the job's own.
        bool isForeign = !isSecret && r.Proposal is { } q && !job.UserWords.Contains(q, StringComparison.OrdinalIgnoreCase) && job.Seen.Concat(sources.Select(s => s.Page.Text)).Any(t => JobReply.Plain(t).Contains(q.TrimEnd('.', '!'), StringComparison.OrdinalIgnoreCase));
        if (isForeign) notes.Add(L10n.Tr("background.note.foreign_proposal"));
        return new(job.Id, job.Number, Host.Now, job.Words, end, r.Text, why, [.. r.Cited.Select(s => new ResearchSource(s.Number, s.Page.Title, s.Site, s.Page.Date, s.Page.Address.AbsoluteUri))], notes, isSecret || isForeign ? null : r.Proposal, job.ByAssistant, job.Kept == job.Words);
    }

    /// <summary>What work the user put into the schedule may read when they are not there: no more than a job of those words.</summary>
    internal async Task<IReadOnlyList<ReadingTool>> ToolsForAsync(string userWords, CancellationToken cancel)
    {
        var research = Host.Feature<ResearchFeature>();
        var (web, read) = research.NewWebWork(userWords);
        return await ToolsAsync(new("", 0, userWords, userWords, false, null, false, web, read), research.IsOn, cancel);
    }
    private async Task<List<ReadingTool>> ToolsAsync(Job job, bool hasWeb, CancellationToken cancel)
    {
        var reach = JobReach.Of(job.UserWords);
        List<ReadingTool> own = [];
        // A page must not be able to ask for the user's files in the words of a search.
        if (hasWeb) own.AddRange(job.Web.Select(t => t with { Run = (a, c) => job.WasPrivate ? throw new ToolException("the internet is closed since you read things of the user; go on with what you have") : t.Run(a, c) }));
        own.AddRange(Host.Tools.All.Where(t => t.Kind == ToolKind.Read && reach.Allows(t.Name)).Select(t => new ReadingTool(t.Name, t.Usage, (a, c) =>
            t.Name == JobReach.FileText && !(a.Count > 0 && reach.AllowsFile(a[0])) ? throw new ToolException("the user named another file, and only that one may be read") : ReadAsync(job, t.Name, "", a, c))));
        if (await ConnectionAsync(job, reach, cancel) is { } connection) own.Add(connection);
        return own;
    }

    /// <param name="whose">Empty: the PC's or the calendar's.</param>
    private async Task<string> ReadAsync(Job job, string tool, string whose, IReadOnlyList<string> arguments, CancellationToken cancel)
    {
        bool isSearch = JobReach.IsSearch(tool);
        if (isSearch) await searching.WaitAsync(cancel);
        string text;
        // One that doesn't listen must not keep the others waiting after its job has ended.
        try { text = await Host.Tools.ReadAsync(tool, arguments, cancel).WaitAsync(cancel); } finally { if (isSearch) searching.Release(); }
        if (JobReach.IsPrivate(tool)) job.Private.Add(whose);
        job.Seen.Add(text);
        return text;
    }
    /// <summary>For the services the user named, which the model is told by name. Null: there is none of them.</summary>
    private async Task<ReadingTool?> ConnectionAsync(Job job, JobReach reach, CancellationToken cancel)
    {
        var all = Host.Tools.All.Where(t => t.Kind == ToolKind.Read).ToList();
        if (all.Find(t => t.Name == JobReach.Connection) is not { } tool) return null;
        var usage = tool.Usage;
        if (all.Any(t => t.Name == JobReach.ConnectionList))
        {
            var named = (await Host.Tools.ReadAsync(JobReach.ConnectionList, [], cancel)).Split('\n').Select(l => ConnectionLine().Match(l)).Where(m => m.Success && reach.AllowsConnection(m.Groups[1].Value)).Select(m => m.Value).ToList();
            if (named.Count == 0) return null;
            usage += " There are: " + string.Join("; ", named);
        }
        return new(tool.Name, usage, (a, c) =>
        {
            if (a.Count == 0 || !reach.AllowsConnection(a[0])) throw new ToolException("the user did not name this service, so it is not asked");
            var whose = a[0].Trim();
            // The words would carry what was read to somebody else.
            if (a.Count > 1 && a[1].Length > 0 && job.Private.Any(p => !p.Equals(whose, StringComparison.OrdinalIgnoreCase))) throw new ToolException("no words go to this service since you read other things of the user; go on with what you have");
            return ReadAsync(job, tool.Name, whose, a, c);
        });
    }
    [GeneratedRegex(@"^""(.+)"": connect\.read\b.*$")] private static partial Regex ConnectionLine();
    [GeneratedRegex(@"^(?:sprawdz|znajdz|znalezc|poszuka|wyszuka|dowiedz|zbada|check|find|look\s|search|research|figure\s+out)", FlatText.Plain)] private static partial Regex LooksUp();

    /// <summary>One number may stand for a whole paragraph: a job's text is longer than an answer to a question.</summary>
    [GeneratedRegex(@"\[\d+\]")] private static partial Regex Cited();

    private void End(Job job, JobResult result)
    {
        Data.Open.RemoveAll(o => o.Id == job.Id);
        // Public pages hold no secret of the user's; what was read here, or asked for near one, may.
        Data.Results.Insert(0, job.WasPrivate || ConversationMemory.HoldsSecret(job.Words) ? result with
        {
            Words = job.Kept, Text = string.Join('\n', result.Text.Split('\n').Select(ConversationMemory.WithoutSecrets)), Why = result.Why is { } w ? ConversationMemory.WithoutSecrets(w) : null,
        } : result);
        if (Data.Results.Count > MostKept) Data.Results.RemoveRange(MostKept, Data.Results.Count - MostKept);
        if (job.Tells && result.End != JobEnd.Stopped && !Host.IsHalted) untold.Add(result);
        Save();
        Host.Log(LogKind.Background, L10n.Format("background.log." + Key(result.End), job.Kept));
        // What another part does with it is no matter of the other jobs.
        foreach (var tell in new[] { job.Ended, Ended }.OfType<Action<JobResult>>().SelectMany(d => d.GetInvocationList().Cast<Action<JobResult>>()))
            try { tell(result); } catch (Exception e) when (e is not OutOfMemoryException) { Host.Log(LogKind.Background, L10n.Format("background.log.error", e.GetType().Name)); }
        job.Stop.Dispose();
        NoteChange();
    }

    private void StopOne(Job job)
    {
        if (!waiting.Remove(job)) { job.Stop.Cancel(); NoteChange(); return; } // RunAsync ends it.
        End(job, Empty(job, JobEnd.Stopped));
    }

    // ---- The app's events

    public override void Launched()
    {
        // Whatever was under way ended with the app; only the user starts it again.
        if (Data.Open.Count + Data.Untold.Count == 0) return;
        if (Data.IsOn) untold.AddRange(Data.Results.Where(r => Data.Untold.Contains(r.Id)).Reverse());
        var broken = Data.Open.Select(o => new JobResult(o.Id, o.Number, Host.Now, o.Words, JobEnd.BrokenOff, "", null, [], [], null, o.ByAssistant, o.MayRunAgain)).ToList();
        Data.Open.Clear();
        Data.Results.InsertRange(0, broken);
        if (Data.Results.Count > MostKept) Data.Results.RemoveRange(MostKept, Data.Results.Count - MostKept);
        if (Data.IsOn) untold.AddRange(broken);
        Save();
        NoteChange();
    }
    public override void Tick() { if (!disposed) TellReady(); }
    public override void Halted() { StopAll(); if (untold.Count == 0) return; untold.Clear(); Save(); }
    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var j in running) j.Stop.Cancel();
    }

    public override bool IsAgreed(string instruction) => accepted?.Words == instruction;
    public override void TaskBegan(string instruction)
    {
        // The words of a proposal are the model's, though the user agreed to them; the same goes for what another part proposed.
        bool isMine = IsAgreed(instruction);
        taskWords = isMine || IsOnlyAgreed(instruction) ? "" : instruction;
        startedByTask.Clear();
        // "Do what you propose" is from now on about this task.
        offered = null;
        if (!isMine) accepted = null;
    }
    public override void Logged(LogKind kind, string text) { if (kind == LogKind.Asked && taskWords is not null && text != taskWords) taskWords += "\n" + text; }
    public override void TaskEnded(TaskEnd end) { taskWords = null; accepted = null; startedByTask.Clear(); }

    // ---- Telling

    private void TellReady()
    {
        if (free - Host.Now > Gap) free = default; // The clock was set back.
        if (untold.Count == 0 || Host.IsHalted || Host.IsOnCall || Host.IsBusy || !Host.IsAway && (Host.MustBeQuiet || !HasTurn()) || Host.Now < free) return;
        bool isNews = untold.Any(r => r.End != JobEnd.BrokenOff);
        if (Host.IsAway && !isNews) return; // It can wait until the user is back.
        var now = untold.ToList();
        untold.Clear();
        Save();
        free = Host.Now + Gap;
        var shown = now.Count == 1 ? Shown(now[0]) : Several(now);
        Offer(now.LastOrDefault(r => r.Proposal is not null));
        if (Host.IsAway)
        {
            Host.Alert("background", L10n.Tr("background.alert"), "", now.Count == 1 ? "A task in the background has ended, sir." : "Some tasks in the background have ended, sir.");
            Host.Tell(shown, null, now.All(r => r.End == JobEnd.NotDone));
        }
        else Host.Tell(shown, isNews ? Aloud(now) : null, now.All(r => r.End == JobEnd.NotDone));
    }
    private void Offer(JobResult? r) { if (r?.Proposal is not null) offered = (r.Id, Host.Now); }

    /// <summary>The program's words: those of the AI may repeat what a page or a file wants to be said.</summary>
    private static string Aloud(IReadOnlyList<JobResult> results)
    {
        var ended = results.Where(r => r.End != JobEnd.BrokenOff).ToList();
        if (ended.Count > 1) return ended.All(r => r.End == JobEnd.Done) ? $"{Capital(Said.Count(ended.Count))} tasks in the background are done, sir. They are on the screen." : $"{Capital(Said.Count(ended.Count))} tasks in the background have ended, sir, but not all of them went well. They are on the screen.";
        var one = ended.Count == 1 ? ended[0] : results[0];
        return one.End switch
        {
            JobEnd.Done => "The task in the background is done, sir. It is on the screen.",
            JobEnd.Partly => "The task in the background is only partly done, sir. It is on the screen.",
            JobEnd.NotDone => "I could not do the task in the background, sir. The reason is on the screen.",
            JobEnd.Stopped => "That task was stopped, sir.",
            _ => "That task was broken off, sir.",
        } + (one.Proposal is null ? "" : " It proposes one change, and nothing is changed yet.");
    }
    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static string Key(JobEnd end) => end.ToString().ToLowerInvariant();
    private static string Title(string words) => LongTaskWords.Short(words, 90);
    private static string Head(JobResult r) => L10n.Format("background.end." + Key(r.End), r.Number, Title(r.Words));
    internal static string Shown(JobResult r)
    {
        var s = new StringBuilder(Head(r));
        if (r.Why is { } why) s.Append('\n').Append(L10n.Format("background.why", why));
        if (r.Text.Length > 0) s.Append("\n\n").Append(r.Text);
        foreach (var n in r.Notes) s.Append("\n\n").Append(n);
        if (r.Sources.Count > 0) s.Append("\n\n").Append(L10n.Tr("research.sources")).Append('\n').AppendJoin('\n', r.Sources.Select(ResearchFeature.Line));
        if (r.Proposal is { } p) s.Append("\n\n").Append(L10n.Format("background.proposal", p)).Append('\n').Append(L10n.Format("background.proposal.how", r.Number));
        if (r.End is JobEnd.BrokenOff && r.MayRunAgain) s.Append('\n').Append(L10n.Format("background.again.how", r.Number));
        return s.ToString();
    }
    private static string Several(IReadOnlyList<JobResult> results) => string.Join("\n\n", results.Select(r => Head(r) + (r.Why is { } why ? "\n" + L10n.Format("background.why", why) : "") + (r.Text.Length > 0 ? "\n" + LongTaskWords.Short(r.Text, 200) : "") + (r.Proposal is { } p ? "\n" + L10n.Format("background.proposal", p) : "")))
        + "\n\n" + L10n.Format("background.several.how", results[0].Number);
}
