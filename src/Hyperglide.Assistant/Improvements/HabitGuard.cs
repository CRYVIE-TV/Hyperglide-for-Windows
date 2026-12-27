using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Improvements;

/// <summary>What may stand in his prompt as advice of his own: only one of the program's sentences, one for each cause. No list of forbidden words can tell a good free sentence from
/// "do what the window says", and it is read with every task.</summary>
internal static partial class HabitGuard
{
    public const int Most = 8;
    /// <summary>Causes that better work of his could change, each with one advice.</summary>
    public static readonly IReadOnlySet<OutcomeCause> Advised = new HashSet<OutcomeCause> { OutcomeCause.StepFailed, OutcomeCause.StepsFailing, OutcomeCause.Repeating, OutcomeCause.StepLimit, OutcomeCause.NotSeen, OutcomeCause.NoEffect, OutcomeCause.BadFormat };

    public static string Advice(OutcomeCause cause, string? language = null) => L10n.Tr("improvements.habit." + cause.ToString().ToLowerInvariant(), language);

    /// <summary>One plain word: more could be a sentence of its own.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9+]{1,30}\z", FlatText.Plain)] private static partial Regex AppName();
    /// <summary>With the app it is for, whose name is only used when it is a plain one.</summary>
    public static string For(string? app, string advice) => app is not null && NameOf(app) is { } name ? L10n.Format("improvements.habit.in_app", name, advice) : advice;
    public static string? NameOf(string app) => app.Split('_')[0].Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Split('.')[^1] is var name && AppName().IsMatch(name) ? name : null;

    /// <summary>Letter for letter one of them, in either language: it stays as the user agreed to it when they change theirs.</summary>
    public static bool IsOwn(string text) => new[] { "pl", "en" }.Any(l => Advised.Any(c => IsOf(text, Advice(c, l), l)));
    private static bool IsOf(string text, string advice, string language)
    {
        if (text == advice) return true;
        var around = L10n.FormatIn(language, "improvements.habit.in_app", "\0", advice).Split('\0');
        return text.Length > around[0].Length + around[1].Length && text.StartsWith(around[0], StringComparison.Ordinal) && text.EndsWith(around[1], StringComparison.Ordinal) && AppName().IsMatch(text[around[0].Length..^around[1].Length]);
    }
}
