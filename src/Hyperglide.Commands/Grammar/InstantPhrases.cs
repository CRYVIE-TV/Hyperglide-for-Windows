using Hyperglide.Core;
namespace Hyperglide.Commands;

/// <summary>The agent's own instant commands ("kopiuj", "open Notepad") keep the words they know. Asked as if a browser were in
/// front and a scroll had just happened, so that every phrase of theirs counts.</summary>
internal static class InstantPhrases
{
    public static bool Match(string text, bool afterScroll = true)
    {
        var now = DateTimeOffset.UtcNow;
        return InstantCommands.Actions(text, "chrome", false, afterScroll ? (now, 1) : null, now) is not null;
    }
}
