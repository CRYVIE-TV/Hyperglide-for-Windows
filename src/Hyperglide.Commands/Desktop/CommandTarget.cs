namespace Hyperglide.Commands;

/// <summary>Where the user worked when they gave a command: the app in front, its window, the focused element and whether something
/// was selected. Identity only, never the text of another app. It belongs to one command, not to the bar.</summary>
public sealed record CommandTarget(int Pid)
{
    public string? AppId { get; init; }
    public string? WindowClass { get; init; }
    public nint? Window { get; init; }
    /// <summary>Equal for the same element.</summary>
    public object? Element { get; init; }
    /// <summary>Only for T3 Code: its window, document and message field, as far as T3 told them then.</summary>
    public T3Recipient? T3 { get; init; }

    /// <summary>T3 Code was in front: a paste goes only into its empty message field.</summary>
    public bool IsT3 => T3 is not null || T3Apps.IsT3(AppId);
    internal bool IsTerminal => FrontApp.IsTerminalApp(AppId, WindowClass);

    /// <summary>recipient is the process, window and document of T3 Code of this place. Null when either side doesn't know one of
    /// them: then nothing may be written.</summary>
    public bool? IsSameT3(T3Recipient recipient)
    {
        if (Pid != recipient.Pid) return false;
        if (Window is not { } window || recipient.Window is not { } current || string.IsNullOrEmpty(T3?.DocumentId) || string.IsNullOrEmpty(recipient.DocumentId)) return null;
        return window == current && T3.DocumentId == recipient.DocumentId;
    }
}

/// <summary>One reading of the target, finished in the background. Whoever took the command holds it, so a late answer reaches that
/// command and no other. A command starts at once, and the step that needs the target waits for the value.</summary>
public sealed class CommandTargetReading
{
    private readonly Task<CommandTarget?> task;
    public CommandTargetReading(Func<CommandTarget?> read) => task = Task.Run(read);
    public CommandTargetReading(Task<CommandTarget?> read) => task = read;

    public Task<CommandTarget?> Value => task;
    /// <summary>Null when it isn't there within limit.</summary>
    public async Task<CommandTarget?> ValueAsync(TimeSpan limit, CancellationToken cancel = default)
    {
        await Task.WhenAny(task, Task.Delay(limit, cancel));
        cancel.ThrowIfCancellationRequested();
        return task.IsCompletedSuccessfully ? task.Result : null;
    }
}

/// <summary>Hands out the readings, and keeps one only while a command may still need it: the bar's while it has the keyboard, the
/// held key's until it listens. An older reading is never used instead of a newer one that found nothing. UI thread.</summary>
public sealed class CommandTargetTracker(Func<bool> barHasKeyboard, Func<CommandTargetReading?>? read = null)
{
    private readonly Func<CommandTargetReading?> read = read ?? CommandTargetReader.Read;
    private CommandTargetReading? bar, tap;
    private (long Session, CommandTargetReading? Reading)? hold;

    /// <summary>Call right before the bar takes the keyboard: afterwards the app in front no longer says where the user was.</summary>
    public void BarWillTakeKeyboard()
    {
        bar = tap ?? read();
        tap = null;
    }
    /// <summary>The keyboard went back, or never came.</summary>
    public void BarLostKeyboard() => bar = null;

    /// <summary>The target of a command given now. While the bar has the keyboard it is the one read before that.</summary>
    public CommandTargetReading? Target() => barHasKeyboard() ? bar : read();

    /// <summary>The main shortcut was pressed; session tells this press from others.</summary>
    public void HoldBegan(long session) => hold = (session, Target());
    /// <summary>The hold listens: its utterance takes the reading over. Null for any other session.</summary>
    public CommandTargetReading? TakeHold(long session)
    {
        if (hold is not { } h || h.Session != session) return null;
        hold = null;
        return h.Reading;
    }
    /// <summary>A tap (opensBar, followed by TapEnded), a cancelled hold or one that failed to listen.</summary>
    public void HoldEnded(bool opensBar = false)
    {
        tap = opensBar ? hold?.Reading : null;
        hold = null;
    }
    public void TapEnded() => tap = null;
}

/// <summary>Reads the target from Windows. It activates nothing and reads no text, except whether T3 Code's message field is empty.</summary>
public static class CommandTargetReader
{
    /// <summary>Notes the app in front and reads the rest in the background. Null when no other app is in front.</summary>
    public static CommandTargetReading? Read() => Desktop.Front() is { HasKeyboard: true } app ? new(() => Complete(app)) : null;

    private static readonly TimeSpan TotalLimit = TimeSpan.FromSeconds(1);

    /// <summary>The focused element first: the bar may be about to take the keyboard. After the limit no further question is asked,
    /// and what is known by then has to do.</summary>
    private static CommandTarget Complete(FrontApp app)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        bool MayAsk() => started.Elapsed < TotalLimit;
        var element = Desktop.Focused(app);
        var target = new CommandTarget(app.Pid) { AppId = app.AppId, WindowClass = app.WindowClass, Window = app.Window, Element = element };
        if (!target.IsT3 || !MayAsk()) return target;
        return target with { T3 = LiveT3Environment.Identify(app, element, MayAsk) };
    }
}
