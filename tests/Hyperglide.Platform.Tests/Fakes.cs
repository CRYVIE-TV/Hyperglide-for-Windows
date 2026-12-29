using System.Collections.Concurrent;
using Hyperglide.Core;
namespace Hyperglide.Platform.Tests;

/// <summary>Runs a test on one thread with a message queue, as the UI thread does.</summary>
internal static class Pump
{
    private sealed class Context : SynchronizationContext
    {
        public readonly BlockingCollection<(SendOrPostCallback, object?)> Work = [];
        public override void Post(SendOrPostCallback d, object? state) { try { Work.Add((d, state)); } catch (InvalidOperationException) { } }
        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();
    }

    public static void Run(Func<Task> test)
    {
        var before = SynchronizationContext.Current;
        var context = new Context();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = test();
            task.ContinueWith(_ => context.Work.CompleteAdding(), TaskScheduler.Default);
            foreach (var (call, state) in context.Work.GetConsumingEnumerable()) call(state);
            task.GetAwaiter().GetResult();
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }
}

internal sealed record FakeForm
{
    public string AppName { get; init; } = "Outlook";
    public string AppId { get; init; } = "outlook";
    public int Pid { get; init; } = 4242;
    public string ElementLabel { get; init; } = "Wyślij";
    public string ElementKey { get; init; } = "el-send-1";
    public string Recipient { get; init; } = "alice@example.com";
    public string? Amount { get; init; } = "10,00 zł";
    public string Content { get; init; } = "Dzień dobry";
    public string? Secret { get; init; }
    public string? Warning { get; init; }
    public bool IsComplete { get; init; } = true;
    public bool Readable { get; init; } = true;

    public ConsentRead Read(ConsentRequest r)
    {
        var fields = new List<ConsentField>
        {
            new(ConsentFieldKind.Recipient, "Odbiorca", Recipient, false, Readable, r.Salt), new(ConsentFieldKind.Subject, "Temat", "Raport", false, true, r.Salt),
            new(ConsentFieldKind.Content, "Treść", r.TypedText ?? Content, r.TypedTextIsSensitive, true, r.Salt),
        };
        if (Amount is not null) fields.Add(new(ConsentFieldKind.Amount, "Kwota", Amount, false, true, r.Salt));
        if (Secret is not null) fields.Add(new(ConsentFieldKind.Other, "Hasło", Secret, true, true, r.Salt));
        return ConsentRead.Verified(new(r.Operation, new()
        {
            AppName = AppName, AppId = AppId, Pid = Pid, WindowTitle = "Nowa wiadomość", WindowIdentity = "win-1", ElementRole = "AXButton", ElementId = r.ElementId ?? 9, ElementLabel = ElementLabel, ElementIdentityKey = ElementKey,
        }, r.Salt, r.Detail, r.Payload, fields, Warning, Warning, IsComplete, r.IsRisky));
    }
}

internal sealed class FakeAccess : IActuationAccess
{
    public FakeForm Form = new();
    public double Clock = 1000;
    public Func<FrontApp?>? OnFront;
    public Func<ConsentRequest, ConsentRead>? OnCapture;
    public Func<PointD, HitElement?> OnHit = _ => null;
    public Func<Task<FocusedField>> OnFocus = () => Task.FromResult(new FocusedField(null, "AXTextField", FieldSecurity.NotSecure, []));
    public Func<FocusedField>? OnDescribe;
    public Func<string, LiveKeyTarget?>? OnKeyTarget;
    public LiveIdentity? Identity;
    public Coverage Cover = Coverage.Clear;
    public FrameReading Frame = new(FrameState.Unavailable);
    public Func<TextState?> OnTextState = () => null;
    public Func<bool> OnSetFocus = () => false;
    public FocusRelation Relation = FocusRelation.Same;
    public PressOutcome Press = PressOutcome.Unsupported;
    public string? Blocked;
    public bool Releases = true;

    public FrontApp? Front => OnFront is null ? new(Form.Pid, Form.AppName, Form.AppId) : OnFront();
    public int OwnPid => 1;
    public IReadOnlyList<RectD> Screens => [new(0, 0, 1280, 800)];
    public string? BlockedApp(PointD? point) => Blocked;
    public double Uptime => Clock;
    public Task<bool> ReleaseKeyboardAsync() => Task.FromResult(Releases);
    public IDisposable? LetMouseThrough(IReadOnlyList<PointD> points) => null;
    public Task WaitAsync(TimeSpan time, CancellationToken cancel) { Clock += time.TotalSeconds; return Task.CompletedTask; }
    public Task<ConsentRead> CaptureAsync(ConsentRequest request) => Task.FromResult(OnCapture?.Invoke(request) ?? Form.Read(request));
    public Task<HitElement?> HitAsync(PointD point) => Task.FromResult(OnHit(point));
    public Task<bool> HitsAsync(object element, PointD point) => Task.FromResult(true);
    public Task<FocusedField> FocusedFieldAsync() => OnFocus();
    public Task<FocusedField> DescribeAsync(object element) => Task.FromResult(OnDescribe!());
    public Task<LiveKeyTarget?> KeyTargetAsync(string key) => Task.FromResult(OnKeyTarget is { } f ? f(key)
        : new(new() { Id = 0, Role = "AXButton", Label = Form.ElementLabel, Focused = true }, null, Form.Warning));
    public Task<LiveIdentity?> IdentityAsync(object element) => Task.FromResult(Identity);
    public Task<string?> DialogTextAsync(object element) => Task.FromResult(Form.Warning);
    public Task<Coverage> CoverageAsync(PointD point, object element) => Task.FromResult(Cover);
    public Task<FrameReading> FrameAsync(object element) => Task.FromResult(Frame);
    public Task<TextState?> TextStateAsync(object element) => Task.FromResult(OnTextState());
    public Task<bool> SetFocusAsync(object element) => Task.FromResult(OnSetFocus());
    public Task<FocusRelation> RelationAsync(ElementRef? focused, object target) => Task.FromResult(Relation);
    public Task<PressOutcome> PressAsync(object element) => Task.FromResult(Press);
    public bool? StartsProgram = false;
    public Task<bool?> StartsProgramAsync(PointD? point) => Task.FromResult(StartsProgram);
    public Task<bool?> IsInsideWebPageAsync(object element) => Task.FromResult<bool?>(false);
}

/// <summary>Records what would have been clicked and typed.</summary>
internal sealed class FakeInput : IAgentInput
{
    public readonly List<PointD> Clicks = [], Moves = [];
    public readonly List<(PointD, PointD)> Drags = [];
    public readonly List<(PointD?, int, int)> Scrolls = [];
    public readonly List<string> Typed = [];
    public readonly List<IReadOnlyList<KeyCombo>> Keys = [];
    public Action? OnMove;
    public Action<IReadOnlyList<KeyCombo>>? OnPress;
    public string KeyText => string.Join(' ', Keys.Select(k => $"[{string.Join(' ', k.Select(c => c.DisplayName))}]"));
    public bool IsUntouched => Clicks.Count + Typed.Count + Keys.Count == 0;

    public PointD MouseLocation { get; set; }
    public Task MoveAsync(PointD to, TimeSpan duration, CancellationToken cancel) { Moves.Add(to); OnMove?.Invoke(); return Task.CompletedTask; }
    public Task ClickAsync(PointD at, MouseButton button, int count, KeyModifiers modifiers, CancellationToken cancel) { Clicks.Add(at); return Task.CompletedTask; }
    public Task DragAsync(PointD from, PointD to, TimeSpan duration, CancellationToken cancel) { Drags.Add((from, to)); return Task.CompletedTask; }
    public Task ScrollAsync(PointD? at, int dx, int dy, CancellationToken cancel) { Scrolls.Add((at, dx, dy)); return Task.CompletedTask; }
    public bool WillPaste(string text) => text.Length > 400;
    public async Task TypeAsync(string text, Func<Task> validate, Action? entered, CancellationToken cancel)
    {
        if (WillPaste(text) || text.Any(c => c is not ('\t' or '\n' or '\r'))) await validate();
        Typed.Add(text);
        entered?.Invoke();
    }
    public Task PressAsync(IReadOnlyList<KeyCombo> combos, CancellationToken cancel) { Keys.Add(combos); OnPress?.Invoke(combos); return Task.CompletedTask; }
    public ClipboardText Clipboard = new(true, null, 1);
    public Task<ClipboardText> ClipboardTextAsync() => Task.FromResult(Clipboard);
    public uint ClipboardStamp => Clipboard.Stamp;
    public IReadOnlyList<string> UnknownKeys(IEnumerable<KeyCombo> combos) => [.. combos.Where(c => c.Key == "nokey").Select(c => c.Key)];
}

internal sealed class FakeOpener : IAppOpener
{
    public readonly List<string> Opened = [];
    public readonly OpenResult? Result = null;
    public string? Prompt;
    public void Prewarm() { }
    public async Task<OpenResult> OpenAsync(string target, Func<string, Task> approve, CancellationToken cancel)
    {
        if (Prompt is not null) await approve(Prompt);
        Opened.Add(target);
        return Result ?? new("opened " + target, null, 4242);
    }
    public Task<OpenResult> OpenWebPageAsync(Uri url, FrontBrowser browser, CancellationToken cancel) { Opened.Add("tab " + url.OriginalString); return Task.FromResult(Result ?? new OpenResult("opened " + url.OriginalString, null, 4242)); }
}

internal sealed class FakeResolver : IElementResolving
{
    private static UIElementInfo Make(int id, string role, string label, double x, double y) => new() { Id = id, Role = role, Label = label, Frame = new(x, y, 100, 32) };
    public Dictionary<int, UIElementInfo> Elements = new[]
    {
        Make(9, "AXButton", "Wyślij", 300, 240), Make(10, "AXButton", "Zapłać", 420, 240), Make(11, "AXImage", "Dokument.pdf", 100, 100), Make(12, "AXRow", "Kosz", 900, 700), Make(13, "AXButton", "Dalej", 540, 240),
    }.ToDictionary(e => e.Id);
    public Dictionary<int, object> Native = [];
    public DateTimeOffset Stamp = DateTimeOffset.Now;
    public string SeenApp = "Outlook";
    public Canvas CurrentCanvas => new(new(0, 0, 1280, 800), new(1280, 800));
    public ScreenObservation? LastObservation => new() { AppName = SeenApp, AppId = SeenApp.ToLowerInvariant(), Pid = 4242, WindowTitle = "Nowa wiadomość", Canvas = CurrentCanvas, Elements = [.. Elements.Values], Timestamp = Stamp, PictureMark = PictureMark };
    public int? PictureMark;
    public Func<RectD, bool?> OnLooksSame = _ => null;
    public Task<bool?> LooksSameAsync(RectD place) => Task.FromResult(OnLooksSame(place));
    public ResolvedElement? Resolve(int id) => Elements.TryGetValue(id, out var e) ? new(e, Native.GetValueOrDefault(id), 4242) : null;
}

internal sealed class FakeOverlay : IOverlayPresenting
{
    public readonly List<ResolvedAnnotation> Drawn = [];
    public int Cleared;
    public Guid ShowAnnotation(ResolvedAnnotation annotation) { Drawn.Add(annotation); return Guid.NewGuid(); }
    public void RemoveAnnotation(Guid id) { }
    public void ClearAnnotations() => Cleared++;
    public void MoveAgentCursor(PointD point, TimeSpan duration) { }
    public void ShowClickRipple(PointD point) { }
    public void HideAgentCursor() { }
    public void SetWorking(bool working) { }
    public void TaskEnded() { }
    public void UserPointerMoved(PointD point) { }
    public void AgentPointerMoved(PointD point) { }
    public bool HasAnnotations => false;
}

internal sealed class FakeDelegate : IActionExecutorDelegate
{
    public readonly List<string> Prompts = [], Failures = [], Descriptions = [], Said = [];
    public Func<string, bool> OnPrompt = _ => true;
    public Action? OnAnnounce;
    public void ExecutorWillPerform(AgentAction action, string description) { Descriptions.Add(description); OnAnnounce?.Invoke(); }
    public void ExecutorDidFail(AgentAction action, string error) => Failures.Add(error);
    public Task<bool> ExecutorNeedsConfirmationAsync(string message) { Prompts.Add(message); return Task.FromResult(OnPrompt(message)); }
    public void ExecutorDidSay(string text) => Said.Add(text);
    public string? Ordered;
    public bool TakesOrders = true;
    public bool ExecutorTakesOrders() => TakesOrders;
    public bool ExecutorHasOrder() => Ordered is not null;
    public bool ExecutorHasOrder(IReadOnlyList<string> recipients) { bool yes = recipients.Count > 0 && recipients.All(r => r == Ordered); if (yes) Ordered = null; return yes; }
}

internal sealed class Rig
{
    public readonly FakeAccess Access = new();
    public readonly FakeInput Input = new();
    public readonly FakeOpener Opener = new();
    public readonly FakeResolver Resolver = new();
    public readonly FakeOverlay Overlay = new();
    public readonly FakeDelegate Delegate = new();
    public readonly AppSettings Settings = new(); // Kept in memory only.
    public readonly ActionExecutor Executor;

    public Rig(bool confirmEveryChange = false, IAgentInput? input = null)
    {
        Settings.ConfirmEveryChange = confirmEveryChange;
        Executor = new(Resolver, Overlay, Settings, Access, input ?? Input, Opener) { Delegate = Delegate };
    }

    /// <summary>#9 becomes a text field with a live element.</summary>
    public Rig WithField(Func<FocusedField> describe)
    {
        Resolver.Elements[9] = Resolver.Elements[9] with { Role = "AXTextField", Label = "Login" };
        Resolver.Native[9] = new object();
        Access.Identity = new("AXTextField", "Login", true);
        Access.OnDescribe = describe;
        return this;
    }

    /// <summary>All on one thread at a time, as in the app: else the queue may run before the next action is in it.</summary>
    public Task Run(params AgentAction[] actions)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new OneAtATime().Post(async _ =>
        {
            try
            {
                foreach (var a in actions) Executor.Enqueue(a);
                await Executor.DrainAsync();
                done.SetResult();
            }
            catch (Exception e) { done.SetException(e); }
        }, null);
        return done.Task;
    }

    private sealed class OneAtATime : SynchronizationContext
    {
        private readonly Lock gate = new();
        private Task last = Task.CompletedTask;
        public override void Post(SendOrPostCallback step, object? state)
        {
            lock (gate) last = last.ContinueWith(_ => { SetSynchronizationContext(this); try { step(state); } finally { SetSynchronizationContext(null); } }, TaskScheduler.Default);
        }
    }
}
