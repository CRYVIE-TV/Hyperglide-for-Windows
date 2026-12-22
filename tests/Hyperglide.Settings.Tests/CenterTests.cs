using Hyperglide.Backends;
using Hyperglide.Settings.Testing;
using static Hyperglide.Settings.Tests.Samples;
namespace Hyperglide.Settings.Tests;

/// <summary>The provider being edited: drafts, keys, lists, tests, saving (upstream AIProviderCenter and related tests).</summary>
public class CenterTests
{
    private const string Key = "sk-very-secret";
    private static ProviderCenter Open(Bench b, string id) { var c = new ProviderCenter(b.Models); c.Inspect(id); return c; }

    [Fact] public void AFreshProfileScansNothingAndOpensTheCatalog() => Ui.Run(async b =>
    {
        var c = new ProviderCenter(b.Models);
        await Ui.Settle();
        Assert.True(c.IsCatalogExpanded);
        Assert.Empty(c.OtherConnections);
        Assert.Null(c.ActiveEntry);
        Assert.Equal((0, 0, 0), (b.ClaudeChecks, b.CodexChecks, b.Listed.Count));
    });
    [Fact] public void LookingAtProvidersNeverSwitchesOrAsksAServer() => Ui.Run(async b =>
    {
        b.Use("sonnet");
        var before = b.Settings.ProviderModels;
        var c = new ProviderCenter(b.Models);
        foreach (var e in ProviderCatalog.Entries.Where(e => !e.IsClaude)) { c.Inspect(e.Id); Assert.Equal(e.Id, c.InspectedId); Assert.False(c.HasUnsavedChanges); }
        await Ui.Settle();
        Assert.Equal(("sonnet", 0, 0), (b.Settings.Model, b.Listed.Count, b.Tested.Count));
        Assert.Same(before, b.Settings.ProviderModels);
        Assert.Equal(["claude"], b.Settings.SavedProviders);
    });
    [Fact] public void SavingKeepsTheActiveModelAndUsingSwitchesIt() => Ui.Run(b =>
    {
        b.Use("sonnet");
        var c = Open(b, "openai");
        c.Draft.KeyText = $" {Key} ";
        Assert.True(c.HasUnsavedChanges);
        Assert.False(b.Keys.HasKey("openai", ModelPreset.Openai.BaseURL));
        Assert.True(c.Save(), c.SaveError);
        Assert.Equal((Key, "sonnet", ""), (b.Keys.RequestKey("openai", ModelPreset.Openai.BaseURL, ""), b.Settings.Model, c.Draft.KeyText));
        Assert.False(c.HasUnsavedChanges);
        Assert.Contains("openai", b.Settings.SavedProviders);
        c.SetModel("openai/mine");
        Assert.True(c.SaveAndUse(), c.SaveError);
        Assert.Equal("openai/mine", b.Settings.Model);
    });
    [Fact] public void AKeyNeverReachesTheSettingsOrAnythingShown() => Ui.Run(b =>
    {
        var c = Open(b, "openai");
        c.Draft.KeyText = Key;
        c.Save();
        var saved = System.Text.Json.JsonSerializer.Serialize(new { b.Settings.ProviderBaseUrls, b.Settings.ProviderModels, b.Settings.SavedProviders });
        Assert.DoesNotContain(Key, saved);
        var d = ApiKeyDisplay.Evaluate(b.Models.KeyStatus(ModelPreset.Openai), "openai", KeyBinding.Create("openai", ModelPreset.Openai.BaseURL), true);
        Assert.True(d.ShowsMask);
        Assert.DoesNotContain(Key, d.ToString());
        Assert.DoesNotContain(Key, c.Draft.ToString());
    });
    [Fact] public void BusyMomentsAndConnectionsInUseWriteNothing() => Ui.Run(b =>
    {
        b.Use("sonnet");
        var c = Open(b, "openai");
        c.Draft.KeyText = Key;
        b.Models.IsActivationBusy = () => true;
        Assert.False(c.SaveAndUse());
        Assert.Equal(L10n.Tr("local_cmd.busy_task"), c.SaveError);
        b.Models.IsConnectionInUse = _ => true;
        Assert.False(c.Save());
        Assert.Equal((L10n.Tr("provider.key.in_use"), 0), (c.SaveError, b.Vault.Writes));
        b.Models.IsConnectionInUse = _ => false;
        Assert.True(c.Save()); // Another connection may be saved during a task.
    });
    [Fact] public void AVaultThatRefusesKeepsTheDraftAndEverySetting() => Ui.Run(b =>
    {
        var c = Open(b, "openai");
        c.Draft.KeyText = Key; c.SetModel("openai/mine");
        b.Vault.Refuses = true;
        Assert.False(c.Save());
        Assert.NotNull(c.SaveError);
        Assert.Equal((Key, false), (c.Draft.KeyText, b.Settings.ProviderModels.ContainsKey("openai")));
        L10n.SetSelection(InterfaceLanguage.Polish); // The message follows the language.
        Assert.Contains("Menedżer", c.SaveError);
    });
    [Fact] public void UnsavedChangesAreAskedAboutBeforeTheyGo() => Ui.Run(b =>
    {
        var c = Open(b, "openai");
        c.Draft.KeyText = Key;
        c.Inspect("groq");
        Assert.Equal((DiscardKind.NavigateAI, "openai"), (c.PendingDiscard!.Kind, c.InspectedId));
        c.KeepEditing();
        Assert.Equal(Key, c.Draft.KeyText);
        Assert.False(c.MayLeaveSection(SettingsSection.Voice));
        c.KeepEditing();
        Assert.False(c.MayClose());
        bool closed = false; c.CloseWindow += () => closed = true;
        c.ConfirmDiscard();
        Assert.True(closed);
        Assert.Equal(("", null, 0), (c.Draft.KeyText, c.InspectedId, b.Vault.Writes));
    });
    [Fact] public void ALinkToTheSameProviderAsksToo() => Ui.Run(b =>
    {
        var c = Open(b, "openai");
        c.Draft.CustomModel = "x";
        c.Navigate(SettingsAITarget.Provider("openai"));
        Assert.NotNull(c.PendingDiscard);
        c.ConfirmDiscard();
        Assert.Equal(("openai", ""), (c.InspectedId, c.Draft.CustomModel));
        c.Navigate(SettingsAITarget.Catalog);
        Assert.True(c.IsCatalogExpanded);
        Assert.Null(c.InspectedId);
    });
    [Fact] public void ACleanDraftFollowsWhatIsSavedElsewhereAndAnEditedOneStopsItsSave() => Ui.Run(b =>
    {
        var c = Open(b, "openai");
        b.Settings.SetRememberedModel("elsewhere", "openai");
        Assert.Equal("elsewhere", c.DraftModelName);
        c.SetModel("openai/mine");
        b.Settings.SetRememberedModel("again", "openai");
        Assert.Equal("mine", c.DraftModelName);
        Assert.True(c.HasConflictingSavedChange);
        Assert.False(c.Save());
        Assert.Equal((L10n.Tr("provider.detail.changed_elsewhere"), "again"), (c.SaveError, b.Settings.ProviderModels["openai"]));
    });

    // ---- Key and address

    [Fact] public void ATypedKeyBelongsToTheAddressItWasTypedFor() => Ui.Run(b =>
    {
        var c = Open(b, ModelPreset.CustomOpenAI.Id);
        c.Draft.UrlText = "https://a.example.com/v1";
        c.Draft.KeyText = Key;
        c.Draft.UrlText = "https://a.example.com/v2"; // Same server.
        Assert.Equal(Key, c.Draft.KeyText);
        c.Draft.UrlText = "https://b.example.com/v1";
        Assert.Equal("", c.Draft.KeyText);
    });
    [Fact] public void ASavedKeyGoesToANewAddressOnlyWithConsentAndOnlyOnSave() => Ui.Run(b =>
    {
        var p = ModelPreset.CustomOpenAI;
        b.Settings.SetBaseUrl("https://old.example.com/v1", p); b.Settings.SetRememberedModel("m", p.Id);
        b.Keys.Save(Key, p.Id, Url("https://old.example.com/v1"));
        var c = Open(b, p.Id);
        c.Draft.UrlText = "https://new.example.com/v1";
        c.SyncUrl();
        Assert.False(c.Save());
        Assert.Contains("https://old.example.com", c.SaveError);
        Assert.Equal("https://old.example.com/v1", b.Settings.StoredBaseUrl(p.Id));
        Assert.True(c.Draft.StageAddressConsent(b.Keys.Status(p.Id, Url("https://new.example.com/v1")).SavedFor(), Url("https://new.example.com/v1")));
        Assert.True(b.Keys.HasKey(p.Id, Url("https://old.example.com/v1")));
        Assert.True(c.Save(), c.SaveError);
        Assert.Equal(Key, b.Keys.RequestKey(p.Id, Url("https://new.example.com/v1"), ""));
        Assert.False(b.Keys.HasKey(p.Id, Url("https://old.example.com/v1")));
    });
    [Fact] public void ConsentEndsWhenTheAddressOrTheKeyChanges() => Ui.Run(b =>
    {
        var p = ModelPreset.CustomOpenAI;
        b.Keys.Save(Key, p.Id, Url("https://old.example.com"));
        var c = Open(b, p.Id);
        c.Draft.UrlText = "https://new.example.com"; c.SyncUrl();
        c.Draft.StageAddressConsent(null, Url("https://new.example.com"));
        c.Draft.UrlText = "https://third.example.com";
        Assert.Null(c.Draft.Staged);
        c.Draft.StageRemoval();
        b.Keys.Save("other", p.Id, Url("https://old.example.com"));
        Assert.Null(c.Draft.Staged);
        Assert.True(b.Keys.HasKey(p.Id, Url("https://old.example.com")));
    });
    [Fact] public void RemovingAKeyCanBeUndoneUntilSaved() => Ui.Run(b =>
    {
        b.Keys.Save(Key, "openai", ModelPreset.Openai.BaseURL);
        var c = Open(b, "openai");
        c.Draft.StageRemoval();
        Assert.True(c.Draft.KeyStatus(ModelPreset.Openai, c.DraftSettings).IsAbsent());
        c.Draft.UndoDecision();
        Assert.False(c.HasUnsavedChanges);
        c.Draft.StageRemoval();
        Assert.True(c.Save());
        Assert.Empty(b.Vault.Values);
    });
    [Fact] public void AnInvalidAddressIsNeverSaved() => Ui.Run(b =>
    {
        var c = Open(b, "ollama");
        c.Draft.UrlText = "http://user:pw@nas";
        Assert.False(c.Save());
        Assert.Equal(L10n.Tr("provider.ui.base_url_error"), c.SaveError);
        Assert.Empty(b.Settings.ProviderBaseUrls);
    });
    [Fact] public void TheKeyFieldOffersOnlyWhatHelps() => Ui.Run(_ =>
    {
        KeyBinding a = KeyBinding.Create("x", Url("https://a.example.com"))!, o = KeyBinding.Create("x", Url("https://o.example.com"))!;
        ApiKeyDisplay Say(APIKeyStatus s, StagedKeyDecision? staged = null, bool typed = false, KeyBinding? to = null) => ApiKeyDisplay.Evaluate(s, "x", to ?? a, true, staged, typed);
        Assert.Equal([ApiKeyAction.Remove], Say(KeyStates.Present).Actions);
        Assert.Empty(Say(KeyStates.Absent).Actions);
        Assert.Equal([ApiKeyAction.TryAgain, ApiKeyAction.Remove], Say(KeyStates.Unreadable).Actions);
        var other = Say(KeyStates.OtherAddress(o));
        Assert.Equal([ApiKeyAction.AllowAddress, ApiKeyAction.Remove], other.Actions);
        Assert.Contains("https://o.example.com", other.Detail); Assert.Contains("https://a.example.com", other.Detail);
        Assert.Equal([ApiKeyAction.ClearDraft], Say(KeyStates.Present, typed: true).Actions);
        Assert.Equal([ApiKeyAction.UndoDecision], Say(KeyStates.Present, new StagedKeyDecision.Remove()).Actions);
        Assert.Equal([ApiKeyAction.UndoDecision, ApiKeyAction.Remove], Say(KeyStates.OtherAddress(o), new StagedKeyDecision.AllowAddress(o, a)).Actions);
        Assert.False(ApiKeyDisplay.Evaluate(KeyStates.Absent, "x", null, true).AcceptsKey);
    });

    // ---- Lists and tests

    private static Task List(ProviderCenter c) => c.Draft.ListAsync(c.DraftSettings);
    private static Task Test(ProviderCenter c) => c.Draft.TestAsync(c.DraftSettings);

    [Fact] public void ALocalModelIsUsedOnlyFromItsCurrentList() => Ui.Run(async b =>
    {
        var c = Open(b, "ollama");
        c.SetModel("ollama/gemma3");
        Assert.False(c.CanActivate);
        Assert.False(c.SaveAndUse());
        b.List = (_, _) => Task.FromException<IReadOnlyList<string>>(new ModelListingException("Down"));
        await List(c);
        Assert.Equal((false, "Down"), (c.CanActivate, c.Draft.ListError));
        b.List = (_, _) => Task.FromResult<IReadOnlyList<string>>(["gemma3:latest"]);
        await List(c);
        Assert.True(c.CanActivate);
        c.SetModel("ollama/other");
        Assert.False(c.CanActivate);
        c.SetModel("ollama/gemma3");
        Assert.True(c.SaveAndUse(), c.SaveError);
        Assert.Equal("ollama/gemma3", b.Settings.Model);
    });
    [Fact] public void AListOfAnotherAddressNeverCounts() => Ui.Run(async b =>
    {
        b.List = (_, _) => Task.FromResult<IReadOnlyList<string>>(["m"]);
        var c = Open(b, "ollama");
        c.SetModel("ollama/m");
        await List(c);
        Assert.True(c.CanActivate);
        c.Draft.UrlText = "http://nas:11434";
        Assert.False(c.CanActivate); // Typed, not yet in the draft.
        c.SyncUrl();
        Assert.Empty(c.Draft.Models);
        c.Draft.UrlText = ""; c.SyncUrl();
        Assert.False(c.CanActivate); // Back at the first one: asked again.
        await List(c);
        Assert.True(c.CanActivate);
    });
    [Fact] public void OnlyATestWithTextConfirmsAListedModel() => Ui.Run(async b =>
    {
        b.List = (_, _) => Task.FromResult<IReadOnlyList<string>>(["m"]);
        var c = Open(b, "lmstudio");
        c.SetModel("lmstudio/m");
        await List(c);
        ModelListState State() => c.Draft.Availability(ModelPreset.Lmstudio, c.DraftSettings).State;
        Assert.Equal(ModelListState.Listed, State());
        await Test(c);
        Assert.Equal(ModelListState.Confirmed, State());
        c.SetModel("lmstudio/x"); c.SetModel("lmstudio/m");
        Assert.Equal(ModelListState.Listed, State());
    });
    [Fact] public void CancellingAListIgnoresItsLateAnswer() => Ui.Run(async b =>
    {
        var gate = new Gate<IReadOnlyList<string>>();
        b.List = (_, c) => gate.Wait(c);
        var c = Open(b, "openrouter");
        c.Draft.KeyText = Key;
        var running = List(c);
        await Ui.Settle();
        Assert.True(c.Draft.IsListing);
        c.Draft.CancelList();
        gate.Answer(["late"]);
        await running;
        Assert.Empty(c.Draft.Models);
        Assert.True(c.Draft.ListWasCancelled && gate.Cancel.IsCancellationRequested);
    });
    [Fact] public void TheDraftsKeyIsSentToItsOwnAddressAndSavedNowhere() => Ui.Run(async b =>
    {
        var c = Open(b, "openai");
        c.Draft.KeyText = Key;
        await List(c); await Test(c);
        Assert.Equal((Key, Key), (b.Listed.Single().ApiKey, b.Tested.Single().ApiKey));
        Assert.Equal(ModelPreset.Openai.BaseURL.Host, b.Listed[0].BaseURL.Host);
        Assert.Equal(0, b.Vault.Writes);
        c.Draft.KeyText = Key + "2";
        Assert.Null(c.Draft.TestResult(c.DraftModelName)); // Another key: tested again.
    });
    [Fact] public void ARefusedKeyStopsUseUntilSomethingChanges() => Ui.Run(async b =>
    {
        b.Keys.Save(Key, "openai", ModelPreset.Openai.BaseURL);
        b.List = (_, _) => Task.FromException<IReadOnlyList<string>>(new ModelListingException("No access", ModelListingReason.AccessDenied));
        var c = Open(b, "openai");
        await List(c);
        Assert.False(c.SaveAndUse());
        Assert.Equal("No access", c.SaveError);
        b.List = (_, _) => Task.FromException<IReadOnlyList<string>>(new ModelListingException("Timeout"));
        await List(c);
        Assert.Equal(ModelListingReason.AccessDenied, c.Draft.ListFailure); // A timeout proves nothing.
        await Test(c); // A test that goes through does.
        Assert.True(c.SaveAndUse(), c.SaveError);
    });
    [Fact] public void ServerTextOutsideHyperglidesOwnWordsIsNotShown() => Ui.Run(async b =>
    {
        b.List = (_, _) => Task.FromException<IReadOnlyList<string>>(new HttpRequestException("Bearer " + Key));
        var c = Open(b, "openai");
        c.Draft.KeyText = Key;
        await List(c);
        Assert.DoesNotContain(Key, c.Draft.ListError);
    });
    [Fact] public void ATypedModelIdIsSavedWithTheRest() => Ui.Run(b =>
    {
        b.Keys.Save(Key, "openrouter", ModelPreset.Openrouter.BaseURL);
        var c = Open(b, "openrouter");
        c.Draft.CustomModel = " vendor/new ";
        Assert.True(c.SaveAndUse(), c.SaveError);
        Assert.Equal("openrouter/vendor/new", b.Settings.Model);
    });

    // ---- Accounts

    [Fact] public void AnotherCodexAccountDropsTheListAndTestAndAsksNothing() => Ui.Run(async b =>
    {
        b.SetCodex(CodexAccountStatus.ChatGPT, 1);
        b.List = (_, _) => Task.FromResult<IReadOnlyList<string>>(["gpt-6-sol"]);
        var c = Open(b, "codex");
        await List(c); await Test(c);
        Assert.NotEmpty(c.Draft.Models);
        b.Codex = new(CodexAccountStatus.ChatGPT, 2); // Before any notice.
        Assert.Empty(c.Draft.Models);
        Assert.Null(c.Draft.TestResult(c.DraftModelName));
        b.Access.NotifyAccountChanged();
        await Ui.Settle();
        Assert.Equal((1, 1), (b.Listed.Count, b.Tested.Count));
    });
    [Fact] public void AReplyForAnEarlierAccountNeverComesBack() => Ui.Run(async b =>
    {
        b.SetCodex(CodexAccountStatus.ChatGPT, 1);
        var gate = new Gate<IReadOnlyList<string>>();
        b.List = (_, c) => gate.Wait(c);
        var c = Open(b, "codex");
        var running = List(c);
        await Ui.Settle();
        b.SetCodex(CodexAccountStatus.ChatGPT, 2);
        Assert.Equal(L10n.Tr("provider.account.changed_during_check"), c.Draft.ListError);
        gate.Answer(["late"]);
        await running;
        Assert.Empty(c.Draft.Models);
    });
    [Fact] public void AnUnreadableOpenCodeSignInSendsNothing() => Ui.Run(async b =>
    {
        var c = Open(b, "opencode");
        b.OpenCode = OpenCodeMark.Unknown;
        await List(c); await Test(c);
        Assert.Equal((0, 0), (b.Listed.Count, b.Tested.Count));
        Assert.Equal(L10n.Tr("provider.opencode.account_unverified"), c.Draft.ListError);
    });
    [Fact] public void CodexIsUsedOnlyWithAConfirmedAccount() => Ui.Run(b =>
    {
        var c = Open(b, "codex");
        Assert.False(c.CanActivate);
        b.SetCodex(CodexAccountStatus.SignedOut);
        Assert.False(c.SaveAndUse());
        Assert.Equal(CodexAccountStatus.SignedOut.Title(), c.SaveError);
        b.SetCodex(CodexAccountStatus.ChatGPT, 2);
        Assert.True(c.CanActivate);
        Assert.True(c.SaveAndUse(), c.SaveError);
    });
    [Fact] public void AnEditedCodexDraftIsNeverSavedUnderAnotherAccount() => Ui.Run(b =>
    {
        b.SetCodex(CodexAccountStatus.ChatGPT, 1);
        var c = Open(b, "codex");
        c.SetModel("codex/gpt-6-sol");
        b.SetCodex(CodexAccountStatus.ChatGPT, 2);
        Assert.False(c.SaveAndUse());
        Assert.Equal(L10n.Tr("provider.detail.changed_elsewhere"), c.SaveError);
    });

    // ---- Claude Code

    [Fact] public void ATypedPathRunsOnlyOnRecheck() => Ui.Run(async b =>
    {
        List<string> asked = [];
        b.Claude = (p, _) => { asked.Add(p); return Task.FromResult(Ready); };
        var c = Open(b, "claude");
        await Ui.Settle();
        Assert.Equal([""], asked);
        Assert.True(c.CanActivate);
        c.SetClaudePath(@"D:\x.exe");
        await Ui.Settle();
        Assert.Equal((1, false, true), (asked.Count, c.CanActivate, c.ClaudeStatus.NeedsAskedCheck));
        c.ClaudeStatus.RecheckAsked();
        await Ui.Settle();
        Assert.Equal(@"D:\x.exe", asked[1]);
        Assert.True(c.SaveAndUse(), c.SaveError);
        Assert.Equal(@"D:\x.exe", b.Settings.ClaudePath);
    });
    [Fact] public void LeavingClaudeStopsItsCheckAndTheLateAnswerIsIgnored() => Ui.Run(async b =>
    {
        var gate = new Gate<ClaudeStatus>();
        b.Claude = (_, c) => gate.Wait(c);
        var c = Open(b, "claude");
        await Ui.Settle();
        Assert.True(c.ClaudeStatus.IsChecking);
        c.BackToHub();
        Assert.True(gate.Cancel.IsCancellationRequested);
        gate.Answer(Ready);
        await Ui.Settle();
        Assert.Null(c.ClaudeStatus.Current);
    });
    [Theory]
    [InlineData("2.1.40", "2.1.40")] [InlineData("2.1.40-beta.1", "2.1.40-beta.1")] [InlineData("error: C:\\Users\\x", null)] [InlineData(null, null)]
    public void OnlyARealVersionIsShown(string? printed, string? shown) => Assert.Equal(shown, ClaudeStatusModel.DisplayVersion(new("c", printed)));
    [Fact] public void TheSignInIsNamedByKindOnly()
    {
        Assert.Equal(L10n.Tr("claude.signin.claude_ai"), ClaudeStatusModel.SignInSummary(new("c", AuthMethod: "claude.ai")));
        Assert.Equal(L10n.Tr("claude.signin.api_key"), ClaudeStatusModel.SignInSummary(new("c", AuthMethod: "api_key")));
        Assert.Equal(L10n.Tr("settings.claude.signed_in"), ClaudeStatusModel.SignInSummary(new("c", AuthMethod: "anna@example.com")));
    }

    // ---- Rows and quick choices

    [Fact] public void RowsKeepConfigurationSessionAndHistoryApart() => Ui.Run(b =>
    {
        b.Use("sonnet");
        b.Installed = ["codex"];
        var c = new ProviderCenter(b.Models);
        string Badge(string id) => c.RowStatus(ProviderCatalog.Entry(id)!).Badge;
        Assert.Equal(L10n.Tr("provider.status.active"), Badge("claude"));
        Assert.Equal(L10n.Tr("provider.status.detected"), Badge("codex"));
        Assert.Equal(L10n.Tr("provider.status.needs_key"), Badge("openai"));
        Assert.Equal(L10n.Tr("provider.status.needs_url"), Badge("custom-openai") is var x && x == L10n.Tr("provider.status.needs_url") ? x : Badge(ModelPreset.CustomOpenAI.Id));
        b.Keys.Save(Key, "openai", ModelPreset.Openai.BaseURL);
        Assert.Equal(L10n.Tr("provider.status.configured"), Badge("openai"));
        Assert.Equal(["codex", "openai"], c.OtherConnections.Select(e => e.Id).Order());
        Assert.True(c.Hide("openai"));
        Assert.Equal(L10n.Tr("provider.status.hidden"), Badge("openai"));
        Assert.False(c.Hide("claude"));
        Assert.False(c.Hide("groq")); // Not on the list.
        c.Restore("openai");
        Assert.Equal(L10n.Tr("provider.status.configured"), Badge("openai"));
        b.Vault.Refuses = true;
        b.Keys.Retry("openai", ModelPreset.Openai.BaseURL);
        Assert.Equal(L10n.Tr("provider.status.key_attention"), Badge("openai"));
    });
    [Fact] public void LeavingSettingsEndsOnlyTheirOwnQuickChoice() => Ui.Run(async b =>
    {
        var gate = new Gate<ClaudeStatus>();
        b.Claude = (_, c) => gate.Wait(c);
        var c = new ProviderCenter(b.Models);
        var mine = c.SelectAsync("opus");
        await Ui.Settle();
        c.CleanupOnClose();
        Assert.Null(b.Models.CheckingModelId);
        Assert.True(gate.Cancel.IsCancellationRequested);
        gate.Answer(Ready);
        Assert.Null(await mine);
        Assert.Equal("sonnet", b.Settings.Model);
        gate = new();
        var bar = b.Models.SelectAsync("opus");
        await Ui.Settle();
        c.CleanupOnClose();
        Assert.Equal("opus", b.Models.CheckingModelId);
        gate.Answer(Ready);
        Assert.Null(await bar);
    });
}
