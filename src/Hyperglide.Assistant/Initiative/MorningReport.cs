using System.Globalization;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Initiative;

/// <summary>One section of the morning report.</summary>
/// <param name="Text">In the user's language; lines are fine. For the bar only.</param>
/// <param name="Spoken">One short English sentence without anything private. What the voice can't read is left out. Null: nothing is said.</param>
public sealed record ReportPart(string Title, string Text, string? Spoken = null);

/// <summary>Once a day, at its time or when the user first sits down after it, never after noon. No AI has a part in it. UI thread.</summary>
internal sealed class MorningReport(IAssistantHost host, Func<TimeZoneInfo> zone, Turns turns, Func<InitiativeSettings> settings, Action saveSettings, Schedule schedule, UnaskedNotes notes, AiLimit limit)
{
    public static readonly TimeOnly Earliest = new(5, 0), Noon = new(12, 0);
    private const int LongestText = 700, LongestSpoken = 700;
    private readonly List<(string Id, Func<CancellationToken, Task<ReportPart?>> Make)> parts = [];
    private DateTimeOffset nextTry;
    private bool isMaking;
    /// <summary>For each part.</summary>
    public TimeSpan PartTime { get; set; } = TimeSpan.FromSeconds(10);
    public Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>The same id takes the place of the earlier part.</summary>
    public void Add(string id, Func<CancellationToken, Task<ReportPart?>> make)
    {
        if (parts.FindIndex(p => p.Id == id) is >= 0 and var at) parts[at] = (id, make); else parts.Add((id, make));
    }

    private DateTime Local => Clock.Local(host.Now, zone());
    private bool IsOpen(DateTime local) => settings().IsReportOn && settings().ReportedOn != DateOnly.FromDateTime(local) && TimeOnly.FromDateTime(local) < Noon;
    /// <summary>It will still come this morning: what came at night waits for it.</summary>
    public bool Comes => Local is var local && IsOpen(local) && TimeOnly.FromDateTime(local) >= Earliest;
    private bool IsDue => Local is var local && IsOpen(local) && TimeOnly.FromDateTime(local) >= settings().ReportAt;

    public void Tick()
    {
        if (nextTry - host.Now > TimeSpan.FromMinutes(1)) nextTry = default;
        if (!isMaking && IsDue && turns.IsAtHand && host.Now >= nextTry) Running = MakeAsync(false);
    }
    /// <summary>The user wants to see it now.</summary>
    public void Show() { if (!isMaking) Running = MakeAsync(true); }

    private async Task MakeAsync(bool isAsked)
    {
        isMaking = true;
        nextTry = host.Now + TimeSpan.FromMinutes(1);
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(host.Stopping);
            var made = await Task.WhenAll(parts.ToList().Select(p => PartAsync(p.Make, stop.Token)));
            if (stop.IsCancellationRequested || host.IsHalted) return;
            // The user may have gone or begun something meanwhile: then it comes later.
            if (isAsked ? !turns.IsHere : !IsDue || !turns.IsAtHand) return;
            settings().ReportedOn = !isAsked || IsDue ? DateOnly.FromDateTime(Local) : settings().ReportedOn;
            saveSettings();
            Tell([.. made.OfType<ReportPart>()], isAsked);
        }
        finally { isMaking = false; }
    }

    /// <summary>One that fails or takes too long is left out.</summary>
    private async Task<ReportPart?> PartAsync(Func<CancellationToken, Task<ReportPart?>> make, CancellationToken stop)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            var making = make(time.Token);
            _ = making.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return await making.WaitAsync(PartTime, stop);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        finally { time.Cancel(); }
    }

    private void Tell(IReadOnlyList<ReportPart> made, bool isAsked)
    {
        var (missed, night, kept) = (schedule.Missed, notes.OfNight, notes.Waiting.ToList());
        List<ReportPart> all = [];
        if (Today() is { } today) all.Add(today);
        int alerts = night.Count + kept.Count;
        if (alerts > 0) all.Add(new(L10n.Tr("initiative.report.alerts"), string.Join("\n", new[] { kept.Count > 0 ? UnaskedNotes.Shown(kept) : "", night.Count > 0 ? string.Join("\n", night.TakeLast(6).Select(n => $"• {Said.Written(n.At, host.Now, zone())}: {n.Shown}")) : "" }.Where(t => t.Length > 0)),
            $"There {(alerts == 1 ? "is one alert" : $"are {Said.Count(alerts)} alerts")} you should see."));
        if (missed.Count > 0) all.Add(new(L10n.Tr("initiative.report.missed"), string.Join("\n", missed.Take(8).Select(schedule.MissedLine)), $"You have missed {Said.Count(missed.Count, "scheduled entry", "scheduled entries")}."));
        all.AddRange(made);
        if (limit.Yesterday is { Total: > 0 } used) all.Add(new(L10n.Tr("initiative.report.ai"), limit.Story(used, false)));
        // In the middle of a task the bar shows it only for a moment: then it doesn't count as told.
        if (!host.IsBusy)
        {
            schedule.MissedWereTold(missed);
            notes.WereTold([.. night, .. kept]);
        }

        bool isMorning = TimeOnly.FromDateTime(Local) < Noon;
        var shown = L10n.Format("initiative.report.title", Local.ToString("dddd, d MMMM", L10n.Culture)) + string.Concat(all.Select(p => "\n\n" + p.Title + "\n" + MailWatch.Cut(ConversationMemory.WithoutSecrets(p.Text.Trim()), LongestText))) + (all.Count == 0 ? "\n" + L10n.Tr("initiative.report.empty") : "");
        var said = isMorning ? "Good morning, sir." : "Here is your report, sir.";
        var sentences = all.Select(p => p.Spoken?.Trim() ?? "").Where(Said.IsReadable).ToList();
        foreach (var s in sentences) if (said.Length + s.Length < LongestSpoken) said += " " + s;
        host.Log(LogKind.Report, L10n.Tr("initiative.log.report"));
        turns.Tell(shown, said + (sentences.Count == 0 ? " Nothing needs your attention." : " The details are on the screen."));
    }

    private ReportPart? Today()
    {
        var today = schedule.Today();
        var calls = host.Settings.PlannedCallAt.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => DateTimeOffset.TryParse(p, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : default)
            .Where(at => at > host.Now && Clock.Day(at, zone()) == Clock.Day(host.Now, zone())).Order().ToList();
        if (today.Count + calls.Count == 0) return null;
        var lines = today.Take(10).Select(t => $"• {Time(t.At)} – {t.Entry.Text}").Concat(calls.Select(c => $"• {Time(c)} – {L10n.Tr("initiative.report.call")}")).ToList();
        if (today.Count > 10) lines.Add(L10n.Format("initiative.more", today.Count - 10));
        var first = today.Select(t => t.At).Concat(calls).Min();
        int count = today.Count + calls.Count;
        return new(L10n.Tr("initiative.report.today"), string.Join("\n", lines), $"You have {Said.Count(count, "entry", "entries")} in your schedule today, {(count == 1 ? "" : "the first ")}at {Said.Time(TimeOnly.FromDateTime(Clock.Local(first, zone())))}.");
        string Time(DateTimeOffset at) => Said.Written(TimeOnly.FromDateTime(Clock.Local(at, zone())));
    }

    // ---- Parts that are always there

    public async Task<ReportPart?> MailAsync(CancellationToken cancel)
    {
        if (!host.IsMailReady || host.Mail is not { } mail) return null;
        var all = MailLine.All(await mail.ListAsync("in:inbox is:unread newer_than:1d", cancel)).Where(m => !m.IsFromUser).ToList();
        if (all.Count == 0) return null;
        // The mailbox gives ten at most.
        var count = all.Count >= 10 ? L10n.Tr("initiative.report.mail.many") : L10n.Format("initiative.report.mail.count", all.Count);
        return new(L10n.Tr("initiative.report.mail"), count + " " + string.Join(", ", all.Select(m => MailWatch.Cut(m.Sender, 40)).Distinct().Take(5)), all.Count >= 10 ? "There are ten or more new emails in my mailbox." : $"There {(all.Count == 1 ? "is one new email" : $"are {Said.Count(all.Count)} new emails")} in my mailbox.");
    }

    public static Task<ReportPart?> ComputerAsync(CancellationToken cancel) => Task.Run<ReportPart?>(() =>
    {
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        double free = drive.AvailableFreeSpace / 1073741824.0, share = 100.0 * drive.AvailableFreeSpace / Math.Max(1, drive.TotalSize);
        int days = (int)TimeSpan.FromMilliseconds(Environment.TickCount64).TotalDays;
        return new(L10n.Tr("initiative.report.pc"), L10n.Format("initiative.report.disk", drive.Name.TrimEnd('\\'), free, share) + (days >= 1 ? " " + L10n.Format("initiative.report.uptime", days) : ""), share < 10 ? "The system drive is almost full." : null);
    }, cancel);
}
