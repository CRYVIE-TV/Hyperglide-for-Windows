using Hyperglide.Backends;
namespace Hyperglide.Settings;

/// <summary>A selectable model. Claude Code models are plain names ("sonnet"); API models are
/// "&lt;preset id&gt;/&lt;model&gt;", split at the first slash.</summary>
public sealed record ModelChoice(string Id, string Name, string Detail)
{
    /// <summary>Run by the local Claude Code CLI.</summary>
    public static IReadOnlyList<ModelChoice> Claude => [.. new[] { "haiku", "sonnet", "opus" }.Select(m => new ModelChoice(m, L10n.Tr($"model.claude.{m}.name"), L10n.Tr($"model.claude.{m}.detail")))];

    private static IReadOnlyList<ModelChoice> Friendly =>
    [
        new("minimax/DeepSeek-Flash", "DeepSeek Flash", L10n.Tr("model.friendly.minimax_deepseek_flash.detail")),
        new("minimax/MiniMax-M3.1-Flash", "MiniMax Flash", L10n.Tr("model.friendly.minimax_m31_flash.detail")),
        new("minimax/MiniMax-M3", "MiniMax M3", L10n.Tr("model.friendly.minimax_m3.detail")),
    ];

    public static string ApiId(ModelPreset preset, string model) => $"{preset.Id}/{model}";

    public static ModelPreset? ApiPreset(string id) =>
        id.IndexOf('/') is var slash and >= 0 && ModelPreset.Preset(id[..slash]) is { Backend: not ModelBackend.ClaudeCode } p ? p : null;

    public static string ApiModel(string id) => id.IndexOf('/') is var slash and >= 0 ? id[(slash + 1)..] : id;

    public static ModelChoice Named(string id)
    {
        if (id == AppSettings.UnselectedModelId) return new(id, L10n.Tr("bar.model.choose_ai"), L10n.Tr("bar.model.choose_ai.detail"));
        if ((Claude.FirstOrDefault(c => c.Id == id) ?? Friendly.FirstOrDefault(c => c.Id == id)) is { } known) return known;
        if (ApiPreset(id) is not { } preset) return new(id, id, id);
        var model = ApiModel(id);
        var cost = L10n.Tr(preset.Backend == ModelBackend.OpenCode ? "model.cost.opencode" : preset.Backend == ModelBackend.Codex ? "model.cost.codex"
            : preset.IsLocal ? "model.cost.local" : "model.cost.api_key");
        return new(id, ShortName(model, preset), L10n.Format("model.detail.format", model.Length == 0 ? L10n.Tr("model.none_chosen") : model, preset.LocalizedTitle, cost));
    }

    /// <summary>"Fastest — Claude Haiku 5.5" for Claude Code; the friendly name or full model id for API models.</summary>
    public string MenuTitle
    {
        get
        {
            if (ApiPreset(Id) is not null) return Friendly.Contains(this) ? Name : ApiModel(Id);
            var model = Detail.Split(" — ")[0];
            return model == Name ? Name : $"{Name} — {model}";
        }
    }

    /// <summary>For the bar's pill: no vendor folder, at most 24 characters.</summary>
    public static string ShortName(string model, ModelPreset preset)
    {
        var last = model.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return last is null ? preset.LocalizedTitle : last.Length > 24 ? last[..23] + "…" : last;
    }

    /// <summary>The model's own name: "Sonnet 5.5", "GPT-6.3 Astra", "DeepSeek Flash", or the short model id.</summary>
    public string DisplayName => DisplayNameOf(Id);
    public static string DisplayNameOf(string id)
    {
        if (id == AppSettings.UnselectedModelId) return L10n.Tr("bar.model.choose_ai");
        if (Claude.FirstOrDefault(c => c.Id == id) is { } known)
        {
            var model = known.Detail.Split(" — ")[0];
            return model.StartsWith("Claude ", StringComparison.Ordinal) ? model["Claude ".Length..] : model;
        }
        if (Friendly.FirstOrDefault(c => c.Id == id) is { } friendly) return friendly.Name;
        return ApiPreset(id) is { } preset ? CodexReasoningCatalog.PrettyName(ApiModel(id)) ?? ShortName(ApiModel(id), preset) : id;
    }

    /// <summary>Up to limit suggested models, then the extra ids not listed yet.</summary>
    public static IReadOnlyList<ModelChoice> Choices(ModelPreset preset, int limit = 5, params IEnumerable<string> extra) =>
        [.. preset.Models.Take(limit).Select(m => ApiId(preset, m)).Concat(extra.Where(id => ApiPreset(id)?.Id == preset.Id && ApiModel(id).Length > 0)).Distinct().Select(Named)];
}

public static class ReasoningEffortLevel
{
    private static bool IsKnown(string level) => level is "low" or "medium" or "high" or "xhigh" or "max" or "ultra" or "persistent";
    public static string Label(string level) => IsKnown(level) ? L10n.Tr("effort.level." + level) : level.Length == 0 ? "" : char.ToUpperInvariant(level[0]) + level[1..];
    public static string Detail(string level) => IsKnown(level) ? L10n.Tr("effort.detail." + level) : Label(level);
}

/// <summary>The reasoning levels each Codex model takes, from the CLI's own catalog. A model that isn't here gets no
/// level picker: a level it may refuse is never offered.</summary>
public static class CodexReasoningCatalog
{
    public const string DefaultLevel = "low";
    private static readonly string[] Five = ["low", "medium", "high", "xhigh", "max"], Six = [.. Five, "ultra"];
    public static readonly IReadOnlyDictionary<string, string[]> LevelsByModel = new Dictionary<string, string[]>
    {
        ["gpt-6.3-astra"] = [.. Six, "persistent"], ["gpt-6.2-astra"] = Six, ["gpt-6.2-sol"] = Six, ["gpt-6.1-terra"] = Six, ["gpt-6.1-sol"] = Six,
        ["gpt-6-astra"] = Six, ["gpt-6-sol"] = Six, ["gpt-6-luna"] = Five, ["gpt-5.6-sol"] = Six, ["gpt-5.6-terra"] = Six, ["gpt-5.6-luna"] = Five,
    };
    public static IReadOnlyList<string> Levels(string model) => LevelsByModel.GetValueOrDefault(model.Trim().ToLowerInvariant()) ?? [];

    /// <summary>"gpt-6.3-astra" → "GPT-6.3 Astra"; null for other names.</summary>
    public static string? PrettyName(string model)
    {
        var parts = model.Trim().Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].Equals("gpt", StringComparison.OrdinalIgnoreCase) || !char.IsDigit(parts[1][0])) return null;
        return string.Join(' ', parts.Skip(2).Select(p => char.ToUpperInvariant(p[0]) + p[1..]).Prepend("GPT-" + parts[1]));
    }
}
