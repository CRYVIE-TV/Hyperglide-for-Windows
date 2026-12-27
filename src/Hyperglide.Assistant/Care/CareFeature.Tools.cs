using System.Globalization;
using System.Text;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Care;

// What the model may ask for. Its answers are English; the questions are the user's.
public sealed partial class CareFeature
{
    internal const int MostAtOnce = 10;
    private IReadOnlyList<AssistantTool>? tools;
    /// <summary>What the last question was about. Only that may be changed, and only once.</summary>
    private (string Tool, string[] Arguments, object Target)? asked;
    private IReadOnlyList<AutostartEntry> listed = [];

    public override IReadOnlyList<AssistantTool> Tools => tools ??=
    [
        Read("care.status", "`use care.status`: temperatures (graphics card, disks), health of the disks, free space and its trend, load, known problems.", async (_, c) => Status(await ReadAsync(c))),
        Read("care.processes", "`use care.processes`: the programs that load the processor and the memory, with process numbers.", async (_, c) => Processes(await ReadAsync(c))),
        Read("care.autostart", "`use care.autostart`: what starts with Windows, with ids.", (_, c) => AutostartAsync(c)),
        Read("care.updates", "`use care.updates`: waiting updates of Windows and of programs, with winget ids; `use care.updates \"online\"` asks Microsoft anew, which takes a minute.", UpdatesAsync),
        Read("care.bigfiles", "`use care.bigfiles` or `use care.bigfiles \"C:\\folder\"`: the largest files and those not changed for a year, in the user's folders or in that one.", BigFilesAsync),
        Change("care.end", "`use care.end \"process number\" \"name\"`: ends one process from care.processes; its unsaved work is lost.", AskEnd, EndAsync),
        Change("care.autostart.off", "`use care.autostart.off \"id\"`: a program no longer starts with Windows; can be taken back.", AskOff, OffAsync),
        Change("care.autostart.on", "`use care.autostart.on \"id\"`: takes that back; only for what you switched off.", AskOn, OnAsync),
        Change("care.update", "`use care.update \"winget id\"`: installs one program update from care.updates.", AskUpdate, UpdateAsync),
        Change("care.recycle", $"`use care.recycle \"C:\\full\\path\" …`: up to {MostAtOnce} files to the Recycle Bin; never folders.", AskRecycle, RecycleAsync),
    ];
    private AssistantTool Read(string name, string usage, Func<IReadOnlyList<string>, CancellationToken, Task<string>> run) => new(name, usage, ToolKind.Read, run) { IsOn = () => Data.IsOn };
    private AssistantTool Change<T>(string name, string usage, Func<IReadOnlyList<string>, (string Question, T Target)> ask, Func<T, CancellationToken, Task<string>> run) where T : class => new(name, usage, ToolKind.Risky, async (a, cancel) =>
    {
        var about = asked;
        asked = null;
        if (about is not { } q || q.Tool != name || !q.Arguments.SequenceEqual(a) || q.Target is not T target) throw new ToolException("the user was not asked about this");
        using var both = Linked(cancel);
        MayGoOn(both.Token);
        return await run(target, both.Token);
    })
    {
        IsOn = () => Data.IsOn,
        Question = a => { asked = null; var (question, target) = ask(a); asked = (name, [.. a], target); return question; },
    };
    /// <summary>Right before every single change.</summary>
    private void MayGoOn(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (Host.IsHalted) throw new ToolException("stopped by the user");
    }
    private void Did(string text) { Host.Log(LogKind.Care, text); NoteChange(); }

    // ---- Reading

    private static string Size(long bytes) => CareText.Size(bytes, CultureInfo.InvariantCulture);
    private string Status(CareReport r)
    {
        var s = new StringBuilder();
        s.AppendLine(CareText.Summary(r, "en"));
        foreach (var d in r.Disks) s.AppendLine($"disk {d.Name}: {(d.Temperature is { } t ? t + " °C" : "temperature unknown")}, health {d.Health?.ToString().ToLowerInvariant() ?? "unknown"}");
        if (r.Cpu is { } cpu) s.AppendLine($"processor {cpu}% busy, memory {r.Memory}% used");
        foreach (var off in Data.Off) s.AppendLine($"autostart switched off by you: {off.Name} (id {off.Id})");
        return s.ToString().TrimEnd();
    }
    private string Processes(CareReport r)
    {
        if (r.Busiest.Count == 0) return "Windows gave no list of processes";
        string Line(ProgramLoad p) => string.Create(CultureInfo.InvariantCulture, $"{p.Name}: {p.Cpu:0.#}% processor, {Size(p.Memory)} memory, {p.Ids.Count} processes, numbers {string.Join(" ", p.Ids.Take(4))}")
            + (LongBusy(p.Name) is { } since ? $", busy for {(int)(Host.Now - since).TotalMinutes} minutes" : "");
        return $"Processor {r.Cpu}% busy, memory {r.Memory}% used.\nMost processor:\n{string.Join('\n', r.Busiest.Take(8).Select(Line))}\nMost memory:\n{string.Join('\n', r.Busiest.OrderByDescending(p => p.Memory).Take(8).Select(Line))}";
    }

    private async Task<string> AutostartAsync(CancellationToken cancel)
    {
        using var both = Linked(cancel);
        listed = await Within("autostart", pc.Autostart, both.Token) ?? throw new ToolException("Windows did not answer in time");
        return listed.Count == 0 ? "nothing found" : string.Join('\n', listed.OrderByDescending(e => e.IsOn).Select(e =>
            CareText.Plain($"{(e.IsOn ? "on" : "off")}: {e.Name} ({Path.GetFileName(e.Program)}), id {e.Id}{(e.CanSwitch ? "" : ", needs an administrator")}")));
    }

    private async Task<string> UpdatesAsync(IReadOnlyList<string> a, CancellationToken cancel)
    {
        using var both = Linked(cancel);
        await LookForWindowsAsync(a.Any(x => x.Equals("online", StringComparison.OrdinalIgnoreCase)), both.Token);
        await LookForProgramsAsync(both.Token);
        var r = Latest!;
        var s = new StringBuilder();
        if (r.Windows is not { } w) s.AppendLine("Windows updates: unknown, Windows did not answer");
        else
        {
            s.AppendLine($"Windows updates waiting: {w.Titles.Count}{(w.NeedsRestart ? "; a restart is needed" : "")}. They are installed in the Windows settings.");
            foreach (var t in w.Titles.Take(30)) s.AppendLine("- " + t);
        }
        if (r.Programs is not { } p) s.AppendLine("Program updates: unknown, winget did not answer");
        else
        {
            s.AppendLine($"Program updates waiting: {p.Count}");
            foreach (var u in p.Take(80)) s.AppendLine($"- {u.Name}: {u.Version} to {u.Available}, id {u.Id}");
        }
        return s.ToString().TrimEnd();
    }

    private async Task<string> BigFilesAsync(IReadOnlyList<string> a, CancellationToken cancel)
    {
        using var both = Linked(cancel);
        var places = await Task.Run(() => pc.Places, both.Token);
        var folders = places.Own;
        if (a.Count > 0)
        {
            var folder = await Task.Run(() => pc.LookAt(a[0]), both.Token) ?? throw new ToolException("there is no such folder");
            if (!folder.Attributes.HasFlag(FileAttributes.Directory)) throw new ToolException("that is a file, not a folder");
            if (CareRules.IsForbidden(folder.Path, places)) throw new ToolException("that folder belongs to Windows, to programs or to somebody else");
            folders = [folder.Path];
        }
        await files.WaitAsync(both.Token); // A job in the background may be searching: this one waits its turn.
        BigFiles found;
        try { var old = Host.Now.LocalDateTime.AddYears(-1); found = await Task.Run(() => pc.FindBigFiles(folders, old, both.Token), both.Token); }
        finally { files.Release(); }
        both.Token.ThrowIfCancellationRequested();
        static string Line(FoundFile f) => $"{Size(f.Size)}, changed {f.Modified:yyyy-MM-dd}: {f.Path}";
        return $"{found.Seen} files looked at{(found.IsPartial ? ", not all: there were too many" : "")}.\nLargest:\n{Lines(found.Biggest)}\nNot changed for a year:\n{Lines(found.Old)}";
        static string Lines(IReadOnlyList<FoundFile> files) => files.Count == 0 ? "none" : string.Join('\n', files.Select(Line));
    }

    // ---- Ending a process

    private (string, ProcessTarget) AskEnd(IReadOnlyList<string> a)
    {
        if (a.Count != 2 || !int.TryParse(a[0], NumberStyles.None, CultureInfo.InvariantCulture, out int id)) throw new ToolException("care.end needs a process number and its name");
        var p = AtOnce(() => pc.FindProcess(id)) ?? throw new ToolException($"there is no process {id}");
        var name = a[1].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? a[1][..^4] : a[1];
        if (!p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) throw new ToolException($"process {id} is {p.Name}, not {name}");
        if (Refusal(p) is { } no) throw new ToolException(no);
        return (L10n.Format("care.ask.end", CareText.Plain(p.Name), p.Id, CareText.Plain(p.Path!)), p);
    }
    private string? Refusal(ProcessTarget p) => CareRules.Refusal(p, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
    private async Task<string> EndAsync(ProcessTarget target, CancellationToken cancel)
    {
        var now = await Task.Run(() => pc.FindProcess(target.Id), cancel) ?? throw new ToolException(L10n.Format("care.fail.gone", target.Name));
        if (now.Name != target.Name || now.Started != target.Started || now.Path != target.Path) throw new ToolException(L10n.Format("care.fail.changed", target.Name));
        if (Refusal(now) is { } no) throw new ToolException(no);
        MayGoOn(cancel);
        await Task.Run(() => pc.End(target), default);
        Did(L10n.Format("care.log.ended", target.Name));
        return $"ended {target.Name}";
    }

    // ---- Autostart

    private (string, AutostartEntry) AskOff(IReadOnlyList<string> a)
    {
        if (a.Count != 1) throw new ToolException("care.autostart.off needs one id");
        var e = listed.FirstOrDefault(e => e.Id.Equals(a[0], StringComparison.OrdinalIgnoreCase)) ?? throw new ToolException("no such id; use care.autostart first");
        if (!e.IsOn) throw new ToolException($"{e.Name} is already off");
        if (CareRules.Refusal(e) is { } no) throw new ToolException(no);
        return (L10n.Format("care.ask.off", CareText.Plain(e.Name), CareText.Plain(e.Program)), e);
    }
    private async Task<string> OffAsync(AutostartEntry target, CancellationToken cancel)
    {
        var now = await FindAsync(target.Id, cancel) ?? throw new ToolException(L10n.Format("care.fail.gone", target.Name));
        if (now.Fingerprint != target.Fingerprint) throw new ToolException(L10n.Format("care.fail.changed", target.Name));
        if (!now.IsOn) return $"{target.Name} was already off";
        if (CareRules.Refusal(now) is { } no) throw new ToolException(no);
        MayGoOn(cancel);
        // First the way back, then the change.
        var kept = new SwitchedOff { Place = now.Place, Name = now.Name, Mark = now.Mark, At = Host.Now };
        var before = Data.Off.ToList();
        Data.Off.RemoveAll(o => o.Id == kept.Id);
        Data.Off.Add(kept);
        if (!store.Save()) { Data.Off = before; throw new ToolException(L10n.Tr("care.fail.keep")); }
        byte[] mark = [3, 0, 0, 0, .. BitConverter.GetBytes(Host.Now.ToFileTime())];
        try { await Task.Run(() => pc.SetMark(now, mark), default); }
        catch { Data.Off.Remove(kept); store.Save(); throw; }
        if (await FindAsync(target.Id, default) is { IsOn: true }) { Data.Off.Remove(kept); store.Save(); throw new ToolException(L10n.Tr("care.fail.autostart")); }
        listed = [];
        Did(L10n.Format("care.log.off", target.Name));
        return $"{target.Name} no longer starts with Windows; care.autostart.on \"{target.Id}\" takes that back";
    }
    private Task<AutostartEntry?> FindAsync(string id, CancellationToken cancel) => Task.Run(() => pc.Autostart().FirstOrDefault(e => e.Id == id), cancel);

    private (string, SwitchedOff) AskOn(IReadOnlyList<string> a)
    {
        if (a.Count != 1) throw new ToolException("care.autostart.on needs one id");
        var off = Data.Off.FirstOrDefault(o => o.Id.Equals(a[0], StringComparison.OrdinalIgnoreCase)) ?? throw new ToolException("Jarvis did not switch that off");
        return (L10n.Format("care.ask.on", CareText.Plain(off.Name)), off);
    }
    private async Task<string> OnAsync(SwitchedOff off, CancellationToken cancel)
    {
        if (!Data.Off.Contains(off)) throw new ToolException(L10n.Format("care.fail.changed", off.Name));
        var now = await FindAsync(off.Id, cancel);
        MayGoOn(cancel);
        if (now is { IsOn: false }) await Task.Run(() => pc.SetMark(now, off.Mark), default);
        Data.Off.Remove(off);
        store.Save();
        listed = [];
        if (now is null) { NoteChange(); throw new ToolException(L10n.Format("care.fail.gone", off.Name)); }
        Did(L10n.Format("care.log.on", off.Name));
        return $"{off.Name} starts with Windows again";
    }
    /// <summary>The user's own press is the yes.</summary>
    private async Task SwitchOnFromCardAsync(SwitchedOff off)
    {
        try
        {
            using var both = Linked(default);
            await OnAsync(off, both.Token);
        }
        catch (ToolException e) { Host.Tell(Host.IsHalted ? L10n.Tr("care.halted") : e.Message, null, true); }
        catch (OperationCanceledException) { if (!disposed) Host.Tell(L10n.Tr("care.halted"), null, true); }
    }
    /// <summary>What the user switched on again in Windows, or what is gone, needs no way back any more.</summary>
    private async Task ForgetSwitchedOnAsync(CancellationToken cancel)
    {
        if (Data.Off.Count == 0 || await Within("autostart", pc.Autostart, cancel) is not { Count: > 0 } all) return;
        cancel.ThrowIfCancellationRequested();
        if (Data.Off.RemoveAll(o => all.Any(e => e.Id == o.Id && e.IsOn)) > 0) { store.Save(); NoteChange(); }
    }

    // ---- Program updates

    private (string, ProgramUpdate) AskUpdate(IReadOnlyList<string> a)
    {
        if (a.Count != 1) throw new ToolException("care.update needs one winget id");
        var u = Latest?.Programs?.FirstOrDefault(p => p.Id.Equals(a[0], StringComparison.OrdinalIgnoreCase)) ?? throw new ToolException("no update with that id is known; use care.updates first");
        if (!WingetTable.IsId(u.Id) || u.Id.Contains("Hyperglide", StringComparison.OrdinalIgnoreCase)) throw new ToolException(L10n.Format("care.no.own", u.Name));
        return (L10n.Format("care.ask.update", CareText.Plain(u.Name), CareText.Plain(u.Version), u.Available, u.Id), u);
    }
    private async Task<string> UpdateAsync(ProgramUpdate update, CancellationToken cancel)
    {
        await updates.WaitAsync(cancel);
        try
        {
            MayGoOn(cancel);
            await Task.Run(() => pc.UpgradeAsync(update, cancel), cancel);
            if (Latest is { Programs: { } all } r) Latest = r with { Programs = [.. all.Where(p => p.Id != update.Id)] };
        }
        finally { updates.Release(); }
        Did(L10n.Format("care.log.updated", update.Name, update.Available));
        return $"{update.Name} is now {update.Available}";
    }

    // ---- The Recycle Bin

    private sealed record Rubbish(IReadOnlyList<(string Asked, FileTarget File)> Files);
    private (string, Rubbish) AskRecycle(IReadOnlyList<string> a)
    {
        if (a.Count is 0 or > MostAtOnce) throw new ToolException($"care.recycle needs one to {MostAtOnce} paths");
        var files = AtOnce(() => Checked(a));
        return (L10n.Format("care.ask.recycle", string.Join('\n', files.Select(f => $"{CareText.Plain(f.File.Path)} ({CareText.Size(f.File.Size, L10n.Culture)})"))), new(files));
    }
    /// <summary>Every file as it really is, or a refusal of them all.</summary>
    private List<(string Asked, FileTarget File)> Checked(IEnumerable<string> paths)
    {
        var files = paths.Select(p => (Asked: p, File: pc.LookAt(p) ?? throw new ToolException(L10n.Format("care.fail.nofile", p)))).DistinctBy(f => f.File.Id).ToList();
        foreach (var (_, file) in files) if (CareRules.Refusal(file, pc.Places, pc.HasPrograms) is { } no) throw new ToolException(no);
        foreach (var drive in files.GroupBy(f => Path.GetPathRoot(f.File.Path), StringComparer.OrdinalIgnoreCase))
            if (pc.BinRoom(drive.First().File.Path) is not { } room || room < drive.Sum(f => f.File.Size)) throw new ToolException(L10n.Format("care.no.bin", drive.First().File.Path));
        return files;
    }
    private async Task<string> RecycleAsync(Rubbish rubbish, CancellationToken cancel)
    {
        var now = await Task.Run(() => Checked(rubbish.Files.Select(f => f.Asked)), cancel);
        if (!now.SequenceEqual(rubbish.Files)) throw new ToolException(L10n.Format("care.fail.changed", rubbish.Files[0].File.Path));
        int moved = 0;
        try
        {
            foreach (var (_, file) in now)
            {
                MayGoOn(cancel);
                await Task.Run(() => pc.Recycle(file), default);
                moved++;
            }
        }
        catch (ToolException e) when (moved > 0) { throw new ToolException($"{e.Message} ({moved} of {now.Count} files are in the Recycle Bin)"); }
        // The names stand in the question before it.
        finally { if (moved > 0) Did(L10n.Format("care.log.recycled", moved, CareText.Size(now.Take(moved).Sum(f => f.File.Size), L10n.Culture))); }
        return $"{moved} files are in the Recycle Bin";
    }
}
