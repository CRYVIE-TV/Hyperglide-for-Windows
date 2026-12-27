using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tools;

// The user's files. Changing one is easy to take back, so a few need no question; many are one question.
public sealed partial class ToolsFeature
{
    internal const int MostUnasked = 3, MostKept = 20, PartLength = 10_000;
    private const int ShownInQuestion = 12;
    private readonly SemaphoreSlim changing = new(1), searching = new(1);
    /// <summary>Changes without a question in this task.</summary>
    private int unasked;
    /// <summary>The whole list of the plan the user is being asked about.</summary>
    private string? waiting;
    private bool ReadsFiles => Data.ReadsFiles;
    private bool ChangesFiles => Data.ChangesFiles;

    private IEnumerable<AssistantTool> FileTools =>
    [
        Reading("files.find", "`use files.find \"words of the name\" \"C:\\folder\" \"kind=pdf\" \"newer=30\" \"older=365\" \"min=10MB\" \"max=1GB\"`: the user's files, newest first; all parts optional, kinds also image video audio document archive program, ages in days; add \"walk\" to look without the index of Windows.", () => ReadsFiles, FindAsync),
        Reading("files.list", "`use files.list \"C:\\folder\"`: what is in a folder.", () => ReadsFiles, ListAsync),
        Reading("files.read", "`use files.read \"C:\\full\\path\" \"part number\"`: the text of a txt, md, csv, json, log, docx, xlsx or pptx.", () => ReadsFiles, ReadAsync),
        Changing("files.move", "`use files.move \"C:\\file\" \"C:\\folder or new path\" …`: files to other folders of the same drive, in pairs, with one question for them all. Never replaces a file.", ToolKind.Change, () => ChangesFiles, a => AskFiles(FileWork.Move, a), DoAsync),
        Changing("files.tidy", "`use files.tidy \"C:\\folder\" \"Pictures=image\" \"Papers=pdf;invoice*.*\" …`: sorts the files right in that folder into its subfolders by kind or pattern, with one question.", ToolKind.Change, () => ChangesFiles, AskTidy, DoAsync),
        Changing("files.rename", "`use files.rename \"C:\\file\" \"new name\"`.", ToolKind.Change, () => ChangesFiles, a => AskFiles(FileWork.Rename, a), DoAsync),
        Changing("files.copy", "`use files.copy \"C:\\file\" \"C:\\folder or new path\" …`, in pairs.", ToolKind.Change, () => ChangesFiles, a => AskFiles(FileWork.Copy, a), DoAsync),
        Changing("files.newfolder", "`use files.newfolder \"C:\\folder\\new\"`.", ToolKind.Change, () => ChangesFiles, a => AskFiles(FileWork.NewFolder, a), DoAsync),
        Changing("files.undo", "`use files.undo`: takes back the last of these changes as a whole.", ToolKind.Change, () => ChangesFiles && Data.Operations.Count > 0, AskUndo, UndoAsync),
    ];

    // ---- Reading

    private static string Size(long bytes) => bytes < 1 << 20 ? $"{Math.Max(bytes > 0 ? 1 : 0, bytes / 1024)} KB" : CareText.Size(bytes, CultureInfo.InvariantCulture);
    private static string Row(FoundFile f, bool nameOnly) => $"{CareText.Plain(nameOnly ? Path.GetFileName(f.Path) : f.Path)} ({Size(f.Size)}, {f.Modified:yyyy-MM-dd HH:mm})";

    [GeneratedRegex(@"^(kind|newer|older|min|max)\s*=\s*(.+)$", RegexOptions.IgnoreCase)] private static partial Regex Option();
    [GeneratedRegex(@"^([0-9]{1,9}(?:\.[0-9]{1,3})?)\s*(b|kb|mb|gb)?$", RegexOptions.IgnoreCase)] private static partial Regex Amount();
    internal static (FileSearch Search, string? Folder, bool Walks) Wanted(IReadOnlyList<string> a, DateTime now)
    {
        List<string> words = [], endings = [];
        long? min = null, max = null;
        DateTime? after = null, before = null;
        string? folder = null;
        bool walks = false;
        foreach (var part in a.Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            if (part is [_, ':', ..]) { folder = part; continue; }
            if (part.Equals("walk", StringComparison.OrdinalIgnoreCase)) { walks = true; continue; }
            if (Option().Match(part) is not { Success: true } o) { words.AddRange(part.Split([' ', '*'], StringSplitOptions.RemoveEmptyEntries)); continue; }
            var value = o.Groups[2].Value.Trim();
            long Bytes() => Amount().Match(value) is { Success: true } m
                ? (long)(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * (m.Groups[2].Value.ToLowerInvariant() switch { "kb" => 1 << 10, "mb" => 1 << 20, "gb" => 1 << 30, _ => 1 })) : throw new ToolException($"no size: {value}; write 10MB");
            DateTime Day() => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int days) && days <= 36500 ? now.AddDays(-days) : throw new ToolException($"no number of days: {value}");
            switch (o.Groups[1].Value.ToLowerInvariant())
            {
                case "kind": foreach (var kind in value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)) endings.AddRange(FileNames.Endings(kind) ?? throw new ToolException($"no kind of file: {kind}")); break;
                case "newer": after = Day(); break;
                case "older": before = Day(); break;
                case "min": min = Bytes(); break;
                default: max = Bytes(); break;
            }
        }
        if (words.Count == 0 && endings.Count == 0 && min is null && max is null && after is null && before is null) throw new ToolException("files.find needs words of the name, a kind, an age or a size");
        return (new(words, endings, min, max, after, before), folder, walks);
    }

    private async Task<string> FindAsync(IReadOnlyList<string> a, CancellationToken cancel)
    {
        NotOnCall();
        var (search, folder, walks) = Wanted(a, Host.Now.LocalDateTime);
        using var both = Linked(cancel);
        await searching.WaitAsync(both.Token); // Jobs in the background search too: the second one waits its turn.
        try
        {
            var (files, fromIndex, isPartial) = await Task.Run(() => desk.Find(search, folder, walks, both.Token), both.Token);
            both.Token.ThrowIfCancellationRequested();
            var more = isPartial ? " There may be more." : "";
            return files.Count == 0 ? "no such file found." + more : $"{files.Count} files{(fromIndex ? " from the index of Windows, which may miss some" : "")}.{more}\n{string.Join('\n', files.Select(f => Row(f, false)))}";
        }
        finally { searching.Release(); }
    }

    private async Task<string> ListAsync(IReadOnlyList<string> a, CancellationToken cancel)
    {
        NotOnCall();
        if (a.Count != 1) throw new ToolException("files.list needs one folder");
        using var both = Linked(cancel);
        var (folder, folders, files) = await Task.Run(() => desk.List(a[0]), both.Token);
        both.Token.ThrowIfCancellationRequested();
        var s = new StringBuilder($"{CareText.Plain(folder)}: {folders.Count} folders, {files.Count} files\n");
        foreach (var f in folders.Take(FileDesk.MostListed / 2)) s.AppendLine($"[{CareText.Plain(f)}]");
        foreach (var f in files.Take(FileDesk.MostListed)) s.AppendLine(Row(f, true));
        if (folders.Count > FileDesk.MostListed / 2 || files.Count > FileDesk.MostListed) s.AppendLine("(not all are listed; files.find looks for a certain one)");
        return s.ToString().TrimEnd();
    }

    private async Task<string> ReadAsync(IReadOnlyList<string> a, CancellationToken cancel)
    {
        NotOnCall();
        int part = 1;
        if (a.Count is 0 or > 2 || a.Count == 2 && (!int.TryParse(a[1], NumberStyles.None, CultureInfo.InvariantCulture, out part) || part < 1)) throw new ToolException("files.read needs a full path, and perhaps the number of a part");
        using var both = Linked(cancel);
        var text = await Task.Run(() => desk.Read(a[0], both.Token), both.Token);
        both.Token.ThrowIfCancellationRequested();
        Host.Log(LogKind.Tool, L10n.Tr("tools.log.read"));
        int parts = Math.Max(1, (text.Length + PartLength - 1) / PartLength);
        if (part > parts) throw new ToolException($"it has only {parts} parts");
        return text.Length == 0 ? "(no text in it)" : $"part {part} of {parts}{(text.Length >= DocumentText.Longest ? ", its end is left out" : "")}:\n{text.Substring((part - 1) * PartLength, Math.Min(PartLength, text.Length - (part - 1) * PartLength))}";
    }

    // ---- Changing

    private (string?, FilePlan) AskFiles(FileWork work, IReadOnlyList<string> a)
    {
        if (work == FileWork.NewFolder ? a.Count != 1 : work == FileWork.Rename ? a.Count != 2 : a.Count == 0 || a.Count % 2 != 0)
            throw new ToolException(work switch { FileWork.NewFolder => "files.newfolder needs one path", FileWork.Rename => "files.rename needs a full path and a new name", _ => "pairs are needed: each file, then its folder or new path" });
        var pairs = work == FileWork.NewFolder ? [("", a[0])] : a.Chunk(2).Select(p => (p[0], p[1])).ToList();
        return Asked(AtOnce(() => desk.Plan(work, pairs)), 0);
    }
    private (string?, FilePlan) AskTidy(IReadOnlyList<string> a)
    {
        if (a.Count < 2) throw new ToolException("files.tidy needs a folder and rules like \"Pictures=image\"");
        var rules = a.Skip(1).Select(r => r.Split('=', 2) is [var name, var patterns] && FileNames.IsGood(name.Trim()) && patterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } all
            ? (name.Trim(), (IReadOnlyList<string>)all) : throw new ToolException($"no rule: {r}; write \"Pictures=image\" or \"Papers=pdf;invoice*.*\"")).ToList();
        var (plan, left) = AtOnce(() =>
        {
            var (pairs, left) = desk.Tidy(a[0], rules);
            return pairs.Count == 0 ? throw new ToolException("no file there fits these rules") : (desk.Plan(FileWork.Move, pairs), left);
        });
        return Asked(plan, left);
    }

    /// <summary>One small change needs no question, for it can be taken back; but not one after another.</summary>
    private (string?, FilePlan) Asked(FilePlan plan, int left)
    {
        if (plan.IsSmall && unasked < MostUnasked) return (null, plan);
        // A file that becomes something else must not hide behind "and 30 more".
        var steps = plan.Steps.OrderBy(x => Path.GetExtension(x.File.Path).Equals(Path.GetExtension(x.To), StringComparison.OrdinalIgnoreCase)).ToList();
        if (steps.Count > ShownInQuestion && !Path.GetExtension(steps[ShownInQuestion].File.Path).Equals(Path.GetExtension(steps[ShownInQuestion].To), StringComparison.OrdinalIgnoreCase)) throw new ToolException($"at most {ShownInQuestion} files may get another ending at once");
        var s = new StringBuilder(L10n.Format("tools.ask." + plan.Work, plan.Steps.Count));
        static string Shown(PlannedStep step, bool whole) => $"{CareText.Plain(whole ? step.File.Path : Path.GetFileName(step.File.Path))}\n   → {CareText.Plain(step.To)}";
        foreach (var f in plan.Folders) s.Append('\n').Append(L10n.Format("tools.ask.folder", CareText.Plain(f)));
        if (plan.Steps.Count > ShownInQuestion)
        {
            foreach (var g in plan.Steps.GroupBy(x => Path.GetDirectoryName(x.To)!, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Take(ShownInQuestion)) s.Append('\n').Append(L10n.Format("tools.ask.count", g.Count(), CareText.Plain(g.Key)));
            waiting = string.Join('\n', plan.Steps.Select(x => Shown(x, true)));
            NoteChange();
        }
        foreach (var x in steps.Take(ShownInQuestion)) s.Append('\n').Append(Shown(x, plan.Steps.Count <= ShownInQuestion));
        if (plan.Steps.Count > ShownInQuestion) s.Append('\n').Append(L10n.Format("tools.ask.more", plan.Steps.Count - ShownInQuestion));
        if (left > 0) s.Append('\n').Append(L10n.Format("tools.ask.left", left));
        return (s.ToString(), plan);
    }

    private async Task<string> DoAsync(FilePlan plan, CancellationToken cancel)
    {
        if (!await changing.WaitAsync(0, cancel)) throw new ToolException("files are being moved already");
        try
        {
            unasked++;
            // First the way back, then the change: a crash in the middle must lose nothing.
            var kept = new FileOperation { Work = plan.Work, At = Host.Now, Folders = [.. plan.Folders], Steps = [.. plan.Steps.Select(s => new FileStep { From = s.File.Path, To = s.To, Id = plan.Work == FileWork.Copy ? "" : s.File.Id, Size = s.File.Size, Modified = s.File.Modified })] };
            Data.Operations.Add(kept);
            if (!store.Save()) { Data.Operations.Remove(kept); throw new ToolException(L10n.Tr("tools.fail.keep")); }
            var folders = new List<string>();
            int done = 0;
            try
            {
                foreach (var folder in plan.Folders)
                {
                    MayGoOn(cancel);
                    if (await Task.Run(() => desk.MakeFolder(folder), default)) folders.Add(folder);
                }
                foreach (var step in plan.Steps)
                {
                    MayGoOn(cancel);
                    var now = await Task.Run(() => plan.Work == FileWork.Copy ? desk.Copy(step.File, step.To) : desk.Move(step.File, step.To), default);
                    (kept.Steps[done].Id, kept.Steps[done].Modified) = (now.Id, now.Modified);
                    done++;
                    // Only its number tells a copy from a file of the user, and a crash must not lose it.
                    if (plan.Work == FileWork.Copy) store.Save();
                }
            }
            catch (Exception e) when (done > 0 && e is ToolException or OperationCanceledException) { throw new ToolException($"{(e is ToolException ? e.Message : "stopped by the user")} ({done} of {plan.Steps.Count} files are done; files.undo takes them back)"); }
            finally
            {
                // Only what happened is taken back.
                kept.Folders = folders;
                kept.Steps.RemoveRange(done, kept.Steps.Count - done);
                if (done == 0 && folders.Count == 0) Data.Operations.Remove(kept);
                if (Data.Operations.Count > MostKept) Data.Operations.RemoveRange(0, Data.Operations.Count - MostKept);
                store.Save();
                if (done > 0 || folders.Count > 0) Did(L10n.Format("tools.log." + plan.Work, done)); else NoteChange();
            }
            return plan.Work == FileWork.NewFolder ? "the folder is there" : plan.Steps.Count == 1 ? $"done: {CareText.Plain(plan.Steps[0].To)}" : $"{done} files done; files.undo takes it back as a whole";
        }
        finally { changing.Release(); }
    }

    // ---- The way back

    private static string Story(FileOperation o) => L10n.Format("tools.did." + o.Work, o.Steps.Count, CareText.Plain(o.Steps.Count > 0 ? Path.GetFileName(o.Steps[0].From) : o.Folders.Count > 0 ? o.Folders[^1] : ""), CareText.Plain(o.Steps.Count > 0 ? Path.GetDirectoryName(o.Steps[0].To) ?? "" : ""));
    private (string?, FileOperation) AskUndo(IReadOnlyList<string> a)
    {
        if (a.Count > 0) throw new ToolException("files.undo takes nothing: it is always the last change");
        var last = Data.Operations.LastOrDefault() ?? throw new ToolException("there is nothing to take back");
        // A copy goes to the Recycle Bin, and that is never done unasked.
        return (last.Work == FileWork.Copy || last.Steps.Count > 1 || unasked >= MostUnasked ? L10n.Format(last.Work == FileWork.Copy ? "tools.ask.undo.copy" : "tools.ask.undo", Story(last)) : null, last);
    }
    private async Task<string> UndoAsync(FileOperation o, CancellationToken cancel)
    {
        if (!await changing.WaitAsync(0, cancel)) throw new ToolException(L10n.Tr("tools.fail.busy"));
        try
        {
            if (!Data.Operations.Contains(o)) throw new ToolException("that is taken back already");
            unasked++;
            int back = 0;
            bool isDone = false;
            var problems = new List<string>();
            var left = new List<FileStep>();
            try
            {
                foreach (var step in o.Steps.AsEnumerable().Reverse().ToList())
                {
                    MayGoOn(cancel);
                    try { if (await Task.Run(() => desk.Undo(o.Work, step), default)) back++; }
                    // One that can't go back must not keep the others.
                    catch (ToolException e) { problems.Add(e.Message); left.Add(step); continue; }
                    o.Steps.Remove(step);
                }
                if (left.Count == 0)
                {
                    var made = o.Folders.AsEnumerable().Reverse().ToList();
                    bool isGone = await Task.Run(() => { foreach (var folder in made) desk.RemoveEmpty(folder); return !made.Any(Path.Exists); }, default);
                    Data.Operations.Remove(o);
                    if (o.Work == FileWork.NewFolder && !isGone) throw new ToolException(L10n.Format("tools.fail.folder", CareText.Plain(o.Folders[0])));
                    isDone = true;
                }
            }
            finally
            {
                store.Save();
                if (back > 0 || isDone) Did(L10n.Format("tools.log.undone", back)); else NoteChange();
            }
            if (problems.Count > 0) throw new ToolException(L10n.Format("tools.fail.undo", back, problems.Count, problems[0]));
            return $"taken back: {back} files";
        }
        finally { changing.Release(); }
    }

    /// <summary>The user's own press or words are the yes.</summary>
    internal async Task UndoFromUserAsync(FileOperation o, bool isAloud)
    {
        try
        {
            using var both = Linked(default);
            MayGoOn(both.Token);
            await UndoAsync(o, both.Token);
            Host.Tell(L10n.Tr("tools.undone"), isAloud ? "The files are back where they were." : null);
        }
        catch (ToolException e) { if (!disposed) Host.Tell(Host.IsHalted ? L10n.Tr("tools.halted") : e.Message, isAloud ? "I could not put everything back." : null, true); }
        catch (OperationCanceledException) { if (!disposed) Host.Tell(L10n.Tr("tools.halted"), null, true); }
    }
    internal Task Undoing { get; private set; } = Task.CompletedTask;

    public override bool Take(string input, InputSource from)
    {
        // During a task the words may be meant for it, and on the phone it may be somebody else.
        if (!ChangesFiles || Host.IsHalted || Host.IsBusy || Host.IsOnCall || Data.Operations.LastOrDefault() is not { Work: FileWork.Move } last || !Back().IsMatch(FlatText.Of(FlatText.Whole(input)))) return false;
        Undoing = UndoFromUserAsync(last, true);
        return true;
    }
    [GeneratedRegex(FlatText.Polite + @"(?:cofnij (?:ostatnie )?(?:przeniesienie|przenoszenie|porzadkowanie) plikow|przenies (?:te )?pliki z powrotem|undo (?:the (?:last )?file move|moving (?:the|my) files)|move the files back|put the files back)" + FlatText.End, FlatText.Plain)] private static partial Regex Back();
}
