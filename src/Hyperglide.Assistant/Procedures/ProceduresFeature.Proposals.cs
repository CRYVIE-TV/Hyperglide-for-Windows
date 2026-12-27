using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Procedures;

// Procedures out of what was done: when the user asks for it, or once somebody gives the same kind of task again and again.
public sealed partial class ProceduresFeature
{
    internal const int Alike = 3, MostRecent = 60;
    internal static readonly TimeSpan RecentFor = TimeSpan.FromDays(30), SuggestedFor = TimeSpan.FromDays(14), Between = TimeSpan.FromDays(7);

    private void Keep(string name)
    {
        if (lastDone is not { } done || !Within(done.At, JustDone)) { Host.Tell(L10n.Tr("procedures.keep.nothing"), "I have finished no task just now that I could keep, sir.", true); return; }
        Draft(done, name, null);
    }
    private void ShowSuggestion(DoneTask s) => Draft(s, "", () => { if (Data.Suggestion == s) { Data.Suggestion = null; Save(); } });

    /// <param name="shown">Once the user sees the text: whatever they say, they have answered.</param>
    private void Draft(DoneTask task, string name, Action? shown)
    {
        if (Host.IsHalted || Host.IsOnCall) return;
        if (ConversationMemory.HoldsSecret(task.Words)) { Host.Tell(L10n.Tr("procedures.wrong.secret"), "I keep no secrets in a procedure, sir.", true); return; }
        Host.Tell(L10n.Tr("procedures.drafting"), "One moment, sir.");
        Working = Go();
        async Task Go()
        {
            var draft = await drafts.OfTaskAsync(task, name);
            // With a name the user gave that is there already, it is a change of that one.
            var old = name.Length > 0 ? Data.Items.FirstOrDefault(p => ProcedureText.Fold(p.Body.Name) == ProcedureText.Fold(draft.Name)) : null;
            if (Host.IsHalted || Host.IsOnCall) return;
            shown?.Invoke();
            AskToSave(old is null ? Free(Usable(draft, null)) : Usable(draft, old), old, L10n.Tr("procedures.ask.wording"));
        }
    }
    /// <summary>A name the user didn't choose must not fail for being there already.</summary>
    private ProcedureBody Free(ProcedureBody b)
    {
        if (Data.Items.All(p => ProcedureText.Fold(p.Body.Name) != ProcedureText.Fold(b.Name))) return b;
        for (int n = 2; ; n++) if ($"{b.Name} {n}" is var name && Data.Items.All(p => ProcedureText.Fold(p.Body.Name) != ProcedureText.Fold(name))) return b with { Name = name };
    }

    /// <summary>Notes a task that ended well, and proposes a procedure when it is the third of its kind.</summary>
    private void Learn(DoneTask task, TaskOutcome came)
    {
        if (!Data.Proposes || came.Work is TaskWork.Answer or TaskWork.Open) return;
        // A message is something else each time, and nobody else's business.
        if (task.Words.Length > 300 || ConversationMemory.HoldsSecret(task.Words) || SendOrder.In(task.Words).Count > 0 || ProcedureWords.Telling(task.Words).Count < 2) return;
        Data.Recent.Add(task);
        if (Data.Recent.Count > MostRecent) Data.Recent.RemoveAt(0);
        var alike = Data.Recent.Where(t => IsAlike(t.Words, task.Words)).ToList();
        if (alike.Count >= Alike && Data.Suggestion is null && !Data.Proposed.Any(w => IsAlike(w, task.Words)) && ProcedureWords.Fits(task.Words, Data.Items) is null
            && (Data.ProposedAt is not { } last || Host.Now - last >= Between || last > Host.Now))
        {
            Data.Proposed.Add(task.Words);
            if (Data.Proposed.Count > MostRecent) Data.Proposed.RemoveAt(0);
            (Data.ProposedAt, Data.Suggestion) = (Host.Now, task);
            Unasked("procedures.proposal", L10n.Format("procedures.proposal", task.Words.TruncatedForDisplay(120)), "I could make a procedure out of a task you often give me, sir. The proposal is on your screen.");
        }
        Save();
    }
    /// <summary>The same order, and at least half of what it is about: "zrób fakturę dla Kowalskiego" and "zrób fakturę dla Nowaka".</summary>
    internal static bool IsAlike(string a, string b)
    {
        var (x, y) = (ProcedureWords.Telling(a), ProcedureWords.Telling(b));
        if (x.Count == 0 || y.Count == 0 || !ProcedureText.IsSame(x[0], y[0])) return false;
        int same = x.Count(w => y.Any(o => ProcedureText.IsSame(w, o)));
        return same >= 2 && same * 2 >= Math.Max(x.Count, y.Count);
    }
    private void Unasked(string key, string shown, string aloud) => Host.Feature<InitiativeFeature>().TellUnasked(key, shown, aloud, L10n.Tr("procedures.phone"));
}
