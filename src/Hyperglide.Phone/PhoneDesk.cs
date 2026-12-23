using System.Text.Json;
namespace Hyperglide.Phone;

/// <summary>What goes on between the page and Jarvis while it is open: words both ways, talking, and approvals, which only a button on the
/// page gives. UI thread.</summary>
public sealed class PhoneDesk(PhoneCenter center, Func<DateTimeOffset>? clock = null)
{
    /// <summary>A question the phone has seen is refused when the phone is gone this long, or gives no answer.</summary>
    public static readonly TimeSpan GoneFor = TimeSpan.FromSeconds(60), Unanswered = TimeSpan.FromMinutes(5);
    private const int LongestText = 4000, Kept = 30;
    private readonly SynchronizationContext ui = SynchronizationContext.Current ?? new();
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Queue<(string Who, string Text)> said = new();
    private PhoneLine? line;
    private bool busy;
    private (string Id, string Text)? question;
    private DateTimeOffset? shownAt, goneAt;

    public bool IsOpen => line is { IsEnded: false };
    public bool IsTalking { get; private set; }
    public Action<string>? OnText { get; set; }
    /// <summary>The line to talk over, or null when talking ends.</summary>
    public Action<PhoneLine?>? OnTalk { get; set; }
    public Action<bool>? OnAnswer { get; set; }
    public Action? OnStop { get; set; }
    public Action? OnOpened { get; set; }

    public void Take(PhoneLine next)
    {
        if (IsTalking) Talk(false);
        line = next;
        goneAt = null;
        next.Message += m => ui.Post(_ => { if (line == next) Read(m); }, null);
        next.Ended += () => ui.Post(_ =>
        {
            if (line != next) return;
            if (IsTalking) Talk(false);
            line = null;
            goneAt = now();
        }, null);
        _ = next.SendAsync(new { type = "hello", push = center.PushKey, pushes = center.CanNotify, said = said.Select(s => new { who = s.Who, text = s.Text }) });
        SendState();
        OnOpened?.Invoke();
    }

    private void Read(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return;
        string Text(string name) => m.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";
        bool Is(string name) => m.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
        switch (Text("type"))
        {
            case "text" when Text("text").Trim() is { Length: > 0 and <= LongestText } text: OnText?.Invoke(text); break;
            case "talk": Talk(Is("on")); break;
            case "stop": OnStop?.Invoke(); break;
            case "answer" when question is { } q && q.Id == Text("id"): OnAnswer?.Invoke(Is("yes")); break; // Never for a question that has changed meanwhile.
            case "push":
                if (m.TryGetProperty("subscription", out var s) && s.ValueKind == JsonValueKind.Object) center.SavePush(s);
                _ = line?.SendAsync(new { type = "pushes", on = center.CanNotify });
                break;
        }
    }

    private void Talk(bool on)
    {
        if (on == IsTalking) return;
        IsTalking = on;
        OnTalk?.Invoke(on ? line : null);
        SendState();
    }
    /// <summary>Jarvis ends the talking; the page stays open.</summary>
    public void StopTalking() { if (IsTalking) Talk(false); }

    public void Say(string who, string text)
    {
        if (text.Trim().Length == 0) return;
        said.Enqueue((who, text));
        if (said.Count > Kept) said.Dequeue();
        _ = line?.SendAsync(new { type = "said", who, text });
    }
    public void SetBusy(bool on) { if (busy == on) return; busy = on; SendState(); }
    public void Ask(string text) { question = (Guid.NewGuid().ToString("N"), text); shownAt = null; SendState(); }
    public void Answered() { if (question is null) return; question = null; shownAt = null; SendState(); }

    private void SendState()
    {
        if (!IsOpen) return;
        if (question is not null) shownAt ??= now();
        _ = line!.SendAsync(new { type = "state", busy, talking = IsTalking, asks = question is { } q ? new { id = q.Id, text = q.Text } : null });
    }

    /// <summary>Every few seconds.</summary>
    /// <param name="isAway">Nobody at the PC could answer instead.</param>
    public void Tick(bool isAway)
    {
        if (question is null || shownAt is not { } shown || !isAway) return;
        if (IsOpen ? now() - shown > Unanswered : goneAt is { } gone && now() - gone > GoneFor && gone >= shown) OnAnswer?.Invoke(false);
    }
}
