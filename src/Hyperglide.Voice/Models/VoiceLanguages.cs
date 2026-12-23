using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>The language to ask the chosen model for.</summary>
public static class VoiceLanguages
{
    /// <summary>The chosen speech locale, or the Windows display language.</summary>
    public static string Locale(AppSettings settings) =>
        settings.VoiceLocale.Trim() is { Length: > 0 } chosen ? chosen : System.Globalization.CultureInfo.CurrentUICulture.Name;
    /// <summary>Null when the model doesn't cover it.</summary>
    public static string? For(AppSettings settings) => For(Locale(settings), settings.VoiceAccuracy);
    internal static string? For(string locale, VoiceAccuracy model) => VoiceModelLanguages.Language(locale, model);

    /// <summary>Letters and digits only: what counts as new speech.</summary>
    internal static string Normalized(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
