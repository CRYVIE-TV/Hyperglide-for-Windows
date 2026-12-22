using Hyperglide.Backends;
using Hyperglide.Settings.Testing;
using static Hyperglide.Settings.Tests.Samples;
namespace Hyperglide.Settings.Tests;

/// <summary>Models, levels, addresses and defaults (upstream ModelEffort, CodexEffort, AppSettingsDefaults, ProviderCatalog).</summary>
public class ModelTests
{
    private readonly AppSettings s = new();

    [Fact] public void FreshSettingsUseTheDefaultsAndActivateNothing()
    {
        Assert.Equal(("sonnet", AIActivationState.Unconfigured, "low", 80), (s.Model, s.AiActivationState, s.Effort, s.MaxStepsPerTask));
        Assert.Equal((ScreenshotPolicy.Auto, 1280, true, VoiceAccuracy.ParakeetV3), (s.ScreenshotPolicy, s.ScreenshotWidth, s.PushToTalk, s.VoiceAccuracy));
        Assert.False(s.CanCompleteOnboarding());
        Assert.False(s.UsesClaudeCode());
        Assert.Empty(s.SavedProviders);
    }
    [Fact] public void ClaudeUsesTheSharedLevelAndKeepsAnUnusualSavedOneVisible()
    {
        Assert.Equal(["low", "medium", "high"], s.EffortOptions("sonnet"));
        Assert.True(s.SetReasoningEffort("high", "opus"));
        Assert.Equal("high", s.ReasoningEffort("sonnet"));
        s.Effort = "max";
        Assert.Equal(["low", "medium", "high", "max"], s.EffortOptions("sonnet"));
        Assert.Equal("max", s.ReasoningEffort("sonnet"));
    }
    [Theory]
    [InlineData("codex/gpt-6.3-astra", "low,medium,high,xhigh,max,ultra,persistent")]
    [InlineData("codex/GPT-6-Luna ", "low,medium,high,xhigh,max")]
    [InlineData("codex/gpt-unknown", "")]
    [InlineData("openai/gpt-6-sol", "")]
    public void LevelsComeFromTheCatalogPerModel(string model, string levels) => Assert.Equal(levels, string.Join(",", s.EffortOptions(model)));
    [Fact] public void CodexRemembersALevelPerModelAndLeavesClaudeAlone()
    {
        Assert.True(s.SetReasoningEffort("xhigh", "codex/gpt-6-sol"));
        Assert.Equal(("xhigh", "low", "low"), (s.ReasoningEffort("codex/gpt-6-sol"), s.ReasoningEffort(Astra), s.Effort));
        Assert.False(s.SetReasoningEffort("ultra", "codex/gpt-6-luna"));
        Assert.False(s.SetReasoningEffort("low", OpenAI));
        Assert.Equal("", s.ReasoningEffort(OpenAI));
    }
    [Fact] public void TheRequestCarriesThePickedLevelAndTheImageMode()
    {
        s.SetReasoningEffort("high", Astra);
        Assert.Equal("high", AiModels.Config(s, Astra, "")!.ReasoningEffort);
        Assert.Null(AiModels.Config(s, "sonnet", ""));
        s.SetImageMode(ProviderImageMode.Never, ModelPreset.Codex);
        Assert.False(AiModels.Config(s, Astra, "")!.SendsImages);
        s.SetImageMode(ProviderImageMode.Always, ModelPreset.Codex);
        Assert.True(AiModels.Config(s, Astra, "")!.SendsImages);
        s.SetImageMode(ProviderImageMode.Automatic, ModelPreset.Codex);
        Assert.Empty(s.ProviderImageModes);
    }
    [Theory]
    [InlineData("codex/gpt-6.3-astra", "GPT-6.3 Astra")]
    [InlineData("minimax/DeepSeek-Flash", "DeepSeek Flash")]
    [InlineData("openrouter/deepseek/deepseek-v4.1-flash", "deepseek-v4.1-flash")]
    [InlineData("openrouter/x/a-very-long-model-name-that-never-ends", "a-very-long-model-name-…")]
    [InlineData("unknown", "unknown")]
    public void ModelsAreShownByTheirOwnNames(string id, string name) => Assert.Equal(name, ModelChoice.DisplayNameOf(id));
    [Fact] public void ClaudeAndTheEmptyChoiceHaveNames()
    {
        Assert.StartsWith("Sonnet", ModelChoice.DisplayNameOf("sonnet"));
        Assert.Equal(L10n.Tr("bar.model.choose_ai"), ModelChoice.DisplayNameOf(AppSettings.UnselectedModelId));
    }
    [Fact] public void OnlyTheFirstSlashSplitsAModelId()
    {
        Assert.Equal(("openrouter", "deepseek/v4"), (ModelChoice.ApiPreset("openrouter/deepseek/v4")!.Id, ModelChoice.ApiModel("openrouter/deepseek/v4")));
        Assert.Null(ModelChoice.ApiPreset("sonnet"));
        Assert.Null(ModelChoice.ApiPreset("nobody/model"));
    }
    [Fact] public void SuggestionsAreLimitedAndExtraModelsAreAddedOnce()
    {
        var p = ModelPreset.Openai;
        var first = ModelChoice.ApiId(p, p.Models[0]);
        var all = ModelChoice.Choices(p, 1, first, "openai/mine", "gemini/other", "openai/");
        Assert.Equal([first, "openai/mine"], all.Select(c => c.Id));
    }
    [Fact] public void EveryProviderComesBackWithItsOwnModelAndActivatesNothing()
    {
        s.SetModel("opus");
        s.SelectProvider("openai");
        s.SetModel("openai/mine");
        s.SelectProvider(ProviderSettings.Claude);
        Assert.Equal("opus", s.Model);
        s.SelectProvider("openai");
        Assert.Equal("openai/mine", s.Model);
        s.SelectProvider("nobody");
        Assert.Equal("openai/mine", s.Model);
        Assert.Equal(AIActivationState.Unconfigured, s.AiActivationState);
    }

    // ---- Addresses

    [Theory]
    [InlineData("localhost:11434", "http://localhost:11434/")]
    [InlineData("192.168.1.20:1234/v1", "http://192.168.1.20:1234/v1")]
    [InlineData("nas:8080", "http://nas:8080/")]
    [InlineData("api.example.com/v1", "https://api.example.com/v1")]
    [InlineData(" https://api.example.com/v1 ", "https://api.example.com/v1")]
    public void AnAddressWithoutASchemeGetsTheOneItsServerSpeaks(string typed, string url) => Assert.Equal(url, ProviderSettings.ParseBaseUrl(typed)!.AbsoluteUri);
    [Theory]
    [InlineData("")] [InlineData("ftp://x.example")] [InlineData("https://")] [InlineData("https://user:pw@x.example")] [InlineData("user@x.example/v1")]
    [InlineData("https://@x.example")] [InlineData("https://x.example/?key=1")] [InlineData("https://x.example/?")] [InlineData("https://x.example/#a")]
    public void AnAddressThatMayCarryASecretIsRefused(string typed)
    {
        Assert.Null(ProviderSettings.ParseBaseUrl(typed));
        if (typed.Length > 0) Assert.False(s.SetBaseUrl(typed, ModelPreset.CustomOpenAI));
        Assert.Empty(s.ProviderBaseUrls);
    }
    [Fact] public void AGenericServerNeedsItsAddressBeforeAnythingElse()
    {
        var p = ModelPreset.CustomOpenAI;
        Assert.Null(s.KeyAddress(p));
        Assert.Contains(p.LocalizedTitle, s.ProviderSetupProblem(p, "m", true));
        Assert.True(s.SetBaseUrl("https://models.example.com/v1", p));
        Assert.Null(s.ProviderSetupProblem(p, "m", true));
        Assert.NotNull(s.ProviderSetupProblem(p, " ", true));
        Assert.Equal("https://models.example.com/v1", s.BaseUrl(p).AbsoluteUri);
        Assert.True(s.SetBaseUrl("", p));
        Assert.True(s.NeedsBaseUrl(p));
    }
    [Fact] public void ThePrivacyNoteSaysWhereTheScreenReallyGoes()
    {
        Assert.Equal(L10n.Tr("provider.privacy.local"), s.PrivacyNote(ModelPreset.Ollama));
        s.SetBaseUrl("http://192.168.1.20:11434", ModelPreset.Ollama);
        var note = s.PrivacyNote(ModelPreset.Ollama);
        Assert.Contains("192.168.1.20:11434", note);
        Assert.Contains(L10n.Tr("provider.privacy.http_transport").Trim(), note);
        Assert.Contains("Credential Manager", s.PrivacyNote(ModelPreset.Openai));
        Assert.Equal(L10n.Tr("provider.privacy.codex"), s.PrivacyNote(ModelPreset.Codex));
    }

    // ---- Anthropic's data retention

    [Fact] public void ARetentionRefusalGoesBackToOpus55ForGood()
    {
        s.SetModel("anthropic/claude-opus-5-6");
        Assert.NotNull(s.ApplyAnthropicFallback("anthropic/claude-opus-5-6"));
        Assert.Equal(("anthropic/claude-opus-5-5", "claude-opus-5-5"), (s.Model, s.ProviderModels["anthropic"]));
    }
    [Fact] public void ARetentionRefusalOfARememberedModelLeavesTheSelectedOne()
    {
        s.SetModel("anthropic/claude-opus-5-6");
        s.SetModel("sonnet");
        Assert.NotNull(s.ApplyAnthropicFallback("anthropic/claude-opus-5-6"));
        Assert.Equal(("sonnet", "claude-opus-5-5"), (s.Model, s.ProviderModels["anthropic"]));
    }
    [Theory]
    [InlineData("openrouter/anthropic/claude-opus-5-6")] [InlineData("anthropic/claude-haiku-5-5")] [InlineData("custom/claude-opus-5-6")] [InlineData("opus")]
    public void TheRetentionFallbackIgnoresOtherModelsAndServices(string model)
    {
        s.SetModel(model);
        Assert.Null(s.ApplyAnthropicFallback(model));
        Assert.Equal(model, s.Model);
    }
    [Fact] public void TheRetentionFallbackIgnoresAnotherServer()
    {
        s.SetBaseUrl("https://proxy.example.com", ModelPreset.Anthropic);
        if (!ModelPreset.Anthropic.AllowsCustomBaseURL) return; // Then its address can't move at all.
        s.SetModel("anthropic/claude-opus-5-6");
        Assert.Null(s.ApplyAnthropicFallback(s.Model));
    }

    // ---- Astra clips

    [Fact] public void ClipsNeedConsentAstraScreenshotsImagesAndAShortcut()
    {
        Assert.Equal(L10n.Tr("astra.blocker.consent"), s.AstraClipBlocker());
        s.AstraClipConsent = true;
        Assert.Equal(L10n.Tr("astra.blocker.model"), s.AstraClipBlocker());
        s.SetModel(Astra);
        s.ScreenshotPolicy = ScreenshotPolicy.Never;
        Assert.Equal(L10n.Tr("astra.blocker.screenshots"), s.AstraClipBlocker());
        s.ScreenshotPolicy = ScreenshotPolicy.Auto;
        s.SetImageMode(ProviderImageMode.Never, ModelPreset.Codex);
        Assert.Equal(L10n.Tr("astra.blocker.codex_images"), s.AstraClipBlocker());
        s.SetImageMode(ProviderImageMode.Automatic, ModelPreset.Codex);
        s.SetHotKey(ShortcutRole.AstraClip, null);
        Assert.Equal(L10n.Tr("astra.blocker.shortcut"), s.AstraClipBlocker());
        Assert.False(s.HoldsAstraClipShortcut());
        s.SetHotKey(ShortcutRole.AstraClip, HotKeyCombo.ControlAltV);
        Assert.Null(s.AstraClipBlocker());
        Assert.True(s.HoldsAstraClipShortcut());
    }

    [Fact] public void TheFivePathsCoverEveryProviderExactlyOnce()
    {
        var ids = Enum.GetValues<ProviderCatalogPath>().SelectMany(ProviderCatalog.EntriesIn).Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(ModelPreset.All.Where(p => p.Backend != ModelBackend.ClaudeCode).Select(p => p.Id).Append("claude").Order(), ids.Order());
        Assert.All(ids, id => Assert.True(ProviderSettings.IsKnownProvider(id)));
    }
    [Fact] public void AnImageModeIsNamedForTheCatalog() => Assert.Equal(["automatic", "always", "never"], Enum.GetValues<ProviderImageMode>().Select(m => m.RawValue()));
}
