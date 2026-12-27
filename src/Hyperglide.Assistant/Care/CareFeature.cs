using Hyperglide.Core;
namespace Hyperglide.Assistant.Care;

/// <summary>The state of the PC: looked at now and then and when asked. It only proposes; what changes something is a tool with a question.</summary>
public sealed partial class CareFeature : AssistantFeature
{
    internal const int MostNotes = 3, MostUrgent = 5;
    internal static readonly TimeSpan First = TimeSpan.FromMinutes(3), Light = TimeSpan.FromMinutes(1), Full = TimeSpan.FromMinutes(30), WindowsEvery = TimeSpan.FromHours(12), ProgramsEvery = TimeSpan.FromHours(24),
        Gap = TimeSpan.FromMinutes(5), Quiet = TimeSpan.FromHours(24), Between = TimeSpan.FromMinutes(10), Here = TimeSpan.FromMinutes(5);

    private readonly IPcCare pc;
    private readonly FeatureStore<CareData> store;
    private readonly SemaphoreSlim gate = new(1), updates = new(1), files = new(1);
    private readonly CancellationTokenSource gone = new();
    private readonly Dictionary<string, Task> reading = [];
    private readonly Dictionary<string, CareFinding> current = [];
    private readonly Dictionary<string, DateTimeOffset> busySince = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? launched, lastLight, lastFull, lastWindows, lastPrograms, lastTold;
    private ProcessSample? lastSample;
    private bool disposed;

    public CareFeature(IAssistantHost host) : this(host, new PcCare()) { }
    internal CareFeature(IAssistantHost host, IPcCare pc) : base(host) => (this.pc, store) = (pc, host.Store<CareData>("care"));

    /// <summary>Between the two samples of a question about the processor.</summary>
    internal TimeSpan SampleTime { get; init; } = TimeSpan.FromSeconds(1);
    internal TimeSpan LongestReading { get; init; } = TimeSpan.FromSeconds(15);
    internal Task Running { get; private set; } = Task.CompletedTask;
    private CareData Data => store.Value;

    // ---- For other parts of the assistant

    public bool IsOn => Data.IsOn;
    /// <summary>What was seen last; it may be from the last minute or from before a game. Null: nothing yet, or switched off.</summary>
    public CareReport? Latest { get; private set; }

    /// <summary>Looks now. Updates come from the last time they were looked for.</summary>
    public async Task<CareReport> ReadAsync(CancellationToken cancel)
    {
        if (!IsOn) throw new ToolException(L10n.Tr("care.off"));
        using var both = Linked(cancel);
        await gate.WaitAsync(both.Token);
        try
        {
            await LookAsync(true, false, both.Token);
            var before = await Within("processes", pc.Processes, both.Token);
            await Task.Delay(SampleTime, both.Token);
            var now = await Within("processes", pc.Processes, both.Token);
            both.Token.ThrowIfCancellationRequested();
            if (!IsOn) throw new OperationCanceledException(); // Switched off meanwhile.
            if (before is not null && now is not null) Latest = WithLoads(Latest!, now, CareJudge.Loads(before, now));
            return Latest!;
        }
        finally { gate.Release(); }
    }

    /// <summary>The state of the PC in a few lines, for a report. In the user's language, or in the one named ("en" for Jarvis' voice). Empty when switched off.</summary>
    public async Task<string> SummaryAsync(CancellationToken cancel, string? language = null)
    {
        if (!IsOn) return "";
        var report = await ReadAsync(cancel);
        return CareText.Summary(report, language ?? L10n.Language);
    }

    // ---- Looking

    public override void Launched() => launched = Host.Now;

    public override void Tick()
    {
        if (disposed || Host.IsHalted || !Data.IsOn || !Data.Checks || launched is not { } start) return;
        SpeakUp();
        if (!Running.IsCompleted || Host.Now - start < First || !IsDue(lastLight, Light)) return;
        // In a game or a film only what costs nothing.
        bool canMore = !Host.MustBeQuiet;
        Running = CheckAsync(canMore && IsDue(lastFull, Full), canMore && IsDue(lastWindows, WindowsEvery), canMore && IsDue(lastPrograms, ProgramsEvery));
    }
    private bool IsDue(DateTimeOffset? last, TimeSpan every) => last is not { } at || Host.Now - at >= every || Host.Now < at; // The clock was set back.

    private async Task CheckAsync(bool full, bool windows, bool programs)
    {
        using var stop = Linked(default);
        try
        {
            // Asked for before the light look, so that its answer is judged there. A failed one is not tried again every minute.
            if (windows) { lastWindows = Host.Now; await LookForWindowsAsync(false, stop.Token); }
            if (programs) { lastPrograms = Host.Now; await LookForProgramsAsync(stop.Token); }
            await gate.WaitAsync(stop.Token);
            try
            {
                await LookAsync(full, true, stop.Token);
                if (full) { await ForgetSwitchedOnAsync(stop.Token); lastFull = Host.Now; }
            }
            finally { gate.Release(); }
            lastLight = Host.Now;
            if (!stop.IsCancellationRequested && Data.IsOn && Data.Checks) SpeakUp();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is not OutOfMemoryException) { Host.Log(LogKind.Care, L10n.Format("care.log.failed", e.GetType().Name)); }
        finally { lastLight = Host.Now; }
    }

    /// <summary>Temperatures, drives and, when full, the disks' health; in a check also what the programs did since the last one.</summary>
    private async Task LookAsync(bool full, bool isCheck, CancellationToken cancel)
    {
        var gpu = await Within("gpu", () => pc.GpuTemperature(), cancel);
        var disks = await Within("disks", () => pc.Disks(full), cancel) ?? [];
        var drives = await Within("drives", pc.Drives, cancel) ?? [];
        var sample = isCheck ? await Within("processes", pc.Processes, cancel) : null;
        cancel.ThrowIfCancellationRequested();
        if (!IsOn) throw new OperationCanceledException(); // Switched off meanwhile.
        var now = Host.Now;
        if (Latest is { } old && !full) disks = [.. disks.Select(d => d with { Health = old.Disks.FirstOrDefault(o => o.Number == d.Number)?.Health })];
        var report = (Latest ?? new(now)) with { At = now, Gpu = gpu, Disks = disks, Drives = WithTrend(drives, now, full) };
        List<ProgramLoad>? loads = null;
        if (sample is not null)
        {
            if (lastSample is { } last && sample.At > last.At && sample.At - last.At <= Gap.TotalMilliseconds)
            {
                var all = CareJudge.Loads(last, sample);
                NoteBusy(all, now);
                report = WithLoads(report, sample, all);
                var ours = CareJudge.Ours(sample, Environment.ProcessId);
                loads = CareJudge.Loads(last, sample with { All = [.. sample.All.Where(p => !ours.Contains(p.Id) && p.Name is not ("Memory Compression" or "Registry"))] });
            }
            else busySince.Clear();
            lastSample = sample;
        }
        Latest = report;
        Judge(CareJudge.Of(report, loads, full, k => Data.Notes.TryGetValue(k, out var n) && n.GoneAt is null), now, isCheck);
    }

    private static CareReport WithLoads(CareReport report, ProcessSample sample, List<ProgramLoad> loads) => report with
    {
        Busiest = loads, Cpu = (int)Math.Round(Math.Min(100, loads.Sum(l => l.Cpu))), MemorySize = sample.MemorySize,
        Memory = sample.MemorySize > 0 ? (int)Math.Round(100.0 * (sample.MemorySize - sample.MemoryFree) / sample.MemorySize) : null,
    };
    private void NoteBusy(List<ProgramLoad> loads, DateTimeOffset now)
    {
        var busy = loads.Where(l => l.Cpu >= 10).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in busySince.Keys.Where(n => !busy.Contains(n)).ToList()) busySince.Remove(name);
        foreach (var name in busy) busySince.TryAdd(name, now);
    }
    /// <summary>Since when a program has kept the processor busy, when that is long.</summary>
    private DateTimeOffset? LongBusy(string name) => busySince.TryGetValue(name, out var since) && Host.Now - since >= TimeSpan.FromMinutes(10) ? since : null;

    private IReadOnlyList<DriveSpace> WithTrend(IReadOnlyList<DriveSpace> drives, DateTimeOffset now, bool keep)
    {
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        if (keep && drives.Count > 0)
        {
            Data.Drives.RemoveAll(d => d.Day.DayNumber < today.DayNumber - 60 || d.Day == today);
            Data.Drives.AddRange(drives.Select(d => new DriveDay { Name = d.Name, Day = today, Free = d.Free }));
            store.Save();
        }
        return [.. drives.Select(d => d with { DaysLeft = CareJudge.DaysLeft(d.Name, d.Free, today, Data.Drives) })];
    }

    private void Judge(Judgement j, DateTimeOffset now, bool isCheck)
    {
        var notes = Data.Notes;
        bool changed = false;
        // Hours of sleep are no hours of work.
        if (isCheck && (lastLight is not { } last || now - last > Gap))
            foreach (var n in notes.Values.Where(n => n.ToldAt is null && CareJudge.IsMomentary(n.Kind))) { n.SeenAt = now; changed = true; }
        foreach (var f in j.Found)
        {
            current[f.Key] = f;
            if (notes.TryGetValue(f.Key, out var n) && (n.GoneAt is not { } over || now - over < Quiet)) { if (n.GoneAt is not null) { n.GoneAt = null; changed = true; } }
            else { notes[f.Key] = new() { Kind = f.Kind, SeenAt = now }; changed = true; }
        }
        foreach (var (key, n) in notes.ToList())
        {
            if (n.GoneAt is { } over) { if (now - over > Quiet) { notes.Remove(key); changed = true; } continue; }
            if (!j.Looked.Contains(n.Kind) || j.Unknown.Contains(key) || j.Found.Any(f => f.Key == key)) continue;
            current.Remove(key);
            if (n.ToldAt is null) notes.Remove(key); else n.GoneAt = now;
            changed = true;
        }
        if (changed) store.Save();
        ShowFindings(now);
    }
    private void ShowFindings(DateTimeOffset now)
    {
        if (Latest is null) return;
        var findings = current.Values.Where(f => IsSure(f, now)).OrderByDescending(f => f.IsUrgent).ThenBy(f => f.Kind).ThenBy(f => f.Name).ToList();
        bool isNew = !findings.Select(f => f.Key).SequenceEqual(Latest.Findings.Select(f => f.Key));
        Latest = Latest with { Findings = findings };
        if (isNew) NoteChange();
    }
    /// <summary>It lasted long enough to be no passing thing.</summary>
    private bool IsSure(CareFinding f, DateTimeOffset now) => Data.Notes.TryGetValue(f.Key, out var n) && (n.ToldAt is not null || now - n.SeenAt >= CareJudge.Delay(f.Kind));

    // ---- Unasked words

    /// <summary>At most one at a time, each problem once and again when it becomes urgent, and only what a check since the start has seen.</summary>
    private void SpeakUp()
    {
        if (Host.IsHalted || Host.IsOnCall || current.Count == 0) return;
        var now = Host.Now;
        if (lastLight is not { } last || now - last > Gap) return; // After a sleep it may be over: first a new look.
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        int told = Data.ToldDay == today ? Data.ToldCount : 0;
        if (told >= MostUrgent) return;
        var next = current.Values.Where(f => CareJudge.IsAnnounced(f.Kind) && IsSure(f, now) && Data.Notes[f.Key] is var n && (n.ToldAt is null || f.IsUrgent && !n.ToldUrgent)).OrderByDescending(f => f.IsUrgent).ThenBy(f => f.Kind).FirstOrDefault();
        if (next is null || !next.IsUrgent && (told >= MostNotes || lastTold is { } word && now >= word && now - word < Between)) return;
        if (Host.IsAway) { if (!next.IsUrgent) return; }
        else if (Host.MustBeQuiet || Host.IsBusy || Host.Idle >= Here || !HasTurn() || !next.IsUrgent && IsNight()) return;
        (Data.Notes[next.Key].ToldAt, Data.Notes[next.Key].ToldUrgent) = (now, next.IsUrgent);
        (Data.ToldDay, Data.ToldCount, lastTold) = (today, told + 1, now);
        store.Save();
        if (Host.IsAway) Host.Alert("care " + next.Key, L10n.Tr("care.alert.title"), next.Text, next.Aloud);
        else Host.Tell(next.Text, next.Aloud);
        Host.Log(LogKind.Care, L10n.Format("care.log.told", next.Text));
    }

    // ---- Updates

    private async Task LookForWindowsAsync(bool online, CancellationToken cancel)
    {
        await updates.WaitAsync(cancel);
        try
        {
            var found = await WithinAsync("windows", () => pc.WindowsUpdatesAsync(online, cancel), TimeSpan.FromSeconds(online ? 120 : 60), cancel);
            cancel.ThrowIfCancellationRequested();
            Latest = (Latest ?? new(Host.Now)) with { Windows = found };
            if (found is not null) lastWindows = Host.Now;
        }
        finally { updates.Release(); }
    }
    private async Task LookForProgramsAsync(CancellationToken cancel)
    {
        await updates.WaitAsync(cancel);
        try
        {
            var found = await WithinAsync("programs", () => pc.ProgramUpdatesAsync(cancel), TimeSpan.FromSeconds(100), cancel);
            cancel.ThrowIfCancellationRequested();
            Latest = (Latest ?? new(Host.Now)) with { Programs = found };
            if (found is not null) lastPrograms = Host.Now;
        }
        finally { updates.Release(); }
    }

    // ---- Helpers

    private Task<T?> Within<T>(string name, Func<T> read, CancellationToken cancel) => WithinAsync(name, () => Task.FromResult((T?)read()), LongestReading, cancel);
    /// <summary>Windows may hang in a reading for minutes: then nothing is known, and it isn't asked again before it is back.</summary>
    private async Task<T?> WithinAsync<T>(string name, Func<Task<T?>> read, TimeSpan longest, CancellationToken cancel)
    {
        if (reading.TryGetValue(name, out var stuck) && !stuck.IsCompleted) return default;
        var task = Task.Run(read, cancel); // Also what only begins there, like starting winget.
        reading[name] = task;
        try { return await task.WaitAsync(longest, cancel); }
        catch (TimeoutException) { return default; }
    }
    /// <summary>For the words of a question, which can't wait: a sleeping disk must not hold the window.</summary>
    private static T AtOnce<T>(Func<T> read)
    {
        var task = Task.Run(read);
        return Task.WaitAny([task], 3000) == 0 ? task.GetAwaiter().GetResult() : throw new ToolException("Windows is slow to answer; try again in a moment");
    }
    private CancellationTokenSource Linked(CancellationToken cancel) => CancellationTokenSource.CreateLinkedTokenSource(cancel, Host.Stopping, gone.Token);

    // ---- Settings

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows = [new FeatureRow.Toggle("on", L10n.Tr("care.card.on"), L10n.Tr("care.card.on.detail"), () => Data.IsOn, on => { Data.IsOn = on; Switched(); })];
            if (Data.IsOn)
            {
                rows.Add(new FeatureRow.Toggle("checks", L10n.Tr("care.card.checks"), L10n.Tr("care.card.checks.detail"), () => Data.Checks, on => { Data.Checks = on; Switched(); }));
                if (Latest is { } r)
                {
                    foreach (var f in r.Findings) rows.Add(new FeatureRow.Info("finding." + f.Key, f.Text, null, true));
                    if (r.Findings.Count == 0) rows.Add(new FeatureRow.Info("fine", L10n.Tr("care.card.fine")));
                }
                else rows.Add(new FeatureRow.Info("none", L10n.Tr("care.card.none")));
            }
            // Also when the rest is off: what Jarvis switched off must stay easy to find.
            foreach (var off in Data.Off)
                rows.Add(new FeatureRow.Entry("off." + off.Id, off.Name, L10n.Format("care.card.off.detail", off.At.LocalDateTime.ToString("d", L10n.Culture)), [new("on", L10n.Tr("care.card.off.on"), () => _ = SwitchOnFromCardAsync(off))]));
            return new("care", L10n.Tr("care.card.title"), L10n.Tr("care.card.detail"), rows);
        }
    }
    private void Switched()
    {
        if (!Data.IsOn || !Data.Checks) { current.Clear(); busySince.Clear(); lastSample = null; }
        if (!Data.IsOn) Latest = null; else if (Latest is not null) Latest = Latest with { Findings = [] };
        store.Save();
        NoteChange();
    }

    public override void Halted() => asked = null;
    public override void Dispose() { if (disposed) return; disposed = true; gone.Cancel(); }
}
