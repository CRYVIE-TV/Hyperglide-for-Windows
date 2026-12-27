using System.Diagnostics;
using Hyperglide.Assistant.Care;
using Xunit.Abstractions;
namespace Hyperglide.Assistant.Tests;

public sealed class CarePartsTests(ITestOutputHelper output)
{
    private const long GB = 1L << 30;

    [Fact] public void TheTrendNeedsDaysAndIsNoSingleDownload()
    {
        var today = new DateOnly(2026, 3, 30);
        List<DriveDay> Days(params long[] free) => [.. free.Select((f, i) => new DriveDay { Name = "C:", Day = today.AddDays(i - free.Length), Free = f * GB })];
        Assert.InRange(CareJudge.DaysLeft("C:", 100 * GB, today, Days(200, 190, 180, 170, 160, 150, 140, 130, 120, 110)) ?? -1, 9, 11);
        Assert.Null(CareJudge.DaysLeft("C:", 100 * GB, today, Days(110, 105, 103)));
        Assert.Null(CareJudge.DaysLeft("C:", 200 * GB, today, Days(200, 200, 200, 200, 200, 200, 200)));
        Assert.Null(CareJudge.DaysLeft("C:", 100 * GB, today, Days(300, 100, 100, 100, 100, 100, 100, 100)));
        Assert.Null(CareJudge.DaysLeft("D:", 100 * GB, today, Days(200, 190, 180, 170, 160, 150, 140)));
    }
    [Fact] public void ADriveThatFillsUpIsAProblemUntilItClearlyIsNot()
    {
        CareReport With(int? days, long free = 500) => new(default(DateTimeOffset)) { Drives = [new("C:", free * GB, 1000 * GB, days)] };
        CareProblem[] Found(CareReport r, bool known) => [.. CareJudge.Of(r, null, false, _ => known).Found.Select(f => f.Kind)];
        Assert.Equal([CareProblem.DriveFilling], Found(With(10), false)); Assert.Empty(Found(With(18), false)); Assert.Equal([CareProblem.DriveFilling], Found(With(18), true)); Assert.Empty(Found(With(30), true)); Assert.Empty(Found(With(null), true));
        Assert.Equal([CareProblem.DriveLow], Found(With(10, 50), false));
    }
    [Fact] public void OnlyWhatWeStartedIsOurs()
    {
        var sample = new ProcessSample(0, [new(10, 1, "us", 100, default, 0, 1), new(11, 10, "child", 200, default, 0, 1), new(12, 11, "grandchild", 300, default, 0, 1), new(13, 10, "older", 50, default, 0, 1), new(14, 1, "other", 400, default, 0, 1)], 0, 0, 1);
        Assert.Equal([10, 11, 12], CareJudge.Ours(sample, 10).Order());
    }

    [Fact] public void WingetsTableIsReadInAnyLanguage()
    {
        const string text = "\r   - \r   \\ \r  ██████▒▒  1.00 MB / 2.00 MB\r                                   \rNazwa            Identyfikator      Wersja  Dostępne   Źródło\r\n" +
            "---------------------------------------------------------------\r\n" +
            "Edytor zdjęć     Maker.Editor       1.0     2.0.1+3    winget\r\n" +
            "Battle.net       Blizzard.BattleNet Unknown 2.0.0.4232 winget\r\n" +
            "Cut              Very.Long.Identif… 1.0     2.0        winget\r\n" +
            "Bad              --all              1.0     2.0        winget\r\n" +
            "3 uaktualnienia są dostępne i jeszcze trochę słów do szerokości.\r\n\r\n" +
            "Następujące pakiety wymagają jawnego wskazania:\r\n" +
            "Name   Id        Version Available\r\n-------------------------------------\r\nChat   Some.Chat 0.9     1.0\r\n";
        var found = WingetTable.Read(text);
        Assert.Equal([new("Edytor zdjęć", "Maker.Editor", "1.0", "2.0.1+3"), new("Battle.net", "Blizzard.BattleNet", "Unknown", "2.0.0.4232"), new("Chat", "Some.Chat", "0.9", "1.0")], found);
        Assert.Empty(WingetTable.Read("No installed package found matching input criteria.\r\n")); Assert.Empty(WingetTable.Read(""));
        // Headers of more words than columns: the table is seen, though not understood.
        const string odd = "Nom   ID   Version installée   Version disponible\r\n-------------------------------------------------\r\nA     B.C  1.0                 2.0\r\n";
        Assert.Empty(WingetTable.Read(odd)); Assert.True(WingetTable.IsIn(odd)); Assert.False(WingetTable.IsIn("No installed package found.\r\n"));
    }
    [Theory]
    [InlineData("\"C:\\A b\\c.exe\" --x \"y\"", @"C:\A b\c.exe")] [InlineData(@"C:\A b\c.exe --token=abc", @"C:\A b\c.exe")] [InlineData(@"C:\Stream.exe files\run.exe -a", @"C:\Stream.exe")] [InlineData("tool -a", "tool")]
    public void OnlyTheProgramOfACommandIsShown(string command, string program) => Assert.Equal(program, PcCare.ProgramOf(command));

    [Fact] public void LinksAreFollowedToTheRealFile()
    {
        var root = Directory.CreateTempSubdirectory("hyperglide-care-").FullName;
        try
        {
            var real = Directory.CreateDirectory(Path.Combine(root, "real")).FullName;
            File.WriteAllText(Path.Combine(real, "a.txt"), "x");
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(root, "way")}\" \"{real}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!) p.WaitForExit(5000);
            var pc = new PcCare();
            var there = pc.LookAt(Path.Combine(real, "a.txt"))!; var through = pc.LookAt(Path.Combine(root, "way", "a.txt"))!;
            Assert.EndsWith(@"real\a.txt", through.Path); Assert.Equal(there, through); Assert.Equal(1, there.Size);
            Assert.True(pc.LookAt(Path.Combine(root, "way"))!.IsLink);
            Assert.Null(pc.LookAt(Path.Combine(real, "none"))); Assert.Null(pc.LookAt("a.txt")); 
            foreach (var far in new[] { @"\\localhost\c$\Windows\win.ini", "//localhost/c$/Windows/win.ini", @"\??\UNC\localhost\c$\Windows\win.ini", @"\??\C:\Windows\win.ini", @"\\?\C:\Windows\win.ini" }) Assert.Null(pc.LookAt(far));
            File.WriteAllText(Path.Combine(real, "a.txt"), "xy"); Assert.NotEqual(there, pc.LookAt(there.Path));
        }
        finally { Directory.Delete(Path.Combine(root, "way")); Directory.Delete(root, true); }
    }

    // ---- The real changes, on things of the test's own

    private static Process Ping(string seconds) => Process.Start(new ProcessStartInfo("ping.exe", $"-n {seconds} 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
    [Fact] public void OnlyTheVeryProcessIsEnded()
    {
        using var ping = Ping("60");
        try
        {
            var pc = new PcCare();
            var target = pc.FindProcess(ping.Id)!;
            Assert.Equal("ping", target.Name, true); Assert.True(target.IsOurs); Assert.False(target.IsCritical); Assert.NotNull(CareRules.Refusal(target, @"C:\Windows"));
            Assert.Throws<ToolException>(() => pc.End(target with { Started = target.Started + 1 })); Assert.Throws<ToolException>(() => pc.End(target with { Path = @"C:\other.exe" }));
            Assert.False(ping.HasExited);
            pc.End(target);
            Assert.True(ping.WaitForExit(1000)); Assert.Null(pc.FindProcess(ping.Id));
            Assert.Throws<ToolException>(() => pc.End(target));
        }
        finally { if (!ping.HasExited) ping.Kill(); }
    }
    [Fact] public void BigFilesInASyncedFolderAreFoundAndThoseBehindALinkAreNot()
    {
        // Beside the tests' own folder, which counts as the app's and is forbidden.
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "..", "care-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string Make(string name) { var p = Path.Combine(root, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); using var f = File.Create(p); f.SetLength(PcCare.Big); return p; }
            ToolsRig.MarkAsSynced(Directory.CreateDirectory(Path.Combine(root, "look", "synced")).FullName);
            var synced = Make(@"look\synced\a.bin"); Make(@"outside\b.bin");
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{root}\\look\\link\" \"{root}\\outside\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!) p.WaitForExit();
            Assert.True(Directory.Exists(Path.Combine(root, @"look\link")));
            Assert.Equal(synced, Assert.Single(new PcCare().FindBigFiles([Path.Combine(root, "look")], DateTime.Now.AddYears(-1), default).Biggest).Path);
        }
        finally { if (Directory.Exists(Path.Combine(root, @"look\link"))) Directory.Delete(Path.Combine(root, @"look\link")); Directory.Delete(root, true); }
    }
    [Fact] public void AMarkIsWrittenAndTakenAway()
    {
        const string root = @"Software\HyperglideTest", path = root + @"\StartupApproved\Run";
        var user = Microsoft.Win32.Registry.CurrentUser;
        try
        {
            byte[] mark = [3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
            PcCare.WriteMark(user, path, "Chat", mark);
            using (var key = user.OpenSubKey(path)!) { Assert.Equal(mark, key.GetValue("Chat")); Assert.Equal(Microsoft.Win32.RegistryValueKind.Binary, key.GetValueKind("Chat")); }
            PcCare.WriteMark(user, path, "Chat", null); PcCare.WriteMark(user, path, "Chat", null);
            using (var key = user.OpenSubKey(path)!) Assert.Empty(key.GetValueNames());
        }
        finally { user.DeleteSubKeyTree(root, false); }
    }
    [Fact] public async Task AProgramThatTakesTooLongIsEndedAndOneThatLeavesAnotherBehindIsNotWaitedFor()
    {
        var time = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => PcCare.RunAsync("cmd.exe", ["/c", "ping -n 47 127.0.0.1"], TimeSpan.FromSeconds(1), default));
        using var stop = new CancellationTokenSource(500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PcCare.RunAsync("cmd.exe", ["/c", "ping -n 47 127.0.0.1"], TimeSpan.FromMinutes(1), stop.Token));
        // The one left behind holds the output open.
        var (code, _) = await PcCare.RunAsync("cmd.exe", ["/c", "start /b ping -n 20 127.0.0.1 & exit 5"], TimeSpan.FromMinutes(1), default);
        Assert.Equal(5, code); Assert.True(time.ElapsedMilliseconds < 15_000, time.ElapsedMilliseconds + " ms");
        Assert.Equal((0, "hi"), await PcCare.RunAsync("cmd.exe", ["/c", "echo hi"], TimeSpan.FromMinutes(1), default) is var (c, text) ? (c, text.Trim()) : default);
    }

    /// <summary>Leaves two tiny files in the Recycle Bin.</summary>
    [Fact, Trait("Category", "Desktop")] public void AFileGoesToTheRealBinAndAnythingElseStays()
    {
        var root = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Hyperglide test " + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var pc = new PcCare();
            string Make(string name) { var p = Path.Combine(root, name); File.WriteAllText(p, "made by a test of Hyperglide"); return p; }
            foreach (var name in new[] { "plain ąę.txt", "read only.txt" })
            {
                var path = Make(name); if (name[0] == 'r') File.SetAttributes(path, FileAttributes.ReadOnly);
                var file = pc.LookAt(path)!; Assert.Null(CareRules.Refusal(file, pc.Places, pc.HasPrograms));
                pc.Recycle(file); Assert.False(File.Exists(path)); output.WriteLine($"{name}: in the bin");
            }
            var held = Make("held.txt");
            using (File.Open(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) output.WriteLine(Assert.Throws<ToolException>(() => pc.Recycle(pc.LookAt(held)!)).Message);
            var changed = Make("changed.txt"); var before = pc.LookAt(changed)!; File.AppendAllText(changed, "!");
            Assert.Throws<ToolException>(() => pc.Recycle(before));
            // Only Windows' own long form reaches a name with a dot at its end; the plain one means another file.
            var dot = Make("dot.txt"); File.WriteAllText(@"\\?\" + dot + ".", "x");
            Assert.Throws<ToolException>(() => pc.Recycle(pc.LookAt(dot)! with { Path = dot + "." }));
            Assert.True(File.Exists(held) && File.Exists(changed) && File.Exists(dot) && File.Exists(@"\\?\" + dot + "."));
            File.Delete(@"\\?\" + dot + ".");
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>Reads this PC and prints it; changes nothing.</summary>
    [Fact, Trait("Category", "Desktop")] public async Task ThisPcCanBeRead()
    {
        var pc = new PcCare();
        var time = Stopwatch.StartNew();
        void Say(string what) { output.WriteLine($"[{time.ElapsedMilliseconds} ms] {what}"); time.Restart(); }
        Say($"elevated {Environment.IsPrivilegedProcess}, gpu {pc.GpuTemperature()}");
        foreach (var d in pc.Disks(true)) Say(d.ToString());
        foreach (var d in pc.Drives()) Say($"{d} bin room {pc.BinRoom(d.Name + "\\x") / GB} GB");
        var one = pc.Processes(); Say($"{one.All.Count} processes, {one.MemoryFree / GB} of {one.MemorySize / GB} GB free");
        await Task.Delay(1000);
        foreach (var l in CareJudge.Loads(one, pc.Processes()).Take(5)) Say($"{l.Name} {l.Cpu:0.0}% {l.Memory >> 20} MB x{l.Ids.Count}");
        var me = pc.FindProcess(Environment.ProcessId)!; Say($"me: {me.Name} ours {me.IsOurs} critical {me.IsCritical} session {me.Session} path {me.Path is not null}");
        Assert.True(me.IsOurs); Assert.False(me.IsCritical); Assert.Equal(Process.GetCurrentProcess().StartTime.ToFileTime(), me.Started);
        foreach (var n in new[] { "csrss", "explorer", "dwm" }) if (one.All.FirstOrDefault(p => p.Name == n) is { } p && pc.FindProcess(p.Id) is { } t) { Say($"{n}: critical {t.IsCritical} path {t.Path}"); Assert.NotNull(CareRules.Refusal(t, @"C:\Windows")); }
        var auto = pc.Autostart(); Say("autostart " + string.Join(", ", auto.GroupBy(e => e.Place).Select(g => $"{g.Key}: {g.Count()} ({g.Count(e => e.IsOn)} on)")));
        Say("places " + string.Join(" | ", pc.Places.Own) + " || " + string.Join(" | ", pc.Places.Forbidden));
        var files = pc.FindBigFiles(pc.Places.Own, DateTime.Now.AddYears(-1), default); Say($"{files.Seen} files, partial {files.IsPartial}, big {files.Biggest.Count}, old {files.Old.Count}, first {files.Biggest.FirstOrDefault()?.Size >> 20} MB");
        var w = await pc.WindowsUpdatesAsync(false, default); Say($"windows {w?.Titles.Count} restart {w?.NeedsRestart}");
        var u = await pc.ProgramUpdatesAsync(default); Say($"programs {u?.Count}: {string.Join(", ", u?.Take(5).Select(x => x.Id + " " + x.Available) ?? [])}");
    }
}
