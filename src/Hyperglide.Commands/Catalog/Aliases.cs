namespace Hyperglide.Commands;

/// <summary>What submitted words come to: a message to show, with nothing run or sent, or the text to route.</summary>
public abstract record CommandRequest
{
    public sealed record Refused(string Message) : CommandRequest;
    public sealed record Text(string Value) : CommandRequest;
}

/// <summary>The user's own phrases. A phrase expands once; the result goes through the same parser and approvals as typed
/// input. Turning built-in commands off and giving them other phrases is here too.</summary>
public static class Aliases
{
    private static readonly HashSet<string> ReservedWords = ["stop", "anuluj", "cancel", "przerwij", "not", "never"];
    private static readonly HashSet<string> ReservedWholePhrases =
        ["tak", "ok", "okej", "yes", "no", "potwierdzam", "zatwierdz", "anuluj", "stop", "cancel", "przerwij", "zatrzymaj"];

    // ---- One phrase

    public static bool IsBuiltinReplacement(this CommandAlias a) => a.ReplacesBuiltin == true;
    public static CommandEntry? Target(this CommandAlias a) => CommandCatalog.Targets.FirstOrDefault(e => e.Id == a.TargetId);
    public static bool AcceptsText(this CommandAlias a) => a.Target()?.AcceptsText == true;
    public static string Title(this CommandAlias a) => a.Target()?.Phrase ?? a.Instruction;
    public static string DisplayPhrase(this CommandAlias a) => a.Phrase.Trim() + (a.AcceptsText() ? "…" : "");
    public static string CopyText(this CommandAlias a) => a.Phrase.Trim() + (a.AcceptsText() ? ": " : "");
    private static List<string> Words(this CommandAlias a) => CommandText.Tokenize(a.Phrase).Words();

    /// <summary>A replaced phrase of one of families. While its command is off it is only kept for later: it runs nothing and takes
    /// no phrase.</summary>
    internal static bool IsReplacementIn(this CommandAlias a, IReadOnlySet<CommandFamily> families) =>
        a.IsBuiltinReplacement() && families.Count > 0 && a.Target()?.Family is { } f && families.Contains(f);
    /// <summary>A replaced phrase of a command that stops something, from hand-edited settings. It does nothing: the command keeps
    /// its own phrase, and this one takes no phrase from others.</summary>
    internal static bool IsIgnored(this CommandAlias a) => a.IsBuiltinReplacement() && a.Target()?.Family?.CanBeDisabled() == false;

    private static bool ConflictsWithCatalog(CommandAlias alias, List<string> key, IReadOnlySet<CommandFamily> disabled) =>
        CommandCatalog.AllEntries.Any(entry =>
        {
            if (entry.Family is { } f && disabled.Contains(f)) return false;
            var words = CommandText.Tokenize(entry.CopyText).Words();
            return words.SequenceEqual(key) || alias.AcceptsText() && words.StartsWith(0, key) || entry.AcceptsText && key.StartsWith(0, words);
        });

    /// <summary>An assistant prompt that is a command itself, on or off, also misheard or without its dictation, or one of the user's
    /// own phrases. Expanded, it would run something or reach the model although its command is off.</summary>
    private static bool IsLocalInstruction(CommandAlias alias, string text, IReadOnlyList<CommandAlias> aliases)
    {
        // Tolerant, as the router reads the expanded text: a misheard command would still run locally.
        if (LocalCommand.Recognize(text) is not null || CommandFamilyRules.OwnerOf(text) is not null || InstantPhrases.Match(text)) return true;
        // Another phrase counts only where the router would read it: from the first character.
        var said = text.Trim();
        var tokens = CommandText.Tokenize(said);
        return tokens.Count > 0 && tokens[0].Start == 0 && aliases.Any(a => a.Id != alias.Id && !a.IsIgnored() && a.IsSaid(said, tokens));
    }

    /// <summary>Why this phrase can't be used, or null. The phrases of the built-in commands in disabled are free. With
    /// checksInstruction off a local command as the assistant prompt is no problem.</summary>
    public static string? Problem(this CommandAlias alias, IReadOnlyList<CommandAlias> among, IReadOnlySet<CommandFamily>? disabled = null, bool checksInstruction = true)
    {
        disabled ??= new HashSet<CommandFamily>();
        var phrase = alias.Phrase.Trim();
        var tokens = CommandText.Tokenize(phrase);
        var key = tokens.Words();
        if (key.Count == 0 || CommandText.Length(phrase) > 80 || CommandText.Length(string.Concat(key)) < 3) return L10n.Tr("alias.problem.length");
        if (tokens[0].Start != 0 || CommandText.ContainsQuotes(phrase) || VoiceGrammar.ContainsNegation(key) || key.Any(ReservedWords.Contains)
            || ReservedWholePhrases.Contains(string.Join(' ', key))) return L10n.Tr("alias.problem.ambiguous");
        if (alias.IsBuiltinReplacement())
        {
            if (CommandCatalog.BasicEntry(alias.TargetId) is null) return L10n.Tr("alias.problem.invalid_target");
            if (alias.IsIgnored()) return L10n.Tr("alias.problem.always_on");
        }
        else if (alias.TargetId == CommandAlias.Agent)
        {
            var text = alias.Instruction.Trim();
            if (text.Length == 0 || CommandText.Length(text) > 1200) return L10n.Tr("alias.problem.instruction");
            if (checksInstruction && IsLocalInstruction(alias, text, among)) return L10n.Tr("alias.problem.local_target");
        }
        else if (alias.Target() is null) return L10n.Tr("alias.problem.invalid_target");

        // A phrase of a command that is off never gets as far as the instant commands ("Otwórz T3 Code" opens no app).
        bool freed = disabled.Count > 0 && CommandFamilyRules.OwnerOf(phrase, true) is { } owner && disabled.Contains(owner);
        if (!freed && (LocalCommand.Recognize(phrase, true) is not null || InstantPhrases.Match(phrase)) || ConflictsWithCatalog(alias, key, disabled))
            return L10n.Tr("alias.problem.builtin");
        bool acceptsText = alias.AcceptsText();
        if (acceptsText && (key is ["otworz"] or ["wpisz"] || VoiceGrammar.ConflictsWithDictationPrefix(key, disabled)
            || InstantPhrases.Match(phrase + " Notepad", false))) return L10n.Tr("alias.problem.builtin");
        bool conflict = among.Any(other =>
        {
            if (other.Id == alias.Id || other.IsIgnored() || other.IsReplacementIn(disabled)) return false;
            if (alias.IsBuiltinReplacement() && other.IsBuiltinReplacement() && other.TargetId == alias.TargetId) return false;
            var words = other.Words();
            return words.SequenceEqual(key) || other.AcceptsText() && key.StartsWith(0, words) || acceptsText && words.StartsWith(0, key);
        });
        return conflict ? L10n.Tr("alias.problem.conflict") : null;
    }

    /// <summary>text starts with this phrase, or is exactly it when nothing is dictated after it. Unlike Expansion it also holds for
    /// a missing dictation.</summary>
    private static bool IsSaid(this CommandAlias alias, string text, List<Token> tokens)
    {
        var key = alias.Words();
        bool acceptsText = alias.AcceptsText();
        if (key.Count == 0 || !acceptsText && tokens.Count != key.Count || !tokens.Words().StartsWith(0, key)) return false;
        return !CommandText.ContainsQuotes(acceptsText ? text[..tokens[key.Count - 1].End] : text);
    }

    private static string? Expansion(this CommandAlias alias, string text, List<Token> tokens)
    {
        var key = alias.Words();
        if (key.Count == 0 || !tokens.Words().StartsWith(0, key)) return null;
        if (alias.Target() is { AcceptsText: true } target)
        {
            int end = tokens[key.Count - 1].End;
            if (CommandText.ContainsQuotes(text.AsSpan()[..end])) return null;
            var tail = CommandText.CleanDictation(text[end..]);
            if (tail is "" or ".") return null;
            var expanded = target.CopyText + tail;
            return LocalCommand.Recognize(expanded) is { } command && target.MatchesAction(command) ? expanded : null;
        }
        if (tokens.Count != key.Count || CommandText.ContainsQuotes(text)) return null;
        return alias.TargetId == CommandAlias.Agent ? alias.Instruction.Trim() : alias.Target()?.CopyText;
    }

    // ---- The saved phrases

    /// <summary>The user's own phrases and assistant prompts, without replaced built-in phrases.</summary>
    public static IReadOnlyList<CommandAlias> AdditionalAliases(this AppSettings s) => [.. s.CommandAliases.Where(a => !a.IsBuiltinReplacement())];
    /// <summary>The phrase the user gave a built-in command instead of its own.</summary>
    public static CommandAlias? BuiltinReplacement(this AppSettings s, string targetId) =>
        s.CommandAliases.FirstOrDefault(a => a.IsBuiltinReplacement() && a.TargetId == targetId && !a.IsIgnored());
    /// <summary>Why alias can't be used with the saved phrases and the commands that are off now, or null.</summary>
    public static string? ProblemFor(this AppSettings s, CommandAlias alias) => alias.Problem(s.CommandAliases, s.DisabledCommands);

    public static bool SetBuiltinPhrase(this AppSettings s, string phrase, string targetId)
    {
        var replacement = new CommandAlias { Id = s.BuiltinReplacement(targetId)?.Id ?? Guid.NewGuid(), Phrase = phrase, TargetId = targetId, ReplacesBuiltin = true };
        // A command that is off keeps its phrase until it is turned on again.
        if (replacement.IsReplacementIn(s.DisabledCommands) || s.ProblemFor(replacement) is not null) return false;
        s.SaveAlias(replacement);
        return true;
    }

    public static void RestoreBuiltinCommand(this AppSettings s, string targetId) =>
        s.CommandAliases = [.. s.CommandAliases.Where(a => !(a.IsBuiltinReplacement() && a.TargetId == targetId))];
    public static void RemoveAlias(this AppSettings s, Guid id) => s.CommandAliases = [.. s.CommandAliases.Where(a => a.Id != id)];

    /// <summary>Saves a valid phrase; an invalid one is left out (ask ProblemFor first).</summary>
    public static void SaveAlias(this AppSettings s, CommandAlias alias)
    {
        if (s.ProblemFor(alias) is not null) return;
        bool replaces = alias.IsBuiltinReplacement();
        var copy = alias with { Phrase = alias.Phrase.Trim(), ReplacesBuiltin = replaces ? true : null, Instruction = alias.TargetId == CommandAlias.Agent ? alias.Instruction : "" };
        bool Same(CommandAlias a) => a.Id == copy.Id || replaces && a.IsBuiltinReplacement() && a.TargetId == copy.TargetId;
        var list = s.CommandAliases.ToList();
        int index = list.FindIndex(Same);
        if (index < 0) list.Add(copy);
        else
        {
            list.RemoveAll(Same);
            list.Insert(index, copy);
        }
        s.CommandAliases = list;
    }

    /// <summary>input is the exact default phrase of a command the user gave another one. Checked on the raw words: the old phrase
    /// stops locally, while the new one, other phrasings and shortcuts keep working.</summary>
    public static (CommandEntry Entry, CommandAlias Replacement)? ReplacedBuiltinEntry(this AppSettings s, string input)
    {
        var text = input.Trim();
        var tokens = CommandText.Tokenize(text);
        if (tokens.Count == 0 || tokens[0].Start != 0) return null;
        var replacements = s.CommandAliases.Where(a => a.IsBuiltinReplacement() && !a.IsReplacementIn(s.DisabledCommands)).ToList();
        if (replacements.Count == 0 || LocalCommand.Recognize(text) is not { } command) return null;
        var words = tokens.Words();
        foreach (var replacement in replacements)
        {
            if (CommandCatalog.BasicEntry(replacement.TargetId) is not { } entry) continue;
            var phrase = CommandText.Tokenize(entry.CopyText).Words();
            if (!words.StartsWith(0, phrase) || !entry.AcceptsText && words.Count != phrase.Count || !entry.MatchesAction(command)
                || s.ProblemFor(replacement) is not null) continue;
            if (!CommandText.ContainsQuotes(entry.AcceptsText ? text[..tokens[phrase.Count - 1].End] : text)) return (entry, replacement);
        }
        return null;
    }

    // ---- What a phrase of the user's own means

    private enum OwnKind
    {
        None,
        /// <summary>May equal the input: a phrase of a command that is off, given back to the same command.</summary>
        Expansion,
        /// <summary>A saved assistant shortcut whose prompt is a command itself. Checked each time: older settings may hold one.</summary>
        LocalInstruction,
        /// <summary>The phrase waits for dictated words, and without them a tolerant reading would run something else.</summary>
        MissingText,
        /// <summary>The replaced phrase of a command that is off.</summary>
        Off,
    }
    private readonly record struct OwnPhrase(OwnKind Kind, string Text = "", CommandFamily Family = default, bool IsAgent = false);

    /// <summary>It loses only to the strict grammar of the commands that are on, never to a corrected mishearing or a hint, also
    /// while its command is off.</summary>
    private static OwnPhrase Own(this AppSettings s, string input)
    {
        if (s.CommandAliases.Count == 0) return default;
        var disabled = s.DisabledCommands;
        bool strict = LocalCommand.Recognize(input, true) is not null;
        if (strict && !(disabled.Count > 0 && CommandFamilyRules.OwnerOf(input, true) is { } owner && disabled.Contains(owner))) return default;
        var text = input.Trim();
        var tokens = CommandText.Tokenize(text);
        if (tokens.Count == 0 || tokens[0].Start != 0) return default;
        foreach (var alias in s.CommandAliases)
        {
            if (alias.IsReplacementIn(disabled) || alias.Expansion(text, tokens) is not { } expansion) continue;
            bool agent = alias.TargetId == CommandAlias.Agent;
            if (s.ProblemFor(alias) is null) return new(OwnKind.Expansion, expansion, IsAgent: agent);
            if (agent && alias.Problem(s.CommandAliases, disabled, false) is null) return new(OwnKind.LocalInstruction);
        }
        var said = s.CommandAliases.Where(a => a.IsSaid(text, tokens)).ToList();
        foreach (var alias in said) // "Stop" in damaged settings means nothing.
            if (alias.IsReplacementIn(disabled) && alias.Target()?.Family is { } family && alias.Problem([], disabled) is null) return new(OwnKind.Off, Family: family);
        return !strict && said.Any(a => a.AcceptsText() && s.ProblemFor(a) is null) && LocalCommand.Recognize(text) is not null ? new(OwnKind.MissingText) : default;
    }

    public static string ExpandedCommand(this AppSettings s, string input) => s.Own(input) is { Kind: OwnKind.Expansion } own ? own.Text : input;
    /// <summary>The request is the prompt of the user's own shortcut to the assistant, not the user's words.</summary>
    public static bool IsAssistantShortcut(this AppSettings s, string input) => s.Own(input) is { Kind: OwnKind.Expansion, IsAgent: true };

    /// <summary>The one way from submitted words to the router and the model. canInterpret: a model may tell what an unclear Shelf
    /// request means (ShelfInterpretation).</summary>
    public static CommandRequest RequestFor(this AppSettings s, string input, bool canInterpret = false) =>
        s.LocalRefusal(input, canInterpret) is { } refusal ? new CommandRequest.Refused(refusal) : new CommandRequest.Text(s.ExpandedCommand(input));

    private static string? OwnPhraseRefusal(this AppSettings s, string input) => s.Own(input).Kind switch
    {
        OwnKind.LocalInstruction => L10n.Tr("alias.local_instruction.message"),
        OwnKind.MissingText => L10n.Tr("alias.missing_text.message"),
        _ => null,
    };

    /// <summary>What to say instead of running input or sending it to the model: its command is off, its phrase was replaced or the
    /// user's own phrase can't run.</summary>
    public static string? LocalRefusal(this AppSettings s, string input, bool canInterpret = false)
    {
        if (s.DisabledCommand(input) is not null && !(canInterpret && s.MayInterpret(input))) return L10n.Tr("alias.disabled.message");
        return s.OwnPhraseRefusal(input) ?? (s.ReplacedBuiltinEntry(input) is null ? null : L10n.Tr("alias.replaced.builtin_message"));
    }

    /// <summary>input is refused only as an unclear paste, while it asks for another Shelf operation that is on.</summary>
    private static bool MayInterpret(this AppSettings s, string input)
    {
        var text = input.Trim();
        return s.Own(input).Kind == OwnKind.None && LocalCommand.Recognize(text) == LocalCommand.UnclearShelf
            && VoiceGrammar.AssessShelfRequest(text, false).AllowsInterpretation
            && VoiceGrammar.FactsOfShelfRequest(text) is { } facts && !s.DisabledCommands.Contains(facts.Family);
    }

    // ---- Previews: recognition only, nothing runs and nothing is read

    private static string EffortPreview(string level, IReadOnlyList<string>? options) => options is null || options.Contains(level)
        ? L10n.Format("alias.preview.effort", CommandMessages.EffortLabel(level))
        : L10n.Format("alias.preview.effort_unsupported", string.Join(", ", options));

    /// <summary>For the editor of a built-in command's phrase. Null for a phrase that can't be used. effortOptions: the levels of the
    /// active model, null when unknown.</summary>
    public static string? BuiltinReplacementPreview(this AppSettings s, CommandAlias candidate, IReadOnlyList<string>? effortOptions = null)
    {
        if (!candidate.IsBuiltinReplacement() || s.ProblemFor(candidate) is not null || CommandCatalog.BasicEntry(candidate.TargetId) is not { } entry) return null;
        if (entry.Expected is LocalCommand.Voice { Command: VoiceCommand.Effort { Level: var level } }) return EffortPreview(level, effortOptions);
        if (entry.NeedsConfirmation) return L10n.Format("alias.preview.requires_confirmation", candidate.DisplayPhrase());
        return L10n.Format(entry.AcceptsText ? "settings.commands.builtin_editor.preview_tail" : "settings.commands.builtin_editor.preview_exact", candidate.Phrase.Trim());
    }

    /// <summary>What input would do, for the test field in Settings.</summary>
    public static string CommandPreview(this AppSettings s, string input, IReadOnlyList<string>? effortOptions = null)
    {
        if (s.DisabledCommand(input) is not null) return L10n.Tr("alias.preview.disabled");
        if (s.OwnPhraseRefusal(input) is { } refusal) return refusal;
        if (s.ReplacedBuiltinEntry(input) is { } replaced) return L10n.Format("alias.preview.replaced_builtin", replaced.Replacement.DisplayPhrase());
        var text = s.ExpandedCommand(input);
        switch (LocalCommand.Recognize(text))
        {
            case null: return text == input ? L10n.Tr("alias.preview.assistant") : L10n.Format("alias.preview.expanded_assistant", text);
            case LocalCommand.Voice { Command: VoiceCommand.ClarifyShelfTransfer }: return L10n.Tr("notes.transfer_help");
            case LocalCommand.Voice { Command: VoiceCommand.ClarifyShelfPaste c }: return CommandMessages.ShelfPasteHelp(c.Scope, c.Position, c.NewThread);
            case LocalCommand.Voice { Command: VoiceCommand.ClarifyPasteSource }: return L10n.Tr("notes.paste_source_help");
            case LocalCommand.Voice { Command: VoiceCommand.ClarifyNote }: return L10n.Tr("notes.clarify");
            case LocalCommand.Voice { Command: VoiceCommand.Effort { Level: var level } }: return EffortPreview(level, effortOptions);
            case { } command:
                // The same action, whether or not its destination was named: both show the phrase that comes first in the sheet.
                var entry = CommandCatalog.AllEntries.FirstOrDefault(e => e.Expected.WithDestination() == command.WithDestination());
                return entry is null ? L10n.Format("alias.preview.local", text)
                    : entry.NeedsConfirmation ? L10n.Format("alias.preview.requires_confirmation", entry.Phrase) : entry.Phrase;
        }
    }

    // ---- Turning built-in commands off and on

    /// <summary>The command that is off and that input asks for in any of its phrasings, its replaced phrase included, or that a hint
    /// would tell the user to say. Null when the user's own shortcut gave the phrase another meaning. Checked on the raw words: a
    /// shortcut to a command that is off keeps running it.</summary>
    public static CommandFamily? DisabledCommand(this AppSettings s, string input)
    {
        if (s.DisabledCommands.Count == 0) return null;
        if (s.Own(input) is { Kind: not OwnKind.None } own) return own.Kind == OwnKind.Off ? own.Family : null;
        var text = input.Trim();
        return text.Length > 0 && (CommandFamilyRules.OwnerOf(text) ?? CommandFamilyRules.SuggestedFor(text)) is { } family
            && s.DisabledCommands.Contains(family) ? family : null;
    }

    /// <summary>Turns family off with all its phrasings. Its replaced phrase is kept for later and shortcuts to it keep working.
    /// False for a command that stops something.</summary>
    public static bool DisableCommand(this AppSettings s, CommandFamily family)
    {
        if (!family.CanBeDisabled()) return false;
        s.DisabledCommands = [.. s.DisabledCommands, family];
        return true;
    }

    /// <summary>The user's phrases that would stop working if family came back: those that took one of its phrases meanwhile, and its
    /// own replacement when that phrase now belongs to another built-in command.</summary>
    public static IReadOnlyList<CommandAlias> Conflicts(this AppSettings s, CommandFamily enabling)
    {
        if (!s.DisabledCommands.Contains(enabling)) return [];
        var after = s.DisabledCommands.Where(f => f != enabling).ToHashSet();
        var taken = s.CommandAliases.Where(a => !a.IsReplacementIn(s.DisabledCommands) && s.ProblemFor(a) is null && a.Problem(s.CommandAliases, after) is not null).ToList();
        var kept = s.CommandAliases.Except(taken).ToList();
        var only = new HashSet<CommandFamily> { enabling };
        return [.. taken, .. kept.Where(a => a.IsReplacementIn(only) && a.Problem(kept, after) is not null)];
    }

    /// <summary>Turns family on again. Refused, changing nothing, unless removing is exactly what it conflicts with now: the user has
    /// seen those phrases and gave them up.</summary>
    public static bool EnableCommand(this AppSettings s, CommandFamily family, IEnumerable<CommandAlias>? removing = null)
    {
        var ids = (removing ?? []).Select(a => a.Id).ToHashSet();
        if (!ids.SetEquals(s.Conflicts(family).Select(a => a.Id))) return false;
        if (ids.Count > 0) s.CommandAliases = [.. s.CommandAliases.Where(a => !ids.Contains(a.Id))];
        s.DisabledCommands = [.. s.DisabledCommands.Where(f => f != family)];
        return true;
    }

    /// <summary>A built-in command is off or has another phrase.</summary>
    public static bool HasChangedBuiltins(this AppSettings s) => s.DisabledCommands.Count > 0 || s.CommandAliases.Any(IsBuiltinReplacement);

    /// <summary>The user's shortcuts that would stop working with every built-in command back to its default.</summary>
    public static IReadOnlyList<CommandAlias> ConflictsRestoringDefaults(this AppSettings s)
    {
        var shortcuts = s.AdditionalAliases();
        return [.. shortcuts.Where(a => s.ProblemFor(a) is null && a.Problem(shortcuts) is not null)];
    }

    /// <summary>Turns every built-in command on with its default phrase and keeps the user's shortcuts. Refused like EnableCommand
    /// unless removing is exactly what conflicts now.</summary>
    public static bool RestoreDefaultCommands(this AppSettings s, IEnumerable<CommandAlias>? removing = null)
    {
        var ids = (removing ?? []).Select(a => a.Id).ToHashSet();
        if (!ids.SetEquals(s.ConflictsRestoringDefaults().Select(a => a.Id))) return false;
        s.CommandAliases = [.. s.CommandAliases.Where(a => !a.IsBuiltinReplacement() && !ids.Contains(a.Id))];
        s.DisabledCommands = [];
        return true;
    }
}
