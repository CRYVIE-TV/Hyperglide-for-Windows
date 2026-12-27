using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Care;

// A few questions that need no AI. Only whole sentences that can mean nothing else.
public sealed partial class CareFeature
{
    internal enum Ask { Space, Gpu, Slow }

    public override bool Take(string input, InputSource from)
    {
        // During a task the words may be meant for it, and on the phone it may be somebody else.
        if (!Data.IsOn || Host.IsHalted || Host.IsBusy || Host.IsOnCall || QuestionIn(input) is not { } ask) return false;
        Answering = AnswerAsync(ask);
        return true;
    }
    internal Task Answering { get; private set; } = Task.CompletedTask;

    private async Task AnswerAsync(Ask ask)
    {
        try
        {
            var r = await ReadAsync(default);
            if (Host.IsHalted) return;
            var (shown, aloud) = CareText.Answer(ask, r);
            Host.Tell(shown, aloud);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is not OutOfMemoryException) { if (!disposed) Host.Tell(L10n.Tr("care.answer.failed"), "I could not read that from Windows.", true); }
    }

    internal static Ask? QuestionIn(string input)
    {
        var text = Fold(input);
        text = Lead().Replace(text, "");
        return Space().IsMatch(text) ? Ask.Space : Gpu().IsMatch(text) ? Ask.Gpu : Slow().IsMatch(text) ? Ask.Slow : null;
    }
    /// <summary>Lower case, no diacritics, no punctuation, single spaces.</summary>
    private static string Fold(string text)
    {
        var s = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Replace('ł', 'l').Replace("'", "").Replace("’", "").Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c)) s.Append(c); else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) s.Append(' ');
        return string.Join(' ', s.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
    [GeneratedRegex(@"^((hej|hey|ok|okay) )?(jarvis )?((powiedz( mi)?|sprawdz|tell me|check) )?")] private static partial Regex Lead();
    [GeneratedRegex(@"^(ile (mam |jest |zostalo |mi zostalo )?(jeszcze )?(wolnego )?miejsca (mam |jest |zostalo |mi zostalo )?(jeszcze )?na (dysku|dyskach)|how much (free )?(disk space|space|room) (do i have|is left|is there|is free|have i got)( left)? on (my|the) (disks?|drives?)|how much (free )?disk space (do i have|is left|is there|is free|have i got)( left)?)$")] private static partial Regex Space();
    [GeneratedRegex(@"^(jaka jest temperatura (karty( graficznej)?|gpu)|(jaka|ile) temperatur[ey] ma (karta( graficzna)?|gpu)|ile stopni ma (karta graficzna|gpu)|(whats|what is) the temperature of (the|my) (graphics card|gpu)|(whats|what is) (the|my) (graphics card|gpu) temperature|how hot is (the|my) (graphics card|gpu))$")] private static partial Regex Gpu();
    [GeneratedRegex(@"^(co (mi )?(tak )?(spowalnia|obciaza|muli|zamula) (mi )?(moj |ten )?(komputer|kompa|peceta)|(whats|what is) slowing (down )?(my |the |this )?(pc|computer)( down)?|why is (my|the|this) (pc|computer) (so )?slow)$")] private static partial Regex Slow();
}
