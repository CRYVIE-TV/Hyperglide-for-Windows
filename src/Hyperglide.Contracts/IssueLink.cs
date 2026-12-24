using System.Globalization;
using System.Text.RegularExpressions;
namespace Hyperglide;

/// <summary>An issue or pull request on github.com.</summary>
public sealed partial record IssueLink(string Repository, int Number)
{
    [GeneratedRegex(@"^(?:https://)?(?:www\.)?github\.com/([A-Za-z0-9-]{1,39}/(?!\.{1,2}/)[A-Za-z0-9._-]{1,100})/(?:issues|pull)/([0-9]{1,9})(?:[/?#].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();
    /// <summary>Null when the text is anything else.</summary>
    public static IssueLink? Of(string text) => Address().Match(text.Trim()) is { Success: true } m ? new(m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : null;
    public override string ToString() => $"{Repository}#{Number}";
}

/// <summary>What is known of the watched issue.</summary>
/// <param name="Opener">Who opened it: the user, whose own comments are nothing new. Empty when GitHub doesn't show the issue.</param>
/// <param name="Seen">The time of the latest comment that was looked at.</param>
public sealed record IssueSeen(IssueLink Link, string Opener, DateTimeOffset Seen)
{
    public static IssueSeen? Of(string text) => text.Split(' ') is [var link, var opener, var at] && IssueLink.Of(link) is { } l
        && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var seen) ? new(l, opener, seen) : null;
    public string Text => string.Create(CultureInfo.InvariantCulture, $"https://github.com/{Link.Repository}/issues/{Link.Number} {Opener} {Seen:O}");
}
