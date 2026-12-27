using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

internal sealed class VoiceSection : Section
{
    private static readonly (string Id, string Key)[] Languages =
        [("", "system"), ("pl-PL", "pl"), ("en-US", "en_us"), ("en-GB", "en_gb"), ("es-ES", "es"), ("fr-FR", "fr"), ("de-DE", "de"), ("it-IT", "it"), ("pt-BR", "pt_br"), ("ja-JP", "ja"), ("ko-KR", "ko"), ("zh-CN", "zh_cn"), ("hi-IN", "hi")];
    private readonly MicrophoneTest test;
    private IReadOnlyList<AudioInputDevice> devices;

    public VoiceSection(SettingsContext context) : base(context)
    {
        test = new(Services.Microphone, Settings, Services.VoiceModels, () => Services.Permissions.State(PermissionKind.Microphone));
        test.Changed += Refresh;
        devices = test.Devices();
        watch = Services.Microphone.Watch(Reload);
        if (Services.Jarvis is { } jarvis) jarvis.Changed += Refresh;
        if (Services.Owner is { } owner) { sample = new(owner, Settings, () => Services.Permissions.State(PermissionKind.Microphone)); owner.Changed += Refresh; sample.Changed += Refresh; }
    }
    private readonly IDisposable? watch;
    private readonly VoiceSample? sample;
    public override void Dispose() { watch?.Dispose(); if (Services.Jarvis is { } jarvis) jarvis.Changed -= Refresh; if (sample is not null) { Services.Owner!.Changed -= Refresh; sample.Changed -= Refresh; sample.Cancel(); } test.Changed -= Refresh; test.Cancel(); }

    public override FrameworkElement Build(Live l)
    {
        var s = Settings;
        string Bar() => s.HotKey(ShortcutRole.Glide)?.DisplayName ?? "";
        return Ui.Stack(
            l.Card(() => L10n.Tr("settings.voice.talk_section_header"), null,
                Mode(l, true, Bar, () => L10n.Tr(s.PushToTalk ? "settings.voice.mode.ptt_title" : "settings.voice.mode.open_bar_title"), () => L10n.Tr(s.PushToTalk ? "settings.voice.mode.ptt_detail" : "settings.voice.mode.open_bar_detail")),
                Mode(l, false, () => "Ctrl+D", () => L10n.Tr("settings.voice.mode.talk_title"),
                    () => L10n.Format("settings.voice.mode.talk_detail", s.HotKey(ShortcutRole.Conversation) is { } k ? L10n.Format("settings.voice.mode.talk_global_hint", k.DisplayName) : "")),
                l.ToggleRow(() => L10n.Tr("menu.mute"), () => s.MicrophoneMuted, v => s.MicrophoneMuted = v, "voice.mute",
                    () => L10n.Format("settings.voice.mute_detail", s.HotKey(ShortcutRole.Mute)?.DisplayName ?? L10n.Tr("settings.shortcuts.recorder.off"))),
                l.ToggleRow(() => L10n.Tr("settings.voice.push_to_talk"), () => s.PushToTalk, v => s.PushToTalk = v, "voice.ptt", () => L10n.Tr("settings.voice.modes_footer")),
                l.ToggleRow(() => L10n.Tr("settings.voice.speak_replies"), () => s.SpeakReplies, ReadAloud, "voice.speak", () => L10n.Tr("settings.voice.speak_replies.detail"))),
            Services.Jarvis is { } jarvis ? JarvisCard(l, jarvis) : new StackPanel(),
            HandsFreeCard(l),
            sample is not null ? OwnerCard(l, Services.Owner!, sample) : new StackPanel(),
            l.Card(() => L10n.Tr("settings.voice.end_header"), () => VoiceCopy.CommitDescription(s.VoiceCommitMode, s.VoiceCommitPause),
                l.Row(() => L10n.Tr("settings.voice.commit_mode"), l.Segmented([VoiceCommitMode.Auto, VoiceCommitMode.Fixed], m => L10n.Tr(m == VoiceCommitMode.Auto ? "settings.voice.commit_mode.auto" : "settings.voice.commit_mode.fixed"), () => s.VoiceCommitMode, v => s.VoiceCommitMode = v, "voice.commit")),
                l.Row(() => L10n.Tr(s.VoiceCommitMode == VoiceCommitMode.Auto ? "settings.voice.pause_limit_auto" : "settings.voice.pause_fixed"), Pause(l))),
            l.Card(() => L10n.Tr("settings.voice.input_header"), () => L10n.Tr("settings.voice.input_footer"),
                l.Row(() => L10n.Tr("settings.voice.language_label"), l.Combo(LanguageOptions, () => s.VoiceLocale, v => s.VoiceLocale = v, "voice.language")),
                l.Row(() => L10n.Tr("settings.voice.microphone_label"), l.Combo(MicrophoneOptions, () => s.VoiceInputDeviceId, PickMicrophone, "voice.microphone", 300)),
                l.Slot(() => IsMissing(), _ => IsMissing() ? l.Row(() => L10n.Tr("settings.voice.mic_using_now"), l.Detail(() => VoiceCopy.ActiveMicrophone(s.VoiceInputDeviceId, s.VoiceInputDeviceName, devices))) : null),
                l.Slot(() => (VoiceCopy.OtherMicrophone(s.VoiceInputDeviceId, devices), L10n.Language), i => VoiceCopy.OtherMicrophone(s.VoiceInputDeviceId, devices) is not { } other ? null
                    : i.Banner(() => Glyphs.Warning, () => Tone.Warning, () => L10n.Tr("settings.voice.mic_other_title"), () => other,
                        Ui.Actions(i.Button(() => L10n.Tr("settings.voice.mic_follow"), () => PickMicrophone(""), id: "voice.microphone.follow")))),
                MicrophoneTestRow.Create(l, test, Reload)));
    }

    /// <summary>His is the only voice, so it is fetched when replies are to be read.</summary>
    private void ReadAloud(bool on)
    {
        Settings.SpeakReplies = on;
        if (on && Services.Jarvis is { State.Phase: VoiceModelPhase.NotInstalled or VoiceModelPhase.Failed }) Download();
    }
    private async void Download()
    {
        if (Services.Jarvis is not { } jarvis) return;
        await jarvis.DownloadAsync();
        if (jarvis.State.Phase == VoiceModelPhase.Ready && Settings.AnswersAsJarvis) Services.TestJarvis?.Invoke(); // He introduces himself.
    }

    private FrameworkElement JarvisCard(Live l, IJarvisVoice jarvis)
    {
        var s = Settings;
        void Turn(bool on)
        {
            if (on) s.SpeakReplies = true;
            s.JarvisMode = on;
            if (!on) return;
            if (jarvis.State.Phase == VoiceModelPhase.Ready) Services.TestJarvis?.Invoke(); else Download();
        }
        async void Delete()
        {
            if (await Context.Ask(L10n.Format("settings.transcription.delete.title", L10n.Tr("settings.jarvis.voice")), L10n.Format("settings.jarvis.delete", jarvis.SizeText), L10n.Tr("settings.commands.delete_alert.delete"), true)) jarvis.Delete();
        }
        string Detail() => jarvis.State switch
        {
            { Phase: VoiceModelPhase.NotInstalled } => L10n.Format("settings.jarvis.not_downloaded", jarvis.SizeText),
            { Phase: VoiceModelPhase.Downloading } d => L10n.Format("voice.model.detail.downloading", (int)(d.Progress * 100)),
            { Phase: VoiceModelPhase.Preparing } => L10n.Tr("voice.model.detail.preparing"),
            { Phase: VoiceModelPhase.Failed } f => f.Error is { Length: > 0 } e ? e : L10n.Tr("voice.model.failed.generic"),
            _ => L10n.Tr("voice.model.detail.ready"),
        };
        return l.Card(() => "Jarvis", () => L10n.Tr("settings.jarvis.footer"),
            l.ToggleRow(() => L10n.Tr("settings.jarvis.toggle"), () => s.JarvisMode, Turn, "voice.jarvis", () => L10n.Tr("settings.jarvis.detail")),
            l.Slot(() => (s.AnswersAsJarvis, jarvis.State.Phase), i =>
            {
                if (!s.AnswersAsJarvis) return null;
                var phase = jarvis.State.Phase;
                FrameworkElement? action = phase switch
                {
                    VoiceModelPhase.Ready => Ui.Line(8, i.Button(() => L10n.Tr("settings.jarvis.listen"), () => Services.TestJarvis?.Invoke(), id: "voice.jarvis.test"),
                        i.IconButton(Glyphs.Delete, () => L10n.Format("settings.transcription.delete.a11y", L10n.Tr("settings.jarvis.voice")), Delete, id: "voice.jarvis.delete")),
                    VoiceModelPhase.Downloading => i.Button(() => L10n.Tr("voice.model.action.cancel"), jarvis.CancelDownload, id: "voice.jarvis.cancel"),
                    VoiceModelPhase.Preparing => null,
                    _ => i.Button(() => L10n.Tr(phase == VoiceModelPhase.Failed ? "voice.model.action.retry" : "settings.jarvis.download"), Download, Look.Accent, id: "voice.jarvis.download"),
                };
                var detail = i.Message(Detail, () => jarvis.State.Phase == VoiceModelPhase.Failed ? Tone.Danger : Tone.Neutral, false);
                detail.Margin = new(0); detail.VerticalAlignment = VerticalAlignment.Center;
                return i.Row(() => L10n.Tr("settings.jarvis.voice"), action is null ? detail : Ui.Line(12, detail, action));
            }));
    }

    private FrameworkElement HandsFreeCard(Live l)
    {
        var s = Settings;
        bool NeedsModel() => (s.WakeWord || s.ConfirmByVoice) && Services.VoiceModels.State(s.VoiceAccuracy).Phase is not (VoiceModelPhase.Ready or VoiceModelPhase.Preparing);
        return l.Card(() => L10n.Tr("settings.wake.header"), () => L10n.Tr("settings.wake.footer"),
            l.ToggleRow(() => L10n.Tr("settings.wake.toggle"), () => s.WakeWord, v => s.WakeWord = v, "voice.wake", () => L10n.Tr("settings.wake.detail")),
            l.Slot(() => s.WakeWord, i => !s.WakeWord ? null : i.Row(() => L10n.Tr("settings.wake.sensitivity"),
                i.Segmented([WakeSensitivity.Low, WakeSensitivity.Normal, WakeSensitivity.High], v => L10n.Tr("settings.wake.sensitivity." + v.ToString().ToLowerInvariant()), () => s.WakeSensitivity, v => s.WakeSensitivity = v, "voice.wake.sensitivity"))),
            l.ToggleRow(() => L10n.Tr("settings.wake.confirm"), () => s.ConfirmByVoice, v => s.ConfirmByVoice = v, "voice.wake.confirm", () => L10n.Tr("settings.wake.confirm_detail")),
            l.Slot(() => NeedsModel(), i => NeedsModel() ? i.Message(() => L10n.Tr("settings.wake.needs_model"), () => Tone.Danger, false) : null));
    }

    private FrameworkElement OwnerCard(Live l, IOwnerVoice owner, VoiceSample sample)
    {
        var s = Settings;
        async void Forget()
        {
            if (await Context.Ask(L10n.Tr("settings.owner.delete.title"), L10n.Tr("settings.owner.delete.message"), L10n.Tr("settings.commands.delete_alert.delete"), true)) { sample.Cancel(); owner.Forget(); }
        }
        string Detail() => owner.State switch
        {
            { Phase: VoiceModelPhase.Downloading } d => L10n.Format("voice.model.detail.downloading", (int)(d.Progress * 100)),
            { Phase: VoiceModelPhase.Preparing } => L10n.Tr("voice.model.detail.preparing"),
            { Phase: VoiceModelPhase.Failed } f => f.Error is { Length: > 0 } e ? e : L10n.Tr("voice.model.failed.generic"),
            _ => owner.HasSample ? L10n.Tr("settings.owner.sample.saved") : L10n.Format("settings.owner.sample.none", owner.SizeText),
        };
        return l.Card(() => L10n.Tr("settings.owner.header"), () => L10n.Tr("settings.owner.footer"),
            l.ToggleRow(() => L10n.Tr("settings.owner.echo"), () => s.CancelEcho, v => s.CancelEcho = v, "voice.echo", () => L10n.Tr("settings.owner.echo_detail")),
            l.ToggleRow(() => L10n.Tr("settings.owner.toggle"), () => s.OnlyMyVoice, sample.Turn, "voice.owner", () => L10n.Tr("settings.owner.detail")),
            l.Slot(() => (owner.State.Phase, owner.HasSample, sample.Phase), i =>
            {
                bool idle = sample.Phase == VoiceSamplePhase.Idle, loading = owner.State.Phase is VoiceModelPhase.Downloading or VoiceModelPhase.Preparing;
                var action = Ui.Line(8);
                if (!idle || loading) action.Children.Add(i.Button(() => L10n.Tr("voice.model.action.cancel"), sample.Cancel, id: "voice.owner.cancel"));
                else action.Children.Add(i.Button(() => L10n.Tr(owner.HasSample ? "settings.owner.record_again" : "settings.owner.record"), () => _ = sample.StartAsync(), owner.HasSample ? Look.Normal : Look.Accent, id: "voice.owner.record"));
                if (idle && owner.HasSample) action.Children.Add(i.IconButton(Glyphs.Delete, () => L10n.Tr("settings.owner.delete.title"), Forget, id: "voice.owner.delete"));
                var detail = i.Message(Detail, () => owner.State.Phase == VoiceModelPhase.Failed ? Tone.Danger : Tone.Neutral, false);
                detail.Margin = new(0); detail.VerticalAlignment = VerticalAlignment.Center;
                return i.Row(() => L10n.Tr("settings.owner.sample"), Ui.Line(12, detail, action));
            }),
            l.Slot(() => sample.Phase, i =>
            {
                if (sample.Phase is not (VoiceSamplePhase.Ready or VoiceSamplePhase.Recording)) return null;
                var level = new ProgressBar { Maximum = 1, Margin = new(0, 10, 0, 0) };
                i.Do(() => { level.Value = Math.Sqrt(sample.Level); AutomationProperties.SetName(level, L10n.Tr("mic_check.level_a11y")); });
                var text = i.Text(() => L10n.Tr("settings.owner.text"), 15, "Ink");
                text.TextWrapping = TextWrapping.Wrap; text.LineHeight = 23;
                var hint = i.Text(() => sample.Phase == VoiceSamplePhase.Ready ? L10n.Format("settings.owner.get_ready", sample.SecondsLeft) : L10n.Format("settings.owner.reading", sample.SecondsLeft), 12, "Accent");
                hint.Margin = new(0, 0, 0, 6);
                AutomationProperties.SetAutomationId(text, "voice.owner.text");
                return new StackPanel { Margin = Ui.RowMargin, Children = { hint, text, level } };
            }),
            l.Slot(() => sample.Message, i => sample.Message.Length == 0 ? null : i.Message(() => sample.Message, () => sample.Tone, false)));
    }

    private FrameworkElement Pause(Live l)
    {
        var slider = new Slider { Minimum = 0.4, Maximum = 1.5, TickFrequency = 0.05, IsSnapToTickEnabled = true, SmallChange = 0.05, LargeChange = 0.1, Width = 180, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(slider, "voice.pause");
        bool quiet = false;
        l.Do(() => { quiet = true; slider.Value = Settings.VoiceCommitPause; quiet = false; });
        slider.ValueChanged += (_, e) => { if (!quiet) Settings.VoiceCommitPause = Math.Round(e.NewValue, 2); };
        var value = l.Text(() => L10n.Format("settings.voice.seconds_format", Settings.VoiceCommitPause.ToString("0.00", L10n.Culture)), 13, "Ink2");
        value.Width = 52; value.TextAlignment = TextAlignment.Right; value.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Line(8, slider, value);
    }

    private void Reload() { devices = test.Devices(); Refresh(); }
    private void PickMicrophone(string id)
    {
        test.Cancel();
        Settings.VoiceInputDeviceName = devices.FirstOrDefault(d => d.Id == id)?.Name ?? (id.Length == 0 ? "" : Settings.VoiceInputDeviceName);
        Settings.VoiceInputDeviceId = id;
    }
    private bool IsMissing() => Settings.VoiceInputDeviceId.Length > 0 && devices.All(d => d.Id != Settings.VoiceInputDeviceId);
    private IReadOnlyList<Option<string>> MicrophoneOptions()
    {
        List<Option<string>> all = [new("", VoiceCopy.SystemMicrophone(devices.FirstOrDefault(d => d.IsDefault)?.Name)), .. devices.Select(d => new Option<string>(d.Id, d.Name))];
        if (IsMissing()) all.Add(new(Settings.VoiceInputDeviceId, L10n.Format("settings.voice.mic_disconnected", Settings.VoiceInputDeviceName.Length > 0 ? Settings.VoiceInputDeviceName : L10n.Tr("settings.voice.mic_unknown"))));
        return all;
    }
    private IReadOnlyList<Option<string>> LanguageOptions()
    {
        List<Option<string>> all = [.. Languages.Select(x => new Option<string>(x.Id, L10n.Tr("settings.voice.language." + x.Key)))];
        if (all.All(o => o.Value != Settings.VoiceLocale))
        {
            string name;
            try { name = CultureInfo.GetCultureInfo(Settings.VoiceLocale).NativeName; } catch (CultureNotFoundException) { name = Settings.VoiceLocale; }
            all.Add(new(Settings.VoiceLocale, name));
        }
        return all;
    }

    /// <summary>A small drawing of what appears on the screen, the key, and one line of detail.</summary>
    private static FrameworkElement Mode(Live l, bool wave, Func<string> key, Func<string> title, Func<string> detail)
    {
        var inside = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (wave)
        {
            foreach (int h in new[] { 3, 5, 8, 12, 7, 10, 15, 9, 13, 6, 9, 5, 3 }) inside.Children.Add(new Rectangle { Width = 2, Height = h, RadiusX = 1, RadiusY = 1, Fill = Ui.Brush("Ink"), Margin = new(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center });
            inside.Children.Add(new Ellipse { Width = 4, Height = 4, Fill = Ui.Brush("Accent"), Margin = new(4, 0, 0, 0) });
        }
        else
        {
            var word = L10n.Tr("settings.voice.mode.sample");
            for (int i = 0; i < word.Length; i++) inside.Children.Add(Ui.Text(word[i].ToString(), 10.5).With(t => { t.FontFamily = (FontFamily)Ui.Resources["MonoFont"]; t.Opacity = Math.Max(0.25, 1 - i * 0.08); AutomationProperties.SetName(t, " "); }));
        }
        var mini = new Border { Width = 84, Height = 30, CornerRadius = new(15), Background = Ui.Brush("Canvas"), BorderBrush = Ui.Brush("Border"), BorderThickness = new(1), Child = inside, Margin = new(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(mini, Dock.Left);
        var d = l.Detail(detail); d.Margin = new(0, 3, 0, 0);
        return new DockPanel { Margin = Ui.RowMargin, Children = { mini, Ui.Stack(Ui.Line(9, l.Text(title, 13, "Ink", FontWeights.Medium), l.Keys(key)), d) } };
    }
}

internal sealed class TranscriptionSection : Section
{
    public TranscriptionSection(SettingsContext context) : base(context) => Services.VoiceModels.Changed += OnChanged;
    public override void Dispose() => Services.VoiceModels.Changed -= OnChanged;
    private void OnChanged() => Refresh();

    // Parakeet TDT v3 knows 25 European languages; Whisper knows every language offered in Voice.
    private static readonly HashSet<string> Parakeet = ["bg", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "de", "el", "hu", "it", "lv", "lt", "mt", "pl", "pt", "ro", "ru", "sk", "sl", "es", "sv", "uk"];
    internal static bool Supports(VoiceAccuracy model, string locale) =>
        model != VoiceAccuracy.ParakeetV3 || Parakeet.Contains((locale.Length == 0 ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : locale.Split('-')[0]).ToLowerInvariant());

    public override FrameworkElement Build(Live l) => Ui.Stack(
        l.Card(() => L10n.Tr("settings.voice.model_header"), () => L10n.Tr("settings.transcription.footer"), VoiceModelRow.Create(l, Context, VoiceAccuracy.ParakeetV3), VoiceModelRow.Create(l, Context, VoiceAccuracy.WhisperTurbo)),
        l.Card(() => L10n.Tr("settings.transcription.privacy_header"), null,
            Ui.InfoRow(Glyphs.Lock, () => L10n.Tr("settings.transcription.local.title"), () => L10n.Tr("settings.transcription.local.detail"), l),
            Ui.InfoRow(Glyphs.Chat, () => L10n.Tr("settings.transcription.text.title"), () => L10n.Tr("settings.transcription.text.detail"), l),
            Ui.InfoRow(Glyphs.Clip, () => L10n.Tr("settings.transcription.clips.title"), () => L10n.Tr("settings.transcription.clips.detail"), l)));
}

/// <summary>The six-second test: a level, then what was heard. Shared with onboarding.</summary>
internal static class MicrophoneTestRow
{
    public static FrameworkElement Create(Live l, MicrophoneTest test, Action reloadDevices)
    {
        var level = new ProgressBar { Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new(14, 0, 8, 0) };
        // The square root lifts quiet speech to where it can be seen.
        l.Do(() => { level.Value = Math.Sqrt(test.Level); AutomationProperties.SetName(level, L10n.Tr("mic_check.level_a11y")); });
        var run = l.Button(() => L10n.Tr(test.Phase == MicrophoneTestPhase.Idle ? "mic_check.button.idle" : "mic_check.button.cancel"), () => { if (test.Phase == MicrophoneTestPhase.Idle) _ = test.StartAsync(); else test.Cancel(); }, id: "voice.test");
        var reload = l.IconButton(Glyphs.Refresh, () => L10n.Tr("mic_check.refresh_a11y"), () => { test.Cancel(); reloadDevices(); }, id: "voice.reload", help: () => L10n.Tr("mic_check.refresh_help"));
        DockPanel.SetDock(run, Dock.Left); DockPanel.SetDock(reload, Dock.Right);
        var message = l.Message(() => test.Message, () => test.Tone); message.Margin = new(0, 8, 0, 0);
        return new StackPanel { Margin = Ui.RowMargin, Children = { new DockPanel { Children = { run, reload, level } }, message } };
    }
}

/// <summary>One speech engine: chosen or not, its files, and what can be done with it. Shared with onboarding.</summary>
internal static class VoiceModelRow
{
    public static FrameworkElement Create(Live l, SettingsContext c, VoiceAccuracy model)
    {
        var s = c.Settings;
        var store = c.Services.VoiceModels;
        var name = VoiceCopy.EngineName(model);
        VoiceModelState State() => store.State(model);
        bool Chosen() => s.VoiceAccuracy == model;
        bool Supported() => TranscriptionSection.Supports(model, s.VoiceLocale);
        string Detail() => !Supported() ? L10n.Tr("voice.model.detail.unsupported") : State() switch
        {
            { Phase: VoiceModelPhase.NotInstalled } => L10n.Format("voice.model.detail.not_downloaded", store.SizeText(model)),
            { Phase: VoiceModelPhase.Downloading } d => L10n.Format("voice.model.detail.downloading", (int)(d.Progress * 100)),
            { Phase: VoiceModelPhase.Preparing } => L10n.Tr("voice.model.detail.preparing"),
            { Phase: VoiceModelPhase.Failed } f => f.Error is { Length: > 0 } e ? e : L10n.Tr("voice.model.failed.generic"),
            _ => L10n.Tr("voice.model.detail.ready"),
        };
        void Use(bool download)
        {
            s.VoiceAccuracy = model;
            if (download) _ = Download(); else store.Prepare();
        }
        async Task Download()
        {
            try { await store.DownloadAsync(model); }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException) { } // The store's state says what failed.
            c.RequestRefresh();
        }
        async void Delete()
        {
            if (await c.Ask(L10n.Format("settings.transcription.delete.title", name), L10n.Format("settings.transcription.delete.message", store.SizeText(model)), L10n.Tr("settings.commands.delete_alert.delete"), true)) store.Delete(model);
        }

        var mark = l.Slot(() => Chosen(), _ => Chosen() ? Ui.Icon(Glyphs.CheckCircle, 18, "Accent") : Ui.Icon(Glyphs.Circle, 18, "Ink3"));
        mark.Margin = new(0, 1, 12, 0); mark.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(mark, Dock.Left);
        var detail = l.Slot(() => (Detail(), State().Phase, Supported()), _ => Ui.Text(Detail(), 12, State().Phase == VoiceModelPhase.Failed ? "Danger" : Supported() ? "Ink2" : "Warning"));
        detail.Margin = new(0, 3, 0, 0);
        var bar = l.Slot(() => State().Phase is VoiceModelPhase.Downloading or VoiceModelPhase.Preparing, i =>
        {
            if (State().Phase is not (VoiceModelPhase.Downloading or VoiceModelPhase.Preparing)) return null;
            var p = new ProgressBar { Maximum = 1, Margin = new(0, 8, 0, 2) };
            AutomationProperties.SetName(p, name);
            i.Do(() => { p.Value = State().Phase == VoiceModelPhase.Preparing ? 1 : State().Progress; p.Opacity = State().Phase == VoiceModelPhase.Preparing ? 0.5 : 1; });
            return p;
        });
        var actions = l.Slot(() => (State().Phase, Chosen(), Supported()), i =>
        {
            var phase = State().Phase;
            var line = Ui.Line(8);
            void Add(string key, Action act, Look look = Look.Normal) => line.Children.Add(i.Button(() => L10n.Tr(key), act, look, id: $"voice.model.{model}", name: () => $"{L10n.Tr(key)} · {name}").With(b => b.Margin = new(line.Children.Count > 0 ? 8 : 0, 0, 0, 0)));
            if (phase is VoiceModelPhase.Downloading) Add("voice.model.action.cancel", () => store.CancelDownload(model));
            else if (!Supported()) { }
            else if (phase == VoiceModelPhase.NotInstalled) Add("voice.model.action.download_use", () => Use(true), Chosen() ? Look.Accent : Look.Normal);
            else if (phase == VoiceModelPhase.Failed) Add("voice.model.action.retry", () => Use(true));
            else if (!Chosen()) Add("voice.model.action.select", () => Use(false));
            if (phase is VoiceModelPhase.Ready) line.Children.Add(i.IconButton(Glyphs.Delete, () => L10n.Format("settings.transcription.delete.a11y", name), Delete, id: $"voice.delete.{model}").With(b => b.Margin = new(6, 0, 0, 0)));
            return line.Children.Count == 0 ? null : line;
        });
        var title = Ui.Line(8, Ui.Text(name, 13.5, "Ink", FontWeights.SemiBold),
            l.Slot(() => (Chosen(), L10n.Language), _ => Chosen() ? Ui.Pill(L10n.Tr("settings.transcription.chosen"), Tone.Accent) : null));
        var about = l.Detail(() => L10n.Tr(model == VoiceAccuracy.ParakeetV3 ? "settings.transcription.parakeet" : "settings.transcription.whisper")); about.Margin = new(0, 3, 0, 0);
        var row = new DockPanel { Margin = Ui.RowMargin, Children = { mark, Ui.Stack(new FitRow { MinFirst = 280, Children = { Ui.Stack(title, about, detail), actions } }, bar) } };
        return row;
    }
}
