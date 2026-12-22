using Hyperglide.Backends;
namespace Hyperglide.Settings;

/// <summary>What the stored settings mean for providers: the model of each, its address, image input and reasoning
/// level. Works on the live settings and on drafts alike, and never touches keys, the network or the disk.</summary>
public static class ProviderSettings
{
    private static readonly string[] ClaudeEfforts = ["low", "medium", "high"];
    public const string Claude = ProviderCatalog.ClaudeProviderID;
    public const string AnthropicFallbackModel = "claude-opus-5-5";

    public static bool IsAISkipped(this AppSettings s) => s.AiActivationState == AIActivationState.Skipped;
    public static bool UsesClaudeCode(this AppSettings s) => s.IsAIActivated && s.ApiPreset() is null;
    public static bool CanCompleteOnboarding(this AppSettings s) => s.AiActivationState != AIActivationState.Unconfigured;
    public static ModelPreset? ApiPreset(this AppSettings s) => ModelChoice.ApiPreset(s.Model);
    public static string ProviderId(this AppSettings s) => s.ApiPreset()?.Id ?? Claude;
    /// <summary>Whether AI runs on this provider now.</summary>
    public static bool IsActiveProvider(this AppSettings s, string id) => s.IsAIActivated && s.ProviderId() == id;
    public static bool IsKnownProvider(string id) => id == Claude || ModelPreset.Preset(id) is { Backend: not ModelBackend.ClaudeCode };

    // ---- Model

    /// <summary>Selects a model and remembers it for its provider. Doesn't activate AI.</summary>
    public static void SetModel(this AppSettings s, string id)
    {
        if (s.Model != id) s.Model = id;
        s.RememberSelectedModel();
    }
    public static void RememberSelectedModel(this AppSettings s) => s.Remember(s.ProviderId(), s.ApiPreset() is null ? s.Model : ModelChoice.ApiModel(s.Model));
    /// <summary>Changes the model a provider comes back with, not the selected one.</summary>
    public static void SetRememberedModel(this AppSettings s, string model, string provider) { if (model.Trim() is { Length: > 0 } m) s.Remember(provider, m); }
    private static void Remember(this AppSettings s, string provider, string model)
    {
        if (s.ProviderModels.GetValueOrDefault(provider) != model) s.ProviderModels = new(s.ProviderModels) { [provider] = model };
    }
    public static string LastModel(this AppSettings s, ModelPreset preset) => s.ProviderModels.GetValueOrDefault(preset.Id) ?? preset.DefaultModel;
    /// <summary>The provider's model as an editor shows it: the selected one, else the one remembered.</summary>
    public static string CurrentModel(this AppSettings s, ModelPreset preset) => (s.ApiPreset()?.Id == preset.Id ? ModelChoice.ApiModel(s.Model) : s.LastModel(preset)).Trim();

    /// <summary>Goes to a provider with the model last used there, else its default.</summary>
    public static void SelectProvider(this AppSettings s, string id)
    {
        if (id == s.ProviderId()) return;
        if (id == Claude) s.SetModel(s.ProviderModels.GetValueOrDefault(Claude) is { } m && ModelChoice.Claude.Any(c => c.Id == m) ? m : "sonnet");
        else if (ModelPreset.Preset(id) is { Backend: not ModelBackend.ClaudeCode } p) s.SetModel(ModelChoice.ApiId(p, s.LastModel(p)));
    }

    // ---- Reasoning level

    public static IReadOnlyList<string> EffortOptions(this AppSettings s, string modelId)
    {
        if (ModelChoice.ApiPreset(modelId) is { } p) return p.Backend == ModelBackend.Codex ? CodexReasoningCatalog.Levels(ModelChoice.ApiModel(modelId)) : [];
        // A saved level outside the usual three is still listed: it is what gets sent.
        return s.Effort.Length == 0 || ClaudeEfforts.Contains(s.Effort) ? ClaudeEfforts : [.. ClaudeEfforts, s.Effort];
    }
    /// <summary>"" when the model has no levels.</summary>
    public static string ReasoningEffort(this AppSettings s, string modelId)
    {
        if (ModelChoice.ApiPreset(modelId) is null) return s.Effort.Length == 0 ? "low" : s.Effort;
        var levels = s.EffortOptions(modelId);
        if (levels.Count == 0) return "";
        var saved = s.CodexEfforts.GetValueOrDefault(EffortKey(modelId)) ?? CodexReasoningCatalog.DefaultLevel;
        return levels.Contains(saved) ? saved : levels.Contains(CodexReasoningCatalog.DefaultLevel) ? CodexReasoningCatalog.DefaultLevel : levels[0];
    }
    /// <summary>False, changing nothing, for a level the model doesn't take.</summary>
    public static bool SetReasoningEffort(this AppSettings s, string level, string modelId)
    {
        if (!s.EffortOptions(modelId).Contains(level)) return false;
        if (ModelChoice.ApiPreset(modelId) is null) { if (s.Effort != level) s.Effort = level; }
        else if (s.CodexEfforts.GetValueOrDefault(EffortKey(modelId)) != level) s.CodexEfforts = new(s.CodexEfforts) { [EffortKey(modelId)] = level };
        return true;
    }
    private static string EffortKey(string modelId) => ModelChoice.ApiModel(modelId).Trim().ToLowerInvariant();

    // ---- Address

    /// <summary>An address as typed. Null when it isn't http(s) or carries a user name, password, query or fragment (even
    /// an empty one): those may be secrets that would sit in settings and logs, and an API address never needs them.</summary>
    public static Uri? ParseBaseUrl(string text) =>
        text.IndexOfAny(['?', '#']) >= 0 || Authority(text).Contains('@') ? null : ParseStoredBaseUrl(text) is { UserInfo.Length: 0 } u ? u : null;
    private static string Authority(string text)
    {
        var t = text.Trim();
        int start = t.IndexOf("://", StringComparison.Ordinal) is var i and >= 0 ? i + 3 : 0;
        int end = t.IndexOfAny(['/', '\\'], start);
        return end < 0 ? t[start..] : t[start..end];
    }

    /// <summary>How a saved address is read. "host:port/path" gets http:// on this PC, the local network and for bare host
    /// names, where self-hosted servers speak plain http, and https:// elsewhere.</summary>
    public static Uri? ParseStoredBaseUrl(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return null;
        if (!t.Contains("://"))
        {
            bool plain = Uri.TryCreate("http://" + t, UriKind.Absolute, out var guess) && guess.Host.Length > 0 && (HTTPModelConfig.IsLocalNetwork(guess) || !guess.Host.Contains('.'));
            t = (plain ? "http://" : "https://") + t;
        }
        return Uri.TryCreate(t, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && url?.Host.Length > 0 ? url : null;
    }
    public static string StoredBaseUrl(this AppSettings s, string presetId) => s.ProviderBaseUrls.GetValueOrDefault(presetId) ?? "";
    public static Uri? CustomBaseUrl(this AppSettings s, ModelPreset p) => p.AllowsCustomBaseURL ? ParseStoredBaseUrl(s.StoredBaseUrl(p.Id)) : null;
    /// <summary>Where requests go.</summary>
    public static Uri BaseUrl(this AppSettings s, ModelPreset p) => s.CustomBaseUrl(p) ?? p.BaseURL;
    /// <summary>The generic presets ship with a placeholder address: they need the user's.</summary>
    public static bool NeedsBaseUrl(this AppSettings s, ModelPreset p) => IsGeneric(p) && s.CustomBaseUrl(p) is null;
    public static bool IsGeneric(ModelPreset p) => p.Id == ModelPreset.Custom.Id || p.Id == ModelPreset.CustomOpenAI.Id;
    /// <summary>Stores, or when empty clears, the address. False, changing nothing, for one ParseBaseUrl refuses. The one
    /// already stored is accepted as it is.</summary>
    public static bool SetBaseUrl(this AppSettings s, string text, ModelPreset p)
    {
        var t = text.Trim();
        if (s.StoredBaseUrl(p.Id) == t) return true;
        if (t.Length > 0 && ParseBaseUrl(t) is null) return false;
        var next = new Dictionary<string, string>(s.ProviderBaseUrls);
        if (t.Length == 0) next.Remove(p.Id); else next[p.Id] = t;
        s.ProviderBaseUrls = next;
        return true;
    }
    /// <summary>The address the provider's key is for; null until a generic preset has one.</summary>
    public static Uri? KeyAddress(this AppSettings s, ModelPreset p) => s.NeedsBaseUrl(p) ? null : s.BaseUrl(p);
    public static string KeyProviderName(this AppSettings s, ModelPreset p) => p.MakeConfig("", baseURL: s.BaseUrl(p)).ProviderName;
    public static bool RequiresApiKey(this AppSettings s, ModelPreset p) => p.MakeConfig("m", baseURL: s.BaseUrl(p)).RequiresAPIKey;
    public static string HostDescription(Uri url) => url.IsDefaultPort ? url.Host : $"{url.Host}:{url.Port}";

    // ---- Image input

    public static ProviderImageMode ImageMode(this AppSettings s, ModelPreset p) => s.ProviderImageModes.GetValueOrDefault(p.Id);
    public static void SetImageMode(this AppSettings s, ProviderImageMode mode, ModelPreset p)
    {
        if (s.ImageMode(p) == mode) return;
        var next = new Dictionary<string, ProviderImageMode>(s.ProviderImageModes);
        if (mode == ProviderImageMode.Automatic) next.Remove(p.Id); else next[p.Id] = mode;
        s.ProviderImageModes = next;
    }
    public static string DisplayName(this ProviderImageMode m) => L10n.Tr(m switch { ProviderImageMode.Automatic => "image_mode.automatic", ProviderImageMode.Always => "image_mode.on", _ => "image_mode.off" });
    public static string RawValue(this ProviderImageMode m) => m.ToString().ToLowerInvariant();

    // ---- What is missing, and where the screen goes

    /// <summary>What keeps an API provider from working, from local state only, or null when it's ready.</summary>
    public static string? ProviderSetupProblem(this AppSettings s, ModelPreset p, string model, bool hasKey, bool trayHint = false, bool includeSettingsLocation = true)
    {
        string Say(string key, string arg) => !includeSettingsLocation ? L10n.Format(key + "_short", arg)
            : trayHint ? L10n.Format(key + "_short", arg).TrimEnd('.') + " " + L10n.Tr("app.hint.in_settings_menubar") : L10n.Format(key, arg);
        if (s.NeedsBaseUrl(p)) return Say("provider.setup.needs_base_url", p.LocalizedTitle);
        var name = s.KeyProviderName(p);
        if (!hasKey && s.RequiresApiKey(p)) return Say("provider.setup.needs_api_key", name);
        return model.Trim().Length == 0 ? Say("provider.setup.needs_model", name) : null;
    }

    public static string PrivacyNote(this AppSettings s, ModelPreset? preset)
    {
        if (preset is not { } p) return L10n.Tr("settings.ai.claude_footer");
        var url = s.BaseUrl(p);
        if (p.Backend == ModelBackend.OpenCode) return L10n.Tr("provider.privacy.opencode");
        if (p.Backend == ModelBackend.Codex) return L10n.Tr("provider.privacy.codex");
        if (p.IsLocal && HTTPModelConfig.IsLoopback(url)) return L10n.Tr("provider.privacy.local");
        var destination = s.NeedsBaseUrl(p) ? L10n.Tr("provider.privacy.dest.entered")
            // A local preset pointed at another computer: say where the screen really goes.
            : p.IsLocal ? L10n.Format("provider.privacy.dest.local_server", p.LocalizedTitle, HostDescription(url)) : s.KeyProviderName(p);
        bool plain = url.Scheme == "http" && !HTTPModelConfig.IsLoopback(url) && !s.NeedsBaseUrl(p);
        return L10n.Format("provider.privacy.body", p.IsLocal ? "" : L10n.Tr("provider.privacy.keychain_prefix"), destination, plain ? L10n.Tr("provider.privacy.http_transport") : "");
    }

    // ---- Astra clips

    public static bool IsAstraClipModelSelected(this AppSettings s) => s.Model == AppSettings.AstraClipModelId;
    /// <summary>Clips are frames of the screen, so Codex's image input Off blocks them like Screenshots set to Never.</summary>
    public static bool CodexAcceptsImages(this AppSettings s) => s.ImageMode(ModelPreset.Codex) != ProviderImageMode.Never;
    /// <summary>Whether the clip shortcut is taken from other apps: only once the user agreed and picked Astra.</summary>
    public static bool HoldsAstraClipShortcut(this AppSettings s) => s.AstraClipConsent && s.IsAstraClipModelSelected() && s.HotKey(ShortcutRole.AstraClip) is not null;
    /// <summary>Why a held clip can't be recorded now, or null.</summary>
    public static string? AstraClipBlocker(this AppSettings s) =>
        !s.AstraClipConsent ? L10n.Tr("astra.blocker.consent")
        : !s.IsAstraClipModelSelected() ? L10n.Tr("astra.blocker.model")
        : s.ScreenshotPolicy == ScreenshotPolicy.Never ? L10n.Tr("astra.blocker.screenshots")
        : !s.CodexAcceptsImages() ? L10n.Tr("astra.blocker.codex_images")
        : s.HotKey(ShortcutRole.AstraClip) is null ? L10n.Tr("astra.blocker.shortcut") : null;

    // ---- Anthropic's data retention

    /// <summary>Anthropic refused Opus 5.6 because the account keeps no data: goes back to Opus 5.5 for good, on the built-in
    /// Anthropic provider only. Returns what to tell the user, or null when this model isn't concerned.</summary>
    public static string? ApplyAnthropicFallback(this AppSettings s, string modelId)
    {
        var id = modelId.Trim();
        if (ModelChoice.ApiPreset(id) is not { } p || p.Id != ModelPreset.Anthropic.Id || !HTTPModelConfig.IsAnthropicHost(s.BaseUrl(p))) return null;
        var model = ModelChoice.ApiModel(id).Trim();
        if (!HTTPModelConfig.IsOpus56Model(model)) return null;
        if (s.Model.Trim() == id) { s.SetModel(ModelChoice.ApiId(p, AnthropicFallbackModel)); return HTTPModelErrors.DataRetentionSwitchedMessage; }
        if (s.ProviderModels.GetValueOrDefault(p.Id)?.Trim() != model) return HTTPModelErrors.DataRetentionMessage;
        s.SetRememberedModel(AnthropicFallbackModel, p.Id);
        return HTTPModelErrors.DataRetentionRememberedMessage;
    }
    public static string? HandleDataRetentionRefusal(this AppSettings s, HTTPModelConfig config) =>
        config.IsAnthropicPreset && HTTPModelConfig.IsOpus56Model(config.Model) ? s.ApplyAnthropicFallback(ModelChoice.ApiId(ModelPreset.Anthropic, config.Model)) : null;
}
