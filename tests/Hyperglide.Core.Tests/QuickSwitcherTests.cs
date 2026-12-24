namespace Hyperglide.Core.Tests;

public class QuickSwitcherTests
{
    private static QuickSwitcher.Option O(int i, string label, bool focused = false, bool selected = false) => new("qs-option-" + i, label, focused, selected);

    [Fact] public void Only_a_certain_result_counts()
    {
        Assert.Equal("Ala", QuickSwitcher.Highlighted([O(0, "Ala", focused: true), O(1, "Ola", selected: true)])!.Label);
        Assert.Equal("Ola", QuickSwitcher.Highlighted([O(0, "Ala"), O(1, "Ola", selected: true)])!.Label);
        Assert.Null(QuickSwitcher.Highlighted([]));
        Assert.Null(QuickSwitcher.Highlighted([O(0, "Ala")]));
        Assert.Null(QuickSwitcher.Highlighted([O(0, "Ala", selected: true), O(1, "Ola", selected: true)]));
        Assert.Null(QuickSwitcher.Highlighted([O(0, " ", focused: true)]));
        Assert.Null(QuickSwitcher.Highlighted([new("send", "Ala", true, true)]));
    }

    [Fact] public void Only_in_discord()
    {
        Assert.All(new[] { "discord", "Discord.exe", "discordptb", "discordcanary" }, id => Assert.True(QuickSwitcher.Knows(id)));
        Assert.All(new[] { "slack", "chrome", "", null }, id => Assert.False(QuickSwitcher.Knows(id)));
    }

    /// <summary>Return in a messaging app still counts as sending until the list is recognized on the live screen.</summary>
    [Fact] public void Return_in_discord_still_asks() => Assert.Equal(ConsentOperation.Send, RiskGate.RiskyShortcut(new(0, "return"), "discord", "Discord"));
}
