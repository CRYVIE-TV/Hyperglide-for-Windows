namespace Hyperglide.Core.Tests;

public sealed class SendStartTests
{
    [Theory]
    [InlineData("Wyślij wiadomość do użytkownika Ala", "AXLink")]
    [InlineData("Send message to Ala", "AXButton")]
    [InlineData("Odpowiedz", "AXButton")]
    [InlineData("Reply", "AXMenuItem")]
    [InlineData("Forward", "AXButton")]
    public void A_named_send_may_only_open_the_place_to_write(string label, string role) => Assert.True(SendStart.Could(ConsentOperation.Send, role, label));

    [Theory]
    [InlineData("Wyślij")]
    [InlineData("Send now")]
    [InlineData("Send (Ctrl+Enter)")]
    [InlineData("Submit")]
    [InlineData("Wyślij przelew")]
    [InlineData("Send payment")]
    [InlineData("Usuń wiadomość")]
    [InlineData("")]
    public void The_button_at_the_end_of_a_form_is_none(string label) => Assert.False(SendStart.Could(ConsentOperation.Send, "AXButton", label));

    [Fact] public void Only_adding_starts_a_publication()
    {
        Assert.True(SendStart.Could(ConsentOperation.Publish, "AXButton", "Dodaj komentarz"));
        Assert.All(new[] { "Opublikuj", "Post", "Udostępnij teraz" }, l => Assert.False(SendStart.Could(ConsentOperation.Publish, "AXButton", l)));
        Assert.False(SendStart.Could(ConsentOperation.Pay, "AXButton", "Wyślij wiadomość do Ali"));
        Assert.False(SendStart.Could(ConsentOperation.Send, "AXTextArea", "Wyślij wiadomość do Ali"));
    }

    [Theory]
    [InlineData("AXTextArea", null, "Napisz wiadomość", "Cześć", false, true)]
    [InlineData("AXTextArea", null, "Napisz wiadomość", "", false, false)]
    [InlineData("AXTextArea", null, "Napisz wiadomość", "Napisz wiadomość", false, false)]
    [InlineData("AXTextArea", null, "", null, true, true)] // Can't be read: maybe a text.
    [InlineData("AXTextField", null, "Temat", "Raport", false, true)]
    [InlineData("AXTextField", null, "Imię", "Ala", false, true)]
    [InlineData("AXTextField", "AXSearchField", "Szukaj", "Ala", false, false)]
    [InlineData("AXComboBox", null, "Szukaj", "Ala", false, false)]
    [InlineData("AXTextField", null, "E-mail", "ala@example.com", false, false)]
    [InlineData("AXTextField", null, "E-mail", null, false, true)]
    [InlineData("AXTextField", null, "E-mail", null, true, false)]
    [InlineData("AXTextField", null, "Hasło", "", true, true)]
    public void Anything_that_may_be_a_text_counts(string role, string? subrole, string label, string? value, bool isLink, bool draft) => Assert.Equal(draft, SendStart.IsDraft(role, subrole, label, value, isLink));
}
