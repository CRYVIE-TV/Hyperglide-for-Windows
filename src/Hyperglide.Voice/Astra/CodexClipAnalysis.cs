using Hyperglide.Backends;
namespace Hyperglide.Voice;

/// <summary>Sends clips to GPT-6.3 Astra through the local Codex CLI and the user's ChatGPT sign-in.</summary>
public static class CodexClipAnalysis
{
    /// <summary>For <see cref="AstraClips"/>: each press is bound to the Codex account confirmed at that moment, without any
    /// request. No confirmed account refuses the press: nothing is captured.</summary>
    /// <param name="effort">Astra's reasoning level as the bar shows it, read when the clip is sent.</param>
    public static Func<AnalyzeClip> For(AppSettings settings, Func<string>? effort = null) => For(effort ?? (() => Effort(settings)), () => CodexAccountTracker.Shared.Snapshot,
        (account, prompt, clip, level, cancel) => CodexMedia.AnalyzeAsync(prompt, clip.Frames, clip.AudioWav, level, account, cancel));

    internal delegate Task<string> Send(CodexAccountBinding account, string prompt, AstraClip clip, string effort, CancellationToken cancel);

    internal static Func<AnalyzeClip> For(Func<string> effort, Func<CodexAccountSnapshot> account, Send send) => () =>
    {
        var snapshot = account();
        var binding = CodexMedia.AccountBinding(snapshot) ?? throw new ClipBlockedException(Refusal(snapshot));
        return (prompt, clip, cancel) => send(binding, prompt, clip, effort(), cancel);
    };

    internal static string Effort(AppSettings settings) =>
        settings.CodexEfforts.GetValueOrDefault(CodexMedia.Model) is { Length: > 0 } effort ? effort : CodexMedia.DefaultEffort;

    /// <summary>In the words the AI settings use. A ChatGPT account Codex couldn't name may be another one.</summary>
    internal static string Refusal(CodexAccountSnapshot snapshot)
    {
        if (snapshot.Status == CodexAccountStatus.ChatGPT) return L10n.Tr("provider.account.changed_during_check");
        var display = snapshot.Status is { } status ? CodexAccountDisplay.Status(status) : CodexAccountDisplay.NotChecked;
        return $"{display.Title}. {display.Detail}";
    }
}
