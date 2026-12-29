using System.Diagnostics;
using Hyperglide.Core;
using Windows.Win32.UI.WindowsAndMessaging;
using Xunit.Abstractions;
namespace Hyperglide.Platform.Tests;

/// <summary>Real accessibility and real input, into the test app's own window only. Every post first checks that this window is in front and that the
/// pointer's target lies over it; otherwise the test ends without sending.</summary>
[Collection("Desktop"), Trait("Category", "Desktop")]
public sealed class ActuationDesktopTests(ITestOutputHelper output)
{
    private sealed class NotInFront : Exception;

    /// <summary>Checks where the pointer would land. The foreground is checked again in Post, before every single batch of events.</summary>
    private sealed class Guarded(TestWindow w, IAgentInput inner) : IAgentInput
    {
        private void Check(PointD? at = null)
        {
            var front = Win.Foreground;
            if (Win.Pid(front) != w.Pid) throw new NotInFront();
            if (at is { } p && Win.Pid(Win.Root(PInvoke.WindowFromPoint(new((int)p.X, (int)p.Y)))) != w.Pid) throw new NotInFront();
        }
        public PointD MouseLocation => inner.MouseLocation;
        public Task MoveAsync(PointD to, TimeSpan duration, CancellationToken cancel) { Check(to); return inner.MoveAsync(to, duration, cancel); }
        public Task ClickAsync(PointD at, MouseButton button, int count, KeyModifiers modifiers, CancellationToken cancel) { Check(at); return inner.ClickAsync(at, button, count, modifiers, cancel); }
        public Task DragAsync(PointD from, PointD to, TimeSpan duration, CancellationToken cancel) { Check(from); Check(to); return inner.DragAsync(from, to, duration, cancel); }
        public Task ScrollAsync(PointD? at, int dx, int dy, CancellationToken cancel) { Check(at ?? MouseLocation); return inner.ScrollAsync(at, dx, dy, cancel); }
        public bool WillPaste(string text) => inner.WillPaste(text);
        public Task TypeAsync(string text, Func<Task> validate, Action? entered, CancellationToken cancel) { Check(); return inner.TypeAsync(text, async () => { await validate(); Check(); }, entered, cancel); }
        public Task PressAsync(IReadOnlyList<KeyCombo> combos, CancellationToken cancel) { Check(); return inner.PressAsync(combos, cancel); }
        public IReadOnlyList<string> UnknownKeys(IEnumerable<KeyCombo> combos) => inner.UnknownKeys(combos);
        public Task<ClipboardText> ClipboardTextAsync() => inner.ClipboardTextAsync();
        public uint ClipboardStamp => inner.ClipboardStamp;
    }

    private sealed class Live : IDisposable
    {
        public readonly TestWindow Window;
        public readonly ForegroundTracker Tracker = new();
        public readonly PerceptionEngine Engine;
        public readonly UiaAccess Access;
        public readonly ActionExecutor Executor;
        public readonly FakeDelegate Delegate = new();
        public readonly FakeClipboard Clipboard = new();
        public Live(string mode = "form")
        {
            Window = new(mode);
            var settings = new AppSettings();
            Engine = new(settings, Tracker) { WindowForTesting = Window.Handle };
            Access = new(Tracker);
            Executor = new(Engine, new FakeOverlay(), settings, Access, new Guarded(Window, new InputController(Clipboard, Access.PasteProbeAsync, Post, () => Win.Cursor, k => (PInvoke.GetAsyncKeyState((int)k) & 0x8000) != 0, InputQueue.HandledAsync)), new FakeOpener()) { Delegate = Delegate };
        }
        private void Post(Windows.Win32.UI.Input.KeyboardAndMouse.INPUT[] events)
        {
            if (Win.Pid(Win.Foreground) != Window.Pid) throw new NotInFront();
            InputController.Send(events);
        }
        public async Task<UIElementInfo> Find(string label) { await Engine.ObserveAsync(false); return Engine.LastObservation!.Elements.First(e => e.Label == label && e.Role != "AXStaticText"); }
        public async Task<Target> On(string label) => new Target.Element((await Find(label)).Id);
        public async Task<bool> Run(params AgentAction[] actions)
        {
            if (!Window.BringToFront()) return false;
            foreach (var a in actions) Executor.Enqueue(a);
            await Executor.DrainAsync();
            return true;
        }
        public void Dispose() { Access.Dispose(); Engine.Dispose(); Tracker.Dispose(); Window.Dispose(); }
    }

    /// <summary>The app handles queued input a little after it was sent.</summary>
    private async Task Eventually<T>(T expected, Func<T> read)
    {
        var clock = Stopwatch.StartNew();
        while (!Equals(expected, read()) && clock.ElapsedMilliseconds < 1000) await Task.Delay(5);
        output.WriteLine($"arrived after {clock.ElapsedMilliseconds} ms");
        Assert.Equal(expected, read());
    }

    private void With(Func<Live, Task> test, string mode = "form") => Pump.Run(async () =>
    {
        using var live = new Live(mode);
        if (!live.Window.BringToFront()) { output.WriteLine("SKIPPED: the test window did not come to the front"); return; }
        await test(live);
        foreach (var f in live.Delegate.Failures) output.WriteLine("failure: " + f);
    });

    [Fact] public void ReadsFocusPasswordCoverageAndDefaultButton() => With(async live =>
    {
        live.Window.Ask("focus name");
        var clock = Stopwatch.StartNew();
        var name = await live.Access.FocusedFieldAsync();
        output.WriteLine($"focused field {clock.ElapsedMilliseconds} ms");
        Assert.Equal(("AXTextField", FieldSecurity.NotSecure, false), (name.Role, name.Security, name.IsPassword));
        Assert.Contains("Full name", name.Labels);
        live.Window.Ask("focus secret");
        var secret = await live.Access.FocusedFieldAsync();
        Assert.True(secret.IsPassword);
        Assert.False(secret.IsSameElement(name));

        var save = await live.Find("Save");
        var native = live.Engine.Resolve(save.Id)!.NativeElement!;
        clock.Restart();
        Assert.Equal(new LiveIdentity("AXButton", "Save", true), await live.Access.IdentityAsync(native));
        var frame = await live.Access.FrameAsync(native);
        Assert.Equal(FrameState.Known, frame.State);
        var center = new PointD(frame.Frame.MidX, frame.Frame.MidY);
        Assert.Equal(CoverageKind.Clear, (await live.Access.CoverageAsync(center, native)).Kind);
        Assert.Equal("Save", (await live.Access.HitAsync(center))!.Info.Label);
        output.WriteLine($"identity, frame, coverage and hit {clock.ElapsedMilliseconds} ms");

        clock.Restart();
        var capture = await live.Access.CaptureAsync(new(ConsentOperation.Click, "click", true) { Element = native, ElementId = save.Id });
        output.WriteLine($"consent capture {clock.ElapsedMilliseconds} ms");
        Assert.NotNull(capture.Snapshot);

        live.Window.Ask("dialog");
        await Task.Delay(600);
        Assert.NotEqual(CoverageKind.Clear, (await live.Access.CoverageAsync(center, native)).Kind);
        var key = await live.Access.KeyTargetAsync("return");
        Assert.Equal("Delete", key?.DefaultButton?.Label);
        Assert.Contains("report.docx", await live.Access.DialogTextAsync((await live.Access.FocusedFieldAsync()).Element!.Native!));
    });

    [Fact] public void TypesClicksAndScrollsForReal() => With(async live =>
    {
        var w = live.Window;
        const string text = "Zażółć gęślą jaźń 👍🏽 @#{}[] end";
        if (!await live.Run(new AgentAction.Set(await live.On("Full name"), "old"), new AgentAction.Set(await live.On("Full name"), text))) return;
        await Eventually(text, () => w.Text());
        await live.Run(new AgentAction.Click(await live.On("Notes")), new AgentAction.Type("first\nsecond"));
        await Eventually("first\r\nsecond", () => w.Text("notes"));
        await live.Run(new AgentAction.Click(await live.On("Save")));
        await Eventually(true, () => w.Ask("log").Contains("saved"));
        await live.Run(new AgentAction.Click(await live.On("Save"), MouseButton.Left, 2), new AgentAction.Click(await live.On("Save"), MouseButton.Right));
        await Eventually(true, () => w.Ask("log").Contains("double"));
        await Eventually(true, () => w.Ask("log").Contains("right"));
        // Ctrl+A, Ctrl+C-free: select all and delete.
        await live.Run(new AgentAction.Click(await live.On("Full name")), new AgentAction.Key([new(KeyModifiers.Control, "a"), new(0, "delete")]));
        await Eventually("", () => w.Text());
        await live.Run(new AgentAction.Click(await live.On("Full name")), new AgentAction.Scroll(await live.On("Save"), 0, 6));
        await Task.Delay(200);
        Assert.True(int.Parse(w.Ask("scroll")) > 0, w.Ask("log"));
        Assert.Empty(live.Delegate.Failures);
    });

    [Fact] public void NeverTypesIntoThePasswordField() => With(async live =>
    {
        await live.Run(new AgentAction.Click(await live.On("Password")), new AgentAction.Type("synthetic"));
        live.Executor.TakeFeedback();
        await live.Run(new AgentAction.Set(await live.On("Password"), "synthetic"));
        live.Executor.TakeFeedback();
        await live.Run(new AgentAction.Set(await live.On("Full name"), "user\tsynthetic"));
        await Eventually("user", () => live.Window.Text());
        await Eventually("", () => live.Window.Text("secret"));
        Assert.Equal(3, live.Delegate.Failures.Count);
        Assert.All(live.Delegate.Failures, f => Assert.StartsWith(ConsentGuard.StopMessage(ConsentStopReason.Password), f));
        live.Delegate.Failures.Clear();
    });

    [Fact] public void ReturnOnADeleteDialogAsksAndANoPressesNothing() => With(async live =>
    {
        live.Window.Ask("dialog");
        await Task.Delay(600);
        var dialog = Win.TopLevel(h => Win.Pid(h) == live.Window.Pid && Win.Title(h) == "Delete file?").First();
        live.Engine.WindowForTesting = dialog;
        await live.Engine.ObserveAsync(false);
        if (Win.Foreground != dialog) { output.WriteLine("SKIPPED: the dialog is not in front"); return; }
        live.Delegate.OnPrompt = _ => false;
        live.Executor.Enqueue(new AgentAction.Key([new(0, "return")]));
        await live.Executor.DrainAsync();
        Assert.Contains("report.docx", Assert.Single(live.Delegate.Prompts));
        Assert.DoesNotContain("deleted", live.Window.Ask("log"));
        live.Executor.TakeFeedback();
        live.Delegate.OnPrompt = _ => true;
        live.Executor.Enqueue(new AgentAction.Click(new Target.Element(live.Engine.LastObservation!.Elements.First(e => e.Label == "Delete").Id)));
        await live.Executor.DrainAsync();
        Assert.Equal(2, live.Delegate.Prompts.Count);
        await Eventually(true, () => live.Window.Ask("log").Contains("deleted"));
    });

    [Fact] public void TheMonitorTellsTheAgentsInputFromTheUsers() => With(async live =>
    {
        using var monitor = new UserActivityMonitor { AgentActive = true };
        int takeovers = 0;
        monitor.OnUserTakeover = () => takeovers++;
        monitor.Start();
        await Task.Delay(100);
        await live.Run(new AgentAction.Click(await live.On("Full name")), new AgentAction.Type("abc"));
        await Task.Delay(100);
        output.WriteLine($"takeovers {takeovers}"); // Not asserted as zero: the person at this PC may be using it.
        await Eventually("abc", () => live.Window.Text());
    });

    /// <summary>Accessibility reads between chunks once turned a queued character into another one (see InputQueue).</summary>
    [Fact] public void ReadingTheFocusBetweenChunksDoesNotGarbleText() => With(async live =>
    {
        var text = string.Concat(Enumerable.Range(0, 100).Select(i => (char)(0x100 + i)));
        for (int i = 0; i < int.Parse(Environment.GetEnvironmentVariable("TEXTS") ?? "10"); i++)
        {
            var set = new AgentAction.Set(await live.On("Full name"), text);
            var clock = Stopwatch.StartNew();
            await live.Run(set);
            output.WriteLine($"set {clock.ElapsedMilliseconds} ms");
            await Eventually(text, () => live.Window.Text());
        }
    });

    /// <summary>The browser part of the test window now and then takes the front for itself for a moment, and other windows may come up too. The page counts
    /// that: only then is it tried again. Without it whatever is missing is a failure.</summary>
    [Fact] public void WorksInAWebPage() => With(async live =>
    {
        const string text = "Zażółć gęślą jaźń 👍🏽 @#{}[] end";
        for (int attempt = 1; ; attempt++)
        {
            live.Delegate.Failures.Clear(); live.Delegate.Prompts.Clear(); live.Executor.TakeFeedback();
            live.Window.Ask("js window.blurs = 0; window.onblur = () => { window.blurs++; }; 1");
            try { await Once(); return; }
            catch (Exception e) when (attempt < 5 && (live.Window.Ask("js window.blurs") != "0" || live.Window.Ask("js document.hasFocus()") != "true")) { output.WriteLine($"attempt {attempt}, the page lost the focus: {e.GetType().Name}"); }
        }
        async Task Once()
        {
            if (!await live.Run(new AgentAction.Set(await live.On("Search"), text), new AgentAction.Set(await live.On("Comment"), "a\nb"))) return;
            await Task.Delay(200);
            Assert.Empty(live.Delegate.Failures);
            Assert.Equal(text, (await live.Find("Search")).Value);
            Assert.Contains("b", (await live.Find("Comment")).Value);
            await live.Run(new AgentAction.Set(await live.On("Card"), "synthetic"));
            Assert.StartsWith(ConsentGuard.StopMessage(ConsentStopReason.Password), Assert.Single(live.Delegate.Failures));
            live.Executor.TakeFeedback();
            // The page names an amount but nobody who gets it, so the payment can't be verified and isn't even asked about.
            live.Delegate.Failures.Clear();
            await live.Run(new AgentAction.Click(await live.On("Pay")));
            Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Unverifiable)], live.Delegate.Failures);
            Assert.Empty(live.Delegate.Prompts);
            live.Delegate.Failures.Clear();
        }
    }, "web");

    /// <summary>"Send message to Ala" on a profile opens the place to write. It was judged as sending, found no text and stopped every time.</summary>
    [Fact] public void ASendButtonOnAProfileAsksAndIsPressed() => With(async live =>
    {
        const string Message = "Wyślij wiadomość do Ala Testowa", Invite = "Wyślij zaproszenie do Ala Testowa";
        string Pressed() => string.Join("; ", live.Window.Ask("log").Split((char)124).Where(l => l.StartsWith("pressed")));
        async Task Click(string label)
        {
            // Whoever uses the PC meanwhile brings other windows to the front; then nothing was pressed, and it is tried again.
            for (int i = 0; i < 5; i++)
            {
                live.Delegate.Prompts.Clear(); live.Delegate.Failures.Clear(); live.Window.Ask("clear"); live.Executor.TakeFeedback();
                await live.Run(new AgentAction.Click(await live.On(label)));
                await Task.Delay(150);
                output.WriteLine($"{label}: {live.Delegate.Prompts.Count} asked, {string.Join(" / ", live.Delegate.Failures)}");
                // "Changed" without a question: another window came to the front before anything was asked.
                bool disturbed = live.Delegate.Failures.Any(f => f.StartsWith(nameof(NotInFront))) || live.Delegate.Prompts.Count == 0 && live.Delegate.Failures is [var only] && only == ConsentGuard.StopMessage(ConsentStopReason.Changed);
                if (!disturbed) return;
            }
        }
        live.Delegate.OnPrompt = _ => true;
        foreach (var (label, id) in new[] { (Message, "link"), (Invite, "invite") })
        {
            await Click(label);
            Assert.Empty(live.Delegate.Failures);
            var prompt = Assert.Single(live.Delegate.Prompts); // Nobody ordered a message.
            Assert.Contains(label, prompt); Assert.Contains(L10n.Tr("risk.consent.no_text"), prompt); Assert.DoesNotContain("zł", prompt);
            Assert.Equal("pressed " + id, Pressed());
        }
        live.Delegate.OnPrompt = _ => false;
        await Click(Invite);
        Assert.Single(live.Delegate.Prompts);
        Assert.Equal("", Pressed());

        // Approved for Ala with nothing written: not for Bob, and not with a text that appeared meanwhile.
        live.Delegate.OnPrompt = _ => { live.Window.Ask("page draft"); Thread.Sleep(200); return true; };
        await Click(Invite);
        Assert.True(ConsentGuard.IsConsentStop(Assert.Single(live.Delegate.Failures)));
        Assert.Equal("", Pressed());

        // With a text on the page the click could send it, and nobody can say to whom: stopped as before. So is a bare "Send".
        live.Delegate.OnPrompt = _ => true;
        await Click(Message);
        Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Unverifiable)], live.Delegate.Failures);
        Assert.Empty(live.Delegate.Prompts);
        live.Window.Ask("page empty"); await Task.Delay(200);
        await Click("Wyślij");
        Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Unverifiable)], live.Delegate.Failures);
        Assert.Equal("", Pressed());

        live.Delegate.OnPrompt = _ => { live.Window.Ask("page bob"); Thread.Sleep(200); return true; };
        await Click(Invite);
        Assert.Single(live.Delegate.Failures);
        Assert.Equal("", Pressed());
        live.Delegate.Failures.Clear();
    }, "profile");

    /// <summary>What goes on elsewhere in the window doesn't spoil a yes; what the button is about still does.</summary>
    [Fact] public void ALivingPageDoesNotStopAnApprovedPostButAChangedPostDoes() => With(async live =>
    {
        var log = new List<string>();
        live.Executor.Log = log.Add;
        string Pressed() => string.Join("; ", live.Window.Ask("log").Split((char)124).Where(l => l.StartsWith("pressed")));
        async Task Publish()
        {
            for (int i = 0; i < 5; i++) // Another window may come to the front meanwhile.
            {
                live.Delegate.Prompts.Clear(); live.Delegate.Failures.Clear(); live.Window.Ask("clear"); live.Executor.TakeFeedback();
                await live.Run(new AgentAction.Click(await live.On("Opublikuj")));
                await Task.Delay(150);
                if (!live.Delegate.Failures.Any(f => f.StartsWith(nameof(NotInFront))) && live.Delegate.Prompts.Count > 0) return;
            }
        }
        live.Delegate.OnPrompt = _ => { Thread.Sleep(400); return true; };
        await Publish();
        Assert.True(live.Delegate.Failures.Count == 0, string.Join("; ", log));
        Assert.Contains("Spotkanie o 18", Assert.Single(live.Delegate.Prompts));
        Assert.Equal("pressed publish", Pressed());

        foreach (var (change, name) in new[] { ("where", "text around it"), ("text", "field Content") })
        {
            live.Delegate.OnPrompt = _ => { live.Window.Ask("page " + change); Thread.Sleep(200); return true; };
            await Publish();
            Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Changed)], live.Delegate.Failures);
            Assert.Equal("", Pressed());
            Assert.EndsWith("differs: " + name, log[^1]);
            Assert.DoesNotContain("innego", log[^1]);
        }
        live.Delegate.Failures.Clear();
    }, "post");

    /// <summary>A real console that prints and turns a sign in its title: only the line the keys go to counts, also when it is wrapped.</summary>
    [Fact] public void InATerminalOnlyTheLineOfTheCaretCounts() => Pump.Run(async () =>
    {
        var signal = Path.Combine(Path.GetTempPath(), $"hg-{Guid.NewGuid():N}");
        var typed = "PS> echo START " + new string('x', 300) + " END";
        var script = $$"""
            $u = $Host.UI.RawUI; Clear-Host; [Console]::SetCursorPosition(0, 5); [Console]::Write('{{typed}}'); $l = [Console]::CursorLeft; $t = [Console]::CursorTop
            for ($n = 0; $n -lt 400; $n++) { [Console]::SetCursorPosition(0, 0); [Console]::Write("line $n"); [Console]::SetCursorPosition($l, $t)
              if (Test-Path '{{signal}}') { [Console]::Write(' more'); $l = [Console]::CursorLeft; $t = [Console]::CursorTop; Remove-Item '{{signal}}' }
              Start-Sleep -Milliseconds 50 }
            """;
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        using var console = Process.Start(new ProcessStartInfo("conhost.exe", $"powershell.exe -NoProfile -EncodedCommand {encoded}") { UseShellExecute = true })!;
        using var tracker = new ForegroundTracker();
        using var access = new UiaAccess(tracker);
        try
        {
            var client = new UiaClient(1000, 2000);
            UiNode? screen = null;
            int pid = 0;
            for (int i = 0; i < 100 && screen is null; i++)
            {
                await Task.Delay(100);
                foreach (var h in Win.TopLevel(h => Win.ClassName(h) == "ConsoleWindowClass" && Win.IsShown(h)))
                {
                    if (client.FromWindow(h) is not { } root || client.ReadTree(root) is not { } tree) continue;
                    if (All(tree).FirstOrDefault(n => n.Role == "AXTextArea" && UiaText.Visible((Interop.UIAutomationClient.IUIAutomationElement)n.Native!, 9000)?.Contains(" END") == true) is { } found) (screen, pid) = (found, (int)Win.AppPid(h));
                }
            }
            Assert.NotNull(screen);
            var request = new ConsentRequest(ConsentOperation.Type, "type:x", true) { Element = screen!.Native, ExpectedApp = new(pid, "Console", "conhost") };
            var first = (await access.CaptureAsync(request)).Snapshot!;
            var line = Assert.Single(first.Fields).DisplayValue!;
            Assert.StartsWith("PS> echo START", line); Assert.EndsWith("x END", line);
            // More stands before the caret than may be read: its end counts, not the lines above.
            Assert.Equal("xxxx END", UiaText.CaretLine((Interop.UIAutomationClient.IUIAutomationElement)screen.Native!, 8));
            await Task.Delay(500);
            var second = (await access.CaptureAsync(request)).Snapshot!;
            Assert.Equal("", first.Differences(second));
            Assert.True(first.Matches(second));

            File.WriteAllText(signal, "");
            await Task.Delay(700);
            Assert.Equal("field Other", first.Differences((await access.CaptureAsync(request)).Snapshot!));
        }
        finally { try { console.Kill(true); } catch (InvalidOperationException) { } File.Delete(signal); }
        static IEnumerable<UiNode> All(UiNode n) => n.Children().SelectMany(All).Prepend(n);
    });

    // ---- Sending in a chat. The window only looks like Discord: nothing leaves it.

    /// <summary>The real accessibility reads, but the test app says it is Discord.</summary>
    public class AsDiscord : System.Reflection.DispatchProxy
    {
        private UiaAccess real = null!;
        private FrontApp? Front => ((IActuationAccess)real).Front is { } f ? f with { Name = "Discord", AppId = "discord" } : null;
        internal static IActuationAccess Of(UiaAccess real) { var p = Create<IActuationAccess, AsDiscord>(); ((AsDiscord)(object)p).real = real; return p; }
        protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? args)
        {
            if (m!.Name == "get_Front") return Front;
            if (m.Name == nameof(IActuationAccess.CaptureAsync)) args = [((ConsentRequest)args![0]!) with { ExpectedApp = Front }];
            try { return m.Invoke(real, args); } catch (System.Reflection.TargetInvocationException e) { throw e.InnerException!; }
        }
    }

    [Fact] public void AnApprovedChatMessageIsSentAndNothingElse() => With(async live =>
    {
        var executor = new ActionExecutor(live.Engine, new FakeOverlay(), new AppSettings(), AsDiscord.Of(live.Access), new Guarded(live.Window, new InputController(live.Clipboard, live.Access.PasteProbeAsync,
            e => { if (Win.Pid(Win.Foreground) != live.Window.Pid) throw new NotInFront(); InputController.Send(e); }, () => Win.Cursor, k => (PInvoke.GetAsyncKeyState((int)k) & 0x8000) != 0, InputQueue.HandledAsync)), new FakeOpener()) { Delegate = live.Delegate };
        async Task Send(params AgentAction[] actions)
        {
            live.Delegate.Prompts.Clear(); live.Delegate.Failures.Clear(); live.Window.Ask("clear"); executor.TakeFeedback();
            live.Window.BringToFront(); live.Window.Ask("page focus"); await Task.Delay(300);
            foreach (var a in actions) executor.Enqueue(a);
            await executor.DrainAsync();
            await Task.Delay(200);
        }
        var enter = new AgentAction.Key([new(0, "return")]);
        string Sent() => string.Join("; ", live.Window.Ask("log").Split((char)124).Where(l => l.StartsWith("sent")));

        // As any other app this window could never be approved: it isn't read completely and changes all the time.
        live.Window.Ask("page focus"); await Task.Delay(300);
        var whole = await live.Access.CaptureAsync(new(ConsentOperation.Send, "x", true) { IsKeyAction = true });
        Assert.True(whole.Snapshot?.IsUnverifiable ?? true);

        // The question takes the front and gives it back, as the card does.
        live.Delegate.OnPrompt = _ => { live.Window.Ask("minimize"); Thread.Sleep(400); live.Window.Ask("restore"); live.Window.BringToFront(); return true; };
        await Send(new AgentAction.Type("Jestem o 18"), new AgentAction.Confirm("Wysłać?"), enter);
        Assert.Empty(live.Delegate.Failures);
        var prompt = Assert.Single(live.Delegate.Prompts);
        Assert.Contains("@Ala", prompt); Assert.Contains("Jestem o 18", prompt); Assert.DoesNotContain("Wiadomość 1", prompt);
        Assert.Equal("sent Napisz na @Ala: Jestem o 18", Sent());

        live.Delegate.OnPrompt = _ => true;
        await Send(new AgentAction.Type("Druga\n"));
        Assert.Empty(live.Delegate.Failures);
        Assert.Equal("sent Napisz na @Ala: Druga", Sent());

        // Approved for Ala and this text. Not for more text, and not for Bob.
        foreach (var change in new[] { "more", "bob" })
        {
            live.Delegate.OnPrompt = _ => { live.Window.Ask("page " + change); Thread.Sleep(200); return true; };
            await Send(new AgentAction.Type("Tajne"), enter);
            Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Changed)], live.Delegate.Failures);
            Assert.Equal("", Sent());
        }
        live.Delegate.OnPrompt = _ => false;
        await Send(enter);
        Assert.Contains("@Bob", Assert.Single(live.Delegate.Prompts));
        Assert.Equal("", Sent());
        live.Delegate.Failures.Clear();
    }, "chat");

    /// <summary>Ctrl+K, a name, Return, a message: on every monitor there is, upright ones too, with another app's window lying over it as picture in picture does.</summary>
    [Fact] public void ItJumpsToAConversationAndWritesThereOnEveryMonitor() => With(async live =>
    {
        using var over = new TestWindow("color");
        var settings = new AppSettings(); // Kept in memory only.
        var executor = new ActionExecutor(live.Engine, new FakeOverlay(), settings, AsDiscord.Of(live.Access), new Guarded(live.Window, new InputController(live.Clipboard, live.Access.PasteProbeAsync,
            e => { if (Win.Pid(Win.Foreground) != live.Window.Pid) throw new NotInFront(); InputController.Send(e); }, () => Win.Cursor, k => (PInvoke.GetAsyncKeyState((int)k) & 0x8000) != 0, InputQueue.HandledAsync)), new FakeOpener()) { Delegate = live.Delegate };
        var log = new List<string>();
        executor.Log = log.Add;
        async Task Do(params AgentAction[] actions)
        {
            live.Delegate.Prompts.Clear(); live.Delegate.Failures.Clear(); executor.TakeFeedback();
            foreach (var a in actions) executor.Enqueue(a);
            await executor.DrainAsync();
            await Task.Delay(200);
        }
        async Task Open() { live.Window.BringToFront(); live.Window.Ask("clear"); live.Window.Ask("page focus"); await Task.Delay(300); }
        string Did() => string.Join("; ", live.Window.Ask("log").Split((char)124).Where(l => l.StartsWith("sent") || l.StartsWith("jump")));
        AgentAction switcher = new AgentAction.Key([new(KeyModifiers.Control, "k")]), enter = new AgentAction.Key([new(0, "return")]);

        foreach (var screen in Display.All())
        {
            var f = screen.Frame;
            int x = (int)f.X + 40, y = (int)f.Y + 60;
            live.Window.Ask($"place {x} {y} 760 640");
            over.Ask($"place {x + 300} {y + 420} 400 260 top");
            await Open();
            Assert.True(live.Window.IsFront);
            output.WriteLine($"{f}: {(f.Height > f.Width ? "upright" : "wide")}");

            // The question takes the front and gives it back, as the card does.
            live.Delegate.OnPrompt = _ => { over.BringToFront(); Thread.Sleep(200); live.Window.BringToFront(); return true; };
            await Do(switcher, new AgentAction.Type("al"), enter);
            Assert.True(live.Delegate.Failures.Count == 0, string.Join("; ", log));
            Assert.Empty(live.Delegate.Prompts); // It only goes to the conversation.
            Assert.Equal("jump Ala", Did());

            await Do(new AgentAction.Type("Hej"), enter);
            Assert.True(live.Delegate.Failures.Count == 0, string.Join("; ", log));
            Assert.Contains(ConsentOperation.Send.LocalizedTitle(), Assert.Single(live.Delegate.Prompts));
            Assert.Equal("jump Ala; sent Napisz na @Ala: Hej", Did());
        }

        // Typed in one go with its Return.
        await Open();
        live.Delegate.OnPrompt = _ => true;
        await Do(switcher, new AgentAction.Type("al\n"));
        Assert.Empty(live.Delegate.Prompts);
        Assert.Equal("jump Ala", Did());

        // A yes for Ola is none for Olek, who took her place meanwhile.
        await Open();
        live.Delegate.OnPrompt = _ => { live.Window.Ask("page other"); Thread.Sleep(200); return true; };
        await Do(switcher, new AgentAction.Type("ola"));
        settings.ConfirmEveryChange = true; // Else going there needs no yes.
        await Do(enter);
        settings.ConfirmEveryChange = false;
        Assert.Contains("Ola, znajomy", Assert.Single(live.Delegate.Prompts));
        Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Changed)], live.Delegate.Failures);
        Assert.Equal("", Did());

        // Nothing found, or a second field in which Return might send: stopped without a question, as before.
        await Open();
        await Do(switcher, new AgentAction.Type("xyz"), enter);
        Assert.Empty(live.Delegate.Prompts);
        Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Unverifiable)], live.Delegate.Failures);
        live.Window.Ask("page field");
        await Open();
        await Do(switcher, new AgentAction.Type("al"), enter);
        Assert.Empty(live.Delegate.Prompts);
        Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Unverifiable)], live.Delegate.Failures);
        Assert.Equal("", Did());

        // The log says why, and nothing of what was seen or typed.
        Assert.Equal(3, log.Count);
        Assert.All(log, l => { Assert.Contains("app discord", l); Assert.DoesNotContain("znajomy", l); Assert.DoesNotContain("Ala", l); Assert.DoesNotContain("Ola", l); });
        output.WriteLine(string.Join("\n", log));
        live.Delegate.Failures.Clear();
    }, "chat");

    /// <summary>The launcher's last step, with nothing but the test app.</summary>
    [Fact] public async Task TheLauncherStartsAndActivatesApps()
    {
        var (first, second) = (new TestWindow(), new TestWindow());
        using var _ = first;
        using var __ = second;
        if (!second.BringToFront()) { output.WriteLine("SKIPPED: the test window did not come to the front"); return; }
        List<RunningApp> running = [new(AppIdentity.Of(first.Pid)!, first.Handle, ["test app"])];
        List<InstalledApp> installed = [new("Test app", TestWindow.Exe, ["test app"], TestWindow.Exe, true)];
        static Task No(string prompt) => throw new InvalidOperationException(prompt);
        var clock = Stopwatch.StartNew();
        var result = await new AppLauncher(() => installed, () => running, AppLauncher.StartAsync).OpenAsync("test app", No, default);
        output.WriteLine($"activate {clock.ElapsedMilliseconds} ms: {result}");
        Assert.Equal(first.IsFront, result.NotInFront is null);
        Assert.True(first.IsFront);

        first.Dispose();
        second.Dispose();
        running.Clear();
        clock.Restart();
        result = await new AppLauncher(() => installed, () => running, AppLauncher.StartAsync).OpenAsync("test app", No, default);
        output.WriteLine($"start {clock.ElapsedMilliseconds} ms: {result}");
        using var started = Process.GetProcessById(result.Pid!.Value);
        Assert.Equal("Hyperglide.Platform.TestApp", started.ProcessName);
        Assert.Equal(started.Id == Win.Pid(Win.Foreground), result.NotInFront is null); // The report is honest either way.
        Assert.True(started.WaitForExit(15000));
    }
}
