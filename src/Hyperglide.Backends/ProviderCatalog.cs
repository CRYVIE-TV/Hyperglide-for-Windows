namespace Hyperglide.Backends;

/// <summary>The five onboarding and catalog paths for connecting AI. Every preset and Claude Code is on exactly one.</summary>
public enum ProviderCatalogPath { Account, OpenCode, Local, ApiKey, CustomServer }

public static class ProviderCatalogPaths
{
    private static string Key(ProviderCatalogPath p) => p switch
    {
        ProviderCatalogPath.Account => "account", ProviderCatalogPath.OpenCode => "opencode", ProviderCatalogPath.Local => "local",
        ProviderCatalogPath.ApiKey => "api_key", _ => "custom_server",
    };
    public static string Title(this ProviderCatalogPath p) => L10n.Tr($"provider.catalog.path.{Key(p)}.title");
    public static string Subtitle(this ProviderCatalogPath p) => L10n.Tr($"provider.catalog.path.{Key(p)}.subtitle");
    /// <summary>Segoe Fluent Icons.</summary>
    public static string Glyph(this ProviderCatalogPath p) => p switch
    {
        ProviderCatalogPath.Account => "\uE77B", ProviderCatalogPath.OpenCode => "\uE943", ProviderCatalogPath.Local => "\uE977",
        ProviderCatalogPath.ApiKey => "\uE8D7", _ => "\uE968",
    };
}

/// <summary>One provider: "claude" (Preset is null) or a ModelPreset. Glyph is from Segoe Fluent Icons.</summary>
public sealed record ProviderCatalogEntry(string Id, ProviderCatalogPath Path, ModelPreset? Preset, string Glyph)
{
    public bool IsClaude => Preset is null;
    public string LocalizedTitle => Preset?.LocalizedTitle ?? L10n.Tr("settings.ai.claude_subscription");
    public string LocalizedSummary => L10n.Tr("provider.catalog.summary." + Id switch
    {
        ProviderCatalog.ClaudeProviderID or "codex" or "opencode" or "ollama" or "lmstudio" => Id,
        "custom" => "custom_anthropic", "custom-openai" => "custom_openai", _ => "api_key",
    });
}

/// <summary>Single source of truth for the catalog shared by Settings and onboarding.</summary>
public static class ProviderCatalog
{
    public const string ClaudeProviderID = "claude";
    public static readonly IReadOnlyList<ProviderCatalogEntry> Entries =
    [
        E(ModelPreset.Codex, ProviderCatalogPath.Account, "\uE943"),
        new(ClaudeProviderID, ProviderCatalogPath.Account, null, "\uE945"),
        E(ModelPreset.Opencode, ProviderCatalogPath.OpenCode),
        E(ModelPreset.Ollama, ProviderCatalogPath.Local), E(ModelPreset.Lmstudio, ProviderCatalogPath.Local),
        E(ModelPreset.Openai, ProviderCatalogPath.ApiKey), E(ModelPreset.Anthropic, ProviderCatalogPath.ApiKey),
        E(ModelPreset.Gemini, ProviderCatalogPath.ApiKey), E(ModelPreset.Openrouter, ProviderCatalogPath.ApiKey),
        E(ModelPreset.Deepseek, ProviderCatalogPath.ApiKey), E(ModelPreset.Minimax, ProviderCatalogPath.ApiKey),
        E(ModelPreset.Kimi, ProviderCatalogPath.ApiKey), E(ModelPreset.Groq, ProviderCatalogPath.ApiKey),
        E(ModelPreset.CustomOpenAI, ProviderCatalogPath.CustomServer), E(ModelPreset.Custom, ProviderCatalogPath.CustomServer),
    ];
    private static ProviderCatalogEntry E(ModelPreset p, ProviderCatalogPath path, string? glyph = null) => new(p.Id, path, p, glyph ?? path.Glyph());

    public static IReadOnlyList<ProviderCatalogEntry> EntriesIn(ProviderCatalogPath path) => [.. Entries.Where(e => e.Path == path)];
    public static ProviderCatalogEntry? Entry(string id) => Entries.FirstOrDefault(e => e.Id == id);
    public static ProviderCatalogPath? Path(string providerID) => Entry(providerID)?.Path;
}

public enum AIImageSupportKind { Confirmed, AutomaticWithFallback, TextOnly }

/// <summary>What happens with images, without claiming vision support merely because a model isn't known as text-only.</summary>
public sealed record AIImageSupportSummary(AIImageSupportKind Kind, string Title, string Detail, string Glyph)
{
    private const string Photo = "\uE8B9", PhotoOk = "\uE8FB", Text = "\uE8E4";

    /// <param name="imageMode">"automatic", "always" or "never" (any case).</param>
    public static AIImageSupportSummary Evaluate(string providerID, string modelName, string imageMode)
    {
        static AIImageSupportSummary Make(AIImageSupportKind kind, string title, string detail, string glyph) =>
            new(kind, L10n.Tr($"provider.images.{title}.title"), detail, glyph);
        static AIImageSupportSummary Unconfirmed() => Make(AIImageSupportKind.AutomaticWithFallback, "unconfirmed", L10n.Tr("provider.images.unconfirmed.detail"), Photo);

        if (providerID == ProviderCatalog.ClaudeProviderID) return Make(AIImageSupportKind.Confirmed, "confirmed", L10n.Tr("provider.images.claude.detail"), PhotoOk);
        if (ModelPreset.Preset(providerID) is not { } preset) return Unconfirmed();
        var mode = imageMode.Trim().ToLowerInvariant();
        var model = modelName.Trim();
        if (mode == "never") return Make(AIImageSupportKind.TextOnly, "text_only", L10n.Tr("provider.images.disabled.detail"), Text);
        if (model.Length > 0 && preset.IsTextOnly(model)) return Make(AIImageSupportKind.TextOnly, "text_only", L10n.Format("provider.images.known_text_only.detail", model), Text);
        if (mode == "always") return Make(AIImageSupportKind.Confirmed, "always", L10n.Tr("provider.images.always.detail"), PhotoOk);
        return preset.Backend == ModelBackend.Codex ? Make(AIImageSupportKind.Confirmed, "confirmed", L10n.Tr("provider.images.codex.detail"), PhotoOk) : Unconfirmed();
    }
}
