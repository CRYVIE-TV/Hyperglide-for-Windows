using Hyperglide.Assistant.Care;
namespace Hyperglide.Assistant.Tools;

// The card: five switches, and below each only what it needs.
public sealed partial class ToolsFeature
{
    private const int ShownOperations = 3;
    /// <summary>The connection whose rows are open.</summary>
    private Guid? edited;

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows = [Switch("read", () => Data.ReadsFiles, on => Data.ReadsFiles = on), Switch("change", () => Data.ChangesFiles, on => Data.ChangesFiles = on)];
            if (waiting is { } list) rows.Add(new FeatureRow.Info("waiting", L10n.Tr("tools.card.waiting"), list, true));
            // Also when it is off: the way back must stay easy to find.
            foreach (var o in Data.Operations.AsEnumerable().Reverse().Take(ShownOperations))
                rows.Add(new FeatureRow.Entry("undo." + o.Key.ToString("N"), Story(o), o.At.LocalDateTime.ToString("g", L10n.Culture), [new("undo", L10n.Tr("tools.card.undo"), () => Undoing = UndoFromUserAsync(o, false))]));

            rows.Add(Switch("calendar", () => Data.UsesCalendar, on => { Data.UsesCalendar = on; if (!on) calendar?.CancelConnecting(); }));
            if (Data.UsesCalendar) rows.AddRange(CalendarRows());
            rows.Add(Switch("phone", () => Data.UsesPhone, on => Data.UsesPhone = on));
            if (Data.UsesPhone && !Host.Settings.PhoneAlerts) rows.Add(new FeatureRow.Info("phone.off", L10n.Tr("tools.phone.off"), null, true));
            rows.Add(Switch("connect", () => Data.UsesConnections, on => { Data.UsesConnections = on; edited = null; }));
            if (Data.UsesConnections) rows.AddRange(ConnectionRows());
            return new("tools", L10n.Tr("tools.card.title"), L10n.Tr("tools.card.detail"), rows);
        }
    }
    private FeatureRow Switch(string id, Func<bool> get, Action<bool> set) => new FeatureRow.Toggle(id, L10n.Tr("tools.card." + id), L10n.Tr("tools.card." + id + ".detail"), get, on => { set(on); Save(); });
    private void Save() { store.Save(); NoteChange(); }

    private IEnumerable<FeatureRow> CalendarRows()
    {
        if (calendar is null) { yield return new FeatureRow.Info("calendar.none", L10n.Tr("tools.card.calendar.none"), null, true); yield break; }
        var problem = calendar.Problem.Length > 0 ? calendar.Problem : null;
        switch (calendar.Phase)
        {
            case MailPhase.Ready:
                yield return new FeatureRow.Entry("calendar.state", L10n.Format("tools.card.calendar.ready", CareText.Plain(calendar.Account)), L10n.Tr(calendar.CanWrite ? "tools.card.calendar.writes" : "tools.card.calendar.reads"), [new("off", L10n.Tr("tools.card.calendar.disconnect"), () => _ = calendar.DisconnectAsync())]);
                break;
            case MailPhase.Connecting:
                yield return new FeatureRow.Entry("calendar.state", L10n.Tr("tools.card.calendar.connecting"), null, [new("cancel", L10n.Tr("tools.card.calendar.cancel"), calendar.CancelConnecting)]);
                break;
            case var _ when !calendar.HasClient:
                yield return new FeatureRow.Info("calendar.client", L10n.Tr("tools.card.calendar.client"), null, true);
                break;
            default:
                yield return new FeatureRow.Choice("calendar.rights", L10n.Tr("tools.card.calendar.rights"), null, [L10n.Tr("tools.card.calendar.reads"), L10n.Tr("tools.card.calendar.writes")], () => Data.WritesCalendar ? 1 : 0, i => { Data.WritesCalendar = i == 1; Save(); });
                yield return new FeatureRow.Entry("calendar.state", L10n.Tr("tools.card.calendar.off"), problem ?? L10n.Tr("tools.card.calendar.off.detail"), [new("on", L10n.Tr("tools.card.calendar.connect"), () => _ = calendar.ConnectAsync(Data.WritesCalendar))]);
                yield break;
        }
        if (problem is not null) yield return new FeatureRow.Info("calendar.problem", problem, null, true);
    }

    private IEnumerable<FeatureRow> ConnectionRows()
    {
        foreach (var c in Data.Connections.ToList())
        {
            var id = c.Key.ToString("N");
            bool isOpen = edited == c.Key;
            var name = c.Name.Length > 0 ? CareText.Plain(c.Name) : L10n.Tr("tools.connect.new");
            yield return new FeatureRow.Entry("connect." + id, name, ConnectionCaller.Problem(c) ?? $"{(c.IsPost ? "POST" : "GET")} {ConnectionCaller.Host(c)}, {L10n.Tr(IsFree(c) ? "tools.connect.free" : "tools.connect.asks")}",
                [new("edit", L10n.Tr(isOpen ? "tools.connect.close" : "tools.connect.edit"), () => { edited = isOpen ? null : c.Key; NoteChange(); }), new("remove", L10n.Tr("tools.connect.remove"), () => { Data.Connections.RemoveAll(x => x.Key == c.Key); Save(); }, true)]);
            if (!isOpen) continue;
            Connection Now() => Data.Connections.FirstOrDefault(x => x.Key == c.Key) ?? c;
            void Put(Func<Connection, Connection> change) { int at = Data.Connections.FindIndex(x => x.Key == c.Key); if (at < 0) return; Data.Connections[at] = change(Data.Connections[at]); Save(); }
            FeatureRow Edit(string field, Func<string> get, Func<Connection, string, Connection> set, bool lines = false) => new FeatureRow.Edit($"connect.{id}.{field}", L10n.Tr("tools.connect." + field), L10n.Tr("tools.connect." + field + ".detail"), get, text => Put(x => set(x, text.Trim())), lines);
            yield return Edit("name", () => Now().Name, (x, t) => x with { Name = OtherName(x, Line(t)) });
            yield return Edit("address", () => Now().Address, (x, t) => x with { Address = t });
            yield return new FeatureRow.Choice($"connect.{id}.method", L10n.Tr("tools.connect.method"), null, ["GET", "POST"], () => Now().IsPost ? 1 : 0, i => Put(x => x with { IsPost = i == 1 }));
            if (!c.IsPost) yield return new FeatureRow.Toggle($"connect.{id}.reading", L10n.Tr("tools.connect.reading"), L10n.Tr("tools.connect.reading.detail"), () => Now().IsReading, on => Put(x => x with { IsReading = on }));
            else yield return Edit("body", () => Now().Body, (x, t) => x with { Body = t }, true);
            yield return Edit("header", () => Now().HeaderName, (x, t) => x with { HeaderName = t, Secret = t.Length == 0 ? "" : x.Secret });
            // What is kept is never shown again.
            yield return new FeatureRow.Edit($"connect.{id}.secret", L10n.Tr("tools.connect.secret"), L10n.Tr(c.Secret.Length > 0 ? "tools.connect.secret.kept" : "tools.connect.secret.detail"), () => "", text => Put(x => x with { Secret = text.Trim() }));
        }
        if (Data.Connections.Count < MostConnections)
            yield return new FeatureRow.Entry("connect.add", L10n.Tr("tools.connect.add"), null, [new("add", L10n.Tr("tools.connect.add.button"), () => { var made = new Connection(); Data.Connections.Add(made); edited = made.Key; Save(); })]);
    }
    /// <summary>The name is all the model and the question go by.</summary>
    private string OtherName(Connection c, string name)
    {
        name = Short(name, 60);
        var start = name;
        for (int n = 2; name.Length > 0 && Data.Connections.Any(x => x.Key != c.Key && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++) name = $"{start} ({n})";
        return name;
    }
}
