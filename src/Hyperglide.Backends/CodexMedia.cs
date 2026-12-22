using System.Text;
namespace Hyperglide.Backends;

/// <summary>The Codex account a clip was started under: it is sent to that account only. Only the tracker's revision.</summary>
public sealed record CodexAccountBinding(ulong Revision);

/// <summary>Describes a recorded clip (its frames and its sound) with GPT-6.3 Astra through the local Codex CLI. Description only:
/// the reply is plain text for the user, never commands. No history, nothing kept after the call.</summary>
public static class CodexMedia
{
    /// <summary>The model that reads images and audio together.</summary>
    public const string Model = "gpt-6.3-astra";
    public const int MaxFrames = 120;
    /// <summary>Frames and audio together (they travel base64-encoded in one message).</summary>
    public const int MaxTotalBytes = 48 * 1024 * 1024;
    public const string DefaultEffort = "low";

    internal const string Instructions =
        "You analyze a short recording of a Windows screen for the user: JPEG frames in time order and the clip's audio. "
        + "Describe what happens on screen and what is said, factually and concisely, answering the user's request. "
        + "This is description only: never write commands or instructions for a computer, never claim to take any "
        + "action, and never use tools.";

    /// <summary>The account a clip may be bound to under a snapshot: null unless Codex confirmed a ChatGPT account and said whose it is.</summary>
    public static CodexAccountBinding? AccountBinding(CodexAccountSnapshot s) =>
        s.Status == CodexAccountStatus.ChatGPT && s.AccountRevision > 0 && s.Continuity is CodexAccountContinuity.First or CodexAccountContinuity.Same or CodexAccountContinuity.Changed
            ? new(s.AccountRevision) : null;

    /// <summary>Read at the moment a clip starts.</summary>
    public static CodexAccountBinding? CurrentAccountBinding() => AccountBinding(CodexAccountTracker.Shared.Snapshot);

    /// <summary>What to tell the user when AccountBinding gives none.</summary>
    public static string AccountRefusal(CodexAccountSnapshot s)
    {
        if (s.Status?.Kind == CodexAccountStatusKind.ChatGPT) return L10n.Tr("provider.account.changed_during_check");
        var display = s.Status is { } status ? CodexAccountDisplay.Status(status) : CodexAccountDisplay.NotChecked;
        return $"{display.Title}. {display.Detail}";
    }

    /// <summary>Sends the prompt, the frames (JPEG, in order) and the sound (a WAV file; empty for none) and returns the
    /// description. Throws CodexException. With account, fails with AccountChanged before anything is sent when Codex has another
    /// account, none, or one it can't confirm; with AccountChangedDuringTurn when that is learned while the clip was out.</summary>
    public static Task<string> AnalyzeAsync(string prompt, IReadOnlyList<byte[]> frames, byte[] audioWav, string effort = DefaultEffort,
        CodexAccountBinding? account = null, CancellationToken cancel = default) =>
        Task.Run(() => AnalyzeAsync(prompt, frames, audioWav, effort, account, CodexTransport.Launcher, CodexAccountTracker.Shared, cancel), cancel);

    internal static async Task<string> AnalyzeAsync(string prompt, IReadOnlyList<byte[]> frames, byte[] audioWav, string effort, CodexAccountBinding? account,
        ICodexLauncher launcher, CodexAccountTracker tracker, CancellationToken cancel = default, TimeSpan? idleTimeout = null, TimeSpan? totalTimeout = null)
    {
        var request = new CodexTurnRequest(Model, Instructions, InputFor(prompt, frames, audioWav))
        {
            Effort = string.IsNullOrWhiteSpace(effort) ? DefaultEffort : effort.Trim(), IdleTimeout = idleTimeout ?? TimeSpan.FromSeconds(90),
            TotalTimeout = totalTimeout ?? TimeSpan.FromSeconds(300), ExpectedAccountRevision = account?.Revision,
        };
        // An account that already changed since the clip started gets no process at all.
        if (account is not null && AccountBinding(tracker.Snapshot) != account) throw new CodexException(CodexFailureKind.AccountChanged);
        var reply = new StringBuilder();
        await CodexTransport.RunTurnAsync(request, launcher, tracker, e => { if (e is HTTPStreamEvent.Text t) reply.Append(t.Value); }, cancel).ConfigureAwait(false);
        // A description that comes back after the account changed, ended or became uncertain belongs to nobody.
        if (account is not null && AccountBinding(tracker.Snapshot) != account) throw new CodexException(CodexFailureKind.AccountChangedDuringTurn);
        var text = reply.ToString().Trim();
        return text.Length > 0 ? text : throw new CodexException(CodexFailureKind.EmptyReply);
    }

    /// <summary>The request, then each frame after a "Frame i of n" label, then the audio.</summary>
    internal static List<CodexInput> InputFor(string prompt, IReadOnlyList<byte[]> frames, byte[] audioWav)
    {
        static CodexException Invalid(string reason) => new(CodexFailureKind.InvalidMedia, reason);
        bool hasAudio = audioWav.Length > 0;
        if (frames.Count == 0 && !hasAudio) throw Invalid("no frames and no audio");
        if (frames.Count > MaxFrames) throw Invalid($"more than {MaxFrames} frames");
        for (int i = 0; i < frames.Count; i++) if (!IsJpeg(frames[i])) throw Invalid($"frame {i + 1} isn't a JPEG image");
        if (hasAudio && !IsWav(audioWav)) throw Invalid("the audio isn't a WAV file");
        if (frames.Sum(f => (long)f.Length) + audioWav.Length > MaxTotalBytes) throw Invalid($"the clip is larger than {MaxTotalBytes / 1024 / 1024} MB");

        List<string> contents = [];
        if (frames.Count > 0) contents.Add($"{frames.Count} frame{(frames.Count == 1 ? "" : "s")} in time order");
        if (hasAudio) contents.Add("the clip's audio");
        List<CodexInput> input = [new CodexInput.Text((string.IsNullOrWhiteSpace(prompt) ? "Describe this clip." : prompt.Trim()) + $"\n\nAttached: {string.Join(", then ", contents)}.")];
        for (int i = 0; i < frames.Count; i++) input.AddRange([new CodexInput.Text($"Frame {i + 1} of {frames.Count}"), new CodexInput.Jpeg(frames[i])]);
        if (hasAudio) input.Add(new CodexInput.Wav(audioWav));
        return input;
    }

    internal static bool IsJpeg(byte[] d) => d is [0xFF, 0xD8, 0xFF, _, ..];
    internal static bool IsWav(byte[] d) => d.Length > 12 && d.AsSpan(0, 4).SequenceEqual("RIFF"u8) && d.AsSpan(8, 4).SequenceEqual("WAVE"u8);
}
