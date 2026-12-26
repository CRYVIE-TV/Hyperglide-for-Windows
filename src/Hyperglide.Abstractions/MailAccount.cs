using System.Text.RegularExpressions;
namespace Hyperglide;

/// <summary>The mailbox that belongs to Jarvis. No other account is ever connected.</summary>
public static partial class MailAccount
{
    public const string Address = "jarvis.cryvie@gmail.com";

    [GeneratedRegex(@"mail|poczt|skrzyn|inbox|wiadomo|messag|odpis|odpowie|repl(?:y|ied|ies)|letter|\blist(?:y|u|ów|em|ach)?\b.*\bod\b|napisa|wrote|written", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Mentions();
    /// <summary>Whether the user spoke of messages at all: otherwise they are asked before any is read.</summary>
    public static bool IsMentioned(IEnumerable<string> words) => words.Any(Mentions().IsMatch);
}
