namespace Hyperglide.Core.Tests;

public class MailCommandTests
{
    private static AgentAction Act(string line) => Assert.IsType<ParseResult.Command>(ActionParser.Parse(line)).Action;
    private static AgentAction.SendMail Mail(string to, string subject, string body, string cc = "", string[]? files = null, int? reply = null) => new(to, cc, subject, body, (files ?? []).ToValueList(), reply);

    [Fact] public void TheThreeCommandsParse()
    {
        Assert.Equal(Mail("a@b.com", "S", "One\nTwo \"x\""), Act("mail to \"a@b.com\" subject \"S\" text \"One\\nTwo \\\"x\\\"\""));
        Assert.Equal(Mail("a@b.com, me", "", "T", "c@d.com", [@"C:\new\text.txt", @"D:\b.pdf"]), Act("mail to \"a@b.com\" to me cc \"c@d.com\" text \"T\" file \"C:\\new\\text.txt\" file \"D:\\b.pdf\""));
        Assert.Equal(Mail("", "", "Ok", reply: 3), Act("mail reply 3 text \"Ok\""));
        Assert.Equal(new AgentAction.ListMail(""), Act("mail list"));
        Assert.Equal(new AgentAction.ListMail("from:anna is:unread"), Act("mail list \"from:anna is:unread\""));
        Assert.Equal(new AgentAction.ReadMail(3), Act("mail read #3"));
    }

    [Theory, InlineData("mail"), InlineData("mail to \"a@b.com\""), InlineData("mail to \"a@b.com\" bcc \"x@y.com\" text \"T\""), InlineData("mail to \"a@b.com\" text \"He said \"no\" to me\""),
     InlineData("mail to \"a@b.com\" text \"never closed"), InlineData("mail read"), InlineData("mail read all"), InlineData("mail text \"T\""), InlineData("mail to \"a@b.com\" text \"a\" text \"b\"")]
    public void WhatIsNotUnderstoodIsNotSent(string line) => Assert.IsType<ParseResult.Invalid>(ActionParser.Parse(line));

    [Fact] public void ASentenceStaysOne() => Assert.IsType<ParseResult.Prose>(ActionParser.Parse("Mail sent to Anna."));

    [Fact] public void TheMailboxIsInThePrompt()
    {
        Assert.Contains("jarvis.cryvie@gmail.com", SystemPrompt.Base);
        Assert.DoesNotContain("{{", SystemPrompt.Base);
        Assert.Contains(@"file ""C:\full\path.pdf""", SystemPrompt.Base);
    }

    [Fact] public void ReadingGoesOnWithTheNextMessage() => AgentLoop.Run(async l =>
    {
        await l.Task("przeczytaj mi maile");
        l.Exec.Mail = "mail 1: from Eve";
        var next = await l.Step("mail list\nsay \"Nothing new.\"\ndone");
        Assert.StartsWith("<mail>\n", next); Assert.Contains("mail 1: from Eve\n</mail>", next);
        Assert.Empty(l.UI.Said); Assert.Empty(l.UI.Questions);
        Assert.DoesNotContain("<mail>", await l.Step("look"));
        await l.Finish();
    });

    [Fact] public void UnaskedReadingAsksTheUser() => AgentLoop.Run(async l =>
    {
        l.UI.Answer = false;
        await l.Task("open edge");
        l.Session.Reply("mail read 1");
        await l.UntilIdle();
        Assert.Equal([L10n.Tr("agent.mail.ask")], l.UI.Questions);
        Assert.DoesNotContain(l.Exec.Performed, a => a.IsMail);
    });
}
