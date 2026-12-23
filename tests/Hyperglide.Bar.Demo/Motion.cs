using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
namespace Hyperglide.Bar.Demo;

/// <summary>Plays the bar's animations in the real windows and reports how evenly the frames come.</summary>
internal static class Motion
{
    public static void Run(string report)
    {
        Look.ReduceMotionOverride = false; // Whatever this PC's Windows setting is.
        var text = new StringBuilder();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { text.AppendLine(e.Exception.ToString()); e.Handled = true; app.Shutdown(); };
        app.Startup += async (_, _) =>
        {
            var (panel, overlay, tray) = Live.Build(app, _ => { });
            var m = panel.Model;
            var window = (BarWindow)panel.Window;
            m.HybridBar = true;
            panel.Show();
            await Task.Delay(1500); // Start-up and JIT are not what is measured.
            text.AppendLine($"tier {RenderCapability.Tier >> 16}, frame {panel.Window.Frame}");

            async Task Measure(string name, double seconds, Func<Task> play)
            {
                var times = new List<double>();
                var spans = new List<double>();
                TimeSpan last = default;
                int moves = 0;
                double left = Native.WindowRect(window.Handle).X;
                void Tick(object? _, EventArgs e)
                {
                    var at = ((RenderingEventArgs)e).RenderingTime;
                    double x = Native.WindowRect(window.Handle).X;
                    if (x != left) { moves++; left = x; }
                    if (at == last) return;
                    last = at;
                    times.Add(Look.Now);
                }
                double began = 0;
                void Started(object? _, DispatcherHookEventArgs e) => began = Look.Now;
                void Completed(object? _, DispatcherHookEventArgs e) { if (e.Operation.Priority == DispatcherPriority.Render) spans.Add((Look.Now - began) * 1000); }
                window.Dispatcher.Hooks.OperationStarted += Started;
                window.Dispatcher.Hooks.OperationCompleted += Completed;
                var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
                CompositionTarget.Rendering += Tick;
                double end = Look.Now + seconds;
                await play();
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, end - Look.Now)));
                CompositionTarget.Rendering -= Tick;
                window.Dispatcher.Hooks.OperationStarted -= Started;
                window.Dispatcher.Hooks.OperationCompleted -= Completed;
                double used = (System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds / seconds * 100;
                var gaps = times.Zip(times.Skip(1), (a, b) => (b - a) * 1000).Order().ToList();
                spans.Sort();
                static double P(List<double> v, double p) => v.Count == 0 ? 0 : v[(int)((v.Count - 1) * p)];
                text.AppendLine($"{name,-22} {times.Count / seconds,4:0} fps  gap ms p50 {P(gaps, .5),5:0.0} p95 {P(gaps, .95),5:0.0} max {P(gaps, 1),5:0.0}  >20ms {gaps.Count(g => g > 20),3}  pass ms p50 {P(spans, .5):0.0} p95 {P(spans, .95):0.0}  one core {used:0}%  window moved {moves}");
            }

            for (int round = 1; round <= 2; round++)
            {
                text.AppendLine($"--- round {round}");
                await Measure("idle bar", 0.6, () => Task.CompletedTask);
                await Measure("open to typing", 0.6, () => { panel.FocusInput(); return Task.CompletedTask; });
                await Measure("close to resting", 0.6, () => { panel.Window.ReturnKeyboard(); return Task.CompletedTask; });
                var random = new Random(1);
                await Measure("listening", 2.5, async () =>
                {
                    string[] words = "Pokaż mi proszę gdzie zmienia się rozdzielczość ekranu w Windows".Split(' ');
                    panel.SetListening(true);
                    for (int i = 0; i < 45; i++)
                    {
                        panel.SetVoiceLevel((float)(0.25 + random.NextDouble() * 0.7));
                        if (i % 5 == 4) panel.SetLiveTranscript(string.Join(' ', words[..Math.Min(words.Length, i / 5 + 1)]));
                        await Task.Delay(50);
                    }
                });
                panel.SetListening(false);
                panel.SetLiveTranscript(null);
                panel.AgentTaskStarted("Zmień rozdzielczość");
                panel.AgentPhaseChanged(AgentPhase.Thinking);
                await Measure("thinking and glow", 1.2, () => { overlay.SetWorking(true); return Task.CompletedTask; });
                await Measure("answer arriving", 1.2, async () =>
                {
                    string reply = "Gotowe. Rozdzielczość to teraz 2560 × 1440, a skalowanie zostało bez zmian, więc tekst ma ten sam rozmiar co wcześniej.";
                    for (int i = 3; i < reply.Length; i += 5) { panel.AgentSaying(reply[..i]); await Task.Delay(30); }
                    panel.AgentSaid(reply);
                    panel.AgentPhaseChanged(AgentPhase.Idle);
                });
                overlay.SetWorking(false);
                var area = Native.MonitorAt(Native.Cursor).Work;
                Guid mark = default;
                await Measure("drawing on screen", 0.8, () => { mark = overlay.ShowAnnotation(new(AnnotationKind.Box, new(area.MidX - 60, area.MidY - 20, 120, 40), ValueList<PointD>.Empty, "Test", null, null)); return Task.CompletedTask; });
                overlay.MoveAgentCursor(new(area.MidX - 400, area.MidY), TimeSpan.Zero);
                await Measure("pointer and click", 0.9, async () =>
                {
                    overlay.MoveAgentCursor(new(area.MidX + 400, area.MidY + 200), TimeSpan.FromMilliseconds(500));
                    await Task.Delay(500);
                    overlay.ShowClickRipple(new(area.MidX + 400, area.MidY + 200));
                });
                overlay.RemoveAnnotation(mark);
                overlay.HideAgentCursor();
                panel.ClearConversation();
                await Measure("hide", 0.4, () => { panel.Hide(); return Task.CompletedTask; });
                await Measure("show", 0.4, () => { panel.Show(); return Task.CompletedTask; });
                await Task.Delay(400);
            }
            tray.Dispose(); overlay.Dispose(); panel.Dispose();
            app.Shutdown();
        };
        app.Run();
        File.WriteAllText(report, text.ToString());
    }
}
