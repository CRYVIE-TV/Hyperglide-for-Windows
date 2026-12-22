using Hyperglide.Backends;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings;

internal enum ApiKeyAction { TryAgain, AllowAddress, Remove, ClearDraft, UndoDecision }

/// <summary>What the key field says about the saved or staged key, and what can be done about it. Never holds the key.</summary>
internal sealed record ApiKeyDisplay(string Title, string Detail, string Glyph, Tone Tone, IReadOnlyList<ApiKeyAction> Actions, bool ShowsMask, bool AcceptsKey)
{
    public static string TitleOf(ApiKeyAction a) => L10n.Tr(a switch
    {
        ApiKeyAction.TryAgain => "provider.key.try_again", ApiKeyAction.AllowAddress => "provider.key.allow", ApiKeyAction.Remove => "provider.ui.remove_key",
        ApiKeyAction.ClearDraft => "provider.key.clear_draft", _ => "provider.key.undo",
    });

    /// <param name="address">Where requests go now; null until one is entered.</param>
    public static ApiKeyDisplay Evaluate(APIKeyStatus status, string presetId, KeyBinding? address, bool requiresKey, StagedKeyDecision? staged = null, bool hasKeyText = false)
    {
        var target = address?.Address ?? "";
        string T(string key) => L10n.Tr(key);
        string F(string key, params object?[] args) => L10n.Format(key, args);
        if (status.IsEnvironment()) return new(F("provider.ui.env_key", KeyStates.EnvironmentVariable(presetId)), T("provider.key.environment.detail"), Glyphs.Code, Tone.Neutral, [], false, false);
        if (hasKeyText)
            return address is null ? new(T("provider.key.draft"), T("provider.key.no_address"), Glyphs.Warning, Tone.Warning, [ApiKeyAction.ClearDraft], false, true)
                : new(T("provider.key.draft"), F(status.IsOtherAddress() ? "provider.key.draft.replace_detail" : "provider.key.draft.detail", target), Glyphs.Edit, Tone.Accent, [ApiKeyAction.ClearDraft], false, true);
        if (staged is StagedKeyDecision.Remove && !status.IsAbsent())
            return new(T("provider.key.remove_staged"), T("provider.key.remove_staged.detail"), Glyphs.Delete, Tone.Accent, [ApiKeyAction.UndoDecision], false, address is not null);
        if (staged is StagedKeyDecision.AllowAddress a && status.IsOtherAddress() && address == a.Target && status.SavedFor() == a.Saved)
            return new(T("provider.key.allow_staged"), F("provider.key.allow_staged.detail", a.Saved?.Address ?? T("provider.key.allow.unknown"), a.Target.Address), Glyphs.Shield, Tone.Accent, [ApiKeyAction.UndoDecision, ApiKeyAction.Remove], true, true);
        if (status.IsAbsent())
            return new(T(requiresKey ? "provider.key.absent" : "provider.key.absent_optional"), address is null ? T("provider.key.no_address") : requiresKey ? F("provider.key.absent.detail", target) : T("provider.ui.key_optional"),
                Glyphs.Key, requiresKey ? Tone.Warning : Tone.Neutral, [], false, address is not null);
        if (status.IsUnreadable()) return new(T("provider.key.unreadable"), T("provider.key.unreadable.detail"), Glyphs.Warning, Tone.Warning, [ApiKeyAction.TryAgain, ApiKeyAction.Remove], false, address is not null);
        if (!status.IsOtherAddress()) return new(T("provider.ui.saved_keychain"), F("provider.key.present.detail", target), Glyphs.CheckCircle, Tone.Positive, [ApiKeyAction.Remove], true, true);
        if (address is null) return new(T("provider.key.other_address"), T("provider.key.no_address"), Glyphs.Shield, Tone.Warning, [ApiKeyAction.Remove], true, false);
        return status.SavedFor() is { } saved
            ? new(T("provider.key.other_address"), F("provider.key.other_address.detail", saved.Address, target), Glyphs.Shield, Tone.Warning, [ApiKeyAction.AllowAddress, ApiKeyAction.Remove], true, true)
            : new(T("provider.key.unknown_address"), F("provider.key.unknown_address.detail", target), Glyphs.Shield, Tone.Warning, [ApiKeyAction.AllowAddress, ApiKeyAction.Remove], true, true);
    }
}

internal static class ApiKeyChanges
{
    /// <summary>Why the key didn't change; null when it did.</summary>
    public static string? Problem(this APIKeyChange c) => c switch
    {
        APIKeyChange.Done => null, APIKeyChange.InUse => L10n.Tr("provider.key.in_use"), APIKeyChange.NoAddress => L10n.Tr("provider.key.no_address"),
        APIKeyChange.ChangedMeanwhile => L10n.Tr("provider.key.changed_meanwhile"), _ => L10n.Tr("provider.ui.keychain_save_failed"),
    };
}
