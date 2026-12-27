using System.Text.RegularExpressions;
namespace Hyperglide.Core;

/// <summary>One yes for closing named documents without saving. Between the model's question and the "Don't save" button lie the clicks that close the tab, so the two can't become one
/// question; and the button's own question doesn't even name the document. The yes counts for the button only when the user read the document's name in it and the dialog asks about exactly
/// that one. Whatever doesn't fit is asked about, as before.</summary>
public sealed partial class DiscardConsent
{
    /// <summary>Seconds. Several documents are closed one after the other, with looks at the screen in between.</summary>
    public const double Window = 120;
    private readonly List<string> names = [];
    private double at;

    /// <summary>The user said yes to `question`. It replaces what was agreed before.</summary>
    public void Approved(string question, double now)
    {
        Clear();
        var said = Fold(question);
        // "Close A without saving and save B": no telling by the program which name is which.
        if (!Discards().IsMatch(said) || Keeps().IsMatch(Discards().Replace(Quoted().Replace(said, " "), " "))) return;
        names.AddRange(Quoted().Matches(said).Select(m => m.Groups[1].Value.Trim()).Where(n => n.Length > 1));
        at = now;
    }
    public void Clear() => names.Clear();

    /// <summary>Whether that yes was about this very button in this very dialog. Each name counts once: a second document of the same name is another one.</summary>
    /// <param name="dialog">The dialog's title and texts.</param>
    public bool Covers(string? button, string? dialog, double now)
    {
        if (names.Count == 0 || now < at || now - at > Window || button is null || dialog is null || !Button().IsMatch(Fold(button))) return false;
        var asked = Fold(dialog);
        return names.FirstOrDefault(n => IsAbout(asked, n)) is { } name && names.Remove(name);
    }

    /// <summary>"… save changes to X?" with nothing of another name around X: "old X" and "X – copy" are other documents.</summary>
    private static bool IsAbout(string dialog, string name)
    {
        for (int i = dialog.IndexOf(name, StringComparison.Ordinal); i >= 0; i = dialog.IndexOf(name, i + 1, StringComparison.Ordinal))
            if (Before().IsMatch(dialog[..i]) && After().IsMatch(dialog[(i + name.Length)..])) return true;
        return false;
    }

    private static string Fold(string text) => Quotes().Replace(ConsentGuard.FoldPolishAndLower(text).Replace('’', '\'').CollapseSpaces(), "\"");
    [GeneratedRegex("[„”“«»‟″]")] private static partial Regex Quotes();
    [GeneratedRegex("\"([^\"]+)\"")] private static partial Regex Quoted();
    [GeneratedRegex(@"\bbez (?:ich |jej |jego )?zapis\w*|\bnie zapis\w*|\bniezapisan\w*|\bodrzuc\w*|\bwithout saving\b|\b(?:don'?t|do not|not) sav\w+|\bunsaved\b|\bdiscard\w*")] private static partial Regex Discards();
    [GeneratedRegex(@"\bzapis\w*|\bzachow\w*|\bzostaw\w*|\bsav\w+|\bkeep\w*|\bleav\w+")] private static partial Regex Keeps();
    [GeneratedRegex(@"^(?:nie zapisuj|don'?t save|do not save|odrzuc(?: zmiany)?|discard(?: changes)?)$")] private static partial Regex Button();
    [GeneratedRegex("\\b(?:zapisac|save)\\b.*\\b(?:zmian\\w*|changes)\\b.*\\b(?:w|do|dla|pliku|dokumencie|dokumentu|karcie|to|in|for|file)[: ]*\"?$")] private static partial Regex Before();
    // The dialog's other fixed words may follow the question mark, but no other text: a title may hold a question mark itself.
    [GeneratedRegex("^\"?(?: ?\\?\"?(?: (?:zapisz|zapisuj|nie|anuluj|save|don'?t|do|not|cancel))*)?$")] private static partial Regex After();
}
