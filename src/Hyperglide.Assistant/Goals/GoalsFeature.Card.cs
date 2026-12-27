using Hyperglide.Assistant.Initiative;
using WhenDays = Hyperglide.Assistant.Initiative.When;
namespace Hyperglide.Assistant.Goals;

// The card. Only one goal is open for changes at a time.
public sealed partial class GoalsFeature
{
    private const int ShownEnded = 10;
    private string? edited;

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows = [new FeatureRow.Toggle("on", T("on"), T("on.detail"), () => Data.IsOn, on => { Data.IsOn = on; if (!on) looking?.Cancel(); Save(); })];
            if (Data.IsOn)
            {
                rows.Add(new FeatureRow.Toggle("looks", T("looks"), T("looks.detail"), () => Data.Looks, SetLooks));
                if (Data.Looks)
                {
                    rows.Add(new FeatureRow.Choice("day", T("day"), null, [.. WhenDays.EveryDay.Select(L10n.Culture.DateTimeFormat.GetDayName)], () => Array.IndexOf(WhenDays.EveryDay, Data.Day), i => SetPlan(WhenDays.EveryDay[i], Data.At)));
                    // An hour set by words may be none of the usual ones.
                    TimeOnly[] hours = [.. Enumerable.Range(7, 15).Select(h => new TimeOnly(h, 0)).Append(Data.At).Distinct().Order()];
                    rows.Add(new FeatureRow.Choice("at", T("at"), T("at.detail"), [.. hours.Select(Said.Written)], () => Array.IndexOf(hours, Data.At), i => SetPlan(Data.Day, hours[i])));
                }
                rows.Add(new FeatureRow.Entry("look", T("look"), null, [new("look", T("look.button"), () => { if (!Host.IsHalted && !NotInACall()) Look(null); })]));
                if (Open is { } p) rows.Add(Question(p));
                rows.Add(new FeatureRow.Edit("new", T("new"), T("new.detail"), () => "", Add));
            }
            // Also when it is off: what is kept must stay easy to find and to remove.
            if (undo is { } u) rows.Add(new FeatureRow.Entry("undo", L10n.Format("goals.card.undo", u.What), null, [new("undo", T("undo.button"), Undo)]));
            var goals = GoalPlan.InOrder(Active, Today).Concat(Data.Goals.Where(g => g.State == GoalState.Paused)).Concat(Data.Goals.Where(g => g.State is GoalState.Reached or GoalState.Dropped).Reverse().Take(ShownEnded)).ToList();
            foreach (var g in goals) rows.AddRange(Rows(g));
            if (goals.Count == 0) rows.Add(new FeatureRow.Info("none", L10n.Tr("goals.none")));
            return new("goals", T("title"), T("detail"), rows);
        }
    }
    private static string T(string key) => L10n.Tr("goals.card." + key);

    private FeatureRow.Entry Question(GoalProposal p)
    {
        var name = ById(p.Goal)!.Name;
        FeatureButton Button(string id, GoalReply reply) => new(id, T("answer." + id), () => { if (!Host.IsHalted) Answer(p, reply); });
        List<FeatureButton> buttons = p.IsPause ? [Button("pause", GoalReply.Yes), Button("keep", GoalReply.No)] : [Button("remind", GoalReply.Remind), Button("later", GoalReply.No)];
        if (p is { IsPause: false, CanDo: true }) buttons.Insert(0, Button("do", GoalReply.Yes));
        return new("question", p.IsPause ? L10n.Format("goals.pause.ask", name) : p.Text, p.IsPause ? null : L10n.Format("goals.card.question", name), buttons);
    }

    private IEnumerable<FeatureRow> Rows(Goal g)
    {
        bool isOpen = edited == g.Id;
        var id = "goal." + g.Id;
        FeatureButton To(string button, GoalState state) => new(button, T(button), () => { if (Data.Goals.Contains(g)) Turn(g, state); });
        List<FeatureButton> buttons = [new("edit", T(isOpen ? "close" : "edit"), () => { edited = isOpen ? null : g.Id; NoteChange(); })];
        if (g.State == GoalState.Active) buttons.AddRange([To("pause", GoalState.Paused), To("reached", GoalState.Reached)]);
        else buttons.Add(To("resume", GoalState.Active));
        buttons.Add(new("remove", T("remove"), () => Removing = RemoveAsync(g), true));
        yield return new FeatureRow.Entry(id, g.Name, Detail(g), buttons);
        if (!isOpen) yield break;

        FeatureRow Field(string field, Func<string> get, Action<string> save) => new FeatureRow.Edit($"{id}.{field}", T(field), T(field + ".detail"), get, text => { if (Data.Goals.Contains(g)) save(GoalWords.Clean(text)); });
        yield return Field("name", () => g.Name, text => { if (WrongGoal(text, g.Why, g) is { } no) Fail(no, LongestName); else if (text != g.Name) Change(g, "changed", () => g.Name = text); });
        yield return Field("why", () => g.Why, text => { if (Wrong(text, LongestText) is { } no) Fail(no, LongestText); else if (text != g.Why) Change(g, "changed", () => g.Why = text); });
        yield return Field("date", () => g.Date is { } d ? GoalPlan.Day(d) : "", text =>
        {
            var day = GoalDates.Whole(text, Today);
            if (text.Length > 0 && day is null) Fail("goals.wrong.date"); else if (day != g.Date) Change(g, "changed", () => g.Date = day);
        });
        yield return Field("note", () => "", text => { if (text.Length == 0) return; if (WrongText(text) is { } no) Fail(no, LongestText); else Report(g, text); });
        yield return Field("step", () => "", text =>
        {
            if (text.Length == 0) return;
            var (what, due) = GoalDates.Split(text, Today);
            if (WrongText(what) is { } no) Fail(no, LongestText); else AddStep(g, what, due);
        });
        foreach (var (s, i) in g.OpenSteps.Take(20).Select((s, i) => (s, i)))
            yield return new FeatureRow.Entry($"{id}.step.{i}", s.Text, s.Due is { } due ? L10n.Format("goals.due", Written(due)) : null, [new("done", T("step.done"), () => EndStep(g, s, true)), new("remove", T("remove"), () => EndStep(g, s, false), true)]);
        foreach (var (n, i) in g.Notes.AsEnumerable().Reverse().Take(5).Select((n, i) => (n, i)))
            yield return new FeatureRow.Info($"{id}.note.{i}", n.Text, Written(Clock.Day(n.At, zone())));
    }
    private void Add(string text)
    {
        if (text.Trim().Length == 0) return;
        if (GoalWords.Read(GoalWords.Clean(text), Today) is not { } wish) { Fail("goals.wrong.empty"); return; }
        if (WrongGoal(wish.Name, wish.Why) is { } wrong) Fail(wrong, LongestName); else Put(wish);
    }
}
