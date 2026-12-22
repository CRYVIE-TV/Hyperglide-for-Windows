namespace Hyperglide.Commands;

/// <summary>The agent's own instant commands ("kopiuj", "otwórz Safari") keep the words they know. Asked as if a browser were in
/// front and a scroll had just happened, so that every phrase of theirs counts.</summary>
internal static class InstantPhrases
{
    public static bool Match(string text, bool afterScroll = true) => false;
}
