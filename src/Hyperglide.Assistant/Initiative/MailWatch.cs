using Hyperglide.Core;
namespace Hyperglide.Assistant.Initiative;

internal sealed class MailWatchData { public Dictionary<string, DateTimeOffset> Seen { get; set; } = []; }

/// <summary>Looks into Jarvis's own mailbox for new messages that fit a rule of the user's. It reads the list only: sender and subject. UI thread.</summary>
internal sealed class MailWatch(IAssistantHost host, Func<InitiativeSettings> settings, Action saveSettings, UnaskedNotes notes)
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(3), AfterFailure = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SeenKept = TimeSpan.FromDays(5);
    private const int Shown = 5;
    private readonly FeatureStore<MailWatchData> store = host.Store<MailWatchData>("mailwatch");
    private DateTimeOffset next;
    private bool isLooking;
    public Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>A rule was added: its first look only learns what is there already.</summary>
    public void LookSoon() => next = default;

    public void Tick()
    {
        if (next - host.Now > AfterFailure) next = default; // The clock was set back.
        if (isLooking || host.Now < next || !host.IsMailReady || host.Mail is not { } mail || settings().Rules.Count == 0) return;
        next = host.Now + Every;
        Running = LookAsync(mail);
    }

    private async Task LookAsync(IMailing mail)
    {
        isLooking = true;
        try
        {
            var asked = settings().Rules.ToList();
            var stopping = host.Stopping;
            var list = await mail.ListAsync("in:inbox is:unread newer_than:2d {" + string.Join(' ', asked.SelectMany(r => r.Search()).Distinct()) + "}", stopping);
            if (host.IsHalted || stopping.IsCancellationRequested) return;
            Take(MailLine.All(list), asked);
        }
        catch (Exception e) when (e is MailException or OperationCanceledException) { next = host.Now + AfterFailure; }
        finally { isLooking = false; }
    }

    private void Take(IReadOnlyList<MailLine> list, List<MailRule> asked)
    {
        var seen = store.Value.Seen;
        // Those taken away while the mailbox was asked count no more.
        var rules = asked.Where(settings().Rules.Contains).ToList();
        List<MailLine> plain = [], urgent = [];
        int before = seen.Count;
        foreach (var m in list.Where(m => m.IsUnread && !m.IsFromUser && !seen.ContainsKey(m.Key)))
        {
            var fitting = rules.Where(r => r.Fits(m)).ToList();
            if (fitting.Count == 0) continue;
            seen[m.Key] = host.Now;
            if (!fitting.Any(r => r.IsPrimed)) continue;
            // Anyone can write a name into the sender: such a mail wakes nobody.
            (fitting.Any(r => r.IsPrimed && r.IsUrgent && (r.IsWord || m.IsVerified)) ? urgent : plain).Add(m);
        }
        if (seen.Count != before)
        {
            foreach (var old in seen.Where(s => host.Now - s.Value > SeenKept).Select(s => s.Key).ToList()) seen.Remove(old);
            store.Save();
        }
        if (rules.Any(r => !r.IsPrimed)) { foreach (var r in rules) r.IsPrimed = true; saveSettings(); }
        Note(plain, false);
        Note(urgent, true);
    }

    private void Note(List<MailLine> mails, bool isUrgent)
    {
        if (mails.Count == 0) return;
        var lines = mails.Take(Shown).Select(m => L10n.Format(m.IsVerified ? "initiative.mail.line" : "initiative.mail.line.unverified", Cut(m.Address.Length > 0 && m.Address != m.Sender ? $"{m.Sender} ({m.Address})" : m.Sender, 90), Cut(ConversationMemory.WithoutSecrets(m.Subject), 100)));
        notes.Add("mail " + mails[0].Key, string.Join("\n", lines) + (mails.Count > Shown ? "\n" + L10n.Format("initiative.more", mails.Count - Shown) : ""),
            mails.Count == 1 ? "An important email has arrived, sir. It is on the screen." : $"{Said.Count(mails.Count)} important emails have arrived, sir. They are on the screen.", L10n.Format("initiative.mail.count", mails.Count), isUrgent);
        host.Log(LogKind.Notice, L10n.Format("initiative.mail.count", mails.Count)); // Only how many.
    }
    internal static string Cut(string text, int most) => text.Length <= most ? text : text[..(most - 1)] + "…";
}
