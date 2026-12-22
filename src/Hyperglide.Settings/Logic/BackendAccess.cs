using Hyperglide.Backends;
namespace Hyperglide.Settings;

/// <summary>Codex's account at one moment: which one, by the tracker's revision, and whether ChatGPT was confirmed.</summary>
public readonly record struct CodexMark(ulong Revision, bool SignedIn)
{
    /// <summary>Whether what was learned under this mark still holds now. The first account read in this run is no change.
    /// failed: a check that ended without an account also stands for the sign-out it saw itself.</summary>
    public bool Continues(CodexMark now, bool failed = false)
    {
        if (now.Revision == Revision && (now.SignedIn == SignedIn || !SignedIn)) return true;
        if (Revision == 0 && now.Revision == 1 && !SignedIn) return true;
        return failed && SignedIn && !now.SignedIn && (now.Revision == Revision || now.Revision == Revision + 1);
    }
}

/// <summary>OpenCode's sign-in file at one moment. Unknown = it can't be read, so nothing can be said about the account.</summary>
public sealed record OpenCodeMark(object? Value)
{
    public static readonly OpenCodeMark Unknown = new((object?)null);
    public bool IsKnown => Value is not null;
}

public static class CodexStatusRules
{
    public static bool IsChatGpt(this CodexAccountStatus? s) => s?.Kind == CodexAccountStatusKind.ChatGPT;
    public static bool IsUnavailable(this CodexAccountStatus? s) => s?.Kind == CodexAccountStatusKind.Unavailable;
    public static string Title(this CodexAccountStatus s) => CodexAccountDisplay.Status(s).Title;
}

/// <summary>What Settings asks of the command-line programs and servers. Tests and previews replace the parts they need; Live is
/// the real one. AccountChanged comes on the thread that made it.</summary>
public sealed class BackendAccess
{
    public required Func<string, CancellationToken, Task<ClaudeStatus>> ClaudeStatus { get; init; }
    /// <summary>true: the user asked to check again, so the session may be renewed. false: a quick choice, or merely showing it.</summary>
    public required Func<bool, CancellationToken, Task<CodexAccountStatus>> CodexCheck { get; init; }
    /// <summary>The account the user agreed to replace, whether the session is in use, "the browser opened".</summary>
    public required Func<CodexAccountStatus?, Func<bool>, Action, CancellationToken, Task<CodexLoginOutcome>> CodexSignIn { get; init; }
    public required Func<CodexAccountSnapshot> CodexAccount { get; init; }
    public required Func<OpenCodeMark> OpenCodeSignIn { get; init; }
    public required Func<HTTPModelConfig, Uri?, CancellationToken, Task<IReadOnlyList<string>>> ListModels { get; init; }
    public required Func<HTTPModelConfig, CancellationToken, Task<ModelConnectionTest>> Test { get; init; }
    /// <summary>By files only; starts nothing.</summary>
    public required Func<string, bool> CliInstalled { get; init; }
    public event Action? AccountChanged;
    public void NotifyAccountChanged() => AccountChanged?.Invoke();

    public CodexAccountStatus? CodexStatus() => CodexAccount().Status;
    public CodexMark CodexMark() => CodexAccount() is var a ? new(a.AccountRevision, a.Status.IsChatGpt()) : default;

    public static BackendAccess Live(AppSettings settings)
    {
        var ui = SynchronizationContext.Current;
        Dictionary<string, (bool Found, long At)> found = [];
        var access = new BackendAccess
        {
            ClaudeStatus = (path, cancel) => ClaudeCLI.StatusAsync(path, exactPath: path.Length > 0, cancel),
            CodexCheck = (renew, cancel) => renew ? CodexAccountCheck.RunAsync(true, cancel) : CodexAccountCheck.ForQuickSelectionAsync(cancel),
            CodexSignIn = (replacing, inUse, opened, cancel) => CodexLogin.RunAsync(address => Task.FromResult(OpenBrowser(address)), opened, replacing, inUse, cancel),
            CodexAccount = () => CodexAccountTracker.Shared.Snapshot,
            OpenCodeSignIn = () => OpenCodeCLI.CurrentSignInMark() is { IsUnknown: false } m ? new(m) : OpenCodeMark.Unknown,
            ListModels = (config, address, cancel) => config.Backend == ModelBackend.OpenCode ? OpenCodeCLI.ListModelsAsync(cancel) : HTTPModelSession.ListModelsAsync(config, address, cancel: cancel),
            Test = (config, cancel) => HTTPModelSession.TestConnectionAsync(config, cancel: cancel),
            CliInstalled = id =>
            {
                // Lists ask on every refresh; looking through PATH takes a moment.
                if (found.TryGetValue(id, out var known) && Environment.TickCount64 - known.At < 5000) return known.Found;
                bool now = id == ProviderSettings.Claude ? ClaudeCLI.Locate(settings.ClaudePath) is not null : id == ModelPreset.Codex.Id ? CodexAppServer.Locate(settings.CodexPath) is not null
                    : id == ModelPreset.Opencode.Id && OpenCodeCLI.IsInstalled;
                found[id] = (now, Environment.TickCount64);
                return now;
            },
        };
        CodexAccountTracker.Shared.Changed += () => { if (ui is null) access.NotifyAccountChanged(); else ui.Post(_ => access.NotifyAccountChanged(), null); };
        return access;
    }
    private static bool OpenBrowser(Uri address)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose(); return true; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>The listed name of a model, or null. OpenCode's own models may come without their provider.</summary>
    public static string? ListedModel(ModelPreset p, string model, IEnumerable<string> names)
    {
        var id = model.Trim();
        if (id.Length == 0) return null;
        return p.Backend == ModelBackend.OpenCode ? names.FirstOrDefault(n => ModelKey(p, n) == ModelKey(p, id)) : p.ListedModel(id, names);
    }
    /// <summary>Two names with one key are one model.</summary>
    internal static string ModelKey(ModelPreset p, string model) => p.Backend switch
    {
        ModelBackend.OpenCode => model.Contains('/') ? model.Trim() : $"{OpenCodeCLI.DefaultProvider}/{model.Trim()}",
        ModelBackend.Ollama => ModelPreset.OllamaModelKey(model.Trim()),
        _ => model.Trim(),
    };
}
