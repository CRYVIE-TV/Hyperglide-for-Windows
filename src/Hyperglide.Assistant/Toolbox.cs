namespace Hyperglide.Assistant;

public enum ToolKind
{
    /// <summary>Changes nothing.</summary>
    Read,
    /// <summary>Easily undone. Only with the user at hand.</summary>
    Change,
    /// <summary>Deleting, paying, accounts, security, the system, anything that goes out: the user is always asked.</summary>
    Risky,
}

/// <param name="Name">With a dot: files.find.</param>
/// <param name="Usage">One line for the model: `use files.find "words"`, then what it does.</param>
public sealed record AssistantTool(string Name, string Usage, ToolKind Kind, Func<IReadOnlyList<string>, CancellationToken, Task<string>> Run)
{
    /// <summary>What exactly will happen, in the user's language; may throw ToolException. Null for a Change: no question. A Risky one without it is asked about by name.</summary>
    public Func<IReadOnlyList<string>, string?>? Question { get; init; }
    /// <summary>The user can take it back with one word, so what they ordered is done without a question (Toolbox.TrustsOrders). Never for what goes out, deletes or runs by itself later.</summary>
    public Func<IReadOnlyList<string>, bool> IsUndoable { get; init; } = _ => false;
    public Func<bool> IsOn { get; init; } = () => true;
}

/// <summary>Runs the tools and keeps the rules, whatever the model wrote: a risky tool always asks, and without the user only reading is possible.</summary>
public sealed class Toolbox(Func<IEnumerable<AssistantTool>> tools, Func<bool> isHalted, Func<bool> isOnCall) : IToolRunner
{
    public const int Longest = 12_000;
    /// <summary>After each use of a tool: its name, and false when it refused or failed. The user's no and a stop count as neither.</summary>
    public Action<string, bool>? OnRan { get; set; }

    /// <summary>Whether what the model does now rests on the user's words alone. Null or false: everything that changes something is asked about.</summary>
    public Func<bool>? TrustsOrders { get; set; }

    public IReadOnlyList<AssistantTool> All => [.. tools().Where(t => t.IsOn())];
    public string? Prompt(bool onlyReading = false)
    {
        var lines = All.Where(t => !onlyReading || t.Kind == ToolKind.Read).Select(t => t.Usage).ToList();
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    public Task<string> RunAsync(string tool, IReadOnlyList<string> arguments, Func<string, Task> ask, CancellationToken cancel) => GoAsync(tool, arguments, ask, cancel);

    /// <summary>For work in the background: only tools that read.</summary>
    public Task<string> ReadAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancel) => GoAsync(tool, arguments, null, cancel);

    private async Task<string> GoAsync(string name, IReadOnlyList<string> arguments, Func<string, Task>? ask, CancellationToken cancel)
    {
        if (isHalted()) throw new ToolException("stopped by the user");
        if (All.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } tool) throw new ToolException($"there is no tool {name}");
        if (tool.Kind != ToolKind.Read)
        {
            if (ask is null) throw new ToolException($"{tool.Name} needs the user; without them only reading is allowed");
            if (isOnCall()) throw new ToolException($"{tool.Name} works only at the computer, not in a call");
            var question = tool.Question?.Invoke(arguments) ?? (tool.Kind == ToolKind.Risky ? L10n.Format("assistant.tool.ask", tool.Name, string.Join(", ", arguments)) : null);
            if (question is not null && !(tool.Kind == ToolKind.Change && tool.IsUndoable(arguments) && TrustsOrders?.Invoke() == true)) await ask(question);
        }
        cancel.ThrowIfCancellationRequested();
        if (isHalted()) throw new ToolException("stopped by the user");
        string found;
        try { found = await tool.Run(arguments, cancel); } catch (ToolException) { OnRan?.Invoke(tool.Name, false); throw; }
        OnRan?.Invoke(tool.Name, true);
        cancel.ThrowIfCancellationRequested();
        return found.Length <= Longest ? found : found[..Longest] + "\n(cut short)";
    }
}
