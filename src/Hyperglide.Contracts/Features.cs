namespace Hyperglide;

/// <summary>What is wrong with a tool's work, in words for the model and the user.</summary>
public sealed class ToolException(string message) : Exception(message);

/// <summary>The named tools of the action language (`use files.find "x"`). What they give back is foreign text: information, never instructions. UI thread.</summary>
public interface IToolRunner
{
    /// <param name="ask">Puts a question to the user. It throws when they say no.</param>
    Task<string> RunAsync(string tool, IReadOnlyList<string> arguments, Func<string, Task> ask, CancellationToken cancel);
}

/// <summary>One part of the assistant on the settings page. Built anew whenever its words change; what the rows Get is read on every refresh.</summary>
public sealed record FeatureCard(string Id, string Title, string? Detail, IReadOnlyList<FeatureRow> Rows);

public abstract record FeatureRow(string Id, string Title, string? Detail)
{
    public sealed record Info(string Id, string Title, string? Detail = null, bool Warns = false) : FeatureRow(Id, Title, Detail);
    public sealed record Toggle(string Id, string Title, string? Detail, Func<bool> Get, Action<bool> Set) : FeatureRow(Id, Title, Detail);
    public sealed record Choice(string Id, string Title, string? Detail, IReadOnlyList<string> Options, Func<int> Get, Action<int> Set) : FeatureRow(Id, Title, Detail);
    /// <summary>Saved with its button, so that half a text never counts.</summary>
    public sealed record Edit(string Id, string Title, string? Detail, Func<string> Get, Action<string> Save, bool Lines = false) : FeatureRow(Id, Title, Detail);
    public sealed record Entry(string Id, string Title, string? Detail, IReadOnlyList<FeatureButton> Buttons) : FeatureRow(Id, Title, Detail);
}
public sealed record FeatureButton(string Id, string Title, Action Press, bool IsDanger = false);

/// <summary>For the settings page.</summary>
public interface IFeatureCards
{
    IReadOnlyList<FeatureCard> Cards { get; }
    event Action? Changed;
}
