using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hyperglide.Backends;
using Hyperglide.Settings.Testing;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Demo;

/// <summary>Settings and setup with made-up data. --snapshots FOLDER draws every page in Polish and English into PNG files;
/// --onboarding opens the setup window, --smoke both for a moment, nothing opens the settings. Reads and saves nothing of the user's.</summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("HYPERGLIDE_DATA", Path.Combine(Path.GetTempPath(), "Hyperglide.Settings.Demo"));
        // The voice texts come with their own project, as in the app.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(System.Reflection.Assembly.Load("Hyperglide.Voice").ManifestModule.ModuleHandle);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        int at = Array.IndexOf(args, "--snapshots");
        if (at >= 0)
        {
            var folder = args[at + 1];
            var only = args.Length > at + 2 ? args[at + 2] : "";
            Directory.CreateDirectory(folder);
            foreach (var language in new[] { InterfaceLanguage.Polish, InterfaceLanguage.English })
            {
                L10n.SetSelection(language);
                foreach (var (name, width, height, make) in Scenes())
                    if (name.Contains(only)) Draw(make, width, height, Path.Combine(folder, $"{name}.{L10n.Language}.png"));
            }
            return 0;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
        var bench = Ready();
        bench.Settings.InterfaceLanguage = InterfaceLanguage.System;
        if (args.Contains("--smoke")) return Smoke(app, bench);
        if (args.Contains("--onboarding")) new OnboardingWindow(bench.Services).Show(); else new SettingsWindow(bench.Services).Show();
        return app.Run();
    }

    /// <summary>Opens and closes both windows once, the settings twice: what only a real window goes through.</summary>
    private static int Smoke(Application app, Bench b)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int failures = 0;
        void Check(bool ok, string what) { Console.WriteLine((ok ? "ok    " : "FAILED ") + what); if (!ok) failures++; }
        app.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                var settings = new SettingsWindow(b.Services);
                settings.Show(SettingsSection.Voice);
                await Task.Delay(400);
                Check(settings.IsOpen && app.Windows.Count == 1, "settings open");
                settings.Show(target: SettingsAITarget.Provider("codex"));
                await Task.Delay(400);
                Check(b.CodexChecks == 1, "the Codex panel checks once when shown");
                b.Settings.Model = "opus"; L10n.SetSelection(InterfaceLanguage.English);
                await Task.Delay(200);
                (app.Windows[0].Left, app.Windows[0].Width) = (140, 820);
                settings.Close();
                await Task.Delay(200);
                Check(!settings.IsOpen && app.Windows.Count == 0, "settings closed");
                settings.Show();
                await Task.Delay(300);
                Check(settings.IsOpen && app.Windows[0].Left == 140 && app.Windows[0].Width == 820, "settings open again at the same place");
                settings.Close();
                var setup = new OnboardingWindow(b.Services);
                setup.Show();
                await Task.Delay(400);
                Check(app.Windows.Count == 1, "setup open");
                app.Windows[0].Close();
                await Task.Delay(200);
                Check(app.Windows.Count == 0, "setup closed");
            }
            catch (Exception e) { Check(false, e.ToString()); }
            app.Shutdown();
        });
        app.Run();
        return failures;
    }

    private static Bench Ready()
    {
        var b = new Bench { Installed = ["claude", "codex"] };
        b.Use("sonnet");
        b.VoiceModels.States[VoiceAccuracy.ParakeetV3] = new(VoiceModelPhase.Ready);
        b.Shortcuts.Start();
        return b;
    }
    private static Bench WithKey(string preset)
    {
        var b = Ready();
        b.Keys.Save("sk-demo", preset, ModelPreset.Preset(preset)!.BaseURL);
        return b;
    }

    private static IEnumerable<(string, double, double, Func<FrameworkElement>)> Scenes()
    {
        static FrameworkElement Control()
        {
            var folder = Path.Combine(Path.GetTempPath(), "Hyperglide.Settings.Demo", "control-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "settings.json"), "{}");
            Core.LastingMemory facts = new(Path.Combine(folder, "Memory", "facts.bin"), x => x, x => x, () => true);
            facts.Add("Wolę krótkie odpowiedzi"); facts.Add("Mój brat ma na imię Marek");
            Core.ActionLog log = new(Path.Combine(folder, "Actions"), x => x, x => x);
            log.Write(Core.LogKind.Asked, "napisz do Marka, że będę później"); log.Write(Core.LogKind.Step, "Klikam „Marek”"); log.Write(Core.LogKind.Ordered, "Marek"); log.Write(Core.LogKind.Done, "");
            Core.DataCopies copies = new(folder, "0.22.0+0b2867f516166"); copies.Make(Core.CopyReason.Asked);
            return new SettingsView(Ready().Services with { Control = new(() => false, _ => { }, facts, log, copies, () => false) }, SettingsSection.Control);
        }
        static SettingsView Open(Bench b, SettingsSection s, Action<SettingsView>? then = null) { var v = new SettingsView(b.Services, s); then?.Invoke(v); return v; }
        (string, double, double, Func<FrameworkElement>) Page(string name, SettingsSection s, double height, Action<Bench>? change = null, double width = 900, Action<SettingsView>? then = null) =>
            (name, width, height, () => { var b = Ready(); change?.Invoke(b); return Open(b, s, then); });
        void Aliases(Bench b)
        {
            b.Settings.CommandAliases = [new() { Phrase = "myśl mocniej", TargetId = "effort" }, new() { Phrase = "podsumuj stronę", TargetId = "agent", Instruction = "Podsumuj otwartą stronę w trzech punktach." }];
            Hyperglide.Commands.Aliases.SetBuiltinPhrase(b.Settings, "schowaj się", "hideBar");
            Hyperglide.Commands.Aliases.DisableCommand(b.Settings, CommandFamily.Effort);
        }

        yield return Page("01-ai-hub", SettingsSection.Ai, 900, b => { b.SetCodex(CodexAccountStatus.ChatGPT); b.Keys.Save("sk-demo", "openrouter", ModelPreset.Openrouter.BaseURL); });
        yield return Page("01b-ai-standin", SettingsSection.Ai, 1200, b => { b.SetCodex(CodexAccountStatus.ChatGPT); b.Settings.SwitchOnLimit = true; });
        yield return Page("02-ai-choose", SettingsSection.Ai, 1900, b => { b.Settings.AiActivationState = AIActivationState.Unconfigured; b.Settings.HiddenProviders = ["groq"]; });
        yield return Page("03-ai-claude", SettingsSection.Ai, 900, then: v => v.Center.Inspect("claude"));
        yield return Page("04-ai-claude-missing", SettingsSection.Ai, 950, b => b.Claude = (_, _) => Task.FromResult(new ClaudeStatus()), then: v => v.Center.Inspect("claude"));
        yield return Page("05-ai-codex", SettingsSection.Ai, 1000, b => { b.SetCodex(CodexAccountStatus.ChatGPT); b.Use("codex/gpt-6.3-astra"); }, then: v => v.Center.Inspect("codex"));
        yield return Page("06-ai-codex-signedout", SettingsSection.Ai, 1000, b => b.SetCodex(CodexAccountStatus.SignedOut), then: v => v.Center.Inspect("codex"));
        yield return ("07-ai-key-saved", 900, 1100, () => Open(WithKey("openrouter"), SettingsSection.Ai, v => v.Center.Inspect("openrouter")));
        yield return Page("08-ai-key-missing", SettingsSection.Ai, 1050, then: v => v.Center.Inspect("anthropic"));
        yield return ("09-ai-key-address", 900, 1150, () =>
        {
            var b = Ready();
            b.Settings.SetBaseUrl("https://models.example.com/v1", ModelPreset.CustomOpenAI);
            b.Keys.Save("sk-demo", ModelPreset.CustomOpenAI.Id, new("https://old.example.com/v1"));
            return Open(b, SettingsSection.Ai, v => v.Center.Inspect(ModelPreset.CustomOpenAI.Id));
        });
        yield return Page("10-ai-ollama", SettingsSection.Ai, 1050, then: v => { v.Center.Inspect("ollama"); _ = v.Center.Draft.ListAsync(v.Center.DraftSettings, names => v.Center.SetModel("ollama/" + names[0])); });
        yield return Page("11-ai-narrow", SettingsSection.Ai, 900, width: 660);
        yield return Page("12-voice", SettingsSection.Voice, 1000);
        yield return Page("13-voice-narrow", SettingsSection.Voice, 1100, b => b.Settings.VoiceInputDeviceId = "9", 660);
        yield return Page("13b-voice-jarvis", SettingsSection.Voice, 1150, b => { b.Settings.JarvisMode = b.Settings.SpeakReplies = b.Settings.WakeWord = b.Settings.ConfirmByVoice = true; b.Jarvis.Put(new(VoiceModelPhase.Ready)); });
        yield return Page("13c-voice-jarvis-download", SettingsSection.Voice, 1250, b => { b.Settings.JarvisMode = true; b.Jarvis.Put(new(VoiceModelPhase.Downloading, 0.42)); }, 660);
        yield return Page("13f-voice-sample", SettingsSection.Voice, 1500, b => { b.Owner.Put(new(VoiceModelPhase.Ready)); b.Owner.HasSample = true; b.Settings.OnlyMyVoice = true; });
        yield return Page("13g-voice-sample-reading", SettingsSection.Voice, 1600, b => b.Owner.Put(new(VoiceModelPhase.Ready)), 660, v => Click(v, "voice.owner.record"));
        yield return Page("13d-phone-signedout", SettingsSection.Phone, 600, b => { b.Settings.PhoneAccess = true; b.Phone.Put(new(PhonePhase.SignedOut)); });
        yield return Page("13e-phone-paired", SettingsSection.Phone, 700, b => { b.Settings.PhoneAccess = true; b.Phone.Put(new(PhonePhase.Ready, "dom.tail1.ts.net", true, true)); }, 660);
        yield return Page("13h-phone-calls", SettingsSection.Phone, 1800, b => { b.Settings.TalkInCalls = true; b.VoiceModels.States[b.Settings.VoiceAccuracy] = new(VoiceModelPhase.Ready); b.Calls.Code = "1"; b.Settings.PhoneAccess = true; b.Phone.Put(new(PhonePhase.Ready, "dom.tail1.ts.net", true)); b.Settings.UserSipName = "jan"; b.Settings.JarvisSipName = "jan-jarvis"; b.Calls.Password = "x"; b.Calls.Put(CallPhase.Idle, CallResult.Answered); });
        yield return Page("13i-phone-mail", SettingsSection.Phone, 2000, b => { b.Settings.UserMailAddress = "anna@example.com"; b.Mail.SaveClient("1234", ""); b.Mail.Put(MailPhase.Ready); });
        yield return Page("13j-notices", SettingsSection.Behavior, 1900, b => { b.Settings.ReadNotifications = true; b.Settings.WatchedApps = [new("com.squirrel.Discord.Discord", "Discord", Aloud: true)]; });
        yield return ("13k-control", 900, 2100, Control);
        yield return Page("14-transcription", SettingsSection.Transcription, 700, b => b.VoiceModels.States[VoiceAccuracy.WhisperTurbo] = new(VoiceModelPhase.Downloading, 0.42));
        yield return Page("15-commands", SettingsSection.Commands, 1500, Aliases);
        yield return Page("16-commands-narrow", SettingsSection.Commands, 1500, Aliases, 660);
        yield return Page("17-commands-editor", SettingsSection.Commands, 700, then: v => Click(v, "commands.add"));
        yield return Page("18-commands-phrase", SettingsSection.Commands, 700, Aliases, then: v => Click(v, "command.edit.hideBar"));
        yield return Page("19-shortcuts", SettingsSection.Shortcuts, 680, b => b.Shortcuts.Change(ShortcutRole.Conversation, HotKeyCombo.ControlAltSpace));
        yield return Page("20-shortcuts-recording", SettingsSection.Shortcuts, 620, b => { b.Shortcuts.BeginRecording(ShortcutRole.Glide); b.Shortcuts.SetHeldModifiers(KeyModifiers.Control | KeyModifiers.Alt); });
        yield return Page("21-astra-off", SettingsSection.AstraClips, 850);
        yield return Page("22-astra-ready", SettingsSection.AstraClips, 850, b => { b.Use(AppSettings.AstraClipModelId); b.Settings.AstraClipConsent = true; });
        yield return Page("23-behavior", SettingsSection.Behavior, 1650);
        yield return Page("24-behavior-narrow", SettingsSection.Behavior, 1800, width: 660);
        yield return Page("25-permissions", SettingsSection.Permissions, 680, b => b.Permissions.Microphone = PermissionState.Denied);
        yield return Page("26-about", SettingsSection.About, 850);
        yield return Page("27-licenses", SettingsSection.About, 700, then: v => Click(v, "about.licenses"));
        yield return Page("28-discard", SettingsSection.Ai, 700, then: v => { v.Center.Inspect("anthropic"); v.Center.Draft.KeyText = "x"; v.Center.BackToHub(); });

        (string, double, double, Func<FrameworkElement>) Step(string name, OnboardingPage p, double height, Action<Bench>? change = null, Action<OnboardingView>? then = null, double width = 680) =>
            (name, width, height, () => { var b = Ready(); change?.Invoke(b); var v = new OnboardingView(b.Services, p); then?.Invoke(v); return v; });
        void Fresh(Bench b) => b.Settings.AiActivationState = AIActivationState.Unconfigured;
        yield return Step("40-setup-welcome", OnboardingPage.Welcome, 740);
        yield return Step("41-setup-ai", OnboardingPage.Ai, 740, Fresh);
        yield return Step("42-setup-ai-chosen", OnboardingPage.Ai, 740);
        yield return Step("43-setup-ai-codex", OnboardingPage.Ai, 740, b => { Fresh(b); b.SetCodex(CodexAccountStatus.SignedOut); }, v => v.Center.Inspect("codex"));
        yield return Step("44-setup-ai-key", OnboardingPage.Ai, 740, Fresh, v => v.Center.Inspect("anthropic"));
        yield return Step("45-setup-microphone", OnboardingPage.Microphone, 740, b => b.VoiceModels.States.Clear());
        yield return Step("46-setup-microphone-denied", OnboardingPage.Microphone, 860, b => { b.Permissions.Microphone = PermissionState.Denied; b.VoiceModels.States[VoiceAccuracy.ParakeetV3] = new(VoiceModelPhase.Failed); });
        yield return Step("47-setup-shortcut", OnboardingPage.Shortcut, 800);
        yield return ("48-setup-shortcut-worked", 680, 740, () => { var b = Ready(); var v = new OnboardingView(b.Services, OnboardingPage.Shortcut); b.HotKeys.Down[ShortcutRole.Glide](); return v; });
        yield return Step("49-setup-done", OnboardingPage.Done, 740);
        yield return Step("50-setup-narrow", OnboardingPage.Shortcut, 900, width: 560);
    }

    private static void Click(FrameworkElement root, string id)
    {
        root.Measure(new(900, 2000)); root.Arrange(new(0, 0, 900, 2000)); root.UpdateLayout();
        Find(root, id)?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }
    private static UIElement? Find(DependencyObject o, string id)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (System.Windows.Automation.AutomationProperties.GetAutomationId(c) == id) return (UIElement)c;
            if (Find(c, id) is { } found) return found;
        }
        return null;
    }

    private static void Draw(Func<FrameworkElement> make, double width, double height, string file)
    {
        var view = make();
        var host = new Border { Child = view, Width = width, Height = height, Background = Ui.Brush("Canvas") };
        TextOptions.SetTextFormattingMode(host, TextFormattingMode.Ideal);
        for (int i = 0; i < 6; i++)
        {
            host.Measure(new(width, height)); host.Arrange(new(0, 0, width, height)); host.UpdateLayout();
            Pump();
        }
        var image = new RenderTargetBitmap((int)(width * 1.25), (int)(height * 1.25), 120, 120, PixelFormats.Pbgra32);
        image.Render(host);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using (var to = File.Create(file)) png.Save(to);
        if (view is SettingsView s) s.Detach(); else if (view is OnboardingView o) o.Detach();
        Console.WriteLine(file);
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }
}
