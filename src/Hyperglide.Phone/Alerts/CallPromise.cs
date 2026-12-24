using System.Text.RegularExpressions;
namespace Hyperglide.Phone;

/// <summary>"Call me when you're done": what the user asked to be called about, and how it went. Given only by the user's own words, kept once,
/// and gone with the task it was given for. UI thread.</summary>
/// <param name="safe">What of a text may be said on a line that isn't private.</param>
public sealed partial class CallPromise(Func<string, string> safe, Func<DateTimeOffset>? clock = null)
{
    public const int Longest = 240;
    /// <summary>For so long the last task is still news to someone who asks to be called now.</summary>
    public static readonly TimeSpan News = TimeSpan.FromHours(1);
    public const string AskedNow = "You asked me to call you.", Unanswered = "It needed your approval, and nobody answered.";
    private const string Ended = "Your task has ended.", Failed = "Your task did not work out.";
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    private string said = "";
    private (string Result, DateTimeOffset At)? last;

    public bool IsGiven { get; private set; }
    public void Give() => IsGiven = true;
    /// <summary>The task was never started, or the user wants no call. False: there was none to drop.</summary>
    public bool Drop() { bool was = IsGiven; IsGiven = false; return was; }

    /// <summary>A new task: what was said before belongs to another.</summary>
    public void Began() => said = "";
    /// <summary>The latest thing told to the user is the result once the task ends.</summary>
    public void Said(string text) { if (!string.IsNullOrWhiteSpace(text)) said = text; }

    /// <summary>The task is over. Gives the call that was promised, once; null when there was none or the user ended it themselves.</summary>
    /// <param name="story">For the summary on this PC.</param>
    public Alert? End(bool failed, bool stopped, string title, string body, string story)
    {
        var (result, spoken) = (Short(safe(said)), failed ? Failed : Ended);
        bool given = Drop();
        said = "";
        last = stopped ? null : ($"{spoken} {result}".TrimEnd(), now());
        return given && !stopped ? new("task", AlertWay.Call, spoken, title, body, story) { IsAsked = true, Result = result } : null;
    }

    /// <summary>"Call me" said now: with how things stand.</summary>
    public Alert Now(bool isBusy) => isBusy ? AlertCenter.Asked(AskedNow + " I am still working on your task.")
        : AlertCenter.Asked(AskedNow) with { Result = last is { } l && now() - l.At < News ? l.Result : "" };

    /// <summary>The first sentences, for the ear.</summary>
    internal static string Short(string text)
    {
        text = Space().Replace(text, " ").Trim();
        if (text.Length <= Longest) return text;
        var cut = text[..Longest];
        int end = cut.LastIndexOfAny(['.', '!', '?']);
        while (end > 0 && text[end + 1] != ' ') end = end == 0 ? -1 : cut.LastIndexOfAny(['.', '!', '?'], end - 1); // Not inside "3.5".
        if (end >= 20) return cut[..(end + 1)];
        int word = cut.LastIndexOf(' ');
        return (word > 0 ? cut[..word] : cut[..(Longest - 1)]).TrimEnd(' ', ',', ';', ':') + "…";
    }
    [GeneratedRegex(@"\s+")] private static partial Regex Space();
}
