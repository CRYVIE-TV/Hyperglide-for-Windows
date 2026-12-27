using Hyperglide.Settings.UI;
namespace Hyperglide.Settings;

internal static class SettingsSections
{
    public static readonly SettingsSection[] All = Enum.GetValues<SettingsSection>();
    private static string Key(SettingsSection s) => s == SettingsSection.AstraClips ? "astra_clips" : s.ToString().ToLowerInvariant();
    public static string Title(this SettingsSection s) => L10n.Tr($"settings.section.{Key(s)}.title");
    public static string Subtitle(this SettingsSection s) => L10n.Tr($"settings.section.{Key(s)}.subtitle");
    public static string Glyph(this SettingsSection s) => s switch
    {
        SettingsSection.Ai => Glyphs.AI, SettingsSection.Voice => Glyphs.Voice, SettingsSection.Transcription => Glyphs.Transcription, SettingsSection.Commands => Glyphs.Commands,
        SettingsSection.Shortcuts => Glyphs.Shortcuts, SettingsSection.AstraClips => Glyphs.Clip, SettingsSection.Behavior => Glyphs.Behavior, SettingsSection.Phone => Glyphs.Phone, SettingsSection.Control => Glyphs.Shield, SettingsSection.Permissions => Glyphs.Lock, SettingsSection.Assistant => Glyphs.Bar, _ => Glyphs.Info,
    };
    /// <summary>Ctrl+1 … Ctrl+9, and Ctrl+0 for the tenth. None for the rest.</summary>
    public static int? ShortcutNumber(this SettingsSection s) => Array.IndexOf(All, s) is < 10 and var at ? (at + 1) % 10 : null;
    public static SettingsSection? ForNumber(int number) => number is >= 0 and <= 9 ? All[(number + 9) % 10] : null;
    public static SettingsSection Stepped(this SettingsSection s, int by) => All[Math.Clamp(Array.IndexOf(All, s) + by, 0, All.Length - 1)];
}

internal enum ClipTone { Ready, NeedsSwitch, Blocked, Off }
internal enum ClipFix { SwitchToAstra, EnableScreenshots, EnableCodexImages, OpenShortcuts }

/// <summary>Whether Astra clips work now, what stops them, and the one step that helps.</summary>
internal sealed record AstraClipSummary(ClipTone Tone, string Badge, string Headline, string Detail, ClipFix? Fix)
{
    public const int MaxSeconds = 10;

    public static AstraClipSummary Evaluate(AppSettings s, ShortcutCenter shortcuts)
    {
        var model = ModelChoice.Named(s.Model).MenuTitle;
        var key = s.HotKey(ShortcutRole.AstraClip)?.DisplayName;
        AstraClipSummary Make(ClipTone tone, string id, string? detail = null, ClipFix? fix = null) =>
            new(tone, L10n.Tr($"settings.astra.summary.{id}_badge"), L10n.Tr($"settings.astra.summary.{id}_headline"), detail ?? L10n.Tr($"settings.astra.summary.{id}_detail"), fix);
        if (!s.AstraClipConsent)
            return s.IsAstraClipModelSelected() ? Make(ClipTone.Off, "off", L10n.Format("settings.astra.summary.off_detail_ready", key ?? L10n.Tr("settings.astra.value.off")))
                : Make(ClipTone.Off, "off", L10n.Format("settings.astra.summary.off_detail_switch", model), ClipFix.SwitchToAstra);
        if (!s.IsAstraClipModelSelected()) return Make(ClipTone.NeedsSwitch, "needs_astra", L10n.Format("settings.astra.summary.needs_astra_detail", model), ClipFix.SwitchToAstra);
        if (s.ScreenshotPolicy == ScreenshotPolicy.Never) return Make(ClipTone.Blocked, "screenshots", fix: ClipFix.EnableScreenshots);
        if (!s.CodexAcceptsImages()) return Make(ClipTone.Blocked, "images", fix: ClipFix.EnableCodexImages);
        if (key is null) return Make(ClipTone.Blocked, "no_shortcut", fix: ClipFix.OpenShortcuts);
        if (!shortcuts.Registered.ContainsKey(ShortcutRole.AstraClip))
            return Make(ClipTone.Blocked, "inactive", shortcuts.Problems.GetValueOrDefault(ShortcutRole.AstraClip) ?? L10n.Format("settings.astra.summary.inactive_detail", key), ClipFix.OpenShortcuts);
        return new(ClipTone.Ready, L10n.Format("settings.astra.summary.ready_badge", key), L10n.Format("settings.astra.summary.ready_headline", key), L10n.Format("settings.astra.summary.ready_detail", key, MaxSeconds), null);
    }
}

internal enum ClipCheckKind { Consent, Model, Screenshots, Images, Shortcut }
internal sealed record AstraClipCheck(ClipCheckKind Kind, string Title, string Value, bool IsMet)
{
    public static IReadOnlyList<AstraClipCheck> Evaluate(AppSettings s, ShortcutCenter shortcuts)
    {
        AstraClipCheck Make(ClipCheckKind kind, string value, bool met) => new(kind, L10n.Tr("settings.astra.check." + kind.ToString().ToLowerInvariant()), value, met);
        string OnOff(bool on) => L10n.Tr(on ? "settings.astra.value.on" : "settings.astra.value.off");
        return
        [
            Make(ClipCheckKind.Consent, OnOff(s.AstraClipConsent), s.AstraClipConsent),
            Make(ClipCheckKind.Model, ModelChoice.Named(s.Model).MenuTitle, s.IsAstraClipModelSelected()),
            Make(ClipCheckKind.Screenshots, L10n.Tr("settings.astra.value." + s.ScreenshotPolicy.ToString().ToLowerInvariant()), s.ScreenshotPolicy != ScreenshotPolicy.Never),
            Make(ClipCheckKind.Images, OnOff(s.CodexAcceptsImages()), s.CodexAcceptsImages()),
            Make(ClipCheckKind.Shortcut, s.HotKey(ShortcutRole.AstraClip)?.DisplayName ?? OnOff(false), // Windows is asked for it only once clips are in use; until then a chosen one is no problem.
                shortcuts.Registered.ContainsKey(ShortcutRole.AstraClip) || s.HotKey(ShortcutRole.AstraClip) is not null && !s.HoldsAstraClipShortcut()),
        ];
    }
}

public static class VoiceCopy
{
    /// <summary>Real quiet that ends a sentence, and one that trails off (upstream UtteranceEnd).</summary>
    public const double Silence = 0.6, UnfinishedSilence = 1.2;

    public static string EngineName(VoiceAccuracy model) => model == VoiceAccuracy.ParakeetV3 ? "Parakeet TDT v3" : "Whisper large-v3-turbo";
    public static string SystemMicrophone(string? defaultName) => string.IsNullOrWhiteSpace(defaultName) ? L10n.Tr("settings.voice.system_mic_plain") : L10n.Format("settings.voice.system_mic_named", defaultName.Trim());
    public static string ActiveMicrophone(string selected, string savedName, IReadOnlyList<AudioInputDevice> devices)
    {
        var fallback = devices.FirstOrDefault(d => d.IsDefault)?.Name.Trim();
        if (selected.Length == 0) return string.IsNullOrEmpty(fallback) ? L10n.Tr("settings.voice.active_mic_default_plain") : L10n.Format("settings.voice.active_mic_default_named", fallback);
        if (devices.FirstOrDefault(d => d.Id == selected) is { } match) return match.IsDefault ? L10n.Format("settings.voice.active_mic_default_named", match.Name) : match.Name;
        var label = savedName.Trim() is { Length: > 0 } name ? name : L10n.Tr("settings.voice.mic_unknown");
        return string.IsNullOrEmpty(fallback) ? L10n.Format("settings.voice.active_mic_missing_plain", label) : L10n.Format("settings.voice.active_mic_missing_named", label, fallback);
    }
    /// <summary>Another microphone is chosen here than the one Windows uses; null when it is the same, or the chosen one isn't connected.</summary>
    public static string? OtherMicrophone(string selected, IReadOnlyList<AudioInputDevice> devices) =>
        devices.FirstOrDefault(d => d.Id == selected) is { IsDefault: false } mine && devices.FirstOrDefault(d => d.IsDefault) is { } windows
            ? L10n.Format("settings.voice.mic_other", mine.Name, windows.Name) : null;
    public static string Seconds(double value) => L10n.Format("settings.voice.seconds_format", value.ToString("0.##", L10n.Culture));
    public static string CommitDescription(VoiceCommitMode mode, double pause) => mode == VoiceCommitMode.Auto
        ? L10n.Format("settings.voice.commit_desc.auto", Seconds(Silence), Seconds(UnfinishedSilence), Seconds(pause)) : L10n.Format("settings.voice.commit_desc.fixed", Seconds(pause));
}
