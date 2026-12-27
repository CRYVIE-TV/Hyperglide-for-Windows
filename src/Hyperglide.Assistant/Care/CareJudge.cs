namespace Hyperglide.Assistant.Care;

/// <summary>What one look says about the problems it looked for.</summary>
/// <param name="Looked">Kinds this look could judge: a known problem of such a kind that wasn't found is over.</param>
/// <param name="Unknown">Keys Windows gave no value for this time: they stay as they were.</param>
internal sealed record Judgement(HashSet<CareProblem> Looked, List<CareFinding> Found, HashSet<string> Unknown);

/// <summary>From numbers to problems. A problem ends later than it begins, so that a value at the edge doesn't come and go.</summary>
internal static class CareJudge
{
    public const int DiskHot = 70, DiskCool = 62, DiskScorching = 82, GpuHot = 87, GpuCool = 80;
    public const int FullInDays = 14, FullLater = 21;
    public const double Heavy = 25, Light = 15, MostMemory = 35, LessMemory = 25;
    public const int MemoryFull = 90, MemoryRoom = 80;

    public static Judgement Of(CareReport r, IReadOnlyList<ProgramLoad>? loads, bool looksAtHealth, Func<string, bool> isKnown)
    {
        Judgement j = new([CareProblem.DiskHot, CareProblem.GpuHot, CareProblem.DriveFilling, CareProblem.DriveLow], [], []);
        void Check(CareProblem kind, string name, double value, bool begins, bool lasts)
        {
            var found = new CareFinding(kind, name, value);
            if (begins || lasts && isKnown(found.Key)) j.Found.Add(found);
        }
        foreach (var d in r.Disks)
            if (d.Temperature is { } t) Check(CareProblem.DiskHot, d.Name, t, t >= DiskHot, t > DiskCool);
            else j.Unknown.Add(new CareFinding(CareProblem.DiskHot, d.Name, 0).Key);
        if (looksAtHealth && r.Disks.Count > 0)
        {
            j.Looked.Add(CareProblem.DiskHealth);
            foreach (var d in r.Disks)
                if (d.Health is { } h) Check(CareProblem.DiskHealth, d.Name, (int)h, h != DiskHealth.Healthy, false);
                else j.Unknown.Add(new CareFinding(CareProblem.DiskHealth, d.Name, 0).Key);
        }
        if (r.Gpu is { } gpu) Check(CareProblem.GpuHot, "GPU", gpu, gpu >= GpuHot, gpu > GpuCool); else j.Looked.Remove(CareProblem.GpuHot);
        if (r.Drives.Count == 0) { j.Looked.Remove(CareProblem.DriveFilling); j.Looked.Remove(CareProblem.DriveLow); }
        foreach (var d in r.Drives)
        {
            bool isLow = d.PercentFree < 10 || d.PercentFree < 12 && isKnown(new CareFinding(CareProblem.DriveLow, d.Name, 0).Key);
            if (isLow) j.Found.Add(new(CareProblem.DriveLow, d.Name, d.Free / (double)(1 << 30)));
            else if (d.DaysLeft is { } left) Check(CareProblem.DriveFilling, d.Name, left, left <= FullInDays, left <= FullLater);
        }
        if (loads is not null)
        {
            j.Looked.UnionWith([CareProblem.HeavyCpu, CareProblem.HeavyMemory]);
            foreach (var p in loads)
            {
                Check(CareProblem.HeavyCpu, p.Name, p.Cpu, p.Cpu >= Heavy, p.Cpu > Light);
                if (r.MemorySize is not > 0) continue;
                double share = 100.0 * p.Memory / r.MemorySize.Value;
                Check(CareProblem.HeavyMemory, p.Name, share, share >= MostMemory && r.Memory >= MemoryFull, share > LessMemory && r.Memory > MemoryRoom);
            }
        }
        if (r.Windows is { } w) { j.Looked.Add(CareProblem.RestartNeeded); Check(CareProblem.RestartNeeded, "Windows", 0, w.NeedsRestart, false); }
        return j;
    }

    /// <summary>How long a problem must last before a word is said about it.</summary>
    public static TimeSpan Delay(CareProblem kind) => kind switch
    {
        CareProblem.HeavyCpu => TimeSpan.FromMinutes(30), CareProblem.HeavyMemory => TimeSpan.FromMinutes(10), CareProblem.DiskHot or CareProblem.GpuHot => TimeSpan.FromMinutes(3),
        CareProblem.RestartNeeded => TimeSpan.FromDays(1), _ => TimeSpan.Zero,
    };
    /// <summary>Watched minute by minute: a gap in the watching (sleep, a break) starts the wait anew.</summary>
    public static bool IsMomentary(CareProblem kind) => kind is CareProblem.HeavyCpu or CareProblem.HeavyMemory or CareProblem.DiskHot or CareProblem.GpuHot;
    /// <summary>Little space and a hot graphics card are already told by the alerts of the phone (PcWatch): here they only stand in the report.</summary>
    public static bool IsAnnounced(CareProblem kind) => kind is not (CareProblem.DriveLow or CareProblem.GpuHot);

    public static int? DaysLeft(string drive, long free, DateOnly today, IEnumerable<DriveDay> history)
    {
        var days = history.Where(d => d.Name == drive && d.Day < today && d.Day.DayNumber >= today.DayNumber - 30).Select(d => (X: (double)(d.Day.DayNumber - today.DayNumber), Y: (double)d.Free)).Append((X: 0, Y: free)).ToList();
        if (days.Count < 5 || days.Min(d => d.X) > -5) return null;
        double x = days.Average(d => d.X), y = days.Average(d => d.Y), slope = days.Sum(d => (d.X - x) * (d.Y - y)) / days.Sum(d => (d.X - x) * (d.X - x));
        // One big download is no trend: the newest days must go the same way.
        if (slope >= -1e8 || days[^1].Y >= days[days.Count / 2].Y) return null;
        return (int)Math.Min(9999, free / -slope);
    }

    /// <summary>Each program's share between two samples, the busiest first. Its processes count together.</summary>
    public static List<ProgramLoad> Loads(ProcessSample before, ProcessSample now)
    {
        var then = before.All.ToDictionary(p => (p.Id, p.Started), p => p.Cpu);
        double time = Math.Max(1, now.At - before.At) * (double)Math.Max(1, now.Cores);
        return [.. now.All.Where(p => p.Id > 4).Select(p => (P: p, Cpu: then.TryGetValue((p.Id, p.Started), out var c) ? 100 * Math.Max(0, (p.Cpu - c).TotalMilliseconds) / time : 0))
            .GroupBy(p => p.P.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProgramLoad(g.First().P.Name, Math.Min(100, g.Sum(p => p.Cpu)), g.Sum(p => p.P.Memory), [.. g.OrderByDescending(p => p.Cpu).ThenByDescending(p => p.P.Memory).Select(p => p.P.Id)]))
            .OrderByDescending(p => p.Cpu).ThenByDescending(p => p.Memory)];
    }

    /// <summary>This program and all it started: its own work is no finding.</summary>
    public static HashSet<int> Ours(ProcessSample sample, int own)
    {
        HashSet<int> ours = [own];
        // Whoever started another is older, so one pass in that order is enough; a number used again doesn't count.
        var born = sample.All.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Started);
        foreach (var p in sample.All.OrderBy(p => p.Started)) if (ours.Contains(p.Parent) && born.TryGetValue(p.Parent, out long up) && up <= p.Started) ours.Add(p.Id);
        return ours;
    }
}

internal sealed class DriveDay { public string Name { get; set; } = ""; public DateOnly Day { get; set; } public long Free { get; set; } }
