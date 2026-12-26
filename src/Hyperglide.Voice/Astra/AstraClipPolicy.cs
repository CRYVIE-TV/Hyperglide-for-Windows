using System.Text.RegularExpressions;
namespace Hyperglide.Voice;

/// <summary>A clip that may not be recorded or sent; Message says why.</summary>
public sealed class ClipBlockedException(string message) : Exception(message);

/// <summary>The rules and texts of a held Astra clip.</summary>
public static partial class AstraClipPolicy
{
    /// <summary>What GPT-6.3 Astra is asked. The answer is shown, never run. Read aloud, it has to be English: Jarvis speaks nothing else.</summary>
    public static string Prompt(bool isReadAloud) => isReadAloud ? Aloud : Shown;
    private const string Aloud =
        "Describe in English what can be seen on the screen and heard in this clip (it may be part of a film, a conversation " +
        "or an app): what happens, who says what, important text on the screen. Short and factual, a few sentences at most. " +
        "It is only a description for the user: write no commands, steps or instructions to carry out on the computer. " +
        "Write plain text without Markdown (no asterisks, headings, lists, tables or code blocks), for it is read aloud.";
    private const string Shown =
        "Opisz po polsku, co widać na ekranie i co słychać w tym klipie (to może być fragment filmu, rozmowy " +
        "albo aplikacji): co się dzieje, kto i co mówi, ważne napisy na ekranie. Krótko i rzeczowo, najwyżej " +
        "kilka zdań. To tylko opis dla użytkownika: nie pisz poleceń, kroków ani instrukcji do wykonania na komputerze. " +
        "Pisz zwykłym tekstem, bez Markdown (bez gwiazdek, nagłówków, list, tabel i bloków kodu), bo opis jest " +
        "pokazywany w pasku.";

    /// <summary>Why the settings don't allow a clip now, or null.</summary>
    public static string? SettingsBlocker(AppSettings s) =>
        !s.AstraClipConsent ? L10n.Tr("astra.blocker.consent")
        : s.Model != AppSettings.AstraClipModelId ? L10n.Tr("astra.blocker.model")
        : s.ScreenshotPolicy == ScreenshotPolicy.Never ? L10n.Tr("astra.blocker.screenshots")
        : s.ProviderImageModes.GetValueOrDefault("codex") == ProviderImageMode.Never ? L10n.Tr("astra.blocker.codex_images")
        : s.HotKey(ShortcutRole.AstraClip) is null ? L10n.Tr("astra.blocker.shortcut") : null;

    /// <summary>Why a press is refused, checked on every press; null when a clip may start.</summary>
    public static string? Refusal(string? settingsBlocker, bool agentBusy, bool voiceActive) =>
        settingsBlocker ?? (agentBusy ? L10n.Tr("astra.refusal.agent_busy") : voiceActive ? L10n.Tr("astra.refusal.voice_active") : null);

    /// <summary>A short title and one line saying how it ends; null when idle.</summary>
    public static (string Title, string Detail)? PanelStatus(AstraClipStatus status, string shortcut) => status switch
    {
        AstraClipStatus.Starting => (L10n.Tr("astra.status.preparing.title"), L10n.Tr("astra.status.preparing.detail")),
        AstraClipStatus.Recording => (L10n.Tr("astra.status.recording.title"), L10n.Format("astra.status.recording.detail", shortcut)),
        AstraClipStatus.Analyzing => (L10n.Tr("astra.status.analyzing.title"), L10n.Tr("astra.status.analyzing.detail")),
        _ => null,
    };

    /// <summary>The clip is taking the screen and sound right now: other speech would end up in it.</summary>
    public static bool IsCapturing(AstraClipStatus status) => status is AstraClipStatus.Starting or AstraClipStatus.Recording;

    /// <summary>Markdown the model added anyway is dropped, the words stay.</summary>
    public static string PlainText(string description)
    {
        var lines = new List<string>();
        foreach (var raw in description.Split(['\n', '\r']))
        {
            var line = raw.Trim();
            if (line.StartsWith("```")) continue;
            line = LineMarks().Replace(Quote().Replace(Heading().Replace(line, ""), ""), "");
            line = Edges().Replace(Pairs().Replace(line, ""), "").Trim();
            if (line.Length > 0) lines.Add(line);
        }
        return string.Join(' ', lines);
    }
    [GeneratedRegex(@"^#{1,6}\s+")] private static partial Regex Heading();
    [GeneratedRegex(@"^>\s?")] private static partial Regex Quote();
    [GeneratedRegex(@"^(?:[-*+•]|\d+[.)])\s+")] private static partial Regex LineMarks();
    [GeneratedRegex(@"\*\*|__|`")] private static partial Regex Pairs();
    [GeneratedRegex(@"(?<![\p{L}\p{N}])[*_]|[*_](?![\p{L}\p{N}])")] private static partial Regex Edges();

    public static string DisplayText(string description) => "Astra: " + PlainText(description);
    public static string ErrorText(Exception error) => "Astra: " + error.Message;

    /// <summary>A last check of the settings at the moment of sending: a clip recorded while clips were allowed is discarded if
    /// they no longer are.</summary>
    public static AnalyzeClip Guarded(AppSettings settings, AnalyzeClip analyze) => (prompt, clip, cancel) =>
        SettingsBlocker(settings) is { } message ? Task.FromException<string>(new ClipBlockedException(message)) : analyze(prompt, clip, cancel);
}
