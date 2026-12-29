using Hyperglide.Core;
namespace Hyperglide.Platform.Tests;

public sealed class SendOrderTests
{
    private static Rig Make(bool every = false)
    {
        var r = new Rig(every);
        r.Access.Form = r.Access.Form with { Recipient = "Ania", Amount = null };
        r.Delegate.Ordered = "Ania";
        return r;
    }
    private static readonly AgentAction Send = new AgentAction.Click(new Target.Element(9)), Pay = new AgentAction.Click(new Target.Element(10));

    [Fact] public async Task AnOrderedMessageGoesOutWithoutAQuestion()
    {
        var r = Make();
        await r.Run(new AgentAction.Confirm("Send?"), Send); // Nor is the model's own question asked.
        Assert.Empty(r.Delegate.Prompts); Assert.Single(r.Input.Clicks);
        await r.Run(Send);
        Assert.Single(r.Delegate.Prompts); // One order, one message.
    }

    [Fact] public async Task AnythingElseStillAsks()
    {
        var other = Make(); other.Access.Form = other.Access.Form with { Recipient = "Bartek" };
        var amount = Make(); amount.Access.Form = amount.Access.Form with { Amount = "10,00 zł" };
        var warned = Make(); warned.Access.Form = warned.Access.Form with { Warning = "Usunąć na stałe?" };
        foreach (var r in new[] { other, amount, warned, Make(every: true) }) { await r.Run(Send); Assert.Single(r.Delegate.Prompts); }
        var pay = Make(); pay.Access.Form = pay.Access.Form with { ElementLabel = "Zapłać", Amount = "10,00 zł" };
        await pay.Run(Pay); Assert.Single(pay.Delegate.Prompts);
    }

    [Fact] public async Task AButtonNamedLikeAReplyNeedsAnOrder()
    {
        // "Reply Yes" sends at once, and nothing but its name tells: only the user's order lets it through.
        foreach (var (label, order, asks) in new[] { ("Odpowiedz", "Ala", 0), ("Wyślij wiadomość do Ali", "Ala", 0), ("Odpowiedz", null, 1), ("Reply Yes", null, 1), ("Send message", null, 1), ("Dodaj komentarz", null, 1) })
        {
            var r = new Rig();
            r.Delegate.Ordered = order;
            r.Access.Identity = new("AXButton", label, true);
            r.Resolver.Elements[9] = r.Resolver.Elements[9] with { Label = label };
            r.Access.OnCapture = request => ConsentRead.Verified(new(ConsentOperation.Click, new() { AppName = "Discord", AppId = "discord", Pid = 4242, ElementRole = "AXButton", ElementLabel = label }, request.Salt, null, request.Payload));
            await r.Run(Send);
            Assert.True(asks == r.Delegate.Prompts.Count, label); Assert.Single(r.Input.Clicks);
        }
    }

    [Fact] public async Task AChangeRightBeforeSendingStillStops()
    {
        var r = Make();
        r.Input.OnMove = () => r.Access.Form = r.Access.Form with { Recipient = "Bartek" };
        await r.Run(Send);
        Assert.Empty(r.Input.Clicks); Assert.Single(r.Delegate.Failures);
    }
}
