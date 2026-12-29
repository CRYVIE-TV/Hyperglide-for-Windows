using System.Diagnostics;
using System.Windows.Threading;
using Hyperglide.Backends;
using Hyperglide.Bar;
using Hyperglide.Core;
using Hyperglide.Phone;
using Hyperglide.Platform;
using Hyperglide.Settings;
using Hyperglide.Voice;
namespace Hyperglide.App;

/// <summary>Command line modes for development, debug builds only:
/// --dump-screen                                   what the model would see of the app in front
/// --survey                                        how well the windows open now can be read: numbers only
/// --dry-run "task" [--model id]                   one real model turn on the real screen; commands are printed, not run
/// --run-task "task" [--model id]                  one real task with real clicks; every question is declined
///   --harmless                                    with --run-task: ends the task before anything is typed, entered, dragged, mailed or done with a tool
///   --interfaces file                             with --run-task: learns interfaces into that file (not the app's own), and says what it knew
///   --test-window exe mode                        with --run-task: starts that window of the tests and ends the task the moment another app is in front, or is to be opened
/// --trace-click label                             clicks that control, then says every moment what had appeared: numbers only; Esc at the end
/// --call "text"                                   one real call to the user's own phone, as these words plan it ("Zadzwoń do mnie za minutę"); he says one sentence
/// --list-models provider                          the models a provider offers
/// --transcribe-bench …                            see TranscribeBench
/// --open app                                      open that app first; nothing is read unless it is then in front
/// --delay seconds                                 wait first, to bring another app to the front</summary>
internal static class DebugModes
{
    private static readonly string[] Modes = ["--dump-screen", "--survey", "--dry-run", "--run-task", "--trace-click", "--call", "--list-models", "--transcribe-bench"];
    public static string? Requested(string[] args) => args.FirstOrDefault(Modes.Contains);

#if DEBUG
    private const int Declined = 4, StoppedByUser = 5;

    public static int Run(string mode, string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (mode == "--transcribe-bench") return TranscribeBench.MainAsync(args, Console.Out).GetAwaiter().GetResult();
        // The same threading as the app: everything on one dispatcher.
        var ui = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(ui));
        int code = 1;
        ui.BeginInvoke(async () =>
        {
            try { code = await RunAsync(mode, args); }
            catch (Exception e) { Console.WriteLine("error: " + e); }
            ui.BeginInvokeShutdown(DispatcherPriority.Background);
        });
        Dispatcher.Run();
        return code;
    }

    private static string? Value(string[] args, string flag) => Array.IndexOf(args, flag) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;

    /// <summary>The app's own way from the words to the ringing phone, without the app. Names and passwords are never printed.</summary>
    private static async Task<int> CallAsync(string text, AppSettings settings, CredentialStore secrets)
    {
        void Say(string what) => Console.WriteLine($"{DateTime.Now:HH:mm:ss.f}  {what}");
        settings.PlannedCallAt = ""; // Those of the app are the app's to make.
        using var jarvis = new JarvisVoice(settings);
        using var calls = new PhoneCalls(settings, secrets, words => TelephoneSpeech.MakeAsync(jarvis, words)) { Log = Say };
        if (calls.Missing is { } missing) { Say(missing); return 2; }
        var last = calls.Phase;
        calls.Changed += () => { if (calls.Phase != last) Say("phase: " + (last = calls.Phase)); };
        var over = new TaskCompletionSource<CallResult>();
        using var alerts = new AlertCenter(settings, new()
        {
            Idle = () => TimeSpan.Zero, IsDark = () => false, IsFullScreen = () => false, IsPhoneOpen = () => false, MayCall = () => calls.Phase == CallPhase.Idle, IsLineBusy = () => calls.Phase != CallPhase.Idle,
            Call = async alert => { Say("he says: " + alert.Words); var result = await calls.CallAsync(alert.Words); over.TrySetResult(result); return result; }, Notify = (_, _) => Task.FromResult(true),
        });
        switch (CallRequest.Of(text))
        {
            case { When: CallWhen.Now }: Say("understood: now"); alerts.Raise(AlertCenter.Asked(CallPromise.AskedNow)); break;
            case { When: CallWhen.Later } later when (later.At is { } time ? alerts.PlanCall(time) : alerts.PlanCall(later.After)) is { } at: Say($"understood: at {at:HH:mm:ss}"); break;
            case var other: Say($"no call: {other?.When.ToString() ?? "not read as one"}"); return 2;
        }
        while (!over.Task.IsCompleted) { alerts.Tick(); await Task.WhenAny(over.Task, Task.Delay(1000)); }
        Say($"result: {await over.Task}, sound from the phone: {(calls.HeardPhone ? "yes" : "no")}");
        return await over.Task == CallResult.Answered ? 0 : 1; // No second try.
    }

    private static async Task<int> RunAsync(string mode, string[] args)
    {
        if (mode == "--survey")
        {
            foreach (var row in await WindowSurvey.RunAsync()) Console.WriteLine(row);
            return 0;
        }
        var settings = new AppSettings(AppSettings.DefaultPath).MakeDraft(); // Never saved.
        var secrets = new CredentialStore();
        var models = new AiModels(settings, new APIKeyStore(new DelegateKeyVault(secrets.Read, secrets.Write, secrets.Delete)));
        CodexAppServer.ConfiguredPath = () => settings.CodexPath;
        if (mode == "--call") return await CallAsync(Value(args, mode) ?? "", settings, secrets);
        if (Value(args, "--model") is { } id) settings.SetModel(id);
        if (mode == "--list-models") return await ListAsync(Value(args, mode) ?? settings.ProviderId(), settings, models);

        using var tracker = new ForegroundTracker();
        using var perception = new PerceptionEngine(settings, tracker);
        await Task.Delay(TimeSpan.FromSeconds(double.TryParse(Value(args, "--delay"), System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 0.3));
        if (Value(args, "--open") is { } app)
        {
            var opened = await new AppLauncher().OpenAsync(app, _ => throw new OperationCanceledException("needs a confirmation"), CancellationToken.None);
            Console.WriteLine(opened.Message);
            await Task.Delay(500);
            if (opened.NotInFront is not null || ForegroundTracker.FrontApp?.Pid != opened.Pid) { Console.WriteLine($"not in front: {app} ({opened.Pid}), but {ForegroundTracker.FrontApp?.AppId}"); return 2; }
        }
        using var window = Value(args, "--test-window") is { } exe ? new TestWindow(exe, args[Array.IndexOf(args, "--test-window") + 2]) : null;
        if (window is not null)
        {
            await Task.Delay(4000);
            if (args.Contains("chat")) window.Ask("page focus"); // Unknown to the page: only gives it the keyboard.
            if (ForegroundTracker.FrontApp?.Pid != window.Pid) { Console.WriteLine("the test window is not in front"); return 2; }
        }
        var clock = Stopwatch.StartNew();
        if (mode == "--dump-screen")
        {
            var seen = await perception.ObserveAsync(true);
            Console.WriteLine(ObservationFormatter.Format(seen));
            Console.WriteLine($"\nread in {clock.ElapsedMilliseconds} ms, screenshot {seen.ScreenshotJpeg?.Length / 1024 ?? 0} KB");
            if (Value(args, "--image") is { } file && seen.ScreenshotJpeg is { } jpeg) File.WriteAllBytes(file, jpeg);
            return 0;
        }

        if (mode == "--trace-click")
        {
            var before = await perception.ObserveAsync(false);
            var control = before.Elements.FirstOrDefault(e => e.Label == Value(args, mode));
            if (control is null) { Console.WriteLine("no such control"); return 2; }
            using var over = new Overlay(settings, new StudioMode(settings));
            var hands = new ActionExecutor(perception, over, settings, tracker);
            if (int.TryParse(Value(args, "--times"), out int times))
            {
                for (int i = 0; i < times; i++)
                {
                    var here = await perception.ObserveAsync(false);
                    if (here.Elements.FirstOrDefault(e => e.Label == control.Label) is not { } c) { Console.WriteLine("gone"); return 2; }
                    if (Value(args, "--away") is { } away)
                    {
                        var (pixels, ms) = (int.Parse(away.Split(',')[0]), int.Parse(away.Split(',')[1]));
                        var at = PointerForTrace();
                        MovePointerForTrace(at.X, at.Y + pixels);
                        await Task.Delay(ms);
                    }
                    hands.Enqueue(new AgentAction.Click(new Target.Element(c.Id)));
                    await hands.DrainAsync();
                    var line = $"{i}: before {here.Elements.Count} ({(c.Focused ? "it had the focus" : "focus " + here.FocusedElement?.Role)})";
                    foreach (int wait in new[] { 20, 150, 400 }) { await Task.Delay(wait); line += $"  menu {(await perception.ObserveAsync(false)).Elements.Count(e => e.Layer == ElementLayer.Menu)}"; }
                    Console.WriteLine(line + "  " + string.Join(" / ", hands.TakeFeedback()));
                    hands.Enqueue(new AgentAction.Key([new KeyCombo(KeyModifiers.None, "escape")]));
                    await hands.DrainAsync();
                    await Task.Delay(int.TryParse(Value(args, "--rest"), out int rest) ? rest : 400);
                }
                return 0;
            }
            hands.Enqueue(new AgentAction.Click(new Target.Element(control.Id)));
            await hands.DrainAsync();
            clock.Restart();
            Console.WriteLine($"{control.Role}, {before.Elements.Count} controls, first mark {ScreenFingerprint.Of(before)}");
            while (clock.ElapsedMilliseconds < 2500)
            {
                long at = clock.ElapsedMilliseconds;
                var now = await perception.ObserveAsync(false);
                var it = now.Elements.FirstOrDefault(e => e.Label == control.Label);
                Console.WriteLine($"{at,5}-{clock.ElapsedMilliseconds,5} ms  {now.Elements.Count,3} controls  menu {now.Elements.Count(e => e.Layer == ElementLayer.Menu)}  popover {now.Elements.Count(e => e.Layer == ElementLayer.Popover)}  focused {now.FocusedElement?.Role}  it {(it is null ? "gone" : it.Focused ? "focused" : "there")}  mark {ScreenFingerprint.Of(now)}");
                await Task.Delay(40);
            }
            hands.Enqueue(new AgentAction.Key([new KeyCombo(KeyModifiers.None, "escape")]));
            await hands.DrainAsync();
            return 0;
        }

        if (Value(args, mode) is not { Length: > 0 } task) { Console.WriteLine($"usage: {mode} \"task\" [--model id]"); return 2; }
        bool real = mode == "--run-task";
        settings.AiActivationState = AIActivationState.Activated;
        if (settings.ApiPreset() is { Backend: ModelBackend.Codex }) await CodexAccountCheck.RunAsync(false);
        var prompt = SystemPrompt.Build(settings.CustomInstructions, settings.AnswersAsJarvis || args.Contains("--jarvis"));
        IModelSession session;
        if (Hyperglide.ForAgent(models.RequestConfig(settings.Model, prompt)) is { } config) session = ModelSessionRouter.MakeAPISession(config);
        else
        {
            var launch = ClaudeCLI.MakeLaunchConfig(models.AgentSettings(), prompt);
            if (launch is null) { Console.WriteLine("error: Claude Code CLI not found."); return 2; }
            session = new ClaudeSession(() => launch, false);
        }
        Console.WriteLine($"model: {models.DisplayName(settings.Model)}  task: {task}");

        var studio = new StudioMode(settings);
        using var overlay = new Overlay(settings, studio);
        var printer = new Printer(real ? new ActionExecutor(perception, overlay, settings, tracker) : null, clock, args.Contains("--harmless"), window?.Pid);
        var ui = new PrintingUI(clock);
        var frozen = models.AgentSettings() with { InstantCommands = false, MaxStepsPerTask = real ? settings.MaxStepsPerTask : 0 };
        var agent = new AgentController(session, perception, printer, ui, () => frozen,
            a => ClaudeCLI.MakeLaunchConfig(a, prompt)) { LocateCli = _ => Task.FromResult(true) };
        Action<ScreenObservation>? onLook = null;
        var judge = new HintJudge();
        ScreenObservation? looked = null;
        if (real && Value(args, "--interfaces") is { } learned)
        {
            var known = agent.Interfaces = new InterfaceMemory(learned, b => b, b => b, () => true);
            var told = new HashSet<string>();
            onLook = seen => { var hints = known.Hints(seen, task); judge.Sees(seen, hints); foreach (var hint in hints) if (told.Add(hint)) Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms  known: {hint}"); };
        }
        using var activity = new UserActivityMonitor();
        string? stoppedBy = null;
        void Stop(string by)
        {
            if (!agent.Phase.IsBusy || stoppedBy is not null) return;
            stoppedBy = by;
            agent.Stop();
        }
        if (real)
        {
            activity.OnDoubleEscape = () => Stop("double Escape");
            activity.OnUserTakeover = () => Stop("mouse or keyboard input");
            activity.Start();
            Console.WriteLine("To abort: press Escape twice, or move the mouse or type.");
        }
        printer.Seen = () => perception.LastObservation;
        printer.OnStep = judge.Clicks;
        printer.OnRefused = () => { Stop("the rule of this trial"); Dispatcher.CurrentDispatcher.BeginInvoke(() => Stop("the rule of this trial")); };
        bool wasBusy = false;
        agent.OnPhaseChange = p => { wasBusy |= p.IsBusy; activity.AgentActive = p.IsBusy; };
        try
        {
            clock.Restart();
            perception.NoteTaskStarted();
            agent.Submit(task, InputSource.Typed);
            while (clock.Elapsed < TimeSpan.FromSeconds(real ? 120 : 60))
            {
                await Task.Delay(50);
                if (perception.LastObservation is { } seen && !ReferenceEquals(seen, looked)) onLook?.Invoke(looked = seen);
                if (!agent.Phase.IsBusy && (wasBusy || agent.Phase.Kind == AgentPhaseKind.Error)) break;
            }
            if (agent.LastMetrics is { } m) Console.WriteLine($"\nscreen {m.PerceptionMs} ms   first token {m.FirstTokenMs} ms   first command {m.FirstActionMs} ms   turn {m.TurnMs} ms");
            string end = $"after {clock.Elapsed.TotalSeconds:0.0} s, {ui.Turns} turns, {printer.Performed} actions, {printer.AtPoints} at coordinates";
            judge.Ends();
            Console.WriteLine($"hints followed: {judge.Right} right, {judge.Wrong} wrong, {judge.Unjudged} not judged; names {judge.NamesRight} of {judge.Names}; failed steps {printer.Failed}");
            if (agent.Phase.IsBusy) { agent.Stop(); Console.WriteLine("timed out " + end); return 3; }
            if (agent.Phase is { Kind: AgentPhaseKind.Error, Message: var message }) { Console.WriteLine($"error {end}: {message}"); return 1; }
            if (stoppedBy is not null) { Console.WriteLine($"stopped by {stoppedBy} {end}"); return StoppedByUser; }
            if (ui.Declined > 0) { Console.WriteLine($"stopped at a question (declined) {end}"); return Declined; }
            Console.WriteLine("done " + end);
            return 0;
        }
        finally
        {
            session.Shutdown();
            perception.StopCapture();
            if (window is not null) Console.WriteLine("the window's own log: " + window.Ask("log"));
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point at);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    private static System.Drawing.Point PointerForTrace() { GetCursorPos(out var at); return at; }
    private static void MovePointerForTrace(int x, int y) => SetCursorPos(x, y);

    private static async Task<int> ListAsync(string provider, AppSettings settings, AiModels models)
    {
        if (ModelPreset.Preset(provider) is not { } preset) { Console.WriteLine("Providers: " + string.Join(", ", ModelPreset.All.Select(p => p.Id))); return 2; }
        if (models.RequestConfig(ModelChoice.ApiId(preset, settings.LastModel(preset))) is not { } config) return 2;
        foreach (var name in await HTTPModelSession.ListModelsAsync(config, preset.ModelsURL)) Console.WriteLine(name);
        return 0;
    }

    /// <summary>Prints every action; performs it only with an executor.</summary>
    private sealed class Printer : IActionExecuting, IActionExecutorDelegate
    {
        private readonly IActionExecuting? inner;
        private readonly Stopwatch clock;
        private readonly bool harmless;
        private readonly int? onlyIn;
        public int Performed { get; private set; }
        public int AtPoints { get; private set; }
        public Action? OnRefused { get; set; }
        public int Failed { get; private set; }
        public Func<ScreenObservation?>? Seen { get; set; }
        public Action<AgentAction>? OnStep { get; set; }
        /// <summary>Changes a setting at once: a switch, a slider, a mute button.</summary>
        private bool Switches(AgentAction action) => action is AgentAction.Click { Target: Target.Element { Id: var id } } && Seen?.Invoke()?.Elements.FirstOrDefault(e => e.Id == id) is { } e
            && (e.Role is "AXCheckBox" or "AXSwitch" or "AXToggle" or "AXSlider" or "AXRadioButton" or "AXIncrementor" || e.Label.Contains("mute", StringComparison.OrdinalIgnoreCase));
        public IActionExecutorDelegate? Delegate { get; set; }
        public Printer(IActionExecuting? inner, Stopwatch clock, bool harmless, int? onlyIn)
        {
            (this.inner, this.clock, this.harmless, this.onlyIn) = (inner, clock, harmless, onlyIn);
            if (inner is not null) inner.Delegate = this;
        }
        public bool IsPaused { get => inner?.IsPaused ?? false; set { if (inner is not null) inner.IsPaused = value; } }
        public bool IsIdle => inner?.IsIdle ?? true;
        public int? OpenedAppPid => inner?.OpenedAppPid;
        public void Enqueue(AgentAction action) { 
            if (onlyIn is not null && action is (AgentAction.Open or AgentAction.SendMail or AgentAction.ListMail or AgentAction.ReadMail or AgentAction.Use) || harmless && (Switches(action) || action is AgentAction.Type or AgentAction.Set or AgentAction.Drag or AgentAction.SendMail or AgentAction.ListMail or AgentAction.ReadMail or AgentAction.Use
                || action is AgentAction.Key key && key.Combos.Any(c => c.EntersText() || c.IsReturn())))
            {
                Print("REFUSED " + action.GetType().Name + (action is AgentAction.Key k ? " " + string.Join(' ', k.Combos) : ""));
                OnRefused?.Invoke();
                return;
            }
            if (inner is null) Print(action.ShortDescription()); else inner.Enqueue(action);
        }
        public Task DrainAsync() => inner?.DrainAsync() ?? Task.CompletedTask;
        public void CancelAll() => inner?.CancelAll();
        public IReadOnlyList<string> TakeFeedback() => inner?.TakeFeedback() ?? [];
        public string? TakeToolAnswers() => inner?.TakeToolAnswers();
        public string? TakeMail() => inner?.TakeMail();
        public void TaskEnded() => inner?.TaskEnded();
        // The executor's description hides what it types into protected fields.
        public void ExecutorWillPerform(AgentAction action, string description) { if (Strayed(action)) return; Performed++; if (action.TouchesUI && action is not AgentAction.Move) OnStep?.Invoke(action); if (action is AgentAction.Click { Target: Target.Point }) AtPoints++; Print(harmless ? action.ShortDescription() : description); Delegate?.ExecutorWillPerform(action, description); }
        public Task ExecutorIsNextAsync(AgentAction action) => Strayed(action) ? Task.CompletedTask : Delegate?.ExecutorIsNextAsync(action) ?? Task.CompletedTask;
        private bool Strayed(AgentAction action)
        {
            if (onlyIn is null || !action.TouchesUI || ForegroundTracker.FrontApp?.Pid == onlyIn) return false;
            Print("another app is in front");
            OnRefused?.Invoke();
            return true;
        }
        public bool ExecutorHasOrder(IReadOnlyList<string> recipients) => Delegate?.ExecutorHasOrder(recipients) == true;
        public bool ExecutorHasOrder() => Delegate?.ExecutorHasOrder() == true;
        public bool ExecutorTakesOrders() => Delegate?.ExecutorTakesOrders() == true;
        public void ExecutorDidFail(AgentAction action, string error) { Failed++; Print("FAILED " + error); Delegate?.ExecutorDidFail(action, error); }
        public Task<bool> ExecutorNeedsConfirmationAsync(string message) => Delegate?.ExecutorNeedsConfirmationAsync(message) ?? Task.FromResult(false);
        public void ExecutorDidSay(string text) => Delegate?.ExecutorDidSay(text);
        private void Print(string text) => Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms  {text}");
    }

    /// <summary>Whether what a hint promised was there after the model's click on its control: judged by the names on the screen, not by what the memory
    /// learned from it. A step that came before the next look leaves the hint before it unjudged.</summary>
    private sealed class HintJudge
    {
        private Dictionary<int, string[]> promised = [];
        private string[]? open;
        private ScreenObservation? clickedOn;
        private bool looked;
        public int Right, Wrong, Unjudged, Names, NamesRight;
        private int best;

        public void Sees(ScreenObservation screen, IReadOnlyList<string> hints)
        {
            if (open is not null && !ReferenceEquals(screen, clickedOn))
            {
                looked = true;
                var there = (screen.Whole ?? []).Concat(screen.Elements).Select(e => e.Label).ToList();
                best = Math.Max(best, open.Count(name => there.Any(label => Is(label, name))));
            }
            promised = [];
            foreach (var hint in hints)
                if (System.Text.RegularExpressions.Regex.Match(hint, @"^click ((?:#\d+ ?)+): (?:opened|led)") is { Success: true } m)
                    foreach (var id in m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        promised[int.Parse(id[1..])] = [.. System.Text.RegularExpressions.Regex.Matches(hint, "“([^”]*)”").Select(n => n.Groups[1].Value)];
            clickedOn = screen;
        }
        /// <summary>The label, or the label with its shortcut or dots after it.</summary>
        private static bool Is(string label, string name) => label.StartsWith(name, StringComparison.Ordinal)
            && (label.Length == name.Length || label[name.Length] is '…' or '.' or ':' || new[] { " (", " Ctrl", " Alt", " Shift", " Win" }.Any(s => label[name.Length..].StartsWith(s, StringComparison.OrdinalIgnoreCase)));
        public void Clicks(AgentAction step)
        {
            Ends();
            if (step is AgentAction.Click { Target: Target.Element { Id: var id } } && promised.TryGetValue(id, out var names) && names.Length > 0) (open, looked, best) = (names, false, 0);
        }
        public void Ends()
        {
            if (open is null) return;
            if (!looked) Unjudged++;
            else
            {
                if (best == open.Length) Right++; else Wrong++;
                Names += open.Length;
                NamesRight += best;
            }
            open = null;
        }
    }

    /// <summary>The window of the desktop tests: answers one line for each line.</summary>
    private sealed class TestWindow : IDisposable
    {
        private readonly Process process;
        public TestWindow(string exe, string mode)
        {
            process = Process.Start(new ProcessStartInfo(exe, mode) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
            process.StandardOutput.ReadLine();
        }
        public int Pid => process.Id;
        public string Ask(string line) { process.StandardInput.WriteLine(line); return process.StandardOutput.ReadLine() ?? ""; }
        public void Dispose()
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(5000)) process.Kill();
            process.Dispose();
        }
    }

    private sealed class PrintingUI(Stopwatch clock) : IAgentUI
    {
        public int Declined { get; private set; }
        public int Turns { get; private set; }
        public void AgentPhaseChanged(AgentPhase phase) { }
        public void AgentActivity(string? text) { }
        public void AgentOutcome(TaskOutcome outcome) => Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms  outcome: {outcome.Kind}, {outcome.Cause}");
        public void AgentSaid(string text) => Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms  say: {text}");
        public void AgentError(string text) => Console.WriteLine("error: " + text);
        public Task<bool> AgentConfirmAsync(string question)
        {
            Declined++;
            Console.WriteLine($"           question: {question} -> declined");
            return Task.FromResult(false);
        }
        public void AgentMetrics(TurnMetrics metrics) => Turns++;
        public void AgentTaskStarted(string instruction) { }
    }
#endif
}
