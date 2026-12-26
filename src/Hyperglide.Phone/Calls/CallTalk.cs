using System.Security.Cryptography;
using System.Text;
namespace Hyperglide.Phone;

/// <summary>A talk during a call, on a line that isn't private and with whoever picked the phone up. So a risky step is approved only by the
/// call code on the phone's keys, never by a word, and only when its question was read out in full. UI thread.</summary>
/// <param name="code">The call code; null when there is none, and nothing can be approved then.</param>
public sealed class CallTalk(Func<string?> code, Func<DateTimeOffset>? clock = null)
{
    public const int Tries = 3, TriesInAll = 9;
    public static readonly TimeSpan FirstWord = TimeSpan.FromSeconds(30), NextWord = TimeSpan.FromSeconds(90), InTask = TimeSpan.FromMinutes(10), Longest = TimeSpan.FromMinutes(30);
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);
    private CallLine? line;
    private string? question;
    private bool isComplete, isReadable = true, opened, reminded, closing, approved;
    private string keys = "";
    private int wrong, wrongInAll;
    private DateTimeOffset began, active;

    /// <summary>Reads one of the app's own lines, or a text, one after another.</summary>
    public required Action<string> Say { get; init; }
    public required Action<string> Read { get; init; }
    public required Action<bool> Answer { get; init; }
    /// <summary>What of a text may be said on this line.</summary>
    public required Func<string, string> Safe { get; init; }
    /// <summary>Whether his voice, which knows only English, can read a question. One nobody understood isn't approved by a code.</summary>
    public Func<string, bool> CanRead { get; init; } = _ => true;
    /// <summary>One of the two is speaking.</summary>
    public required Func<bool> IsSomeoneSpeaking { get; init; }
    public required Func<bool> IsBusy { get; init; }
    public required Func<bool> CodeFirst { get; init; }

    public bool IsOn => line is not null;
    /// <summary>Nothing is told and nothing taken until the code was entered.</summary>
    public bool IsLocked => line is not null && !opened;
    /// <summary>The user said something in the latest call.</summary>
    public bool HasSpoken { get; private set; }

    public static bool IsCode(string text) => text.Length is >= 4 and <= 8 && text.All(char.IsAsciiDigit);

    /// <summary>What the next call is to bring: told once, and only when nothing has to be entered first or it was.</summary>
    public string Result { get; set; } = "";

    /// <param name="spoken">Why he calls, in general terms; empty when the user rang him.</param>
    public void Begin(CallLine next, string spoken)
    {
        line = next;
        (began, active) = (now(), now());
        (keys, wrong, HasSpoken, reminded, closing, approved) = ("", 0, false, false, false, false);
        opened = !CodeFirst();
        Read($"Good day, sir. This is Jarvis. {spoken}".TrimEnd());
        if (opened) Introduce();
        // Asked for, but gone or unreadable: nobody can be told apart from the user.
        else if (code() is null) { Say("no_code"); closing = true; }
        else Say("code_first");
    }
    public void End() => (line, keys) = (null, "");

    private void Introduce()
    {
        if (Result.Length > 0) Read(Result);
        Result = "";
        if (question is null) Say("listening"); else ReadQuestion();
    }

    public void Ask(string text)
    {
        (question, keys, reminded) = (text, "", false);
        if (line is null) return;
        active = now();
        if (opened) ReadQuestion();
    }
    public void Answered()
    {
        bool told = approved;
        (question, keys, approved) = (null, "", false);
        if (line is null) return;
        active = now();
        if (told) Say("approved");
    }
    private void ReadQuestion()
    {
        isReadable = CanRead(question!);
        isComplete = isReadable && Safe(question!) == question;
        if (!isComplete) { Hint(); return; }
        Read(question!);
        Hint();
    }
    private void Hint() => Say(!isReadable ? "foreign_question" : !isComplete ? "private_question" : code() is null || wrongInAll >= TriesInAll ? "approve_page" : "approve");

    /// <summary>What was said. True: it was no instruction.</summary>
    /// <param name="answer">Whether it means yes or no.</param>
    public bool Heard(bool? answer)
    {
        if (line is null) return false;
        (active, HasSpoken, reminded) = (now(), true, false);
        if (!opened) { Say("code_first"); return true; }
        if (question is null) return false;
        if (answer == false) Answer(false);
        else if (answer == true) Hint();
        else ReadQuestion();
        return true;
    }

    public void Press(char key)
    {
        if (line is null || closing) return;
        active = now();
        if (key == '*') { keys = ""; return; }
        if (opened && question is null) return;
        if (key != '#') keys = keys.Length < 8 ? keys + key : keys;
        if (code() is not { } right || wrongInAll >= TriesInAll || opened && !isComplete)
        {
            if (key != '#' && keys.Length < 4) return;
            keys = "";
            Hint();
            return;
        }
        if (key != '#' && keys.Length < right.Length || keys.Length == 0) return;
        bool isRight = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(keys), Encoding.ASCII.GetBytes(right));
        keys = "";
        if (isRight)
        {
            wrong = wrongInAll = 0;
            if (opened) { approved = true; Answer(true); return; }
            opened = HasSpoken = true;
            Introduce();
            return;
        }
        wrongInAll++;
        if (++wrong < Tries) { Say("wrong_code"); return; }
        Say("locked");
        closing = true;
    }

    /// <summary>He takes his leave and hangs up. A task goes on.</summary>
    public void Close()
    {
        if (line is null || closing) return;
        Say("goodbye");
        closing = true;
    }

    /// <summary>Twice a second.</summary>
    public void Tick()
    {
        if (line is null) return;
        if (IsSomeoneSpeaking()) { if (!closing) active = now(); return; }
        if (closing) { line.HangUp(); return; }
        var quiet = now() - active;
        var limit = !HasSpoken ? FirstWord : question is null && IsBusy() ? InTask : NextWord;
        if (quiet >= limit || now() - began >= Longest) Close();
        else if (quiet >= limit / 2 && !reminded && limit != InTask) { reminded = true; var since = active; Say(opened ? "still" : "code_first"); active = since; }
    }
}
