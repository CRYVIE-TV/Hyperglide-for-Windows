namespace Hyperglide.Core;

/// <summary>What holds from one app to the next: what a control of some kind and meaning usually opens. It is worked out from what is known for sure in single apps, so it goes with them
/// when they are forgotten. Never positions, ways, shortcuts or what opened: those differ. In a new app it is only a guess, and what was seen there always counts more.</summary>
public sealed partial class InterfaceMemory
{
    /// <summary>In this many apps or sites it has to be the same.</summary>
    private const int EnoughPlaces = 3, ToldGuesses = 2;

    private static List<string> General(ScreenObservation screen, IReadOnlyList<Lesson> all)
    {
        static string? About(string? role, string? name) => role is null || name is null || InterfaceTerms.Meaning(RiskGate.Words(name)) is not { Length: > 0 } meaning ? null : role + "|" + meaning;
        var usual = all.Where(l => l.Way == "click" && l.Worked >= Enough && l.Failed == 0).GroupBy(l => About(l.Role, l.Name)).Where(g => g.Key is not null)
            .Select(g => (g.Key, Votes: g.GroupBy(l => l.Place).Select(p => p.MaxBy(l => l.Worked)!.Opens).ToList())).Where(g => g.Votes.Count >= EnoughPlaces)
            .Select(g => (g.Key, Most: g.Votes.GroupBy(v => v).MaxBy(v => v.Count())!, All: g.Votes.Count)).Where(g => g.Most.Count() >= EnoughPlaces && g.Most.Count() * 4 >= g.All * 3)
            .ToDictionary(g => g.Key!, g => g.Most.Key);
        if (usual.Count == 0) return [];
        var guesses = new List<string>();
        foreach (var e in screen.Elements.Where(e => e.Enabled && IsControl(e)))
        {
            if (guesses.Count == ToldGuesses) break;
            if (About(RoleOf(e), InterfaceTerms.Name(e.Label)) is not { } about || !usual.TryGetValue(about, out var opens) || opens == Opened.Nothing) continue;
            if (RiskGate.RiskyLabel(e) is not null || PlaceOf(screen, e) is not { } place || all.Any(l => l.Place == place && l.Way == "click" && About(l.Role, l.Name) == about)) continue;
            guesses.Add($"click #{e.Id}: a guess from other apps, not seen here yet: such a control usually {(opens == Opened.View ? "leads to another view" : $"opens a {opens.ToString().ToLowerInvariant()}")}");
        }
        return guesses;
    }
}
