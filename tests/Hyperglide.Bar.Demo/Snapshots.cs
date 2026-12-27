using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Hyperglide.Bar.Demo;

/// <summary>Renders the real views with fake data, without a window. Never touches the desktop.</summary>
internal static class Snapshots
{
    private static readonly double[] Scales = [1, 1.5];
    private static string folder = "";
    private static readonly List<(string Name, FrameworkElement Element)> all = [];

    public static void Run(string to)
    {
        folder = to;
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
        Look.FrozenAt = 500;
        Look.ReduceMotionOverride = false;
        Look.HighContrastOverride = false;
        L10n.SetSelection(InterfaceLanguage.Polish);
        Bars();
        L10n.SetSelection(InterfaceLanguage.English);
        Bar("en-typing", true, p => { p.FocusInput(); });
        Bar("en-confirm", true, p => { Busy(p); p.FocusInput(); _ = p.AgentConfirmAsync("Move 14 files from Downloads to the Recycle Bin?"); });
        L10n.SetSelection(InterfaceLanguage.Polish);
        Look.HighContrastOverride = true;
        Bar("contrast-typing", true, p => p.FocusInput());
        Bar("contrast-confirm", true, p => { Busy(p); _ = p.AgentConfirmAsync("Przenieść 14 plików do Kosza?"); });
        Look.HighContrastOverride = false;
        OverlaySnapshots.Run();
        Sheets();
    }

    private static void Busy(CommandPanel p, string task = "Posprzątaj folder Pobrane")
    {
        p.AgentTaskStarted(task);
        p.AgentPhaseChanged(AgentPhase.Acting);
        ((StillClock)p.Clock).Now += 74;
        p.AgentActivity("Klikam #12 „Opróżnij Kosz”");
    }
    private static void Talk(CommandPanel p, params (string Q, string A)[] turns)
    {
        foreach (var (q, a) in turns)
        {
            p.AgentTaskStarted(q);
            p.AgentPhaseChanged(AgentPhase.Thinking);
            p.AgentSaid(a);
            p.AgentPhaseChanged(AgentPhase.Idle);
        }
    }
    private const string Long = "Żeby zmienić rozdzielczość, otwórz Ustawienia → System → Wyświetlacz i wybierz wartość z listy. Zalecana jest oznaczona dopiskiem.\n\nJeśli tekst wyda się za mały, zwiększ skalowanie do 125% lub 150%. Aplikacje dopasują się od razu, ale część starszych programów trzeba uruchomić ponownie. Możesz też użyć polecenia `claude doctor`, żeby sprawdzić instalację.";
    private const string StepsText = "1. Otwórz Ustawienia.\n2. Wybierz System, a potem Wyświetlacz.\n3. Ustaw skalowanie na 125%.";

    private static void Bars()
    {
        Bar("memory-only", true, p => { p.AgentTaskStarted("Moim ulubionym jedzeniem jest pizza"); p.AgentPhaseChanged(AgentPhase.Thinking); p.ShowMemoryNote("Zapamiętane: Ulubione jedzenie to pizza", () => { }); p.AgentPhaseChanged(AgentPhase.Idle); });
        Bar("memory-reply", true, p => { Talk(p, ("Lubię jazz. Która godzina?", "It is ten past two, sir.")); p.ShowMemoryNote("Zapamiętane: Lubi jazz", () => { }); });
        Bar("01-resting", true, p => p.Show());
        Bar("02-resting-classic", false, p => p.Show());
        Bar("03-typing", true, p => p.FocusInput());
        Bar("04-typing-text", true, p => { p.FocusInput(); p.Model.Input = "Zmniejsz głośność i włącz tryb ciemny"; });
        Bar("05-typing-multiline", true, p => { p.FocusInput(); p.Model.Input = "Przygotuj krótkie podsumowanie tej strony po polsku:\n– najważniejsze liczby\n– co trzeba zrobić do piątku"; });
        Bar("06-typing-classic", false, p => { p.FocusInput(); p.Model.Input = "Otwórz Notatnik"; });
        Bar("07-hint", true, p => { p.SetSetupHint("Wybierz AI, żeby zacząć. Możesz użyć Claude Code, Codexa albo własnego klucza API.", "Wybierz AI", () => { }); p.FocusInput(); });
        Bar("08-listening-empty", true, p => { p.Show(); p.SetListening(true); }, 3);
        Bar("09-listening-words", true, p => { p.Show(); p.SetListening(true); }, 3, "Pokaż mi proszę gdzie zmienia się", "Pokaż mi proszę gdzie zmienia się rozdzielczość ekranu w tym");
        Bar("10-listening-classic", false, p => { p.Show(); p.SetListening(true); }, 3, "Pokaż mi proszę gdzie zmienia się", "Pokaż mi proszę gdzie zmienia się rozdzielczość ekranu w tym systemie");
        Bar("11-push-to-talk", true, p => { p.Show(); p.SetListening(true, true); }, 1);
        Bar("12-transcribing", true, p => { p.Show(); p.VoiceCommitted("Otwórz przeglądarkę i znajdź pogodę na weekend w Zakopanem, a potem zapisz ją w notatkach"); });
        Bar("13-working-compact", true, p => { p.Show(); Busy(p); });
        Bar("14-working-escape", true, p => { p.Show(); Busy(p); p.Model.EscapeArmed = true; });
        Bar("15-working-classic", false, p => { p.Show(); Busy(p); });
        Bar("16-steering", true, p => { p.FocusInput(); Busy(p); p.FocusInput(); });
        Bar("17-confirm", true, p => { p.Show(); Busy(p); _ = p.AgentConfirmAsync("Przenieść 14 plików z folderu Pobrane do Kosza?"); p.SetHearsAnswer(true); });
        Bar("18-confirm-focused", true, p => { p.Show(); Busy(p); p.Studio.ShowBarInCapture = true; _ = p.AgentConfirmAsync("Wysłać wiadomość „Będę o 17:00” do Anny w aplikacji Poczta? Tej czynności nie da się cofnąć, a odbiorca zobaczy ją od razu."); p.FocusInput(); p.Model.ConfirmationAttemptRefused = true; });
        Bar("19-error", true, p => { p.Show(); Busy(p); p.AgentError("Brak połączenia z dostawcą AI. Sprawdź internet i spróbuj ponownie."); p.AgentPhaseChanged(AgentPhase.Error("x")); });
        Bar("20-error-focused", true, p => { p.Show(); Busy(p); p.AgentError("Brak połączenia z dostawcą AI. Sprawdź internet i spróbuj ponownie."); p.AgentPhaseChanged(AgentPhase.Error("x")); p.FocusInput(); });
        Bar("21-finished", true, p => { p.Show(); Talk(p, ("Jaka jest rozdzielczość ekranu?", "Twój ekran działa teraz w rozdzielczości 2560 × 1440.")); });
        Bar("22-finished-long", true, p => { p.Show(); Talk(p, ("Jak zmienić rozdzielczość ekranu w Windows, jeśli tekst jest za mały?", Long)); p.FocusInput(); });
        Bar("23-finished-steps", true, p => { p.Show(); Talk(p, ("Jak powiększyć tekst?", StepsText)); });
        Bar("24-history-hybrid", true, p => { p.Show(); Talk(p, ("Jaka jest rozdzielczość?", "2560 × 1440."), ("Jak powiększyć tekst?", StepsText)); p.FocusInput(); p.Model.HistoryExpanded = true; });
        Bar("25-history-classic", false, p => { p.Show(); Talk(p, ("Jaka jest rozdzielczość?", "2560 × 1440."), ("Jak powiększyć tekst?", StepsText)); p.FocusInput(); });
        Bar("26-finished-classic", false, p => { p.Show(); Talk(p, ("Jaka jest rozdzielczość ekranu?", "Twój ekran działa teraz w rozdzielczości 2560 × 1440.")); });
        Bar("27-stopped", true, p => { p.Show(); Busy(p); p.NoteStopRequested(); p.AgentPhaseChanged(AgentPhase.Idle); });
        Bar("28-dial", true, p => { p.FocusInput(); p.Model.ShowsEffortDial = true; });
        Bar("29-dial-max", true, p => { ((FakeCatalog)p.Catalog).Level = "max"; ((FakeCatalog)p.Catalog).Raise(); p.FocusInput(); p.Model.ShowsEffortDial = true; });
        Bar("30-checking", true, p => { ((FakeCatalog)p.Catalog).Checking = "codex/gpt-6.3-astra"; ((FakeCatalog)p.Catalog).Raise(); p.FocusInput(); });
        Bar("31-clip-recording", true, p => { p.Show(); p.SetClipStatus(new(ClipStage.Recording, "Nagrywam ekran i dźwięk", "Puść skrót, żeby wysłać klip", p.Clock.Now - 7)); });
        Bar("32-clip-analyzing", true, p => { p.Show(); p.SetClipStatus(new(ClipStage.Analyzing, "Astra ogląda klip", "To może potrwać kilkanaście sekund")); });
        Bar("33-new-thread", true, p => { p.FocusInput(); p.ClearConversation(); });
        Bar("34-hover", true, p => { p.Show(); Busy(p); p.Model.IsHovered = true; });
        Bar("35-listening-reply", true, p => { p.Show(); Talk(p, ("Jaka jest rozdzielczość ekranu?", "Twój ekran działa teraz w rozdzielczości 2560 × 1440.")); p.SetListening(true); }, 2, "A jaka", "A jaka jest częstotliwość odświeżania");
        Bar("36-steering-voice", true, p => { p.Show(); Busy(p); p.SetListening(true); p.SetLiveTranscript("a potem zamknij to okno"); }, 1);
        void Mute(CommandPanel p) => p.Model.MicrophoneMuted = true;
        Bar("m1-resting", true, p => { p.Show(); Mute(p); });
        Bar("m2-resting-classic", false, p => { p.Show(); Mute(p); });
        Bar("m3-typing", true, p => { p.FocusInput(); Mute(p); });
        Bar("m4-typing-classic", false, p => { p.FocusInput(); Mute(p); });
        Bar("m5-working", true, p => { p.Show(); Busy(p); Mute(p); });
        Bar("m6-working-classic", false, p => { p.Show(); Busy(p); Mute(p); });
        Bar("m7-confirm", true, p => { p.Show(); Busy(p); Mute(p); _ = p.AgentConfirmAsync("Przenieść 14 plików do Kosza?"); });
        Bar("m8-finished-classic", false, p => { p.Show(); Mute(p); p.ShowNotice("Mikrofon wyciszony. Jarvis Cię nie słyszy, inne programy tak. Włączysz go z powrotem: Ctrl+Alt+J."); });
        Bar("m9-finished", true, p => { p.Show(); Mute(p); p.ShowNotice("Mikrofon wyciszony. Jarvis Cię nie słyszy, inne programy tak. Włączysz go z powrotem: Ctrl+Alt+J."); });
        Bar("37-working-reply", true, p => { p.Show(); Busy(p); p.AgentSaying("Opróżniłem Kosz. Teraz sprawdzam największe pliki w folderze Pobrane…"); });
    }

    /// <summary>drive sets the state; seconds and words then let the dictation's own clock run.</summary>
    private static void Bar(string name, bool hybrid, Action<CommandPanel> drive, double seconds = 0, params string[] words)
    {
        Look.FrozenAt = 500;
        var settings = new AppSettings { Model = "sonnet", AiActivationState = AIActivationState.Activated };
        var catalog = new FakeCatalog(settings);
        var panel = new CommandPanel(settings, catalog, new(settings), new() { HybridBar = hybrid }, new StillClock(), p => new OffscreenBarWindow(p));
        panel.Model.MaxWidth = 1256;
        panel.Model.MaxCardHeight = 420;
        var view = new BarView(panel);
        drive(panel);
        var host = new Grid { Children = { view } };
        void Lay() { view.Refresh(false); double h = view.ContentSize.Height + 2 * BarView.Shadow; host.Measure(new(620, h)); host.Arrange(new(0, 0, 620, h)); host.UpdateLayout(); }
        Lay();
        if (seconds > 0)
        {
            var random = new Random(4);
            for (int i = 0; i < 12; i++) panel.SetVoiceLevel((float)(0.5 + random.NextDouble() * 0.45));
            for (int i = 0; i < words.Length; i++)
            {
                Look.FrozenAt = 500 + seconds * i / words.Length;
                panel.SetLiveTranscript(words[i]);
                Lay();
            }
            Look.FrozenAt = words.Length > 0 ? Look.FrozenAt + 0.68 : 500 + seconds;
            view.InvalidateVisual();
            Walk(view, e => { if (e is GlyphView g) g.InvalidateArrange(); });
            Lay();
        }
        Walk(view, e => { if (e is FadingScroll f) f.SettleForSnapshot(); });
        Walk(view, e => { if (e is LevelBars b) b.InvalidateVisual(); });
        host.UpdateLayout();
        Save("bar-" + name, host, new(620, host.ActualHeight));
    }

    private static void Walk(DependencyObject o, Action<DependencyObject> visit)
    {
        visit(o);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i), visit);
    }

    /// <summary>Over a backdrop that is half light, half dark, so contrast and the shadow show on both.</summary>
    public static void Save(string name, Visual visual, Size size, bool backdrop = true) { foreach (var scale in Scales) SaveAt(name, visual, size, scale, backdrop); }

    public static void SaveAt(string name, Visual visual, Size size, double scale, bool backdrop)
    {
        var target = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        if (backdrop)
        {
            var back = new DrawingVisual();
            using (var d = back.RenderOpen())
                d.DrawRectangle(new LinearGradientBrush([new(Color.FromRgb(236, 238, 242), 0), new(Color.FromRgb(200, 208, 220), 0.5), new(Color.FromRgb(38, 44, 58), 0.5), new(Color.FromRgb(22, 24, 32), 1)], 0), null, new(size));
            target.Render(back);
        }
        target.Render(visual);
        Write($"{name}@{scale * 100:0}", target);
    }
    public static void Write(string name, BitmapSource image)
    {
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(file);
    }

    /// <summary>Contact sheets: every state on a few pages, for a quick look.</summary>
    private static void Sheets()
    {
        foreach (var scale in Scales)
        {
            var files = Directory.GetFiles(folder, $"bar-*@{scale * 100:0}.png").Order().ToArray();
            for (int page = 0; page * 10 < files.Length; page++)
            {
                var columns = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Black };
                var parts = files.Skip(page * 10).Take(10).ToArray();
                for (int c = 0; c < 2; c++)
                {
                    var column = new StackPanel { Width = 620 };
                    foreach (var f in parts.Skip(c * 5).Take(5))
                    {
                        var image = new BitmapImage();
                        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.UriSource = new(Path.GetFullPath(f)); image.EndInit();
                        column.Children.Add(new TextBlock { Text = Path.GetFileNameWithoutExtension(f), Foreground = Brushes.White, FontSize = 11, Margin = new(6, 4, 0, 2) });
                        column.Children.Add(new Image { Source = image, Width = image.Width, Height = image.Height, HorizontalAlignment = HorizontalAlignment.Left });
                    }
                    columns.Children.Add(column);
                }
                columns.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
                columns.Arrange(new(columns.DesiredSize));
                var target = new RenderTargetBitmap((int)(columns.DesiredSize.Width * scale), (int)(columns.DesiredSize.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                target.Render(columns);
                var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(target) } };
                using var file = File.Create(Path.Combine(folder, $"sheet-{page + 1}@{scale * 100:0}.png"));
                png.Save(file);
            }
        }
    }
}
