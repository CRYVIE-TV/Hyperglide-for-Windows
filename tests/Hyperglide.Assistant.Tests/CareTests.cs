using Hyperglide.Assistant.Care;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

public sealed class CareTests : IDisposable
{
    private readonly FakeHost host = new();
    private readonly CareFakePc pc = new();
    private readonly CareFeature care;
    private readonly List<string> asked = [];
    private Action? onAsk;
    private bool yes = true;
    public CareTests() { care = Make(); host.OwnTools = [.. care.Tools]; }
    private CareFeature Make() { var c = new CareFeature(host, pc) { SampleTime = TimeSpan.Zero, LongestReading = TimeSpan.FromSeconds(5) }; c.Launched(); return c; }
    public void Dispose() { care.Dispose(); host.Dispose(); }

    private Task<string> Use(string tool, params string[] a) => host.Tools.RunAsync(tool, a, q => { asked.Add(q); onAsk?.Invoke(); return yes ? Task.CompletedTask : throw new OperationCanceledException("declined"); }, default);
    private Task<ToolException> Refused(string tool, params string[] a) => Assert.ThrowsAsync<ToolException>(() => Use(tool, a));
    /// <summary>Time goes by in steps of a minute, with a look at each.</summary>
    private async Task Pass(int minutes, params (string, double)[] loads)
    {
        for (int i = 0; i < minutes; i++) { host.Now += TimeSpan.FromMinutes(1); pc.Minute(loads); care.Tick(); await care.Running; }
    }

    // ---- Changes

    /// <summary>Every tool that changes something, with a target it accepts.</summary>
    private async Task<(string Tool, string[] Arguments, string Named)[]> Changes()
    {
        await Use("care.autostart"); await Use("care.updates");
        pc.File(CareFakePc.Me + @"\Downloads\old.iso");
        return [("care.end", ["100", "game"], "game"), ("care.autostart.off", ["UserKey/Chat"], "Chat"), ("care.update", ["Maker.Editor"], "Maker.Editor"), ("care.recycle", [CareFakePc.Me + @"\Downloads\old.iso"], @"Downloads\old.iso")];
    }

    [Fact] public async Task EveryChangeAsksByNameAndHappensOnce()
    {
        foreach (var (tool, a, named) in await Changes())
        {
            asked.Clear(); pc.Done.Clear();
            await Use(tool, a);
            Assert.Contains(named, Assert.Single(asked));
            Assert.Single(pc.Done);
        }
        Assert.Equal(4, host.Logged.Count(l => l.Kind == LogKind.Care));
    }
    [Fact] public async Task ANoChangesNothing()
    {
        var changes = await Changes(); yes = false;
        foreach (var (tool, a, _) in changes) await Assert.ThrowsAsync<OperationCanceledException>(() => Use(tool, a));
        Assert.Equal(4, asked.Count); Assert.Empty(pc.Done); Assert.Empty(host.Logged);
        Assert.DoesNotContain(care.Card!.Rows, r => r is FeatureRow.Entry);
    }
    [Fact] public async Task AFullStopDuringTheQuestionChangesNothing()
    {
        var changes = await Changes(); onAsk = host.Halt;
        foreach (var (tool, a, _) in changes) { host.IsHalted = false; await Assert.ThrowsAnyAsync<Exception>(() => Use(tool, a)); }
        Assert.Empty(pc.Done);
    }
    [Fact] public async Task WithoutTheUserAndInACallNothingIsChanged()
    {
        var changes = await Changes();
        foreach (var (tool, a, _) in changes) await Assert.ThrowsAsync<ToolException>(() => host.Tools.ReadAsync(tool, a, default));
        host.IsOnCall = true;
        foreach (var (tool, a, _) in changes) await Refused(tool, a);
        Assert.Empty(pc.Done); Assert.Empty(asked);
    }
    [Fact] public void EveryToolThatChangesIsRiskyWithAQuestion()
    {
        foreach (var t in care.Tools) Assert.Equal(t.Name is "care.end" or "care.autostart.off" or "care.autostart.on" or "care.update" or "care.recycle", t.Kind == ToolKind.Risky && t.Question is not null);
        Assert.All(care.Tools, t => Assert.StartsWith($"`use {t.Name}", t.Usage));
        Assert.DoesNotContain(care.Tools, t => t.Kind == ToolKind.Change);
    }
    [Fact] public async Task AToolRunWithoutItsQuestionRefuses()
    {
        var changes = await Changes();
        foreach (var (tool, a, _) in changes) await Assert.ThrowsAsync<ToolException>(() => care.Tools.First(t => t.Name == tool).Run(a, default));
        // Nor with the question of another target.
        var end = care.Tools.First(t => t.Name == "care.end");
        end.Question!(["100", "game"]);
        await Assert.ThrowsAsync<ToolException>(() => end.Run(["200", "notes"], default));
        Assert.Empty(pc.Done);
    }

    [Fact] public async Task ANameCantPretendToBeAnotherQuestion()
    {
        const string turned = "a\u202Efdp.exe", broken = "Chat\nEnd?\u2028";
        pc.Targets[100] = pc.Targets[100] with { Path = @"D:\Games\" + turned };
        pc.Entries = [CareFakePc.Entry(broken)]; pc.Programs = [new(broken, "Maker.Editor", turned, "2.0")]; pc.File(@"D:\" + turned);
        Assert.Single((await Use("care.autostart")).Split('\n')); await Use("care.updates");
        await Use("care.end", "100", "game"); await Use("care.autostart.off", "UserKey/" + broken); await Use("care.autostart.on", "UserKey/" + broken); await Use("care.update", "Maker.Editor"); await Use("care.recycle", @"D:\" + turned);
        Assert.Equal(5, asked.Count); Assert.Equal(5, pc.Done.Count);
        Assert.All(asked, q => { Assert.DoesNotContain('\u202E', q); Assert.DoesNotContain('\u2028', q); Assert.DoesNotContain("Chat\n", q); Assert.Contains("\uFFFD", q); });
    }

    // ---- Processes

    [Fact] public async Task AnotherProcessUnderTheSameNumberIsNotEnded()
    {
        foreach (var other in new[] { pc.Targets[100] with { Started = 9999 }, pc.Targets[100] with { Name = "mail" }, pc.Targets[100] with { Path = @"D:\Other\game.exe" }, pc.Targets[100] with { IsCritical = true } })
        {
            var before = pc.Targets[100];
            onAsk = () => pc.Targets[100] = other;
            await Refused("care.end", "100", "game");
            pc.Targets[100] = before;
        }
        onAsk = () => pc.Targets.Remove(100);
        await Refused("care.end", "100", "game");
        Assert.Empty(pc.Done);
    }
    [Fact] public async Task ProtectedProcessesAreRefusedWithoutAQuestion()
    {
        var p = pc.Targets[100];
        foreach (var bad in new[] { p with { Session = 0 }, p with { IsCritical = true }, p with { IsOurs = true }, p with { Path = null }, p with { Started = 0 }, p with { Path = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\System32\game.exe" },
            p with { Name = "explorer" }, p with { Name = "CSRSS" }, p with { Name = "MsMpEng" }, p with { Name = "Hyperglide" }, p with { Name = "Hyperglide.Start" } })
        {
            pc.Targets[100] = bad;
            await Refused("care.end", "100", bad.Name);
        }
        pc.Targets[100] = p;
        await Refused("care.end", "100", "notes"); await Refused("care.end", "100"); await Refused("care.end", "-100", "game"); await Refused("care.end", "7", "game");
        Assert.Empty(asked); Assert.Empty(pc.Done);
    }
    [Fact] public async Task ProcessesAreListedWithTheirNumbersAndTheBusiestFirst()
    {
        int reads = 0;
        pc.OnRead = () => { if (pc.Looked.Count(l => l == "processes") == 1 && reads++ == 0) pc.Minute(("notes", 40)); };
        var text = await Use("care.processes");
        Assert.True(text.IndexOf("notes: 40") is > 0 and var n && n < text.IndexOf("game: 0"), text); Assert.Contains("numbers 200", text);
    }

    // ---- Autostart

    [Fact] public async Task AnAutostartEntryGoesOffAndComesBackAsItWas()
    {
        pc.Entries = [CareFakePc.Entry("Chat", mark: [2, 0, 0, 7])];
        await Use("care.autostart"); await Use("care.autostart.off", "userkey/chat");
        Assert.False(pc.Entries[0].IsOn);
        // As the Task Manager writes it: 3, then the time.
        Assert.Equal([3, 0, 0, 0, .. BitConverter.GetBytes(host.Now.ToFileTime())], pc.Entries[0].Mark!);
        // Kept over a restart of the app.
        using var later = Make();
        var row = Assert.Single(later.Card!.Rows.OfType<FeatureRow.Entry>()); Assert.Equal("Chat", row.Title);
        await Use("care.autostart.on", "UserKey/Chat");
        Assert.Equal([2, 0, 0, 7], pc.Entries[0].Mark!); Assert.Equal(2, asked.Count);
        Assert.Empty(care.Card!.Rows.OfType<FeatureRow.Entry>());
        await Refused("care.autostart.on", "UserKey/Chat");
    }
    [Fact] public async Task TheCardSwitchesAnEntryOnAgain()
    {
        await Use("care.autostart"); await Use("care.autostart.off", "UserKey/Chat");
        care.Card!.Rows.OfType<FeatureRow.Entry>().Single().Buttons[0].Press();
        for (int i = 0; i < 200 && !pc.Entries[0].IsOn; i++) await Task.Delay(10);
        Assert.True(pc.Entries[0].IsOn); Assert.Null(pc.Entries[0].Mark);
    }
    [Fact] public async Task AProtectedOrChangedEntryStaysOn()
    {
        pc.Entries = [CareFakePc.Entry("Hyperglide"), CareFakePc.Entry("SecurityHealth"), CareFakePc.Entry("Machine", AutostartPlace.MachineKey, false), CareFakePc.Entry("Chat"), CareFakePc.Entry("Off", mark: [3])];
        await Refused("care.autostart.off", "UserKey/Chat"); // Not listed yet.
        await Use("care.autostart");
        foreach (var id in new[] { "UserKey/Hyperglide", "UserKey/SecurityHealth", "MachineKey/Machine", "UserKey/Off", "UserKey/None" }) await Refused("care.autostart.off", id);
        Assert.Empty(asked);
        onAsk = () => pc.Entries[3] = pc.Entries[3] with { Fingerprint = "another" };
        await Refused("care.autostart.off", "UserKey/Chat");
        Assert.Empty(pc.Done); Assert.Empty(care.Card!.Rows.OfType<FeatureRow.Entry>());
    }
    [Fact] public async Task WithoutAWayBackNothingIsSwitchedOff()
    {
        await Use("care.autostart");
        var folder = Path.Combine(host.Folder, "Memory"); if (Directory.Exists(folder)) Directory.Delete(folder, true); File.WriteAllText(folder, ""); // Nothing can be saved there.
        await Refused("care.autostart.off", "UserKey/Chat");
        Assert.Empty(pc.Done);
        File.Delete(folder);
        pc.Fail = _ => new ToolException("no rights");
        await Refused("care.autostart.off", "UserKey/Chat");
        Assert.Empty(care.Card!.Rows.OfType<FeatureRow.Entry>());
    }

    // ---- Updates

    [Fact] public async Task OnlyAListedUpdateIsInstalledAndExactlyThatVersion()
    {
        await Refused("care.update", "Maker.Editor");
        pc.Programs = [new("Editor", "Maker.Editor", "1.0", "2.0"), new("Us", "Some.Hyperglide", "1", "2"), new("Odd", "--all", "1", "2")];
        Assert.Contains("id Maker.Editor", await Use("care.updates"));
        await Refused("care.update", "Some.Hyperglide"); await Refused("care.update", "--all"); await Refused("care.update", "Other.One");
        Assert.Empty(asked);
        await Use("care.update", "Maker.Editor");
        Assert.Contains("2.0", asked[0]); Assert.Equal(["upgrade Maker.Editor 2.0"], pc.Done);
        await Refused("care.update", "Maker.Editor"); // It is done.
    }
    [Fact] public async Task SilentUpdateServicesAreToldAsUnknown()
    {
        pc.Windows = null; pc.Programs = null;
        var text = await Use("care.updates", "online");
        Assert.Contains("Windows updates: unknown", text); Assert.Contains("Program updates: unknown", text); Assert.Contains("windows online", pc.Looked);
    }

    // ---- The Recycle Bin

    [Fact] public async Task ForbiddenFilesAreRefusedWithoutAQuestion()
    {
        const string me = CareFakePc.Me;
        pc.ProgramFolders.Add(@"D:\Games\Big");
        foreach (var path in new[] { @"C:\Windows\a.log", @"c:\program files\App\x.dat", @"C:\ProgramData\x", @"D:\Windows\a", @"D:\Program Files\x\a", @"D:\$Recycle.Bin\x\a", me + @"\AppData\Local\x.db", me + @"\.ssh\id", @"C:\Users\other\Desktop\a.txt", @"E:\OurData\Memory\a.bin",
            @"D:\Games\Big\data\level.pak", @"D:\" + new string('x', 257), @"\\server\share\a", me + @"\Downloads\a.txt:hidden" }) { pc.File(path); await Refused("care.recycle", path); }
        pc.File("folder", attributes: FileAttributes.Directory, real: me + @"\Downloads\dir"); pc.File("system", attributes: FileAttributes.System, real: me + @"\Downloads\s");
        pc.File("link", isLink: true, real: me + @"\Downloads\l"); pc.File("cloud", attributes: (FileAttributes)0x400000, real: me + @"\Downloads\c");
        pc.File(me + @"\Downloads\innocent.txt", real: @"C:\Windows\win.ini"); // Through a junction.
        foreach (var path in new[] { "folder", "system", "link", "cloud", me + @"\Downloads\innocent.txt", me + @"\Downloads\none" }) await Refused("care.recycle", path);
        await Refused("care.recycle"); await Refused("care.recycle", [.. Enumerable.Repeat("x", 11)]);
        // One bad file refuses all.
        pc.File(me + @"\Downloads\good"); await Refused("care.recycle", me + @"\Downloads\good", @"C:\Windows\a.log");
        Assert.Empty(asked); Assert.Empty(pc.Done);
    }
    [Fact] public async Task AFileOutsideTheUsersFoldersGoesOnlyWhenNoProgramIsNear()
    {
        pc.File(@"D:\old.iso"); pc.File(@"D:\Mine\setup\a.bin"); pc.ProgramFolders.Add(@"D:\Mine\setup");
        await Use("care.recycle", @"D:\old.iso", @"D:\Mine\setup\a.bin");
        Assert.Contains(@"D:\old.iso", asked[0]); Assert.Contains(@"D:\Mine\setup\a.bin", asked[0]);
        Assert.Equal([@"recycle D:\old.iso", @"recycle D:\Mine\setup\a.bin"], pc.Done);
    }
    [Fact] public async Task WithoutABinOrWithTooLittleRoomNothingIsThrownAway()
    {
        pc.File(@"D:\a", 3 * CareFakePc.GB); pc.File(@"D:\b", 3 * CareFakePc.GB);
        foreach (long? room in new long?[] { null, 0, 5 * CareFakePc.GB }) { pc.Room = room; await Refused("care.recycle", @"D:\a", @"D:\b"); }
        pc.Room = 100 * CareFakePc.GB; onAsk = () => pc.Room = null;
        await Refused("care.recycle", @"D:\a");
        Assert.Single(asked); Assert.Empty(pc.Done);
    }
    [Fact] public async Task AFileChangedAfterTheYesStays()
    {
        var path = CareFakePc.Me + @"\Downloads\old.iso";
        var file = pc.File(path);
        foreach (var other in new[] { file with { Path = CareFakePc.Me + @"\Desktop\work.doc" }, file with { Id = "another" }, file with { Size = 5 }, file with { Modified = new(2026, 1, 1) }, file with { IsLink = true } })
        {
            pc.Files[path] = file; onAsk = () => pc.Files[path] = other;
            await Refused("care.recycle", path);
        }
        pc.Files[path] = file; onAsk = () => pc.Files.Remove(path);
        await Refused("care.recycle", path);
        Assert.Empty(pc.Done);
    }
    [Fact] public async Task AFailureInTheMiddleSaysHowFarItWent()
    {
        pc.File(@"D:\a"); pc.File(@"D:\b");
        pc.Fail = w => w.EndsWith('b') ? new ToolException("held") : null;
        Assert.Contains("1 of 2", (await Refused("care.recycle", @"D:\a", @"D:\b")).Message);
        Assert.Single(host.Logged);
        Assert.DoesNotContain(host.Logged, l => l.Text.Contains(@"D:\"));
    }
    [Fact] public async Task BigFilesAreLookedForOnlyWhereTheUserKeepsThem()
    {
        Assert.Contains("film.mkv", await Use("care.bigfiles")); Assert.Equal(pc.Places.Own, pc.Searched[0]);
        pc.File("win", attributes: FileAttributes.Directory, real: @"C:\Windows\Temp"); pc.File("file", real: @"D:\a"); pc.File("fine", attributes: FileAttributes.Directory, real: @"D:\Films");
        await Refused("care.bigfiles", "win"); await Refused("care.bigfiles", "file"); await Refused("care.bigfiles", "none");
        await Use("care.bigfiles", "fine");
        Assert.Equal([@"D:\Films"], pc.Searched[1]); Assert.Equal(2, pc.Searched.Count);
    }

    // ---- Unasked words

    [Fact] public async Task AProblemIsToldOnceUntilItWasGoneForLong()
    {
        pc.AllDisks[0] = pc.AllDisks[0] with { Temperature = 72 };
        await Pass(5); Assert.Empty(host.Told); // Not for a passing moment.
        await Pass(5); Assert.Single(host.Told);
        // At the edge it is still the same problem, and so it is soon after.
        foreach (int degrees in new[] { 68, 72, 50, 72, 72, 72, 72, 72 }) { pc.AllDisks[0] = pc.AllDisks[0] with { Temperature = degrees }; await Pass(2); }
        Assert.Single(host.Told);
        // Nor does a restart of the app tell it again.
        using (var later = Make()) { for (int i = 0; i < 12; i++) { host.Now += TimeSpan.FromMinutes(1); later.Tick(); await later.Running; } }
        Assert.Single(host.Told);
        pc.AllDisks[0] = pc.AllDisks[0] with { Temperature = 40 }; await Pass(1);
        host.Now += TimeSpan.FromHours(30); await Pass(1);
        pc.AllDisks[0] = pc.AllDisks[0] with { Temperature = 72 }; await Pass(6);
        Assert.Equal(2, host.Told.Count);
        Assert.All(host.Told, t => Assert.Equal("A disk in your computer is running hot.", t.Aloud));
    }
    [Fact] public async Task NothingIsSaidWhenItWouldDisturb()
    {
        pc.AllDisks[0] = pc.AllDisks[0] with { Health = DiskHealth.Warning };
        host.IsBusy = true; await Pass(40); host.IsBusy = false;
        host.Idle = TimeSpan.FromMinutes(20); await Pass(3); host.Idle = default;
        host.IsOnCall = true; await Pass(3); host.IsOnCall = false;
        host.IsAway = true; await Pass(3); host.IsAway = false;
        host.MustBeQuiet = true; await Pass(3); host.MustBeQuiet = false;
        Assert.Empty(host.Told); Assert.Empty(host.Alerts);
        care.Tick(); Assert.Single(host.Told);
    }
    [Fact] public async Task AnUrgentProblemGoesToThePhoneWhenNobodyIsHere()
    {
        pc.AllDisks[0] = pc.AllDisks[0] with { Health = DiskHealth.Failing };
        host.IsAway = true; await Pass(6);
        var a = Assert.Single(host.Alerts); Assert.Contains("Disk A", a.Body); Assert.DoesNotContain("Disk A", a.Spoken);
        host.IsAway = false; await Pass(6);
        Assert.Empty(host.Told); Assert.Single(host.Alerts);
    }
    [Theory, InlineData(false), InlineData(true)] public async Task AProblemThatBecomesUrgentIsToldOnceMore(bool away)
    {
        pc.AllDisks[0] = pc.AllDisks[0] with { Health = DiskHealth.Warning }; await Pass(40);
        Assert.Single(host.Told);
        host.Now += TimeSpan.FromDays(3); host.IsAway = away;
        pc.AllDisks[0] = pc.AllDisks[0] with { Health = DiskHealth.Failing }; await Pass(120);
        Assert.Equal(away ? (1, 1) : (2, 0), (host.Told.Count, host.Alerts.Count));
        Assert.Contains("failing", away ? host.Alerts[0].Spoken : host.Told[^1].Aloud);
        // Milder and worse again is nothing new.
        host.IsAway = false;
        foreach (var h in new[] { DiskHealth.Warning, DiskHealth.Failing }) { pc.AllDisks[0] = pc.AllDisks[0] with { Health = h }; await Pass(120); }
        Assert.Equal(away ? 1 : 2, host.Told.Count);
    }
    [Fact] public async Task ADiskThatGetsMuchHotterIsToldOnceMore()
    {
        pc.AllDisks[0] = pc.AllDisks[0] with { Temperature = 71 }; await Pass(20); Assert.Single(host.Told);
        foreach (int degrees in new[] { 78, 90, 75, 91 }) { pc.AllDisks[0] = pc.AllDisks[0] with { Temperature = degrees }; await Pass(20); }
        Assert.Equal(2, host.Told.Count); Assert.Contains("90", host.Told[^1].Shown);
    }
    [Fact] public async Task NoMoreThanAFewNotesADay()
    {
        pc.AllDisks = [.. Enumerable.Range(0, 9).Select(i => new DiskState(i, "Disk " + i, 72, DiskHealth.Healthy))];
        await Pass(200); Assert.Equal(CareFeature.MostNotes, host.Told.Count);
        pc.AllDisks = [.. pc.AllDisks.Select(d => d with { Health = DiskHealth.Failing })];
        await Pass(100); Assert.Equal(CareFeature.MostUrgent, host.Told.Count);
        host.Now += TimeSpan.FromDays(1); await Pass(60); Assert.True(host.Told.Count > CareFeature.MostUrgent);
    }
    [Fact] public async Task WhatThePhoneAlreadyTellsIsOnlyShown()
    {
        pc.Gpu = 95; pc.AllDrives = [new("C:", 5 * CareFakePc.GB, 1000 * CareFakePc.GB)];
        await Pass(60);
        Assert.Empty(host.Told); Assert.Empty(host.Alerts);
        Assert.Equal([CareProblem.DriveLow, CareProblem.GpuHot], care.Latest!.Findings.Select(f => f.Kind));
    }
    [Fact] public async Task AProgramThatIsBusyForLongIsToldButNotAShortOneNorOurOwn()
    {
        pc.Running.Add(new(Environment.ProcessId, 4, "us", 10, default, 0, 1)); pc.Running.Add(new(300, Environment.ProcessId, "model", 20, default, 0, 1));
        await Pass(20, ("game", 60), ("model", 30)); await Pass(5, ("model", 30)); await Pass(20, ("game", 60), ("model", 30));
        Assert.Empty(host.Told);
        await Pass(20, ("game", 60), ("model", 30));
        Assert.Contains("game", Assert.Single(host.Told).Shown);
        await Pass(60, ("model", 90)); Assert.Single(host.Told);
    }
    [Fact] public async Task SleepIsNoWork()
    {
        await Pass(15, ("game", 60));
        host.Now += TimeSpan.FromHours(8); await Pass(20, ("game", 60));
        Assert.Empty(host.Told);
        await Pass(15, ("game", 60)); Assert.Single(host.Told);
    }
    [Fact] public async Task AReadingThatFailsEndsNoProblem()
    {
        pc.AllDisks[0] = pc.AllDisks[0] with { Health = DiskHealth.Warning }; await Pass(5); Assert.Single(host.Told);
        host.Now += TimeSpan.FromHours(1); pc.AllDisks[0] = pc.AllDisks[0] with { Health = null }; await Pass(1);
        host.Now += TimeSpan.FromDays(3); pc.AllDisks[0] = pc.AllDisks[0] with { Health = DiskHealth.Warning }; await Pass(40);
        Assert.Single(host.Told);
    }

    // ---- Checks

    [Fact] public async Task OneCheckAtATimeAndTheTickReturnsAtOnce()
    {
        using var held = new ManualResetEventSlim();
        pc.OnRead = () => held.Wait(TimeSpan.FromSeconds(4));
        host.Now += TimeSpan.FromMinutes(5);
        var time = System.Diagnostics.Stopwatch.StartNew();
        care.Tick(); var first = care.Running; Assert.False(first.IsCompleted);
        host.Now += TimeSpan.FromMinutes(5); care.Tick();
        Assert.Same(first, care.Running); Assert.True(time.ElapsedMilliseconds < 1000);
        held.Set(); await first;
    }
    [Fact] public async Task AHangingReadingIsLeftOutAndNotStartedAgain()
    {
        using var held = new ManualResetEventSlim();
        int gpu = 0;
        pc.OnRead = () => { if (pc.Looked[^1] == "gpu") { gpu++; held.Wait(TimeSpan.FromSeconds(20)); } };
        using var quick = new CareFeature(host, pc) { SampleTime = TimeSpan.Zero, LongestReading = TimeSpan.FromMilliseconds(300) };
        var r = await quick.ReadAsync(default); Assert.Null(r.Gpu); Assert.Single(r.Drives);
        await quick.ReadAsync(default); Assert.Equal(1, gpu);
        held.Set();
    }
    [Fact] public async Task AFullStopEndsACheckAndNothingIsTold()
    {
        pc.AllDisks[0] = pc.AllDisks[0] with { Health = DiskHealth.Failing };
        pc.OnRead = host.Halt;
        await Pass(5);
        Assert.Empty(host.Told); Assert.Empty(host.Alerts); Assert.Null(care.Latest);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => care.SummaryAsync(default));
        Assert.False(care.Take("jaka jest temperatura karty", InputSource.Typed));
    }
    [Fact] public async Task SwitchedOffItLooksAtNothing()
    {
        ((FeatureRow.Toggle)care.Card!.Rows.First(r => r.Id == "checks")).Set(false);
        await Pass(40); Assert.Empty(pc.Looked);
        Assert.NotEqual("", await care.SummaryAsync(default)); pc.Looked.Clear(); // Still when asked.
        ((FeatureRow.Toggle)care.Card!.Rows.First(r => r.Id == "on")).Set(false);
        await Pass(5); Assert.Empty(pc.Looked); Assert.Empty(host.Tools.All); Assert.Equal("", await care.SummaryAsync(default)); Assert.Null(care.Latest);
        Assert.False(care.Take("jaka jest temperatura karty", InputSource.Typed));
    }
    [Fact] public async Task SwitchedOffDuringALookItKeepsNothing()
    {
        // The test has no thread of its own to come back to, so the reading itself may switch it off.
        foreach (var at in new[] { "gpu", "processes" })
        {
            using var c = Make();
            var on = (FeatureRow.Toggle)c.Card!.Rows.First(r => r.Id == "on");
            pc.Looked.Clear(); pc.OnRead = () => { if (pc.Looked[^1] == at) { pc.OnRead = null; on.Set(false); } };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.ReadAsync(default));
            Assert.Null(c.Latest); on.Set(true);
        }
    }
    [Fact] public async Task InAGameOnlyTheLightLook()
    {
        host.MustBeQuiet = true; await Pass(10);
        Assert.Contains("processes", pc.Looked); Assert.DoesNotContain("programs", pc.Looked); Assert.DoesNotContain("windows", pc.Looked);
        host.MustBeQuiet = false; await Pass(60);
        Assert.Single(pc.Looked, "programs"); Assert.Single(pc.Looked, "windows");
    }
    [Fact] public async Task TheSummaryIsInTheLanguageThatWasAskedFor()
    {
        await Use("care.updates");
        var en = await care.SummaryAsync(default, "en"); var pl = await care.SummaryAsync(default, "pl");
        Assert.Contains("Drive C: 500 GB free of 1000 GB.".Replace("1000 GB", "1.0 TB"), en); Assert.Contains("Program updates waiting: 1.", en);
        Assert.Contains("Dysk C:", pl); Assert.Contains("Nie widać żadnych problemów.", pl);
    }

    // ---- Questions without the AI

    [Theory]
    [InlineData("Ile mam miejsca na dysku?", "free")] [InlineData("Jarvis, ile zostało wolnego miejsca na dysku?", "free")] [InlineData("How much free space is left on my drive?", "free")] [InlineData("how much disk space do I have", "free")]
    [InlineData("Jaka jest temperatura karty?", "50 degrees")] [InlineData("ile stopni ma karta graficzna", "50 degrees")] [InlineData("How hot is my GPU?", "50 degrees")]
    [InlineData("Co spowalnia komputer?", "processor")] [InlineData("What's slowing the PC?", "processor")] [InlineData("What is slowing down my computer", "processor")]
    public async Task AClearQuestionIsAnsweredWithoutTheAI(string words, string aloud)
    {
        Assert.True(care.Take(words, InputSource.Voice)); await care.Answering;
        Assert.Contains(aloud, Assert.Single(host.Told).Aloud); Assert.Empty(host.AiAsked);
    }
    [Theory]
    [InlineData("zwolnij miejsce na dysku")] [InlineData("ile mam miejsca na dysku google")] [InlineData("co spowalnia komputer i jak to naprawić")] [InlineData("ile mam miejsca")] [InlineData("jaka jest temperatura")]
    [InlineData("jaka jest temperatura w Warszawie")] [InlineData("write what's slowing the PC in the document")] [InlineData("how much space do I have")] [InlineData("")]
    public void EverythingElseGoesToTheAI(string words) => Assert.False(care.Take(words, InputSource.Typed));
    [Fact] public void DuringATaskOrACallTheWordsAreNotTaken()
    {
        host.IsBusy = true; Assert.False(care.Take("co spowalnia komputer", InputSource.Voice)); host.IsBusy = false;
        host.IsOnCall = true; Assert.False(care.Take("co spowalnia komputer", InputSource.Voice));
    }
}
