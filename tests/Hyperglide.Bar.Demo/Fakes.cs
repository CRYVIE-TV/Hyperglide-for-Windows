namespace Hyperglide.Bar.Demo;

internal sealed class FakeCatalog(AppSettings settings) : IModelCatalog
{
    private static readonly string[] Levels = ["low", "medium", "high", "xhigh", "max"];
    public string Level = "medium";
    public string? Checking;
    public IReadOnlyList<ModelMenuSection> MenuSections { get; } =
    [
        new("claude", "Claude Code", [new("haiku", "Haiku 5.5 · Najszybszy", "Claude Haiku 5.5"), new("sonnet", "Sonnet 5.5 · Zrównoważony", "Claude Sonnet 5.5"), new("opus", "Opus 5.5 · Najmądrzejszy", "Claude Opus 5.5")]),
        new("codex", "Codex (ChatGPT)", [new("codex/gpt-6.3-astra", "GPT-6.3 Astra", "Przez Codex CLI i konto ChatGPT")]),
        new("openrouter", "OpenRouter", []),
    ];
    public string DisplayName(string id) => MenuSections.SelectMany(s => s.Choices).FirstOrDefault(c => c.Id == id)?.Name.Split(" · ")[0] ?? id;
    public IReadOnlyList<string> EffortOptions(string id) => Levels;
    public string SelectedEffort(string id) => Level;
    public string EffortLabel(string level) => level switch { "low" => "Niski", "medium" => "Średni", "high" => "Wysoki", "xhigh" => "Bardzo wysoki", _ => "Maksymalny" };
    public string EffortDetail(string level) => level switch
    {
        "low" => "Najszybsza odpowiedź, dobra do prostych poleceń.", "medium" => "Równowaga między szybkością a dokładnością.",
        _ => "Dłużej myśli przed działaniem. Lepszy przy trudnych zadaniach, zużywa więcej limitu.",
    };
    public string? CheckingModelId => Checking;
    public event Action? Changed;
    public void Raise() => Changed?.Invoke();
    public void Pick(string id) { settings.Model = id; Raise(); }
}

/// <summary>Plays the app's part: submitted text runs a short scripted task.</summary>
internal sealed class FakeApp(CommandPanel panel, FakeCatalog catalog) : IPanelDelegate
{
    private int run;
    private bool listening;
    public Action<string>? Log = null;

    public async void PanelSubmitted(string text)
    {
        if (panel.Model.Phase.IsBusy) return;
        int mine = ++run;
        async Task<bool> Step(int ms) { await Task.Delay(ms); return mine == run; }
        panel.AgentTaskStarted(text);
        panel.AgentPhaseChanged(AgentPhase.Thinking);
        if (!await Step(1200)) return;
        panel.AgentPhaseChanged(AgentPhase.Acting);
        panel.AgentActivity("Otwieram Ustawienia…");
        if (!await Step(1500)) return;
        panel.AgentActivity("Klikam „Wyświetlacz”");
        if (!await Step(1500)) return;
        panel.AgentPhaseChanged(AgentPhase.Confirming);
        bool yes = await panel.AgentConfirmAsync("Zmienić rozdzielczość ekranu na 2560 × 1440?");
        if (mine != run) return;
        panel.AgentPhaseChanged(AgentPhase.Acting);
        string reply = yes ? "Gotowe. Rozdzielczość to teraz 2560 × 1440." : "Dobrze, zostawiam obecną rozdzielczość.";
        for (int i = 1; i <= reply.Length; i += 3) { panel.AgentSaying(reply[..i]); if (!await Step(40)) return; }
        panel.AgentSaid(reply);
        panel.AgentPhaseChanged(AgentPhase.Idle);
    }
    public void PanelRequestedStop() { run++; panel.NoteStopRequested(); panel.AgentPhaseChanged(AgentPhase.Idle); }
    public async void PanelToggledVoice()
    {
        listening = !listening;
        panel.SetListening(listening);
        if (!listening) { var said = panel.Model.LiveTranscript; panel.SetLiveTranscript(null); if (said is not null) { panel.VoiceCommitted(said); await Task.Delay(700); PanelSubmitted(said); } return; }
        string[] words = "Pokaż mi proszę gdzie zmienia się rozdzielczość ekranu w Windows".Split(' ');
        var random = new Random();
        for (int i = 0, ticks = 0; listening; ticks++)
        {
            panel.SetVoiceLevel((float)(0.25 + random.NextDouble() * 0.7));
            if (ticks % 6 == 5 && i < words.Length) panel.SetLiveTranscript(string.Join(' ', words[..++i]));
            await Task.Delay(50);
        }
    }
    public void PanelCancelledVoice() { listening = false; panel.SetListening(false); panel.SetLiveTranscript(null); }
    public void PanelRequestedNewConversation() => panel.ClearConversation();
    public void PanelRequestedSettings() => Log?.Invoke("settings");
    public void PanelRequestedAISetup(SettingsAITarget target) => Log?.Invoke("ai setup " + target);
    public void PanelSelectedModel(string id) => catalog.Pick(id);
    public void PanelSelectedEffort(string level) { catalog.Level = level; catalog.Raise(); }
    public void PanelRequestedShelf() => Log?.Invoke("shelf");
}

internal sealed class StillClock : IBarClock
{
    public double Now { get; set; } = 1000;
    public IDisposable After(double seconds, Action action) => new Nothing();
    private sealed class Nothing : IDisposable { public void Dispose() { } }
}
