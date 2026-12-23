using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
namespace Hyperglide.Backends;

public enum ClaudeSessionErrorKind
{
    CliNotFound, LaunchFailed, NotRunning,
    /// <summary>The conversation was held with an account that isn't, or may not be, the current one: nothing was sent.</summary>
    AccountChanged,
}

public sealed class ClaudeSessionException(ClaudeSessionErrorKind kind, string? reason = null) : UserFacingException
{
    public ClaudeSessionErrorKind Kind => kind;
    public override string Message => kind switch
    {
        ClaudeSessionErrorKind.AccountChanged => ConnectionIdentities.ChangedMessage,
        ClaudeSessionErrorKind.CliNotFound => L10n.Tr("claude.error.cli_not_found"),
        ClaudeSessionErrorKind.LaunchFailed => L10n.Format("claude.error.launch_failed", reason),
        _ => L10n.Tr("claude.error.not_running"),
    };
}

/// <summary>The Claude Code backend: a long-lived claude -p --input-format stream-json process, plus (optionally) a pre-warmed
/// standby so that starting a new conversation costs no CLI startup time. UI thread only; reading, decoding and writing
/// happen in the background.</summary>
public sealed class ClaudeSession : IModelSession
{
    public Action<ModelEvent>? EventHandler { get; set; }
    public Action<string?>? TerminationHandler { get; set; }
    public bool IsRunning => active?.Process.IsRunning == true;

    private readonly UiContext ui = new();
    private readonly Func<ModelLaunchConfig?> configProvider;
    /// <summary>Whom Claude Code is signed in as now. Each process keeps what it was when it was launched.</summary>
    private readonly Func<ClaudeAccountMark> readAccount;
    private readonly bool prewarmStandby;
    private readonly TimeSpan standbyDelayAfterInit, standbyDelayAfterPromotion;
    private Child? active, standby;
    private CancellationTokenSource? standbyLaunch;

    private sealed class Child(ModelLaunchConfig config, ClaudeAccountMark account)
    {
        public readonly ModelLaunchConfig Config = config;
        public readonly ClaudeAccountMark Account = account;
        public ChildProcess Process = null!;
        public ModelEvent.Initialized? Init;
        /// <summary>A message was sent to it.</summary>
        public bool HasMessages;
        /// <summary>It died as the active process and was replaced before its exit was delivered.</summary>
        public bool ExitUnreported;
    }

    /// <param name="configProvider">Called whenever a process must be launched (ClaudeCLI.MakeLaunchConfig); null means no CLI.</param>
    /// <param name="prewarmStandby">Keep a spare process running so Restart is instant.</param>
    public ClaudeSession(Func<ModelLaunchConfig?> configProvider, bool prewarmStandby = true)
        : this(configProvider, new ClaudeAccountReader().Read, prewarmStandby, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(1500)) { }

    internal ClaudeSession(Func<ModelLaunchConfig?> configProvider, Func<ClaudeAccountMark> readAccount, bool prewarmStandby, TimeSpan standbyDelayAfterInit, TimeSpan standbyDelayAfterPromotion)
    {
        (this.configProvider, this.readAccount, this.prewarmStandby) = (configProvider, readAccount, prewarmStandby);
        (this.standbyDelayAfterInit, this.standbyDelayAfterPromotion) = (standbyDelayAfterInit, standbyDelayAfterPromotion);
    }

    internal int? ActivePid => active?.Process.Id;
    internal int? StandbyPid => standby?.Process.Id;
    internal bool StandbyIsInitialized => standby?.Init is not null;

    public void Start()
    {
        if (active is not null)
        {
            if (IsRunning) return;
            active.ExitUnreported = true;
            active = null;
        }
        Activate(configProvider() ?? throw new ClaudeSessionException(ClaudeSessionErrorKind.CliNotFound));
    }

    public void Send(string text, byte[]? imageJpeg, MessagePriority? priority)
    {
        // Before Start(): a process that died must not be replaced by one of another account for this message.
        if (AccountMayHaveChanged) throw new ClaudeSessionException(ClaudeSessionErrorKind.AccountChanged);
        // Nor by any other: the conversation died with it. Its exit is reported on its own.
        if (active is { HasMessages: true } && !IsRunning) throw new ClaudeSessionException(ClaudeSessionErrorKind.NotRunning);
        Start();
        active!.HasMessages = true;
        active.Process.Write(() => Encoding.UTF8.GetBytes(ClaudeStreamEncoder.UserMessage(text, imageJpeg, priority)));
    }

    public void Interrupt()
    {
        if (IsRunning) active!.Process.Write(Encoding.UTF8.GetBytes(ClaudeStreamEncoder.Interrupt($"glide-interrupt-{Guid.NewGuid()}")));
    }

    public void Restart(ModelLaunchConfig? config)
    {
        var wanted = config ?? configProvider() ?? throw new ClaudeSessionException(ClaudeSessionErrorKind.CliNotFound);
        var old = active;
        active = null;
        // The old process is retired only after its replacement is up, so the swap is as quick as possible.
        try { Activate(wanted); } finally { Retire(old); }
    }

    public void Shutdown()
    {
        standbyLaunch?.Cancel();
        standbyLaunch = null;
        var (a, s) = (active, standby);
        active = standby = null;
        Retire(a);
        Retire(s);
    }

    /// <summary>The end of its input ends the CLI; one that is still there after a second is killed.</summary>
    private static void Retire(Child? child) => child?.Process.End(TimeSpan.FromSeconds(1));

    /// <summary>The process reads Claude Code's sign-in again by itself, so a conversation can end up with another account.</summary>
    public bool AccountHasChanged => active is not null && active.Account != readAccount();

    /// <summary>Also true once something was sent while no account is known.</summary>
    public bool AccountMayHaveChanged => active is { } a && readAccount() is var now && (now != a.Account || (now == ClaudeAccountMark.Unknown && a.HasMessages));

    // ---- Processes

    /// <summary>Promotes a matching standby (instant) or launches anew. A standby launched under another account, or one nobody can
    /// tell, is never promoted.</summary>
    private void Activate(ModelLaunchConfig config)
    {
        standbyLaunch?.Cancel();
        standbyLaunch = null;
        var spare = standby;
        standby = null;
        if (spare is not null && spare.Process.IsRunning && spare.Config == config && spare.Account != ClaudeAccountMark.Unknown && spare.Account == readAccount())
        {
            active = spare;
            BackendLog.Info($"Promoted standby claude (pid {spare.Process.Id})");
            // Its init was swallowed while it was a standby. Not from inside this call, and only if it is still the active one.
            if (spare.Init is { } init) ui.Post(() => { if (active == spare) EventHandler?.Invoke(init); });
            // Don't let the next spare compete with the first turn of the promoted one.
            ScheduleStandby(standbyDelayAfterPromotion);
            return;
        }
        Retire(spare);
        active = Launch(config); // The next standby is scheduled once it reports system/init.
    }

    private Child Launch(ModelLaunchConfig config)
    {
        if (CliCommand.Resolve(config.ExecutablePath) is not { } command) throw new ClaudeSessionException(ClaudeSessionErrorKind.LaunchFailed, config.ExecutablePath);
        // The account is read before the launch: a sign-in while the process starts counts as a change.
        var child = new Child(config, readAccount());
        var splitter = new LineSplitter(keepEmpty: false);
        var started = new TaskCompletionSource<ChildProcess>();
        void Deliver(IEnumerable<string> lines)
        {
            var events = lines.Select(ClaudeStreamDecoder.Decode).OfType<ModelEvent>().ToList();
            // We run without tools, so nothing should ask; decline at once so the CLI never waits.
            foreach (var r in events.OfType<ModelEvent.ControlRequest>())
                started.Task.Result.Write(Encoding.UTF8.GetBytes(ClaudeStreamEncoder.ControlError(r.RequestId, $"Hyperglide doesn't support {(r.Subtype.Length == 0 ? "this request" : r.Subtype)}")));
            if (events.Count > 0) ui.Post(() => Receive(events, child));
        }
        try
        {
            child.Process = new ChildProcess(command, config.Arguments(ClaudeLaunch.NeedsPromptFile(config.SystemPrompt) ? PromptFile(config.SystemPrompt) : null),
                ClaudeEnvironment.Sanitized(ProcessEnvironment.Current()), config.WorkingDirectory, chunk => Deliver(splitter.Push(chunk.Span)), keepErrors: true);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new ClaudeSessionException(ClaudeSessionErrorKind.LaunchFailed, e.Message);
        }
        started.SetResult(child.Process);
        // After everything it wrote was delivered.
        _ = child.Process.Exited.ContinueWith(exit =>
        {
            if (splitter.Finish() is { } last) Deliver([last]);
            var tail = child.Process.ErrorTail.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).TakeLast(40).ToList();
            ui.Post(() => ProcessExited(child, exit.Result, tail.Count == 0 ? null : string.Join('\n', tail)));
        }, TaskScheduler.Default);
        BackendLog.Info($"Launched claude (pid {child.Process.Id}, model {config.Model})");
        return child;
    }

    /// <summary>One file per prompt, named after its content, so a running process never sees it change.</summary>
    private static string PromptFile(string prompt)
    {
        var bytes = Encoding.UTF8.GetBytes(prompt);
        var folder = WorkFolders.Create("prompts");
        var file = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(bytes))[..32] + ".txt");
        if (File.Exists(file)) return file;
        foreach (var old in Directory.GetFiles(folder))
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(old) > TimeSpan.FromDays(1)) try { File.Delete(old); } catch (IOException) { }
        var draft = file + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(draft, bytes);
        FileRetry.Replace(draft, file);
        return file;
    }

    private void ScheduleStandby(TimeSpan delay)
    {
        if (!prewarmStandby) return;
        standbyLaunch?.Cancel();
        var mine = standbyLaunch = new();
        ui.PostAfter(delay, mine.Token, () =>
        {
            standbyLaunch = null;
            // One of an unknown account could never be promoted.
            if (standby is not null || !IsRunning || readAccount() == ClaudeAccountMark.Unknown) return;
            try { standby = Launch(active!.Config); }
            catch (ClaudeSessionException) { BackendLog.Info("Couldn't launch a standby claude"); }
        });
    }

    private void Receive(List<ModelEvent> events, Child from)
    {
        foreach (var e in events)
        {
            if (from == active)
            {
                if (e is ModelEvent.Initialized init)
                {
                    from.Init = init;
                    if (standby is null && standbyLaunch is null) ScheduleStandby(standbyDelayAfterInit);
                }
                EventHandler?.Invoke(e); // It may restart or shut down the session; re-checked for every event.
            }
            else if (from == standby) { if (e is ModelEvent.Initialized init) from.Init = init; } // Never forwarded.
            else return;
        }
    }

    private void ProcessExited(Child child, int status, string? errors)
    {
        if (child == active || child.ExitUnreported)
        {
            if (child == active) active = null;
            child.ExitUnreported = false;
            BackendLog.Info($"claude (pid {child.Process.Id}) exited unexpectedly, status {status}");
            TerminationHandler?.Invoke(errors);
        }
        else if (child == standby) standby = null;
    }
}
