using System.Text;
namespace Hyperglide.Backends;

public enum ChatRole { User, Assistant }

public abstract record ChatBlock
{
    public sealed record Text(string Value) : ChatBlock;
    public sealed record Jpeg(byte[] Data) : ChatBlock;
}

/// <summary>One message of the conversation HTTPModelSession keeps, for any backend.</summary>
public sealed record HTTPChatMessage(ChatRole Role, ValueList<ChatBlock> Blocks)
{
    public static HTTPChatMessage User(params IEnumerable<ChatBlock> blocks) => new(ChatRole.User, blocks.ToValueList());
    public static HTTPChatMessage User(string text) => User(new ChatBlock.Text(text));
    public static HTTPChatMessage Assistant(string text) => new(ChatRole.Assistant, [new ChatBlock.Text(text)]);
    public string JoinedText => string.Join("\n\n", Blocks.OfType<ChatBlock.Text>().Select(t => t.Value));
    public IEnumerable<byte[]> Images => Blocks.OfType<ChatBlock.Jpeg>().Select(j => j.Data);
    public bool HasImages => Blocks.Any(b => b is ChatBlock.Jpeg);
    internal HTTPChatMessage Map(Func<ChatBlock, ChatBlock> f) => this with { Blocks = Blocks.Select(f).ToValueList() };
}

/// <summary>History rules: only the newest user message keeps its screenshot, roles always alternate (a user message after
/// a turn without assistant text merges into the previous one), and the history is bounded.</summary>
internal static class HTTPModelHistory
{
    public const string OmittedScreenshotNote = "[earlier screenshot omitted]";
    public const string OmittedElementsNote = "elements: (omitted from this earlier screen)";
    /// <summary>Replaces screenshots for models that can't read images.</summary>
    public const string ImageUnsupportedNote = "(A screenshot was taken but this model can't see images; use the element list.)";

    private static ChatBlock WithoutImage(ChatBlock b) => b is ChatBlock.Jpeg ? new ChatBlock.Text(ImageUnsupportedNote) : b;
    public static List<ChatBlock> WithoutImages(IEnumerable<ChatBlock> blocks) => [.. blocks.Select(WithoutImage)];
    public static List<HTTPChatMessage> WithoutImages(IEnumerable<HTTPChatMessage> history) => [.. history.Select(m => m.HasImages ? m.Map(WithoutImage) : m)];

    /// <summary>Older screenshots become a short note, and older screens are compacted when asked, except the newest full
    /// element list while a change list builds on it.</summary>
    public static List<HTTPChatMessage> AppendingUser(IReadOnlyList<ChatBlock> blocks, IReadOnlyList<HTTPChatMessage> history, bool compactOlderScreens)
    {
        bool newHasFullList = blocks.Any(b => b is ChatBlock.Text t && HasFullElementList(t.Value));
        int spared = newHasFullList ? -1 : NewestFullListIndex(history);
        var result = history.Select((m, i) => m.Role != ChatRole.User ? m : m.Map(b => b switch
        {
            ChatBlock.Jpeg => new ChatBlock.Text(OmittedScreenshotNote),
            ChatBlock.Text t when compactOlderScreens && i != spared => new ChatBlock.Text(CompactScreens(t.Value)),
            _ => b,
        })).ToList();
        if (result.Count > 0 && result[^1].Role == ChatRole.User) result[^1] = result[^1] with { Blocks = result[^1].Blocks.Concat(blocks).ToValueList() };
        else result.Add(HTTPChatMessage.User(blocks));
        return result;
    }

    /// <summary>A screen with its whole element list, not a change list.</summary>
    public static bool HasFullElementList(string text) => text.Contains("<screen") && text.Contains("\nelements:\n");

    public static int NewestFullListIndex(IReadOnlyList<HTTPChatMessage> history)
    {
        for (int i = history.Count - 1; i >= 0; i--)
            if (history[i].Role == ChatRole.User && history[i].Blocks.Any(b => b is ChatBlock.Text t && HasFullElementList(t.Value))) return i;
        return -1;
    }

    /// <summary>Drops the oldest pairs once there are more than maxTurns user messages, down to targetTurns: in batches, so
    /// the cached prefix stays stable between trims.</summary>
    public static List<HTTPChatMessage> Trimmed(List<HTTPChatMessage> history, int maxTurns, int targetTurns)
    {
        int users = history.Count(m => m.Role == ChatRole.User);
        if (users <= maxTurns) return history;
        int start = 0;
        for (int drop = users - Math.Max(1, Math.Min(targetTurns, maxTurns)); drop > 0 && start < history.Count; drop--) start = AfterPair(history, start);
        return history[start..];
    }

    private static int AfterPair(IReadOnlyList<HTTPChatMessage> history, int start)
    {
        start++;
        while (start < history.Count && history[start].Role == ChatRole.Assistant) start++;
        return start;
    }

    /// <summary>Under budget nothing changes (the cached prefix stays valid). Over budget every screen but the newest is
    /// compacted, and if that is not enough the oldest turns go.</summary>
    public static List<HTTPChatMessage> Budgeted(List<HTTPChatMessage> history, int budgetTokens)
    {
        if (EstimatedTokens(history) <= budgetTokens) return history;
        int newestUser = history.FindLastIndex(m => m.Role == ChatRole.User), spared = NewestFullListIndex(history);
        // A change list in the newest message reads against the newest full list: that one stays whole.
        var compacted = history.Select((m, i) => i < newestUser && i != spared && m.Role == ChatRole.User
            ? m.Map(b => b is ChatBlock.Text t ? new ChatBlock.Text(CompactScreens(t.Value)) : b) : m).ToList();
        return Fitted(compacted, budgetTokens);
    }

    /// <summary>Drops the oldest pairs down to about 75% of the budget, always keeping the newest user message.</summary>
    public static List<HTTPChatMessage> Fitted(List<HTTPChatMessage> history, int budgetTokens)
    {
        if (budgetTokens <= 0 || EstimatedTokens(history) <= budgetTokens) return history;
        int target = (int)((long)budgetTokens * 3 / 4), start = 0;
        while (history.Count - start > 1 && EstimatedTokens(history.Skip(start)) > target) start = AfterPair(history, start);
        return history[start..];
    }

    /// <summary>Deliberately pessimistic: screens are dense (ids, numbers, punctuation).</summary>
    public static int EstimatedTokens(IEnumerable<HTTPChatMessage> messages) =>
        messages.Sum(m => 4 + m.Blocks.Sum(b => b is ChatBlock.Text t ? EstimatedTokens(t.Value) : 1_500));
    public static int EstimatedTokens(string text) => Encoding.UTF8.GetByteCount(text) / 3 + 1;

    /// <summary>Removes the element or change list, menu line and running apps from every screen block, keeping the header, the
    /// results of the last commands and everything outside the block.</summary>
    public static string CompactScreens(string text)
    {
        if (!text.Contains("<screen")) return text;
        List<string> output = [];
        bool inScreen = false, inFeedback = false, omitted = false;
        foreach (var line in text.Split('\n'))
        {
            bool Starts(string s) => line.StartsWith(s, StringComparison.Ordinal);
            if (!inScreen)
            {
                if (Starts("<screen")) (inScreen, inFeedback, omitted) = (true, false, false);
            }
            else if (Starts("</screen>")) inScreen = false;
            else if (!inFeedback)
            {
                if (Starts("results of your last commands:")) inFeedback = true;
                // "elements: unavailable…" and "elements: none found…" are notes about that screen, kept as before.
                else if (line is "elements:" or "changed:" or "added:" || Starts("#") || Starts("elements: same ") || Starts("menu: ")
                    || Starts("running apps: ") || Starts("… (list truncated") || Starts("removed: #"))
                {
                    if (!omitted && !Starts("running apps: "))
                    {
                        output.Add(OmittedElementsNote);
                        omitted = true;
                    }
                    continue;
                }
            }
            output.Add(line);
        }
        return string.Join('\n', output);
    }
}
