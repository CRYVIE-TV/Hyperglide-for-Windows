namespace Hyperglide.Core;

/// <summary>Word lists of the consent guard: labels without diacritics, lower case, English and Polish.</summary>
internal static class ConsentTerms
{
    public static readonly string[] SensitiveTerms =
    [
        "password", "passcode", "pin", "cvv", "cvc", "csc", "otp", "2fa", "mfa",
        "token", "secret", "api key", "apikey", "private key", "card number", "credit card",
        "debit card", "haslo", "hasla", "kod sms", "kod blik", "blik", "kod weryfikacyjny",
        "sekret", "klucz api", "klucz prywatny", "numer karty", "nr karty", "pesel", "kod dostepu",
        "verification code", "security code", "one time code", "recovery key", "seed phrase",
    ];

    public static readonly string[] RecipientTerms =
    [
        "to", "recipient", "recipients", "cc", "bcc", "email", "e-mail", "mail", "address",
        "phone", "mobile", "contact", "channel", "dm", "user", "username", "handle",
        "receiver", "payee", "beneficiary", "account", "iban", "destination", "send to", "share with",
        "do", "odbiorca", "odbiorcy", "adresat", "dw", "udw", "adres", "telefon", "nr telefonu",
        "numer telefonu", "kontakt", "kanal", "uzytkownik", "odbierajacy", "beneficjent",
        "rachunek", "konto", "nr konta", "numer konta", "odbiorca przelewu", "wyslij do", "udostepnij dla",
    ];

    public static readonly string[] AmountTerms =
    [
        "amount", "total", "price", "sum", "cost", "subtotal", "payment", "value",
        "fee", "tax", "tip", "charge", "transfer", "balance", "currency",
        "order total", "grand total", "you pay", "to pay",
        "kwota", "suma", "razem", "lacznie", "cena", "koszt", "wartosc", "platnosc",
        "do zaplaty", "przelew", "oplata", "podatek", "napiwek", "waluta", "saldo",
        "kwota przelewu", "calosc", "naleznosc",
    ];

    public static readonly string[] SubjectTerms =
    [
        "subject", "title", "topic", "headline", "heading",
        "temat", "tytul", "tytul przelewu", "naglowek",
    ];

    public static readonly string[] ContentTerms =
    [
        "message", "body", "content", "comment", "post", "reply", "text", "note",
        "description", "compose", "draft", "reason", "memo", "caption", "tweet", "details",
        "wiadomosc", "tresc", "komentarz", "odpowiedz", "tekst", "notatka", "opis", "wpis",
        "uwagi", "uzasadnienie", "szczegoly", "powod",
    ];

    public static readonly string[] PasswordTerms =
    [
        "password", "passcode", "passphrase", "pass phrase", "pass word", "pass code", "passwd", "pwd",
        "passwordconfirmation", "passwordconfirm", "passwordfield", "passwordinput",
        "haslo", "hasla", "haslu", "haslem", "hasle", "hasel", "haslom", "haslami", "haslach",
    ];

    public static readonly string[] PasswordEndings =
    [
        "password", "passcode", "passphrase", "passwd", "pwd", "haslo", "hasla"
    ];

    public static readonly string[] OneTimeCodeNames =
    [
        "one time password", "one time passcode", "one time pass code", "onetime password", "onetime passcode",
        "onetimepassword", "onetimepasscode", "otp password", "otp passcode", "sms password", "sms passcode",
        "haslo jednorazowe", "hasla jednorazowe", "hasla jednorazowego", "haslem jednorazowym", "jednorazowe haslo",
        "jednorazowego hasla", "haslo sms", "hasla sms", "haslo z sms", "hasla z sms", "sms haslo",
    ];

}
