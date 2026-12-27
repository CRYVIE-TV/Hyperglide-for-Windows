using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tests;

/// <summary>The feature in a fake app, on a Warsaw clock. It starts on Wednesday, 4 March 2026, at 10:00.</summary>
internal sealed class InitiativeRig : IDisposable
{
    public static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
    public readonly FakeHost Host = new();
    public InitiativeFeature It = null!;
    public InitiativeRig(bool withReport = false)
    {
        this.withReport = withReport;
        Start();
    }
    private readonly bool withReport;
    public void Start()
    {
        Host.Features = new(Host, (w, e) => Assert.Fail(w + e), h => [new InitiativeFeature(h, Warsaw)]);
        It = Host.Features.Get<InitiativeFeature>();
        // The real one looks at this PC.
        It.AddReportPart("pc", _ => Task.FromResult<ReportPart?>(null));
        if (!withReport) It.Settings.IsReportOn = false;
        Host.Features.Launched();
    }
    /// <summary>The program ends and starts again.</summary>
    public void Restart() { Host.Features!.Dispose(); Start(); }
    public static DateTimeOffset At(int month, int day, int hour, int minute = 0, int second = 0, int year = 2026)
    {
        var local = new DateTime(year, month, day, hour, minute, second);
        return new(local, Warsaw.GetUtcOffset(local));
    }
    public void Go(DateTimeOffset at) { Host.Now = at; Tick(); }
    public void Go(int month, int day, int hour, int minute = 0, int second = 0) => Go(At(month, day, hour, minute, second));
    public void Tick() { Host.Features!.Tick(); It.Schedule.Running.Wait(5000); It.Mail.Running.Wait(5000); It.Report.Running.Wait(5000); }
    /// <summary>A minute of ticks: all that waits its turn is told.</summary>
    public void Settle() { for (int i = 0; i < 12; i++) { Host.Now += TimeSpan.FromSeconds(5); Tick(); } }
    public bool Say(string text) => Host.Features!.Take(text, InputSource.Typed);
    public void Dispose() { Host.Features!.Dispose(); Host.Dispose(); }
}
