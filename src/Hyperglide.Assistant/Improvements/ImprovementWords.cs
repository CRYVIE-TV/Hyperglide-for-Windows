using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Improvements;

internal enum ImprovementWish { Propose, List, TakeBack }

/// <summary>What the user says about his own improvements. Whole, plain sentences only: "ulepsz zdjęcie" and "popraw ten tekst" are work.</summary>
internal static partial class ImprovementWords
{
    private const RegexOptions Plain = FlatText.Plain;
    private const string Better = @"(?:poprawic|ulepszyc|usprawnic|udoskonalic)", Would = @"(?:poprawil[ao]?|ulepszyl[ao]?|usprawnil[ao]?|zmienil[ao]?|udoskonalil[ao]?)", InYou = @"(?:w\s+sobie|u\s+siebie|w\s+swoim\s+dzialaniu)", Your = @"(?:(?:swoje|wlasne|twoje|swoje\s+wlasne)\s+)?";
    [GeneratedRegex(FlatText.Polite + @"(?:jak\s+(?:mozesz|moglbys|moglabys)\s+sie\s+" + Better + "|(?:powiedz\\s*,?\\s+)?co\\s+(?:mozesz|moglbys|moglabys)\\s+(?:" + InYou + @"\s+" + Better + "|" + Better + @"\s+" + InYou + @")|co\s+(?:bys\s+(?:" + InYou + @"\s+" + Would + "|" + Would + @"\s+" + InYou + ")|" + InYou + @"\s+bys\s+" + Would + @")|zaproponuj\s+(?:mi\s+)?(?:jakies\s+)?" + Your + @"(?:ulepszenia|ulepszenie)(?:\s+siebie)?|zaproponuj\s*,?\s+jak\s+(?:mozesz\s+)?sie\s+" + Better
        + @"|(?:czy\s+)?masz\s+(?:jakies\s+)?(?:pomysly|propozycje)\s*,?\s+jak\s+sie\s+" + Better
        + @"|how\s+(?:can|could|would)\s+you\s+improve(?:\s+yourself)?|what\s+(?:would|could|can)\s+you\s+(?:improve|change)\s+(?:about|in)\s+yourself|(?:propose|suggest)\s+(?:some\s+)?(?:your\s+own\s+improvements?|improvements?\s+(?:to|for|of)\s+yourself))" + FlatText.End, Plain)] private static partial Regex Asks();
    [GeneratedRegex(FlatText.Polite + @"(?:(?:pokaz|wymien)\s+(?:mi\s+)?(?:swoje|twoje|wlasne)\s+ulepszenia|jak\s+(?:dzialaja|sprawdzaja\s+sie|wypadly)\s+(?:twoje|swoje)\s+ulepszenia|(?:show|list)\s+(?:me\s+)?your\s+(?:own\s+)?improvements|how\s+(?:are|did)\s+your\s+(?:own\s+)?improvements\s+(?:doing|working|do|work(?:\s+out)?))" + FlatText.End, Plain)] private static partial Regex Lists();
    [GeneratedRegex(FlatText.Polite + @"(?:(?:cofnij|wycofaj)\s+(?:(?:swoje|twoje|to)\s+)?(?:ostatnie\s+)?ulepszenie|(?:undo|revert|take\s+back)\s+(?:your|the|that)\s+(?:(?:last|latest)\s+)?(?:own\s+)?improvement)" + FlatText.End, Plain)] private static partial Regex TakesBack();

    public static ImprovementWish? Of(string said)
    {
        if (said.Length > 120) return null;
        var flat = FlatText.Of(FlatText.Whole(said.Trim()));
        return Asks().IsMatch(flat) ? ImprovementWish.Propose : Lists().IsMatch(flat) ? ImprovementWish.List : TakesBack().IsMatch(flat) ? ImprovementWish.TakeBack : null;
    }

    [GeneratedRegex(FlatText.Polite + @"(?:tak(?:\s*,?\s*(?:zrob\s+to|poprosze|chetnie|zgadzam\s+sie))?|zrob\s+to|zgoda|zgadzam\s+sie|poprosze|jasne|pewnie|yes(?:\s*,?\s*(?:do\s+it|please))?|do\s+it|go\s+ahead|sure)" + FlatText.End, Plain)] private static partial Regex Agrees();
    [GeneratedRegex(FlatText.Polite + @"(?:nie(?:\s*,?\s*(?:teraz|dzieki|dziekuje|chce|rob\s+tego|zgadzam\s+sie))?|no(?:\s*,?\s*(?:thanks|thank\s+you|don't))?|not\s+now|don't(?:\s+do\s+(?:it|that))?)" + FlatText.End, Plain)] private static partial Regex Refuses();
    /// <summary>To his question. Null: something else was said.</summary>
    public static bool? ReplyOf(string said)
    {
        if (said.Length > 60) return null;
        var flat = FlatText.Of(FlatText.Whole(said.Trim()));
        return Agrees().IsMatch(flat) ? true : Refuses().IsMatch(flat) ? false : null;
    }
}
