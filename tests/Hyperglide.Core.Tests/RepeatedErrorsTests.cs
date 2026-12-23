namespace Hyperglide.Core.Tests;

public class RepeatedErrorsTests
{
    private static Exception Thrown(string text) { try { throw new FileNotFoundException(text); } catch (Exception e) { return e; } }

    [Fact]
    public void OneThatComesAgainAndAgainIsLoggedAFewTimesAndThenEnded()
    {
        var errors = new RepeatedErrors(() => 0);
        var said = Enumerable.Range(0, 24).Select(_ => errors.Report(Thrown("x"))).ToList();
        Assert.Equal(3, said.Count(v => v == RepeatedErrors.Verdict.Log));
        Assert.Equal([11, 23], said.Index().Where(v => v.Item == RepeatedErrors.Verdict.Break).Select(v => v.Index));
    }

    [Fact]
    public void NowAndThenIsNoSeries()
    {
        double now = 0;
        var errors = new RepeatedErrors(() => now);
        for (int i = 0; i < 40; i++, now += 4) Assert.Equal(RepeatedErrors.Verdict.Log, errors.Report(Thrown("x")));
    }
}
