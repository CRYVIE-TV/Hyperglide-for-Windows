using System.Text.RegularExpressions;
namespace Hyperglide.Settings;

/// <summary>Claude Code's status for the path being edited. A result belongs to the path it was checked for. Recheck is a check
/// nobody asked for and runs only for the saved path; a path just typed waits for RecheckAsked.</summary>
internal sealed partial class ClaudeStatusModel(Func<string, CancellationToken, Task<ClaudeStatus>> check)
{
    private CancellationTokenSource? running;
    private string checkingPath = "";
    private ClaudeStatus? result;
    private string? checkedPath;

    public Func<string> CurrentPath { get; set; } = () => "";
    public Func<string, bool> MayCheckWithoutAsking { get; set; } = _ => true;
    public event Action? Changed;
    public bool IsChecking => running is not null;
    public ClaudeStatus? Current => StatusFor(CurrentPath());
    public ClaudeStatus? StatusFor(string path) => checkedPath == path.Trim() ? result : null;
    public bool IsReadyFor(string path) => !IsChecking && StatusFor(path) is { IsInstalled: true, LoggedIn: true };
    /// <summary>Only the button will check the path typed.</summary>
    public bool NeedsAskedCheck => !IsChecking && Current is null && !MayCheckWithoutAsking(CurrentPath().Trim());

    public void Recheck() { if (MayCheckWithoutAsking(CurrentPath().Trim())) _ = RunAsync(); }
    public void RecheckAsked() => _ = RunAsync();

    internal async Task RunAsync()
    {
        Reset();
        var mine = running = new();
        var path = checkingPath = CurrentPath().Trim();
        Changed?.Invoke();
        await Task.Yield();
        ClaudeStatus? answer = null;
        if (running == mine && CurrentPath().Trim() == path)
            try { answer = await check(path, mine.Token); }
            catch (OperationCanceledException) { }
        if (running != mine) return;
        running = null;
        // Kept only while the path being edited is still the one it is about.
        if (answer is not null && CurrentPath().Trim() == path) (result, checkedPath) = (answer, path);
        Changed?.Invoke();
    }
    public void PathChanged()
    {
        var path = CurrentPath().Trim();
        if (IsChecking ? checkingPath == path : checkedPath == path) return;
        Reset();
    }
    public void CancelCheck() { if (IsChecking) Reset(); }
    public void Reset()
    {
        if (running is null && result is null && checkedPath is null) return;
        var was = running;
        (running, result, checkedPath) = (null, null, null);
        was?.Cancel();
        Changed?.Invoke();
    }

    [GeneratedRegex(@"^\d+(\.\d+){0,3}([-+][0-9A-Za-z.]{1,16})?$")] private static partial Regex VersionPattern();
    /// <summary>Digits and dots with a short suffix, never other text the program printed.</summary>
    public static string? DisplayVersion(ClaudeStatus s) => s.Version is { Length: <= 32 } v && VersionPattern().IsMatch(v) ? v : null;
    /// <summary>A known kind of sign-in only, never a name the program reported.</summary>
    public static string SignInSummary(ClaudeStatus s)
    {
        var m = (s.AuthMethod ?? "").ToLowerInvariant();
        return L10n.Tr(m.Contains("claude.ai") || m.Contains("claudeai") || m.Contains("oauth") || m.Contains("subscription") ? "claude.signin.claude_ai"
            : m.Contains("api") ? "claude.signin.api_key" : m.Contains("console") ? "claude.signin.console" : "settings.claude.signed_in");
    }
}
