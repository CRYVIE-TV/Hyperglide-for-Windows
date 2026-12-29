using System.Globalization;
using Hyperglide.Assistant.Care;
using Hyperglide.Core;
using Hyperglide.Mail;
namespace Hyperglide.Assistant.Tools;

/// <summary>Files, calendar, phone and direct connections. Each is switched on by the user; what isn't is never named to the model.</summary>
public sealed partial class ToolsFeature : AssistantFeature
{
    private readonly FeatureStore<ToolsData> store;
    private readonly FileDesk desk;
    private readonly ConnectionCaller caller;
    private readonly CancellationTokenSource gone = new();
    private IReadOnlyList<AssistantTool>? tools;
    /// <summary>What the last question was about. Only that may be done, and only once.</summary>
    private (string Tool, string[] Arguments, object Target)? asked;
    private bool disposed;

    public ToolsFeature(IAssistantHost host) : this(host, new FileDesk(new PcCare()), new ConnectionCaller()) { }
    internal ToolsFeature(IAssistantHost host, FileDesk desk, ConnectionCaller caller) : base(host) => (this.desk, this.caller, store) = (desk, caller, host.Store<ToolsData>("tools"));
    private ToolsData Data => store.Value;

    public override IReadOnlyList<AssistantTool> Tools => tools ??= [.. FileTools, .. CalendarTools, .. PhoneTools, .. ConnectionTools];

    // ---- Kinds of tools

    private static AssistantTool Reading(string name, string usage, Func<bool> isOn, Func<IReadOnlyList<string>, CancellationToken, Task<string>> run) => new(name, usage, ToolKind.Read, run) { IsOn = isOn };
    /// <param name="ask">Gives exactly what will be done, and the question; null: none is needed, for the user can take it back.</param>
    private AssistantTool Changing<T>(string name, string usage, ToolKind kind, Func<bool> isOn, Func<IReadOnlyList<string>, (string? Question, T Target)> ask, Func<T, CancellationToken, Task<string>> run) where T : class => new(name, usage, kind, async (a, cancel) =>
    {
        var about = asked;
        Forget();
        if (about is not { } q || q.Tool != name || !q.Arguments.SequenceEqual(a) || q.Target is not T target) throw new ToolException("the user was not asked about this");
        using var both = Linked(cancel);
        MayGoOn(both.Token);
        if (!isOn()) throw new ToolException("the user switched this off");
        return await run(target, both.Token);
    })
    {
        IsOn = isOn, IsUndoable = _ => kind == ToolKind.Change && !name.StartsWith("files.", StringComparison.Ordinal), // Files know themselves which change is small (Asked).
        Question = a => { Forget(); var (question, target) = ask(a); asked = (name, [.. a], target); return question; },
    };
    private void Forget() { asked = null; if (waiting is not null) { waiting = null; NoteChange(); } }
    /// <summary>Right before every single change.</summary>
    private void MayGoOn(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (Host.IsHalted) throw new ToolException("stopped by the user");
    }
    /// <summary>Whoever holds the phone may not be the user.</summary>
    private void NotOnCall() { if (Host.IsOnCall) throw new ToolException("this works only at the computer, not in a call"); }
    private void Did(string text) { Host.Log(LogKind.Tool, text); NoteChange(); }
    private CancellationTokenSource Linked(CancellationToken cancel) => CancellationTokenSource.CreateLinkedTokenSource(cancel, Host.Stopping, gone.Token);
    /// <summary>For the words of a question, which can't wait: a sleeping disk must not hold the window.</summary>
    private static T AtOnce<T>(Func<T> read)
    {
        var task = Task.Run(read);
        return Task.WaitAny([task], 3000) == 0 ? task.GetAwaiter().GetResult() : throw new ToolException("Windows is slow to answer; try again in a moment");
    }
    /// <summary>Lines of a text as they are shown and sent: nothing in them is unseen or turns the writing round.</summary>
    private static string Lines(string text) => string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Select(l => CareText.Plain(l.Replace('\t', ' ')).TrimEnd())).Trim();
    private static string Line(string text) => CareText.Plain(text.ReplaceLineEndings(" ").Replace('\t', ' ')).Trim();

    // ---- Phone

    private const int LongestNote = 300;
    private IEnumerable<AssistantTool> PhoneTools =>
    [
        Changing("phone.notify", "`use phone.notify \"text\"`: a short message to the user's own phone.", ToolKind.Change, () => Data.UsesPhone, AskNotify, (text, _) =>
        {
            if (!Host.Settings.PhoneAlerts) throw new ToolException(L10n.Tr("tools.phone.off"));
            Host.Alert("tools.notify " + Guid.NewGuid().ToString("N"), L10n.Tr("tools.phone.title"), text, "I have sent you a message.");
            Did(L10n.Tr("tools.log.phone"));
            // He sends nothing to a phone whose owner sits at the PC.
            return Task.FromResult(Host.IsAway ? "handed over to the phone" : "handed over; the phone gets it only if the user leaves the PC within ten minutes");
        }),
    ];
    private (string?, string) AskNotify(IReadOnlyList<string> a)
    {
        if (a.Count != 1 || Line(a[0]) is not { Length: > 0 } text) throw new ToolException("phone.notify needs one text");
        if (text.Length > LongestNote) throw new ToolException($"at most {LongestNote} characters");
        if (!Host.Settings.PhoneAlerts) throw new ToolException(L10n.Tr("tools.phone.off"));
        return (L10n.Format("tools.ask.phone", text), text);
    }

    public override void TaskBegan(string instruction) => unasked = 0;
    public override void TaskEnded(TaskEnd end) => Forget();
    public override void Halted() => Forget();
    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        gone.Cancel();
        if (calendar is not null) calendar.Changed -= NoteChange;
        caller.Dispose();
    }
}
