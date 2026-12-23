namespace Hyperglide;

/// <summary>Tells one mistake from a window that fails every time it is drawn. WPF tries a failed layout again at once, so without an end to
/// it the UI thread does nothing else: hearing, speaking and the task all stand still.</summary>
public sealed class RepeatedErrors(Func<double> now)
{
    public enum Verdict { Log, Skip, Break }
    private const int Logged = 3, Most = 12;
    private const double Within = 3;
    private string? last;
    private double since;
    private int count;

    public Verdict Report(Exception e)
    {
        var key = e.GetType().FullName + e.StackTrace?.Split('\n').FirstOrDefault();
        if (key != last || now() - since > Within) (last, since, count) = (key, now(), 0);
        if (++count % Most == 0) { since = now(); return Verdict.Break; }
        return count <= Logged ? Verdict.Log : Verdict.Skip;
    }
}
