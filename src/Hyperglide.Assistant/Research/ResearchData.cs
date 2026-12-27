namespace Hyperglide.Assistant.Research;

public sealed record ResearchSource(int Number, string Title, string Site, DateOnly? Date, string Address);

/// <summary>One finished research.</summary>
/// <param name="Text">The answer in the user's language, with [n]; empty when nothing was found.</param>
/// <param name="Aloud">English, without links.</param>
/// <param name="Notes">In the user's language: what the program found wrong or worth knowing (an invented source, old ones, cut short).</param>
/// <param name="FromCall">Asked in a phone call, so the answer may be told in one.</param>
public sealed record ResearchResult(string Id, DateTimeOffset At, string Question, string Text, string? Disagreement, string Aloud, IReadOnlyList<ResearchSource> Sources, IReadOnlyList<string> Notes, bool FromCall)
{
    public bool IsFound => Text.Length > 0;
}

public enum SearchChoice { Free, Brave, Own }

internal sealed class ResearchData
{
    public bool IsOn { get; set; } = true;
    public SearchChoice Search { get; set; }
    public string BraveKey { get; set; } = "";
    public string OwnAddress { get; set; } = "";
    /// <summary>Questions to Mwmbl in the month named (UTC), which it limits.</summary>
    public string MwmblMonth { get; set; } = "";
    public int MwmblAsked { get; set; }
    /// <summary>Newest first.</summary>
    public List<ResearchResult> Results { get; set; } = [];
}
