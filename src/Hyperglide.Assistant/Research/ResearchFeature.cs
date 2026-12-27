using System.Text;
using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Research;

/// <summary>Looking things up, with sources. In the background and without the mouse: it only reads public pages.</summary>
public sealed partial class ResearchFeature : AssistantFeature
{
    internal const int MostWaiting = 3, MostKept = 20, LongestQuestion = 400;
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);

    /// <param name="UserWords">Addresses in them may be opened.</param>
    private sealed record Job(string Question, string UserWords, bool FromCall, ReadTrail Trail);

    private readonly FeatureStore<ResearchData> store;
    private readonly WebReader reader;
    private readonly HttpClient services, own;
    private readonly WebSearch search;
    private readonly Queue<Job> waiting = new();
    private readonly List<ResearchResult> untold = [];
    /// <summary>When the assistant last got a task of its own: "what did you find?" is then about that.</summary>
    private DateTimeOffset taskAt;
    /// <summary>Of the task on the screen, whose model may search and read by itself.</summary>
    private ReadTrail trail;
    private Job? current;
    private CancellationTokenSource? stop;
    private bool disposed;

    public ResearchFeature(IAssistantHost host) : this(host, WebReader.Guarded(System.Net.Dns.GetHostAddressesAsync, WebReader.ConnectAsync, WebReader.OwnAddresses),
        new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, AutomaticDecompression = System.Net.DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10) }) { }
    /// <param name="web">For everything on the internet.</param>
    /// <param name="ownService">Only for the search address the user typed in.</param>
    internal ResearchFeature(IAssistantHost host, HttpMessageHandler web, HttpMessageHandler ownService, TimeSpan? pause = null) : base(host)
    {
        store = host.Store<ResearchData>("research");
        reader = new(web);
        services = WebReader.Client(web);
        own = WebReader.Client(ownService);
        search = new(Services, () => host.Now) { Pause = pause ?? TimeSpan.FromSeconds(1.2) };
        trail = NewTrail();
    }
    private ReadTrail NewTrail() => new(search, reader, () => Host.Now);
    private ResearchData Data => store.Value;
    internal ReadingLimits Limits { get; init; } = new();
    /// <summary>The work under way, for tests.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    private IReadOnlyList<IReadOnlyList<ISearchSource>> Services()
    {
        var language = L10n.Language;
        IReadOnlyList<ISearchSource> free = [new WikipediaSource(services, language), .. language == "en" ? (ISearchSource[])[] : [new WikipediaSource(services, "en")], new MwmblSource(services, TakeOneOfMwmbl)];
        return Data.Search switch
        {
            SearchChoice.Brave when Data.BraveKey.Length > 0 => [[new BraveSource(services, Data.BraveKey)], free],
            SearchChoice.Own when SearxSource.Checked(Data.OwnAddress) is { } at => [[new SearxSource(own, at)], free],
            _ => [free],
        };
    }

    /// <summary>Kept, so that a restart gives no new thousand. False: the month's are used up.</summary>
    private bool TakeOneOfMwmbl()
    {
        var month = Host.Now.UtcDateTime.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        if (Data.MwmblMonth != month) (Data.MwmblMonth, Data.MwmblAsked) = (month, 0);
        if (Data.MwmblAsked >= MwmblSource.MostInAMonth) return false;
        Data.MwmblAsked++;
        store.Save();
        return true;
    }

    // ---- For the other parts

    public bool IsOn => Data.IsOn;
    public bool IsRunning => current is not null;
    /// <summary>Newest first.</summary>
    public IReadOnlyList<ResearchResult> Results => Data.Results;
    /// <summary>web.search and web.read for a ReadingLoop of another part, with a memory of their own: addresses count as known from its searches, its pages and `userWords` only.</summary>
    public IReadOnlyList<ReadingTool> NewWebTools(string userWords) => NewWebWork(userWords).Tools;
    /// <summary>The same with what is read, for a part that names its sources. Of `modelWords` only the addresses count that the task on the screen knows.</summary>
    internal (IReadOnlyList<ReadingTool> Tools, ReadTrail Read) NewWebWork(string userWords, string modelWords = "")
    {
        var mine = NewTrail();
        mine.HearUser(userWords);
        mine.TakeOver(trail, modelWords);
        return ([.. mine.Tools.Select(t => t with { Run = (a, cancel) => IsOn ? t.Run(a, cancel) : throw new ToolException("looking things up is switched off") })], mine);
    }
    /// <summary>Begins or queues a research; the user is told the result when it is ready. The question must be the user's own words.</summary>
    /// <returns>Why not, in the user's language. Null: it was taken on.</returns>
    public string? Ask(string question) => Begin(question, question, NewTrail())?.Shown;

    // ---- What the user says

    public override bool Take(string input, InputSource from)
    {
        if (!Data.IsOn) return false;
        trail.HearUser(input); // Said during a task, an address is the user's too.
        var request = ResearchRequest.Of(input);
        // A lone "stop" is for whatever is under way: a task of the user's comes first.
        if (request?.Wish == ResearchWish.Stop || !Host.IsBusy && ControlRequest.Of(input)?.Wish == ControlWish.Stop)
        {
            if (!IsRunning) return false;
            Stop();
            Host.Tell(L10n.Tr("research.stopped"), "I stopped looking, sir.");
            return true;
        }
        switch (request?.Wish)
        {
            // During a task the words may be meant for it.
            case ResearchWish.Sources when !Host.IsBusy && Last is { } last: TellAgain(last); return true;
            case ResearchWish.Found when !Host.IsBusy: return TellFound(request.Text);
            case ResearchWish.Ask when !Host.IsBusy:
                if (Begin(request.Text, input, NewTrail()) is { } no) Host.Tell(no.Shown, no.Aloud, true);
                else if (waiting.Count > 0) Host.Tell(L10n.Format("research.queued", request.Text), "I will look that up next, sir.");
                else Host.Tell(L10n.Format("research.began", request.Text), "I am looking it up, sir.");
                return true;
            default: return false;
        }
    }

    private ResearchResult? Last => Data.Results.FirstOrDefault() is { } r && r.At >= taskAt && Host.Now - r.At < TimeSpan.FromDays(1) ? r : null;
    private bool TellFound(string about)
    {
        var words = Words(about);
        var match = words.Count == 0 ? Last : Data.Results.Select(r => (Result: r, Hits: Words(r.Question).Intersect(words).Count())).Where(r => r.Hits * 2 >= words.Count).OrderByDescending(r => r.Hits).Select(r => r.Result).FirstOrDefault();
        if (current is { } job && (words.Count == 0 || Words(job.Question).Overlaps(words)))
        {
            if (Host.IsOnCall && !job.FromCall) TellNotInCalls(); else Host.Tell(L10n.Format("research.still", job.Question), "I am still looking, sir.");
            return true;
        }
        if (match is null) return false;
        TellAgain(match);
        return true;
    }
    private static HashSet<string> Words(string text) => [.. WordsIn().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length > 2 && !Small.Contains(w)).Select(w => w.Length > 5 ? w[..5] : w)]; // The endings change with the sentence.
    /// <summary>Nearly every question has one of them, so they tell nothing about which is meant.</summary>
    private static readonly HashSet<string> Small = ["the", "and", "for", "are", "was", "were", "who", "how", "what", "when", "where", "which", "about", "from", "with", "does", "did", "has", "have", "jest", "są", "był", "była", "było", "kto", "jak", "jaki", "jaka", "jakie", "ile", "kiedy", "gdzie", "czy", "który", "która", "które", "dla", "nad", "pod", "przez"];
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex WordsIn();

    private void TellAgain(ResearchResult r) { if (Host.IsOnCall && !r.FromCall) TellNotInCalls(); else Host.Tell(Shown(r), r.Aloud); }
    private void TellNotInCalls() => Host.Tell(L10n.Tr("research.not_in_calls"), "That I tell only at the computer, sir.");

    // ---- The research

    /// <summary>Null: it was taken on.</summary>
    private (string Shown, string Aloud)? Begin(string question, string userWords, ReadTrail its)
    {
        question = HtmlText.Clean(question).ReplaceLineEndings(" ");
        if (disposed || Host.IsHalted) return (L10n.Tr("research.halted"), "I am stopped, sir.");
        if (!Data.IsOn) return (L10n.Tr("research.off"), "Looking things up is switched off, sir.");
        if (question.Length is < 3 or > LongestQuestion) return (L10n.Tr("research.too_long"), "Please ask that more briefly, sir.");
        if (current?.Question == question && stop is not { IsCancellationRequested: true } || waiting.Any(w => w.Question == question)) return (L10n.Format("research.still", question), "I am already on it, sir.");
        if (waiting.Count >= MostWaiting) return (L10n.Format("research.full", MostWaiting), "I have too many questions waiting, sir.");
        try { Host.OpenTalk("", AiPurpose.Research).Dispose(); } // Costs nothing; better said now than after the promise.
        catch (AiException e) { return (L10n.Format("research.no_ai", e.Message), "The AI is not available for that now, sir."); }
        its.HearUser(userWords);
        waiting.Enqueue(new(question, userWords, Host.IsOnCall, its));
        if (current is null) Running = RunAsync();
        NoteChange();
        return null;
    }

    /// <summary>The one under way and those waiting.</summary>
    public void Stop() { waiting.Clear(); stop?.Cancel(); }
    public override void Halted() { Stop(); untold.Clear(); }
    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        reader.Dispose(); services.Dispose(); own.Dispose();
    }

    private async Task RunAsync()
    {
        while (!disposed && waiting.TryDequeue(out var job))
        {
            using var mine = stop = CancellationTokenSource.CreateLinkedTokenSource(Host.Stopping);
            current = job;
            var logged = ConversationMemory.WithoutSecrets(job.Question);
            Host.Log(LogKind.Background, L10n.Format("research.log.began", logged));
            string end = "research.log.stopped";
            (string Shown, string Aloud)? failure = null;
            NoteChange();
            try
            {
                await Task.Yield(); // Whoever asked says so first.
                var result = await ResearchAsync(job, mine.Token);
                if (result is null) { end = "research.log.failed"; failure = (L10n.Format("research.time_over", job.Question), "I ran out of time looking that up, sir."); }
                else
                {
                    end = result.IsFound ? "research.log.done" : "research.log.nothing";
                    Keep(result with { Question = logged });
                    untold.Add(result);
                }
            }
            catch (OperationCanceledException) { }
            catch (AiException e) { end = "research.log.failed"; failure = (L10n.Format("research.no_ai", e.Message), "The AI is not available for that now, sir."); }
            catch (Exception e) when (e is not OutOfMemoryException) { end = "research.log.failed"; failure = (L10n.Format("research.failed", job.Question, e.GetType().Name), "Something went wrong while I was looking that up, sir."); }
            finally { (current, stop) = (null, null); }
            if (disposed) return;
            Host.Log(LogKind.Background, L10n.Format(end, logged));
            if (failure is { } f && !Host.IsHalted) { if (MayTell(job.FromCall)) Host.Tell(f.Shown, f.Aloud, true); else untold.Add(new("", Host.Now, job.Question, "", null, f.Aloud, [], [f.Shown], job.FromCall)); }
            TellReady();
            NoteChange();
        }
    }

    /// <summary>Null: the time was over.</summary>
    private async Task<ResearchResult?> ResearchAsync(Job job, CancellationToken cancel)
    {
        var loop = new ReadingLoop(Host, AiPurpose.Research) { Own = job.Trail.Tools, Limits = Limits, Check = a => ResearchAnswer.Complaint(a, job.Trail.Sources) };
        var done = await loop.RunAsync(ResearchAnswer.Prompt(L10n.Language, Host.Now), job.Question, cancel);
        cancel.ThrowIfCancellationRequested();
        if (done.End == ReadingEnd.TimeOver) return null;
        var a = ResearchAnswer.Of(done.Answer, job.Trail.Sources);
        if (!a.IsFound && job.Trail.WasRefused) a = a with { Aloud = "I could not find a reliable answer, sir, but not every search service answered." };
        var notes = new List<string>();
        if (a.IsFound)
        {
            if (a.HadInvented) notes.Add(L10n.Tr("research.note.invented"));
            if (a.HasUncited) notes.Add(L10n.Tr("research.note.uncited"));
            if (a.Cited.All(s => s.Page.Date is not null) && a.Cited.Max(s => s.Page.Date!.Value) is var newest && newest < DateOnly.FromDateTime(Host.Now.LocalDateTime).AddYears(-2)) notes.Add(L10n.Format("research.note.old", newest.ToString("d", L10n.Culture)));
            if (done.End == ReadingEnd.CutShort) notes.Add(L10n.Tr("research.note.cut"));
        }
        else if (job.Trail.WasRefused) notes.Add(L10n.Tr("research.note.refused"));
        return new(Guid.NewGuid().ToString("N"), Host.Now, job.Question, a.Text, a.Disagreement, a.Aloud, [.. a.Cited.Select(s => new ResearchSource(s.Number, s.Page.Title, s.Site, s.Page.Date, s.Page.Address.AbsoluteUri))], notes, job.FromCall);
    }

    private void Keep(ResearchResult result)
    {
        Data.Results.Insert(0, result);
        if (Data.Results.Count > MostKept) Data.Results.RemoveRange(MostKept, Data.Results.Count - MostKept);
        store.Save();
    }

    // ---- Telling

    /// <summary>In a call only what was asked in one. Otherwise not into a task, a film or a talk: it waits.</summary>
    private bool MayTell(bool fromCall) => !Host.IsHalted && (Host.IsOnCall ? fromCall : !Host.IsBusy && (Host.IsAway || !Host.MustBeQuiet && HasTurn()));

    public override void Tick() { if (!disposed) TellReady(); }
    private void TellReady()
    {
        // One from the computer must not hold back what was asked in a call.
        if (untold.FirstOrDefault(u => MayTell(u.FromCall)) is not { } r) return;
        untold.Remove(r);
        bool failed = r.Id.Length == 0;
        var shown = failed ? r.Notes[0] : Shown(r);
        if (Host.IsAway && !Host.IsOnCall)
        {
            Host.Alert("research", L10n.Tr("research.alert"), failed ? shown : r.IsFound ? r.Text : L10n.Tr("research.nothing"), "I have finished looking something up for you, sir.");
            Host.Tell(shown, null, failed);
        }
        else Host.Tell(shown, r.Aloud, failed);
    }

    internal static string Shown(ResearchResult r)
    {
        var s = new StringBuilder(r.Question).Append("\n\n").Append(r.IsFound ? r.Text : L10n.Tr("research.nothing"));
        if (r.Disagreement is { } d) s.Append("\n\n").Append(L10n.Format("research.disagree", d));
        foreach (var n in r.Notes) s.Append("\n\n").Append(n);
        if (r.Sources.Count > 0) s.Append("\n\n").Append(L10n.Tr("research.sources")).Append('\n').AppendJoin('\n', r.Sources.Select(Line));
        return s.ToString();
    }
    internal static string Line(ResearchSource s) => $"[{s.Number}] {s.Title} – {s.Site}, {s.Date?.ToString("d", L10n.Culture) ?? L10n.Tr("research.no_date")}\n{s.Address}";

    public override string? ForTask(string instruction)
    {
        if (!Data.IsOn || Host.IsOnCall || Data.Results.FirstOrDefault() is not { IsFound: true } r || Host.Now - r.At is not { Ticks: >= 0 } age || age > Fresh) return null;
        var text = r.Text.Length > 1200 ? r.Text[..1200] + "…" : r.Text;
        return $"You looked this up for the user {(int)age.TotalMinutes} minutes ago: {r.Question}\n{text}\nSources: {string.Join("; ", r.Sources.Take(5).Select(s => $"[{s.Number}] {s.Title}, {s.Address}"))}";
    }

    // ---- For the assistant's own model

    public override void TaskBegan(string instruction) { trail = NewTrail(); trail.HearUser(instruction); taskAt = Host.Now; }

    public override string? Prompt => !Data.IsOn ? null : """
        # Looking things up
        For facts from the internet use web.search and web.read instead of a browser, and name the site a fact is from. When it needs several pages, hand it over with research.ask, say that you will tell the answer when it is ready, and end the task. Use the browser when the user wants to see a page or do something on it.
        """;

    private IReadOnlyList<AssistantTool>? tools;
    public override IReadOnlyList<AssistantTool> Tools => tools ??=
    [
        new("web.search", ReadTrail.SearchUsage, ToolKind.Read, (a, cancel) => trail.SearchAsync(a, cancel)) { IsOn = () => Data.IsOn },
        new("web.read", ReadTrail.ReadUsage, ToolKind.Read, (a, cancel) => trail.ReadAsync(a, cancel)) { IsOn = () => Data.IsOn },
        // Not a reading tool: work in the background must not start more of it.
        new("research.ask", "`use research.ask \"question\"`: looks it up in the background, on several pages; the user gets the answer with sources later.", ToolKind.Change, (a, _) =>
        {
            var question = string.Join(' ', a);
            var its = NewTrail();
            its.TakeOver(trail, question);
            return Begin(question, "", its) is { } no ? throw new ToolException(no.Shown) : Task.FromResult("begun; the user will be told the answer when it is ready");
        }) { IsOn = () => Data.IsOn },
    ];

    // ---- Settings

    private const string Hidden = "••••••••";
    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows = [new FeatureRow.Toggle("on", L10n.Tr("research.card.on"), L10n.Tr("research.card.on.detail"), () => Data.IsOn, on => { Data.IsOn = on; if (!on) { Stop(); untold.Clear(); } Save(); })];
            if (Data.IsOn)
            {
                rows.Add(new FeatureRow.Choice("search", L10n.Tr("research.card.search"), L10n.Tr("research.card.search.detail"), [L10n.Tr("research.search.free"), L10n.Tr("research.search.brave"), L10n.Tr("research.search.own")], () => (int)Data.Search, i => { Data.Search = (SearchChoice)i; search.Reset(); Save(); }));
                if (Data.Search == SearchChoice.Brave)
                    rows.Add(new FeatureRow.Edit("key", L10n.Tr("research.card.key"), L10n.Tr("research.card.key.detail"), () => Data.BraveKey.Length > 0 ? Hidden : "", text => { if (text.Trim() == Hidden) return; Data.BraveKey = text.Trim(); search.Reset(); Save(); }));
                if (Data.Search == SearchChoice.Own)
                {
                    rows.Add(new FeatureRow.Edit("address", L10n.Tr("research.card.address"), L10n.Tr("research.card.address.detail"), () => Data.OwnAddress, text => { Data.OwnAddress = text.Trim(); search.Reset(); Save(); }));
                    if (Data.OwnAddress.Length > 0 && SearxSource.Checked(Data.OwnAddress) is null) rows.Add(new FeatureRow.Info("bad", L10n.Tr("research.card.address.bad"), null, true));
                }
                if (search.Problem is { } problem) rows.Add(new FeatureRow.Info("problem", L10n.Tr("research.card.problem"), problem, true));
                if (current is { } job) rows.Add(new FeatureRow.Entry("running", L10n.Format("research.still", job.Question), waiting.Count > 0 ? L10n.Format("research.card.waiting", waiting.Count) : null, [new("stop", L10n.Tr("research.card.stop"), Stop)]));
            }
            // Also when it is off: what is kept must stay easy to delete.
            foreach (var r in Data.Results)
                rows.Add(new FeatureRow.Entry("result." + r.Id, r.Question, r.At.ToLocalTime().ToString("g", L10n.Culture) + "\n" + (r.IsFound ? r.Text + "\n" + string.Join('\n', r.Sources.Select(Line)) : L10n.Tr("research.nothing")), [new("delete", L10n.Tr("research.card.delete"), () => { Data.Results.RemoveAll(x => x.Id == r.Id); Save(); }, true)]));
            if (Data.Results.Count > 1) rows.Add(new FeatureRow.Entry("all", L10n.Tr("research.card.all"), null, [new("delete", L10n.Tr("research.card.all.delete"), () => { Data.Results.Clear(); Save(); }, true)]));
            return new("research", L10n.Tr("research.card.title"), L10n.Tr("research.card.detail"), rows);
        }
    }
    private void Save() { store.Save(); NoteChange(); }
}
