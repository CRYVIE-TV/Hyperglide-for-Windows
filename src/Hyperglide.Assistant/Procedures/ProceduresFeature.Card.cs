namespace Hyperglide.Assistant.Procedures;

public sealed partial class ProceduresFeature
{
    private const string New = "new";
    /// <summary>The one whose text is open, or New.</summary>
    private string? editing;
    /// <summary>A text that couldn't be saved stays in the editor, with the reason.</summary>
    private (string Text, string Why)? refused;

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows =
            [
                new FeatureRow.Toggle("proposals", L10n.Tr("procedures.card.proposals"), L10n.Tr("procedures.card.proposals.detail"), () => Data.Proposes, on =>
                {
                    Data.Proposes = on;
                    if (!on) { Data.Recent.Clear(); Data.Proposed.Clear(); Data.Suggestion = null; }
                    Save();
                }),
            ];
            if (Data.Suggestion is { } s) rows.Add(new FeatureRow.Entry("suggestion", L10n.Tr("procedures.card.suggestion"), s.Words,
                [new("show", L10n.Tr("procedures.card.suggestion.show"), () => { if (Data.Suggestion == s && !IsStuck()) ShowSuggestion(s); }), new("no", L10n.Tr("procedures.card.suggestion.no"), () => { if (Data.Suggestion == s) { Data.Suggestion = null; Save(); } })]));
            foreach (var p in Data.Items.ToList())
            {
                List<FeatureButton> buttons = [new("run", L10n.Tr("procedures.card.run"), () => { if (Data.Items.Contains(p) && !Host.IsHalted) Begin(new(p, [], null, [])); }), new("edit", L10n.Tr(editing == p.Id ? "procedures.card.close" : "procedures.card.edit"), () => Edit(p.Id))];
                if (p.Before.Count > 0) buttons.Add(new("back", L10n.Tr("procedures.card.back"), () => { if (Data.Items.Contains(p) && !IsStuck()) GoBack(p); }));
                buttons.Add(new("remove", L10n.Tr("procedures.card.remove"), () => { if (Data.Items.Contains(p) && !IsStuck()) Remove(p); }, true));
                rows.Add(new FeatureRow.Entry("item." + p.Id, p.Body.Name, Story(p), buttons));
                if (editing == p.Id) rows.Add(Editor(p));
            }
            if (Data.Items.Count == 0) rows.Add(new FeatureRow.Info("none", L10n.Tr("procedures.list.none"), L10n.Tr("procedures.card.none.detail")));
            rows.Add(new FeatureRow.Entry("add", L10n.Tr("procedures.card.add"), L10n.Tr("procedures.card.add.detail"), [new("add", L10n.Tr(editing == New ? "procedures.card.close" : "procedures.card.add.button"), () => Edit(New))]));
            if (editing == New) rows.Add(Editor(null));
            return new("procedures", L10n.Tr("procedures.card.title"), L10n.Tr("procedures.card.detail"), rows);
        }
    }
    private static string Story(Procedure p) => (p.Body.Words.Count > 0 ? string.Join(" · ", p.Body.Words) + "\n" : "") + L10n.Format("procedures.card.counts", p.Worked, p.Failed)
        + (p.LastUsed is { } at ? " · " + L10n.Format("procedures.card.used", at.LocalDateTime.ToString("g", L10n.Culture)) : "");
    /// <summary>A question can't be put now; without a word the button would seem broken.</summary>
    private bool IsStuck()
    {
        if (!Host.IsHalted && !Host.IsBusy && !Host.IsOnCall) return false;
        if (!Host.IsHalted) CannotBegin();
        return true;
    }

    private void Edit(string id) { (editing, refused) = (editing == id ? null : id, null); NoteChange(); }
    /// <summary>What the user writes and saves here they have seen and approved.</summary>
    private FeatureRow Editor(Procedure? p) => new FeatureRow.Edit("text." + (p?.Id ?? New), L10n.Tr("procedures.card.text"), refused?.Why ?? L10n.Tr("procedures.card.text.detail"),
        () => refused?.Text ?? (p is null ? L10n.Tr("procedures.card.template") : ProcedureText.Write(p.Body)), text =>
        {
            if (Host.IsHalted || Host.IsOnCall || p is not null && !Data.Items.Contains(p)) return;
            var body = ProcedureText.Read(text);
            var why = body is null ? L10n.Tr("procedures.wrong.form") : Problem(body, p);
            if (why is null) { (editing, refused) = (null, null); Put(body!, p); } else refused = (text, why);
            NoteChange();
        }, true);
}
