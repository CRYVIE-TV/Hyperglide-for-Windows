using System.Globalization;
namespace Hyperglide.Assistant.Care;

/// <summary>Readings in words.</summary>
internal static class CareText
{
    /// <summary>Counted like in the Explorer.</summary>
    public static string Size(long bytes, CultureInfo culture)
    {
        double gb = bytes / (double)(1 << 30);
        return gb >= 1000 ? (gb / 1024).ToString("0.0", culture) + " TB" : gb >= 10 ? gb.ToString("0", culture) + " GB" : gb >= 1 ? gb.ToString("0.0", culture) + " GB" : (bytes / (double)(1 << 20)).ToString("0", culture) + " MB";
    }

    /// <summary>A name in a question or a list: with line breaks or marks that turn the writing round it could pretend to be something else.</summary>
    public static string Plain(string name) => string.Concat(name.Select(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? '\uFFFD' : c));

    public static string Summary(CareReport r, string language)
    {
        var culture = CultureInfo.GetCultureInfo(language == "pl" ? "pl-PL" : "en-US");
        string T(string key, params object?[] a) => L10n.FormatIn(language, key, a);
        var lines = r.Drives.Select(d => T("care.sum.drive", d.Name, Size(d.Free, culture), Size(d.Size, culture)) + (d.DaysLeft is { } days and <= 90 ? " " + T("care.sum.trend", days) : "")).ToList();
        if (r.Gpu is { } gpu) lines.Add(T("care.sum.gpu", gpu));
        if (r.Windows is { } w) lines.Add(T("care.sum.windows", w.Titles.Count));
        if (r.Programs is { } p) lines.Add(T("care.sum.programs", p.Count));
        lines.AddRange(r.Findings.Select(f => f.TextIn(language)));
        if (r.Findings.Count == 0) lines.Add(T("care.sum.fine"));
        return string.Join('\n', lines);
    }

    /// <summary>What is shown in the user's language, and what Jarvis says in English.</summary>
    public static (string Shown, string Aloud) Answer(CareFeature.Ask ask, CareReport r)
    {
        switch (ask)
        {
            case CareFeature.Ask.Space:
                if (r.Drives.Count == 0) break;
                return (string.Join('\n', r.Drives.Select(d => L10n.Format("care.sum.drive", d.Name, Size(d.Free, L10n.Culture), Size(d.Size, L10n.Culture)))),
                    string.Join(" ", r.Drives.Select(d => $"Drive {d.Name.TrimEnd(':')} has {Spoken(d.Free)} free.")));
            case CareFeature.Ask.Gpu:
                if (r.Gpu is not { } degrees) break;
                return (L10n.Format("care.sum.gpu", degrees), $"Your graphics card is at {degrees} degrees.");
            default:
                if (r.Busiest.Count == 0) break;
                var cpu = r.Busiest.Where(p => p.Cpu >= 5).Take(3).ToList();
                var memory = r.Busiest.MaxBy(p => p.Memory)!;
                var shown = cpu.Count == 0 ? L10n.Format("care.answer.idle", r.Cpu) : L10n.Format("care.answer.slow", r.Cpu, string.Join(", ", cpu.Select(p => $"{p.Name} {p.Cpu.ToString("0", L10n.Culture)}%")));
                return (shown + "\n" + L10n.Format("care.answer.memory", r.Memory, memory.Name, Size(memory.Memory, L10n.Culture)),
                    (cpu.Count == 0 ? "Nothing is loading the processor right now." : $"{cpu[0].Name} is using the processor the most, at {cpu[0].Cpu:0} percent.") + $" Your memory is {r.Memory} percent full.");
        }
        return (L10n.Tr("care.answer.unknown"), "Windows did not tell me.");
    }
    private static string Spoken(long bytes) => Size(bytes, CultureInfo.InvariantCulture).Replace("TB", "terabytes").Replace("GB", "gigabytes").Replace("MB", "megabytes");
}
