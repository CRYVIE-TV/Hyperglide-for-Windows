namespace Hyperglide.Core;

/// <summary>Echo: a text that only repeats the name of a control on the same screen, such as the bubble that explains it.</summary>
public enum ElementTier { Interactive, Structure, Text, Echo }

/// <summary>One candidate for the element list. Same label and rounded frame: a duplicate, listed once.</summary>
/// <param name="Region">Which part of the window it is in (a column, a bar, the content).</param>
/// <param name="Wanted">The model asked for it (`find`).</param>
public readonly record struct ElementEntry(bool Layered, bool Focused, ElementTier Tier, string Label, RectD Frame, int Region = 0, bool Wanted = false);

/// <summary>Picks which elements fit the observation's element cap: layer elements first (a dialog's buttons must not be cut for a long page behind it), then the focused
/// element and what was asked for, controls, structure (rows, headings) and texts. When not all of a kind fit, every region of the window gets its turn, so one long
/// column can't fill the list, and some texts of the main content always have a place.</summary>
public static class ElementSelection
{
    /// <summary>Chosen: indices into the entries, in their original order. Truncated: something was left out for lack of room.</summary>
    public sealed record Selection(IReadOnlyList<int> Chosen, bool Truncated)
    {
        /// <summary>What was left out, by region: rows and controls, and texts.</summary>
        public IReadOnlyDictionary<int, (int Controls, int Texts)> LeftOut { get; init; } = new Dictionary<int, (int, int)>();
    }

    public const int MostWanted = 40;
    /// <summary>Of the room for all, kept for texts of the main content.</summary>
    private const int MainTexts = 45, RoomToShare = 100;

    /// <param name="budget">Room left in the list.</param>
    /// <param name="layerBudget">Of that room, how much layer elements may take before the rest gets a turn. Layer elements past
    /// it still compete with the rest for what is left.</param>
    /// <param name="maxTexts">Most static texts, focused ones aside.</param>
    /// <param name="main">The region with the content; null: not known.</param>
    /// <param name="newestLast">What matters most in the content is at its end, as in a chat.</param>
    public static Selection Choose(IReadOnlyList<ElementEntry> entries, int budget, int layerBudget, int maxTexts, int? main = null, bool newestLast = false)
    {
        var chosen = new bool[entries.Count];
        var repeats = new bool[entries.Count];
        var dedupe = new HashSet<(string, int, int, int, int)>();
        int texts = 0, used = 0;
        budget = Math.Max(0, budget);

        static bool IsText(ElementEntry e) => e.Tier is ElementTier.Text or ElementTier.Echo;
        // Each region in its own order, in turns.
        void Fill(int limit, int textLimit, Func<ElementEntry, bool> takes)
        {
            var regions = new Dictionary<int, List<int>>();
            for (int i = 0; i < entries.Count; i++)
                if (!chosen[i] && !repeats[i] && takes(entries[i])) (regions.TryGetValue(entries[i].Region, out var r) ? r : regions[entries[i].Region] = []).Add(i);
            foreach (var (region, items) in regions) if (newestLast && region == main && items.Any(i => IsText(entries[i]))) items.Reverse();
            var turns = regions.Values.Select(r => new Queue<int>(r)).ToList();
            while (turns.Count > 0)
            {
                foreach (var turn in turns)
                {
                    if (used >= limit) return;
                    while (turn.TryDequeue(out int i))
                    {
                        var e = entries[i];
                        if (IsText(e) && !e.Focused && texts >= textLimit) { turn.Clear(); break; }
                        if (!dedupe.Add((e.Label.ToLowerInvariant(), TextTools.R(e.Frame.X), TextTools.R(e.Frame.Y), TextTools.R(e.Frame.Width), TextTools.R(e.Frame.Height)))) { repeats[i] = true; continue; }
                        chosen[i] = true;
                        used++;
                        if (IsText(e)) texts++;
                        break;
                    }
                }
                turns.RemoveAll(t => t.Count == 0);
            }
        }
        void All(int limit, Func<ElementEntry, bool> takes)
        {
            Fill(limit, maxTexts, e => takes(e) && e.Focused);
            Fill(Math.Min(limit, used + MostWanted), int.MaxValue, e => takes(e) && e.Wanted);
            foreach (var tier in Enum.GetValues<ElementTier>()) Fill(limit, maxTexts, e => takes(e) && e.Tier == tier);
        }

        All(Math.Min(budget, Math.Max(0, layerBudget)), e => e.Layered);
        if (main is { } content && budget >= RoomToShare)
        {
            Fill(budget, maxTexts, e => e.Focused);
            Fill(Math.Min(budget, used + MostWanted), int.MaxValue, e => e.Wanted);
            int kept = Math.Min(MainTexts, Math.Min(maxTexts - texts, entries.Where((e, i) => !chosen[i] && e.Tier == ElementTier.Text && e.Region == content).Count()));
            Fill(budget - Math.Max(0, kept), 0, e => e.Tier == ElementTier.Interactive);
            Fill(budget, texts + Math.Max(0, kept), e => e.Tier == ElementTier.Text && e.Region == content);
        }
        All(budget, _ => true);

        var left = new Dictionary<int, (int Controls, int Texts)>();
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (chosen[i] || repeats[i] || e.Tier == ElementTier.Echo || dedupe.Contains((e.Label.ToLowerInvariant(), TextTools.R(e.Frame.X), TextTools.R(e.Frame.Y), TextTools.R(e.Frame.Width), TextTools.R(e.Frame.Height)))) continue;
            var (controls, words) = left.GetValueOrDefault(e.Region);
            left[e.Region] = e.Tier == ElementTier.Text ? (controls, words + 1) : (controls + 1, words);
        }
        return new([.. Enumerable.Range(0, entries.Count).Where(i => chosen[i])], left.Count > 0) { LeftOut = left };
    }
}

/// <summary>`find "words"`: which controls and texts it means.</summary>
public static class ElementFinder
{
    public static string[] Words(string query, int most = 8) => [.. TextTools.Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('.', ',', '!', '?', ':', ';', '"', '„', '”', '“', '(', ')')).Where(w => w.Length > 0).Take(most)];
    /// <summary>Every word is somewhere in the name or the value; endings don't matter for longer words ("ustawień" finds "Ustawienia").</summary>
    /// <summary>Common interface words match in English and Polish.</summary>
    public static bool Matches(string[] words, string label, string? value = null)
    {
        if (words.Length == 0) return false;
        var text = TextTools.Fold(label + " " + value);
        HashSet<string>? meanings = null;
        // "ustawienia" finds "Settings" too.
        bool MeansTheSame(string w) => InterfaceTerms.Meaning(w) is var means && (meanings ??= [.. RiskGate.Words(label).Select(InterfaceTerms.Meaning)]).Contains(means);
        return words.All(w => text.Contains(w, StringComparison.Ordinal) || w.Length >= 6 && text.Contains(w[..^2], StringComparison.Ordinal) || MeansTheSame(w));
    }
}
