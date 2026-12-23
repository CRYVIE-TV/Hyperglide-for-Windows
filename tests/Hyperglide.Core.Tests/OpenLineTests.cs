using static Hyperglide.Core.Tests.AgentLoop;
using static Hyperglide.Core.Tests.UiThread;
namespace Hyperglide.Core.Tests;

public class OpenLineTests
{
    [Theory]
    [InlineData("Your meeting is at three, sir.", "Your meeting is at three, sir.")]
    [InlineData("The mail is open. The password is hunter2.", "The mail is open. LEFT")]
    [InlineData("Twoje hasło to kot.", "LEFT")]
    [InlineData("Your verification code is 482913.", "LEFT")]
    [InlineData("The account is 12 3456 7890 1234.", "The account is ….")]
    [InlineData("Wysłać do ania@example.com?", "Wysłać do …?")]
    public void SecretsAreLeftOut(string text, string said) => Assert.Equal(said, ConversationMemory.ForOpenLine(text, "LEFT"));

    [Fact]
    public void TheModelKnowsItIsAPhoneCall() => Run(async l =>
    {
        bool calls = true;
        l.Agent.OnInstruction = () => calls ? TurnMessage.OnThePhone : null;
        await l.Task("x");
        Assert.EndsWith(TurnMessage.OnThePhone, l.Session.Last);
        l.Session.Reply("done"); await l.UntilIdle();
        calls = false;
        await l.Task("y");
        Assert.DoesNotContain("phone call", l.Session.Last);
    });
}
