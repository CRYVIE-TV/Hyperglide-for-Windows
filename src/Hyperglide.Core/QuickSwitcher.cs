namespace Hyperglide.Core;

/// <summary>Discord's list behind Ctrl+K. Return there opens the highlighted conversation and sends nothing, so an approval names that conversation instead of a
/// recipient and a text. Known by its fixed ids, never by words; anything that isn't exactly this list is judged as before.</summary>
public static class QuickSwitcher
{
    public const string ResultsId = "qs-results-listbox", OptionPrefix = "qs-option-";

    public sealed record Option(string Id, string Label, bool Focused, bool Selected);

    public static bool Knows(string? appId) => KnownApps.Canonical(appId) is "discord" or "discordptb" or "discordcanary";

    /// <summary>What Return would open: the result with the focus, or while the field has it the only selected one. Null when that isn't certain.</summary>
    public static Option? Highlighted(IReadOnlyList<Option> options)
    {
        var known = options.Where(o => o.Id.StartsWith(OptionPrefix, StringComparison.Ordinal)).ToList();
        var candidates = known.Where(o => o.Focused).ToList();
        if (candidates.Count == 0) candidates = known.Where(o => o.Selected).ToList();
        return candidates is [var one] && !string.IsNullOrWhiteSpace(one.Label) ? one : null;
    }
}
