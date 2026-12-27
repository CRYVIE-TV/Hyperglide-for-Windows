using System.Diagnostics;
using Hyperglide.Assistant.Background;
using Hyperglide.Assistant.Research;
using Hyperglide.Backends;
using Hyperglide.Core;
using Xunit.Abstractions;
namespace Hyperglide.Assistant.Tests;

/// <summary>For developers: three jobs at once with the real internet and the Claude Code this PC is signed in to. It uses the plan's answers, at most 25, so it only runs with HYPERGLIDE_REAL_BACKGROUND=1.</summary>
public sealed class BackgroundLiveTests(ITestOutputHelper output)
{
    private sealed class RealAiFact : FactAttribute { public RealAiFact() { if (Environment.GetEnvironmentVariable("HYPERGLIDE_REAL_BACKGROUND") != "1") Skip = "HYPERGLIDE_REAL_BACKGROUND=1 runs it"; } }

    /// <summary>The app for a test, but with talks of the real model.</summary>
    private sealed class RealHost(FakeHost fake, Func<string, IAiTalk> open) : IAssistantHost
    {
        public AppSettings Settings => fake.Settings; public DateTimeOffset Now => DateTimeOffset.Now; public bool IsHalted => fake.IsHalted; public bool IsBusy => fake.IsBusy; public bool IsAway => fake.IsAway;
        public TimeSpan Idle => fake.Idle; public bool MustBeQuiet => fake.MustBeQuiet; public bool IsOnCall => fake.IsOnCall; public CancellationToken Stopping => fake.Stopping;
        public void Tell(string shown, string? aloud, bool failed) => fake.Tell(shown, aloud, failed);
        public void Alert(string key, string title, string body, string spoken, bool call) => fake.Alert(key, title, body, spoken, call);
        public Task<bool> ConfirmAsync(string question) => fake.ConfirmAsync(question);
        public bool StartTask(string instruction) => fake.StartTask(instruction);
        public IAiTalk OpenTalk(string systemPrompt, AiPurpose purpose) => open(systemPrompt);
        public void Log(LogKind kind, string text) => fake.Log(kind, text);
        public IMailing? Mail => null; public bool IsMailReady => false; public Toolbox Tools => fake.Tools;
        public T Feature<T>() where T : AssistantFeature => fake.Feature<T>();
        public FeatureStore<T> Store<T>(string name) where T : class, new() => fake.Store<T>(name);
        public string DataFolder => fake.DataFolder;
    }
    private sealed class Noted(IAiTalk inner, Action<string> note, Action closed) : IAiTalk
    {
        private bool isClosed;
        public async Task<string> AskAsync(string text, CancellationToken cancel)
        {
            note(">>> " + (text.Length > 600 ? text[..600] + "…" : text));
            var answer = await inner.AskAsync(text, cancel);
            note("<<< " + answer);
            return answer;
        }
        public void Dispose() { inner.Dispose(); if (!isClosed) closed(); isClosed = true; }
    }

    [RealAiFact, Trait("Category", "RealAI")] public void ThreeJobsAtOnceWithTheRealModel() => TrialsThread.Run(async () =>
    {
        const int most = 25;
        using var fake = new FakeHost();
        var settings = new AppSettings();
        var model = new AgentSettings { Model = settings.Model, Effort = settings.Effort };
        var clock = Stopwatch.StartNew();
        int answers = 0, open = 0, opened = 0, atOnce = 0;
        void Note(string text) => output.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s {text}\n");
        var before = Claudes();
        var host = new RealHost(fake, prompt =>
        {
            int n = ++opened; atOnce = Math.Max(atOnce, ++open);
            return new Noted(new AiTalk(new ClaudeSession(() => ClaudeCLI.MakeLaunchConfig(model, prompt), false), _ => answers++, () => answers >= most ? "enough" : null, default), t => Note($"[{n}] {t}"), () => open--);
        });
        using var features = fake.Features = new Features(host, (w, e) => Assert.Fail(w + e), h => [new ResearchFeature(h), new BackgroundFeature(h) { Limits = new() { Turns = 9, Time = TimeSpan.FromMinutes(5) } }]);
        var jobs = features.Get<BackgroundFeature>();
        foreach (var words in new[] { "W tle porównaj Rysy i Śnieżkę: wysokość i pasmo górskie", "in the background, find out when Venus was first reached by a space probe and which one it was", "przygotuj w tle szkic zaproszenia dla sąsiadów na sobotni grill i zapisz go w Notatniku" })
            Assert.True(features.Take(words, InputSource.Typed), words);
        int processes = 0;
        while (jobs.IsRunning) { Assert.True(clock.Elapsed < TimeSpan.FromMinutes(12)); processes = Math.Max(processes, Claudes().Except(before).Count()); await Task.Delay(250); }
        features.Tick();
        Note($"======== aloud: {fake.Told[^1].Aloud}\n{fake.Told[^1].Shown}");
        foreach (var r in jobs.Results) Note("======== " + BackgroundFeature.Shown(r));
        await Task.Delay(3000);
        Note($"{answers} answers, {model.Model}/{model.Effort}; {atOnce} talks at once, {open} left open; {processes} processes at once, {Claudes().Except(before).Count()} left");
        Assert.Equal(0, open); Assert.Equal(3, jobs.Results.Count); Assert.True(answers <= most);
    });
    private static HashSet<int> Claudes() { var all = Process.GetProcessesByName("claude"); try { return [.. all.Select(p => p.Id)]; } finally { foreach (var p in all) p.Dispose(); } }
}
