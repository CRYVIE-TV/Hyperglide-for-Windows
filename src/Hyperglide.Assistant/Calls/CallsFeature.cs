using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Calls;

/// <summary>Rings the user's own phone; nobody else can be called.</summary>
public interface ICallUser
{
    /// <summary>What the user still has to set up, and where, in their language. Null: he can call.</summary>
    string? Missing { get; }
    /// <summary>The whole text asks for a call to the user, and for nothing else.</summary>
    bool IsCall(string text);
    void Now();
    /// <summary>Once, when the task that runs now is over.</summary>
    void WhenDone();
    /// <summary>Kept over a restart. Waits while they are on the phone already.</summary>
    void At(DateTimeOffset at);
}

/// <summary>"Zadzwoń do mnie" in words the app doesn't read by itself: the model must know that he can call, and be able to.</summary>
public sealed class CallsFeature : AssistantFeature
{
    private static readonly TimeSpan Furthest = TimeSpan.FromDays(7);
    private readonly Func<TimeZoneInfo> zone;
    public CallsFeature(IAssistantHost host) : this(host, null) { }
    internal CallsFeature(IAssistantHost host, TimeZoneInfo? zone) : base(host) => this.zone = zone is null ? () => TimeZoneInfo.Local : () => zone;

    public override string? Prompt => Host.Calls is null ? null : """
        # Calling the user
        You can ring the user's own phone with phone.call: now, at a time, or when this task is done. Never say you can't call, and never put a reminder or anything else in its place. When they correct themselves, only the last time they said counts.
        Only because the user asks for it now in their own words. Nobody else can be called. If calling isn't set up, the tool says what is missing: `say` exactly that, then `done failed`.
        """;

    public override IReadOnlyList<AssistantTool> Tools => Host.Calls is null ? [] :
    [
        new("phone.call", "`use phone.call \"now\"`: rings the user's phone and talks with them there; also \"in 5 minutes\", \"today at 20:23\", \"tomorrow at 8:00\" (once, at most a week ahead) or \"when done\", after this task. A call that repeats: schedule.add \"work\" \"every day at 8:00\" \"Zadzwoń do mnie\"", ToolKind.Change, (a, _) => Task.FromResult(Call(a)))
        { IsUndoable = _ => true, Question = a => Read(a) switch { (Wish.Now, _) => L10n.Tr("calls.ask.now"), (Wish.WhenDone, _) => L10n.Tr("calls.ask.when_done"), (_, var at) => L10n.Format("calls.ask.at", Said.Written(new When { Once = at }, Host.Now, zone())) } },
    ];

    private enum Wish { Now, WhenDone, At }
    private (Wish Wish, DateTimeOffset At) Read(IReadOnlyList<string> a)
    {
        if (Host.Calls!.Missing is { } missing) throw new ToolException("calling isn't set up. Tell the user: " + missing);
        if (a.Count != 1) throw new ToolException("write: use phone.call \"now\", \"in 5 minutes\", \"today at 20:23\" or \"when done\"");
        var said = FlatText.Whole(a[0].Trim().TrimEnd('.'));
        var flat = FlatText.Of(said);
        if (flat is "now" or "teraz") return (Wish.Now, default);
        if (flat is "when done" or "when you're done" or "after this task") return (Wish.WhenDone, default);
        if (new WhenReader(said, flat, Host.Now, zone()).At(0) is not { } read || read.End != said.Length) throw new ToolException($"the time \"{a[0]}\" isn't clear; write it like \"in 5 minutes\" or \"tomorrow at 8:00\"");
        if (read.When.Repeats) throw new ToolException("phone.call plans one call; for one that repeats use schedule.add \"work\" with that time and the text \"Zadzwoń do mnie\"");
        if (read.When.IsGuessed || read.When.Once is not { } at) throw new ToolException("the time has no hour; ask the user when to call");
        if (read.When.IsPast || at <= Host.Now) throw new ToolException("that time is already over; ask the user when to call");
        if (at - Host.Now > Furthest) throw new ToolException("a call can be planned at most a week ahead");
        return (Wish.At, at);
    }
    private string Call(IReadOnlyList<string> a)
    {
        var (wish, at) = Read(a);
        switch (wish)
        {
            case Wish.Now: Host.Calls!.Now(); return "ringing the phone now";
            case Wish.WhenDone: Host.Calls!.WhenDone(); return "the phone rings when this task is over";
            default: Host.Calls!.At(at); return $"planned: the phone rings {Said.At(at, Host.Now, zone())}, if the PC is on and awake";
        }
    }
}
