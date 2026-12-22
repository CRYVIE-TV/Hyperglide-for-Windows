using Hyperglide.Backends;
using Hyperglide.Settings.Testing;
using static Hyperglide.Settings.Tests.Samples;
namespace Hyperglide.Settings.Tests;

/// <summary>Quick choices, activation, readiness and visibility (upstream ModelSelection, ModelReadiness, ProviderVisibility).</summary>
public class SelectionTests
{
    [Fact] public void AModelIsActivatedOnlyAfterAPositiveCheck() => Ui.Run(async b =>
    {
        var gate = new Gate<ClaudeStatus>();
        b.Claude = (_, c) => gate.Wait(c);
        var choice = b.Models.SelectAsync(" opus ");
        await Ui.Settle();
        Assert.Equal(("opus", "sonnet", AIActivationState.Unconfigured), (b.Models.CheckingModelId, b.Settings.Model, b.Settings.AiActivationState));
        gate.Answer(Ready);
        Assert.Null(await choice);
        Assert.Equal((null, "opus", AIActivationState.Activated), (b.Models.CheckingModelId, b.Settings.Model, b.Settings.AiActivationState));
        Assert.Contains("claude", b.Settings.SavedProviders);
    });
    [Fact] public void ARefusedCheckSaysWhyAndChangesNothing() => Ui.Run(async b =>
    {
        b.Claude = (_, _) => Task.FromResult(SignedOut);
        Assert.Equal(L10n.Tr("app.hint.claude_signed_out"), await b.Models.SelectAsync("opus"));
        Assert.Equal(("sonnet", AIActivationState.Unconfigured), (b.Settings.Model, b.Settings.AiActivationState));
        Assert.Null(b.Models.CheckingModelId);
    });
    [Fact] public void AnEmptyChoiceABusyTaskAndAConnectionInUseAreRefusedWithoutACheck() => Ui.Run(async b =>
    {
        Assert.Equal(L10n.Tr("model.none_chosen"), await b.Models.SelectAsync(" "));
        b.Models.IsConnectionInUse = id => id == "claude";
        Assert.Equal(L10n.Tr("provider.key.in_use"), await b.Models.SelectAsync("opus"));
        b.Models.IsActivationBusy = () => true;
        Assert.Equal(L10n.Tr("local_cmd.busy_task"), await b.Models.SelectAsync("opus"));
        Assert.Equal(0, b.ClaudeChecks);
    });
    [Fact] public void ATaskStartedDuringTheWaitWins() => Ui.Run(async b =>
    {
        b.Claude = (_, _) => { b.Models.IsActivationBusy = () => true; return Task.FromResult(Ready); };
        Assert.Equal(L10n.Tr("local_cmd.busy_task"), await b.Models.SelectAsync("opus"));
        Assert.Equal("sonnet", b.Settings.Model);
    });
    [Fact] public void ANewerChoiceEndsTheOlderOne() => Ui.Run(async b =>
    {
        var gate = new Gate<ClaudeStatus>();
        b.Claude = (_, c) => gate.Wait(c);
        int told = 0;
        var older = b.Models.SelectAsync("opus", () => told++);
        await Ui.Settle();
        b.Claude = (_, _) => Task.FromResult(Ready);
        Assert.Null(await b.Models.SelectAsync("haiku"));
        gate.Answer(Ready);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => older);
        Assert.Equal(("haiku", 1, true), (b.Settings.Model, told, gate.Cancel.IsCancellationRequested));
    });
    [Fact] public void ANewerChoiceRefusedAtOnceStillEndsTheOlderOne() => Ui.Run(async b =>
    {
        var gate = new Gate<ClaudeStatus>();
        b.Claude = (_, c) => gate.Wait(c);
        var older = b.Models.SelectAsync("opus");
        await Ui.Settle();
        Assert.NotNull(await b.Models.SelectAsync(""));
        gate.Answer(Ready);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => older);
        Assert.Equal("sonnet", b.Settings.Model);
    });
    [Fact] public void CancelEndsTheChoiceOnce() => Ui.Run(async b =>
    {
        var gate = new Gate<ClaudeStatus>();
        b.Claude = (_, c) => gate.Wait(c);
        int told = 0;
        var choice = b.Models.SelectAsync("opus", () => told++);
        await Ui.Settle();
        b.Models.CancelSelection(); b.Models.CancelSelection();
        gate.Answer(Ready);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => choice);
        Assert.Equal((1, "sonnet"), (told, b.Settings.Model));
    });
    [Fact] public void ACheckThatEndsByItselfIsUnconfirmed() => Ui.Run(async b =>
    {
        b.Claude = (_, _) => Task.FromException<ClaudeStatus>(new OperationCanceledException());
        Assert.Equal(L10n.Tr("codex.status.not_checked"), await b.Models.SelectAsync("opus"));
        Assert.Null(b.Models.CheckingModelId);
    });
    [Theory]
    [InlineData("activated")] [InlineData("skipped")] [InlineData("hidden")] [InlineData("edited")]
    public void ADecisionMadeMeanwhileIsNeverOverwritten(string change) => Ui.Run(async b =>
    {
        b.Use("sonnet");
        b.SetCodex(CodexAccountStatus.ChatGPT);
        var gate = new Gate<CodexAccountStatus>();
        b.CodexCheck = (_, c) => gate.Wait(c);
        var choice = b.Models.SelectAsync(Astra);
        await Ui.Settle();
        switch (change)
        {
            case "activated": b.Settings.SetModel("haiku"); break;
            case "skipped": b.Settings.AiActivationState = AIActivationState.Skipped; break;
            case "hidden": b.Settings.HiddenProviders = ["codex"]; break;
            default: b.Settings.SetImageMode(ProviderImageMode.Never, ModelPreset.Codex); break;
        }
        gate.Answer(CodexAccountStatus.ChatGPT);
        Assert.Equal(L10n.Tr("provider.detail.changed_elsewhere"), await choice);
        Assert.NotEqual(Astra, b.Settings.Model);
    });
    [Fact] public void AKeyChangedMeanwhileIsNoSuccess() => Ui.Run(async b =>
    {
        b.Keys.Save("sk-1", "openai", ModelPreset.Openai.BaseURL);
        b.Settings.SetBaseUrl("http://127.0.0.1:9", ModelPreset.Lmstudio);
        var choice = b.Models.SelectAsync(OpenAI);
        b.Keys.Save("sk-2", "openai", ModelPreset.Openai.BaseURL); // Between the click and the start.
        Assert.Equal(L10n.Tr("provider.detail.changed_elsewhere"), await choice);
        Assert.Equal("sonnet", b.Settings.Model);
        Assert.Null(await b.Models.SelectAsync(OpenAI));
        Assert.Equal(OpenAI, b.Settings.Model);
    });
    [Fact] public void TheFirstAccountReadDuringTheWaitIsNoChangeButAnotherOneIs() => Ui.Run(async b =>
    {
        b.CodexCheck = (_, _) => { b.SetCodex(CodexAccountStatus.ChatGPT, 1); return Task.FromResult(CodexAccountStatus.ChatGPT); };
        Assert.Null(await b.Models.SelectAsync(Astra));
        b.CodexCheck = (_, _) => { b.SetCodex(CodexAccountStatus.ChatGPT, 2); return Task.FromResult(CodexAccountStatus.ChatGPT); };
        Assert.Equal(L10n.Tr("provider.detail.changed_elsewhere"), await b.Models.SelectAsync("codex/gpt-6-sol"));
        Assert.Equal(Astra, b.Settings.Model);
        Assert.False(b.Settings.AstraClipConsent); // Choosing Astra never agrees to clips.
    });
    [Fact] public void AnUnreadableOpenCodeSignInStopsItsUseButNotLeavingIt() => Ui.Run(async b =>
    {
        b.OpenCode = OpenCodeMark.Unknown;
        Assert.Equal(L10n.Tr("provider.opencode.account_unverified"), await b.Models.SelectAsync("opencode/a/b"));
        Assert.Empty(b.Listed);
        b.Use("opencode/a/b");
        Assert.Null(await b.Models.SelectAsync("sonnet"));
        Assert.Equal("sonnet", b.Settings.Model);
    });
    [Fact] public void ActivatingAndSkippingAreRefusedWhileATaskRuns() => Ui.Run(b =>
    {
        b.Models.IsActivationBusy = () => true;
        Assert.False(b.Models.Activate("opus"));
        Assert.False(b.Models.Skip());
        Assert.Equal(("sonnet", AIActivationState.Unconfigured), (b.Settings.Model, b.Settings.AiActivationState));
        b.Models.IsActivationBusy = () => false;
        Assert.True(b.Models.Skip());
        Assert.True(b.Settings.CanCompleteOnboarding());
        b.Settings.SelectProvider("openai");
        Assert.True(b.Settings.IsAISkipped()); // Choosing alone never turns AI on.
        Assert.Null(b.Models.RequestConfig(b.Settings.Model));
    });

    // ---- Readiness

    [Theory]
    [InlineData(true, true, null)] [InlineData(true, false, "app.hint.claude_signed_out")] [InlineData(false, false, "claude.status.not_installed_detail")]
    public void ClaudeCodeNeedsItsOwnPathAndASession(bool installed, bool signedIn, string? problem) => Ui.Run(async b =>
    {
        b.Settings.ClaudePath = @" D:\claude.exe ";
        string? asked = null;
        b.Claude = (p, _) => { asked = p; return Task.FromResult(new ClaudeStatus(installed ? p : null, null, signedIn)); };
        Assert.Equal(problem is null ? null : L10n.Tr(problem), await b.Models.ReadinessProblemAsync("sonnet", default));
        Assert.Equal(@"D:\claude.exe", asked);
    });
    [Fact] public void AnAnswerForAnotherClaudePathNeverStands() => Ui.Run(async b =>
    {
        b.Claude = (_, _) => { b.Settings.ClaudePath = @"D:\other.exe"; return Task.FromResult(Ready); };
        Assert.Equal(L10n.Tr("provider.detail.changed_elsewhere"), await b.Models.ReadinessProblemAsync("sonnet", default));
    });
    [Fact] public void CodexIsReadyOnlyWithAChatGptAccountAndIsNeverRenewedForAQuickChoice() => Ui.Run(async b =>
    {
        bool? renewed = null;
        b.CodexCheck = (r, _) => { renewed = r; return Task.FromResult(CodexAccountStatus.ApiKey); };
        Assert.Equal(CodexAccountStatus.ApiKey.Title(), await b.Models.ReadinessProblemAsync(Astra, default));
        Assert.False(renewed);
        b.CodexCheck = (_, _) => throw new IOException("C:\\secret");
        Assert.Equal(L10n.Tr("codex.status.unavailable"), await b.Models.ReadinessProblemAsync(Astra, default));
        b.CodexCheck = (_, _) => Task.FromResult(CodexAccountStatus.ChatGPT);
        Assert.Null(await b.Models.ReadinessProblemAsync(Astra, default));
    });
    [Fact] public void ALocalModelMustBeOnTheListItsServerGivesNow() => Ui.Run(async b =>
    {
        b.List = (_, _) => Task.FromResult<IReadOnlyList<string>>(["gemma3:latest", "Qwen3:8b"]);
        Assert.Null(await b.Models.ReadinessProblemAsync("ollama/gemma3", default));
        Assert.Contains("nope", await b.Models.ReadinessProblemAsync("ollama/nope", default));
        Assert.Contains("gemma3", await b.Models.ReadinessProblemAsync("lmstudio/gemma3", default)); // LM Studio: the exact id only.
        b.List = (_, _) => Task.FromResult<IReadOnlyList<string>>([]);
        Assert.Equal(L10n.Tr("provider.local.empty_list.ollama"), await b.Models.ReadinessProblemAsync("ollama/gemma3", default));
        b.List = (_, _) => Task.FromException<IReadOnlyList<string>>(new HttpRequestException("10.0.0.1 secret"));
        Assert.DoesNotContain("secret", await b.Models.ReadinessProblemAsync("ollama/gemma3", default));
        Assert.All(b.Listed, c => Assert.True(c.BaseURL.IsLoopback));
    });
    [Fact] public void AnAnswerOfAnotherServerNeverStands() => Ui.Run(async b =>
    {
        b.List = (_, _) => { b.Settings.SetBaseUrl("http://192.168.1.9:11434", ModelPreset.Ollama); return Task.FromResult<IReadOnlyList<string>>(["m"]); };
        Assert.Equal(L10n.Tr("provider.detail.changed_elsewhere"), await b.Models.ReadinessProblemAsync("ollama/m", default));
    });
    [Fact] public void OpenCodeStopsWhenItsSignInChangesMeanwhile() => Ui.Run(async b =>
    {
        b.List = (_, _) => Task.FromResult<IReadOnlyList<string>>(["a/b"]);
        Assert.Null(await b.Models.ReadinessProblemAsync("opencode/a/b", default));
        b.List = (_, _) => { b.OpenCode = new("other"); return Task.FromResult<IReadOnlyList<string>>(["a/b"]); };
        Assert.Equal(L10n.Tr("provider.account.changed_during_check"), await b.Models.ReadinessProblemAsync("opencode/a/b", default));
    });
    [Fact] public void AnApiNeedsItsKeyAndNothingIsSentToCheckIt() => Ui.Run(async b =>
    {
        Assert.NotNull(await b.Models.ReadinessProblemAsync(OpenAI, default));
        b.Keys.Save("sk-1", "openai", ModelPreset.Openai.BaseURL);
        Assert.Null(await b.Models.ReadinessProblemAsync(OpenAI, default));
        Assert.Empty(b.Listed); Assert.Empty(b.Tested);
        Assert.Equal("sk-1", b.Models.RequestConfig(OpenAI)!.ApiKey);
    });
    [Fact] public void AKeyWindowsRefusesOrSavedForAnotherAddressStopsEveryRequest() => Ui.Run(async b =>
    {
        var p = ModelPreset.CustomOpenAI;
        b.Keys.Save("sk-1", p.Id, Url("https://old.example.com/v1"));
        b.Settings.SetBaseUrl("https://new.example.com/v1", p);
        Assert.NotNull(await b.Models.ReadinessProblemAsync(p.Id + "/m", default));
        Assert.Equal(APIKeyRepair.EnterKey, b.Models.KeyRepair(p));
        Assert.ThrowsAny<UserFacingException>(() => b.Models.RequestKey(p));
        var refusing = new Bench();
        refusing.Vault.Refuses = true;
        Assert.Equal(APIKeyRepair.RetryRead, refusing.Models.KeyRepair(ModelPreset.Openai));
    });
    [Fact] public void ACancelledCheckThrows() => Ui.Run(async b =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b.Models.ReadinessProblemAsync("sonnet", new(true))));

    // ---- The list of connections and the bar's menu

    [Fact] public void OnlyRealEvidenceListsAProvider() => Ui.Run(b =>
    {
        Assert.All(ProviderCatalog.Entries, e => Assert.Null(b.Models.Evidence(e.Id)));
        b.Installed = ["codex"];
        b.Keys.Save("k", "groq", ModelPreset.Groq.BaseURL);
        b.Settings.SetBaseUrl("http://nas:1234", ModelPreset.Lmstudio);
        b.Settings.SetRememberedModel("x", "gemini"); // Browsing isn't evidence.
        Assert.Equal((ProviderEvidence?)ProviderEvidence.Detected, b.Models.Evidence("codex"));
        Assert.Equal((ProviderEvidence?)ProviderEvidence.Configured, b.Models.Evidence("groq"));
        Assert.Equal((ProviderEvidence?)ProviderEvidence.Configured, b.Models.Evidence("lmstudio"));
        Assert.Null(b.Models.Evidence("gemini"));
        Assert.Null(b.Models.Evidence("nobody"));
        b.Models.Activate("codex/gpt-6-sol");
        Assert.Equal((ProviderEvidence?)ProviderEvidence.Active, b.Models.Evidence("codex"));
    });
    [Fact] public void HidingKeepsTheDataAndIsUndoneBySavingOrUsing() => Ui.Run(b =>
    {
        b.Keys.Save("k", "groq", ModelPreset.Groq.BaseURL);
        Assert.True(b.Models.HideProvider("groq"));
        Assert.Null(b.Models.Evidence("groq"));
        Assert.True(b.Models.KeyStatus(ModelPreset.Groq).IsPresent());
        b.Models.MarkProviderSaved("groq");
        Assert.NotNull(b.Models.Evidence("groq"));
        b.Models.HideProvider("groq");
        b.Models.Activate("groq/m");
        Assert.DoesNotContain("groq", b.Settings.HiddenProviders);
        Assert.False(b.Models.HideProvider("groq")); // Active.
        Assert.False(b.Models.HideProvider("nobody"));
        b.Models.IsConnectionInUse = _ => true;
        Assert.False(b.Models.HideProvider("openai"));
    });
    [Fact] public void TheActiveProviderStaysVisibleEvenIfHidden() => Ui.Run(b =>
    {
        b.Settings.HiddenProviders = ["claude"];
        b.Settings.AiActivationState = AIActivationState.Activated;
        Assert.False(b.Models.IsProviderHidden("claude"));
        Assert.Contains(b.Models.MenuSections, m => m.Choices.Any(c => c.Id == "sonnet"));
    });
    [Fact] public void TheMenuListsTheModelInUseAndOffersNoCodexModelBeforeAnAccount() => Ui.Run(b =>
    {
        b.Use("codex/my-own");
        var codex = b.Models.MenuSections.Single();
        Assert.Empty(codex.Choices);
        Assert.Contains(L10n.Tr("codex.status.not_checked"), codex.Title);
        b.SetCodex(CodexAccountStatus.ChatGPT);
        codex = b.Models.MenuSections.Single();
        Assert.Contains(codex.Choices, c => c.Id == "codex/my-own");
        Assert.DoesNotContain("·", codex.Title);
    });
    [Fact] public void TheMenuFollowsEveryChangeAndTheLanguage() => Ui.Run(b =>
    {
        int changes = 0;
        b.Models.Changed += () => changes++;
        b.Settings.Model = "opus"; b.Settings.HiddenProviders = ["groq"]; b.Keys.Save("k", "openai", ModelPreset.Openai.BaseURL); b.SetCodex(null);
        Assert.True(changes >= 4);
        int before = changes;
        L10n.SetSelection(InterfaceLanguage.Polish);
        Assert.True(changes > before);
    });
    [Fact] public void AnotherServerKeyOrAccountStartsANewConversation() => Ui.Run(b =>
    {
        b.Settings.SetModel(OpenAI);
        b.Keys.Save("1", "openai", ModelPreset.Openai.BaseURL);
        var first = b.Models.AgentSettings().Connection;
        Assert.Equal(first, b.Models.AgentSettings().Connection);
        b.Keys.Save("2", "openai", ModelPreset.Openai.BaseURL);
        Assert.NotEqual(first, b.Models.AgentSettings().Connection);
        b.Settings.SetModel(Astra);
        b.SetCodex(CodexAccountStatus.ChatGPT, 1);
        var account = b.Models.AgentSettings().Connection;
        b.SetCodex(CodexAccountStatus.ChatGPT, 2);
        Assert.NotEqual(account, b.Models.AgentSettings().Connection);
    });
    [Fact] public void AnUnsupportedLevelIsRefusedByName() => Ui.Run(b =>
    {
        Assert.Null(b.Models.SelectEffort("high"));
        Assert.Contains("Ultra", b.Models.SelectEffort("ultra"));
        b.Settings.SetModel(OpenAI);
        Assert.NotNull(b.Models.SelectEffort("low"));
    });
}
