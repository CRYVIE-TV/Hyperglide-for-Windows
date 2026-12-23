using System.Globalization;
using Hyperglide.Backends;
namespace Hyperglide.Settings;

/// <summary>Claude's plan is used up: the provider chosen in Settings stands in for it, and Claude comes back once the plan is renewed.</summary>
public sealed class LimitFallback
{
    private static readonly TimeSpan Unknown = TimeSpan.FromHours(1), Longest = TimeSpan.FromDays(8), Margin = TimeSpan.FromMinutes(1);
    private readonly AppSettings settings;
    private readonly AiModels models;
    private readonly Func<DateTimeOffset> now;
    private bool isMine;

    public LimitFallback(AppSettings settings, AiModels models, Func<DateTimeOffset>? now = null)
    {
        (this.settings, this.models, this.now) = (settings, models, now ?? (() => DateTimeOffset.Now));
        models.ModelActivated += () => { if (!isMine) Forget(); }; // The user has chosen.
    }

    /// <summary>With the provider's name, once it has taken over.</summary>
    public Action<string>? OnSwitched { get; set; }
    public bool StandsIn => settings.ReturnToModel.Length > 0;
    public DateTimeOffset? ReturnsAt => StandsIn && DateTimeOffset.TryParse(settings.ReturnAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

    /// <summary>What can stand in: connections set up before, and Codex.</summary>
    public static IReadOnlyList<ModelPreset> Choices(AppSettings s) =>
        [.. ModelPreset.All.Where(p => p.Backend != ModelBackend.ClaudeCode && (p.Id == ModelPreset.Codex.Id || p.Id == s.FallbackProvider || s.SavedProviders.Contains(p.Id) && !s.HiddenProviders.Contains(p.Id)))];

    /// <summary>For AgentController.OnUsageLimit.</summary>
    public async Task<string?> SwitchAsync(DateTimeOffset? resetsAt)
    {
        if (!settings.SwitchOnLimit || !settings.UsesClaudeCode() || ModelPreset.Preset(settings.FallbackProvider) is not { Backend: not ModelBackend.ClaudeCode } p) return "";
        var before = settings.Model;
        isMine = true;
        try { if (await models.ReplaceDuringTaskAsync(ModelChoice.ApiId(p, settings.LastModel(p))) is { } problem) return L10n.Format("settings.fallback.failed", p.LocalizedTitle, problem); }
        finally { isMine = false; }
        var at = resetsAt is { } r && r > now() ? r + Margin : now() + Unknown;
        settings.ReturnAt = (at < now() + Longest ? at : now() + Longest).ToString("o", CultureInfo.InvariantCulture);
        settings.ReturnToModel = before;
        OnSwitched?.Invoke(p.LocalizedTitle);
        return null;
    }

    /// <summary>Now and then, between tasks. True when Claude is back.</summary>
    public bool Return()
    {
        if (!StandsIn) return false;
        if (settings.ProviderId() != settings.FallbackProvider && settings.ApiPreset() is null) { Forget(); return false; }
        if (ReturnsAt is { } at && now() < at || !settings.IsAIActivated || models.CheckingModelId is not null) return false;
        var model = settings.ReturnToModel;
        if (!models.Activate(model)) return false; // Something runs: later. Otherwise this has also cleared what was noted.
        return true;
    }

    private void Forget() => settings.ReturnToModel = settings.ReturnAt = "";
}
