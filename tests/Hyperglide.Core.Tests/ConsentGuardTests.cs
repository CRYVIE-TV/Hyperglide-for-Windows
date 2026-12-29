namespace Hyperglide.Core.Tests;

public class ConsentGuardTests
{
    [Theory]
    [InlineData("Napisz na @Ala", "@Ala"), InlineData("Napisz do @Ala Nowak", "@Ala Nowak"), InlineData("Message #general", "#general"), InlineData("Message @bob", "@bob"), InlineData("Message to general", "general")]
    [InlineData("Type a message to Ania", "Ania"), InlineData("Wpisz wiadomość do Ania", "Ania"), InlineData("Wiadomość na #ogólny", "#ogólny")]
    [InlineData("Type a message", null), InlineData("Message", null), InlineData("Wpisz wiadomość", null), InlineData("", null), InlineData("Szukaj", null), InlineData("Message @", null)]
    public void AChatFieldNamesItsConversation(string label, string? recipient) => Assert.Equal(recipient, ChatField.Recipient(label));

    [Fact]
    public void TheUnreadCountIsNoPartOfAChatsTitle()
    {
        Assert.Equal(ChatField.Title("@Ala - Discord"), ChatField.Title("(12) @Ala - Discord"));
        Assert.NotEqual(ChatField.Title("(1) @Ala - Discord"), ChatField.Title("(1) @Bob - Discord"));
        Assert.Equal(ChatField.Title("\u2810 build"), ChatField.Title("\u2733 build"));
        Assert.True(ChatField.IsBlank("\uFEFF\n")); Assert.False(ChatField.IsBlank("a"));
    }

    [Fact]
    public void PasswordLabels()
    {
        string[] passwords = ["Password", "Confirm password *", "new-password", "Passcode", "Hasło", "HASŁO:", "Powtórz hasło", "Potwierdzenie hasła", "Passphrase", "Pass phrase", "passwd", "pwd", "PWD:",
            "loginPassword", "login_password", "newpassword", "userPwd", "password2", "PassWord", "hasłem", "Zaloguj hasłem", "haśle", "ha\u0073\u0301le", "hasłu", "haseł", "noweHasło", "haslo_1",
            "Password. OTP is not accepted", "Hasło. OTP nie jest akceptowane", "Password - OTP", "Password (OTP)", "Hasło (OTP)", "Password: OTP", "Password\nOTP", "Password OTP", "Hasło\nSMS", "Hasło. SMS",
            "One-time password or password", "One time - password", "Password, not a one-time password", "Wpisz hasło", "Enter your password (6 digits)", "Hasło (6 cyfr)", "Wpisz hasło. Hasło jednorazowe",
            "Nie wpisuj hasła jednorazowego", "Hasło SMS (6 cyfr) lub hasło", "Hasło SMS (6 cyfr", "Hasło SMS (stałe)", "Hasło SMS\n(6 cyfr)", "Enter one-time password. Or your password",
            "Password or one-time password", "Hasło / OTP", "OTP/Password", "Hasło lub OTP", "Temporary password", "passwordConfirmation", "passwordconfirmation", "passwordfield", "Pass word", "pass-code", "confirmHasla", "confirmhasla"];
        foreach (var label in passwords) Assert.True(ConsentGuard.IsPasswordLabel(label), label);
        string[] others = ["", "E-mail", "Passport number", "Hasłowanie", "PIN", "Kod PIN", "CVV2", "cardNumber", "2FA", "kodBLIK", "Compass", "Pass", "Bypass", "Passenger", "Passport", "Passwordless"];
        foreach (var label in others) Assert.False(ConsentGuard.IsPasswordLabel(label), label);
        foreach (var label in new[] { "PIN", "CVV", "CVC", "Numer karty", "Card number", "Kod SMS", "Kod BLIK", "Kod dostępu", "Security code", "Token", "Klucz API" })
        {
            Assert.False(ConsentGuard.IsPasswordLabel(label), label);
            Assert.True(ConsentGuard.IsSensitiveLabel(label), label);
        }
        foreach (var label in new[] { "Passphrase", "pwd", "loginPassword", "hasłem" }) Assert.False(ConsentGuard.IsSensitiveLabel(label), label);
    }

    [Fact]
    public void OneTimeCodesAreNotPasswords()
    {
        string[] codes = ["One-time password", "one-time passcode", "oneTimePassword", "oneTimePasscode", "onetimepassword", "one_time_password", "Hasło jednorazowe", "Jednorazowe hasło", "Hasło SMS", "Hasło SMS:",
            "Hasło z SMS *", "OTP", "OTP password", "Kod OTP", "Wpisz hasło jednorazowe", "Podaj swoje hasło SMS:", "Wprowadź hasło jednorazowe *", "Hasło SMS (6 cyfr)", "Hasło SMS 6 cyfr", "Enter one-time password",
            "Enter your one-time password (6 digits):", "Type the one-time passcode", "Provide SMS password 6-digit"];
        foreach (var label in codes)
        {
            Assert.False(ConsentGuard.IsPasswordLabel(label), label);
            Assert.True(ConsentGuard.HasCodeRules(label), label);
        }
    }

    private static readonly byte[] Salt = ConsentGuard.NewSalt();
    private static ConsentField Field(ConsentFieldKind kind, string label, string value) => new(kind, label, value, false, true, Salt);

    private static ConsentSnapshot Snapshot(string recipient = "alice@example.com", string? amount = "10,00 zł", string content = "Hello Alice", string window = "New Message", string windowId = "win-1",
        string elementKey = "el-9", int pid = 4242, string? warning = null, bool complete = true, ConsentOperation operation = ConsentOperation.Send, bool withRecipient = true)
    {
        var fields = new List<ConsentField> { Field(ConsentFieldKind.Content, "Body", content) };
        if (withRecipient) fields.Add(Field(ConsentFieldKind.Recipient, "To", recipient));
        if (amount is not null) fields.Add(Field(ConsentFieldKind.Amount, "Amount", amount));
        var target = new ConsentTargetIdentity
        {
            AppName = "Outlook", AppId = "OUTLOOK", Pid = pid, WindowTitle = window, WindowIdentity = windowId, ElementRole = "AXButton", ElementId = 9, ElementLabel = "Send",
            ElementIdentifier = "btn-send", ElementIdentityKey = elementKey,
        };
        return new(operation, target, Salt, null, "click:left|1|#9", fields, warning, warning, complete);
    }

    private static ConsentStopReason? Verify(ConsentSnapshot approved, ConsentRead live, double now = 105) => ConsentGuard.Verify(approved, live, 100, now);

    [Fact]
    public void ConsentIsInvalidatedByAnyChangeDespiteAnIdenticalLabel()
    {
        var approved = Snapshot();
        Assert.Null(Verify(approved, ConsentRead.Verified(Snapshot())));
        ConsentSnapshot[] changes =
        [
            Snapshot(recipient: "mallory@example.com"), Snapshot(amount: "999,00 zł"), Snapshot(content: "Hello Mallory"), Snapshot(window: "Other"), Snapshot(windowId: "win-2"),
            Snapshot(elementKey: "el-99"), Snapshot(pid: 9999), Snapshot(warning: "This cannot be undone"),
        ];
        foreach (var changed in changes) Assert.Equal(ConsentStopReason.Changed, Verify(approved, ConsentRead.Verified(changed)));
        Assert.Equal(ConsentStopReason.Unverifiable, Verify(approved, ConsentRead.Verified(Snapshot(complete: false))));
        Assert.Equal(ConsentStopReason.Unverifiable, Verify(approved, ConsentRead.Unverifiable(ConsentStopReason.Unverifiable)));
        Assert.Equal(ConsentStopReason.Expired, Verify(approved, ConsentRead.Verified(Snapshot()), 115));
        Assert.Equal(ConsentStopReason.Expired, Verify(approved, ConsentRead.Verified(Snapshot()), 99));
    }

    [Fact]
    public void TheLogNamesWhatDiffersButNotWhatItSays()
    {
        var approved = Snapshot();
        Assert.Equal("", approved.Differences(Snapshot()));
        (ConsentSnapshot Now, string Names)[] cases =
        [
            (Snapshot(recipient: "mallory@example.com"), "field Recipient"), (Snapshot(window: "Secret title"), "window title"), (Snapshot(windowId: "win-2", elementKey: "el-99"), "window, element"),
            (Snapshot(amount: null), "fields 3->2"), (Snapshot(warning: "This cannot be undone"), "text around it"), (Snapshot(pid: 9999), "app"),
        ];
        foreach (var (now, names) in cases)
        {
            Assert.Equal(names, approved.Differences(now));
            Assert.NotNull(Verify(approved, ConsentRead.Verified(now)));
        }
    }

    [Fact]
    public void MissingFieldsAreUnverifiable()
    {
        Assert.True(Snapshot(amount: null, operation: ConsentOperation.Pay).IsUnverifiable);
        Assert.True(Snapshot(withRecipient: false).IsUnverifiable);
        var prefix = "Treść: " + string.Concat(Enumerable.Repeat("abc ", 70));
        var first = ConsentGuard.ExtractStaticFields([prefix + "A"], Salt);
        Assert.NotEmpty(first);
        Assert.NotEqual(first[0].ValueDigest, ConsentGuard.ExtractStaticFields([prefix + "B"], Salt)[0].ValueDigest);
    }

    [Fact]
    public void DeletingInExplorerIsBoundToTheSelectedFile()
    {
        var list = new ConsentTargetIdentity { AppName = "File Explorer", AppId = "explorer", Pid = 80, WindowIdentity = "win-1", ElementRole = "AXList", ElementIdentityKey = "list-1" };
        ConsentSnapshot Selection(string path) => new(ConsentOperation.Delete, list, Salt, null, "key:delete", [new(ConsentFieldKind.File, "", path, false, true, Salt)]);
        var first = Selection(@"C:\synthetic\A.txt");
        Assert.Contains(@"C:\synthetic\A.txt", ConsentGuard.FormatPrompt(first));
        Assert.Equal(ConsentStopReason.Changed, Verify(first, ConsentRead.Verified(Selection(@"C:\synthetic\B.txt"))));
    }

    [Fact]
    public void SensitiveFieldsAreRedactedInPromptAndLogs()
    {
        const string secret = "SuperSecret!9876";
        var field = new ConsentField(ConsentFieldKind.Other, "Hasło", secret, true, true, Salt);
        Assert.Null(field.DisplayValue);
        Assert.DoesNotContain(secret, field.ToString());
        var snapshot = new ConsentSnapshot(ConsentOperation.Password, new() { AppName = "Edge", Pid = 77 }, Salt, null, "type:" + secret, [field]);
        Assert.DoesNotContain(secret, snapshot.ToString());
        var prompt = ConsentGuard.FormatPrompt(snapshot);
        Assert.DoesNotContain(secret, prompt);
        Assert.Contains(L10n.Tr("risk.consent.redacted"), prompt);
        Assert.DoesNotContain("alice", Snapshot().ToString());
        Assert.DoesNotContain("Message", Snapshot().Target.ToString());
    }

    [Fact]
    public void StaticFields()
    {
        var fields = ConsentGuard.ExtractStaticFields(["Odbiorca: jan@example.pl", "Do zapłaty: 199,00 zł", "Total: $10.00 and fee $2.50", "Notify alice@example.com or bob@example.org", "Hasło: TopSecretValue"], Salt);
        foreach (var value in new[] { "jan@example.pl", "alice@example.com", "bob@example.org" }) Assert.Contains(fields, f => f.Kind == ConsentFieldKind.Recipient && f.DisplayValue == value);
        foreach (var value in new[] { "199,00 zł", "$10.00", "$2.50" }) Assert.Contains(fields, f => f.Kind == ConsentFieldKind.Amount && f.DisplayValue == value);
        Assert.Null(Assert.Single(fields, f => f.IsSensitive).DisplayValue);
    }

    [Fact]
    public void StopMessagesAndExternalChanges()
    {
        foreach (var reason in Enum.GetValues<ConsentStopReason>())
            foreach (var lang in new[] { "en", "pl" }) Assert.True(ConsentGuard.IsConsentStop(L10n.Tr(reason.LocalizationKey(), lang)));
        Assert.True(ConsentGuard.IsConsentStop(ConsentGuard.StopMessage(ConsentStopReason.Password) + "\n16"));
        Assert.False(ConsentGuard.IsConsentStop("16\n" + ConsentGuard.StopMessage(ConsentStopReason.Password)));
        Assert.False(ConsentGuard.IsConsentStop("element not found"));
        foreach (var action in new[] { Click(1), new Drag(El(1), El(2)), Scrolled(5), TypeText("hi"), new Set(El(1), "hi"), Press("a"), new Open("Notepad") }) Assert.True(action.IsExternalChange());
        foreach (var action in new AgentAction[] { new Move(El(1)), new Say("hi"), new Confirm("ok?") }) Assert.False(action.IsExternalChange());
        Assert.True(ConsentGuard.ShouldConfirm(Click(1), false, true));
        Assert.False(ConsentGuard.ShouldConfirm(Click(1), false, false));
        Assert.True(ConsentGuard.ShouldConfirm(new Say("x"), true, false));
    }

    [Fact]
    public void EveryOperationAndFieldHasAName()
    {
        foreach (var o in Enum.GetValues<ConsentOperation>()) Assert.DoesNotContain("risk.", o.LocalizedTitle());
        foreach (var k in Enum.GetValues<ConsentFieldKind>()) Assert.DoesNotContain("risk.", k.LocalizedLabel());
    }
}
