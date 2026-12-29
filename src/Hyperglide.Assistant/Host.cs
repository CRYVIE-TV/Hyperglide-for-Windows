using System.Runtime.CompilerServices;
using Hyperglide.Core;
namespace Hyperglide.Assistant;

internal static class AssistantStrings
{
#pragma warning disable CA2255 // The texts must be there before anything asks for one.
    [ModuleInitializer] internal static void Register() => L10n.Register(typeof(AssistantStrings).Assembly);
#pragma warning restore CA2255
}

public enum AiPurpose { Task, Report, Research, Background, Trial }
/// <summary>One answer of the AI. Null: the service didn't say.</summary>
public sealed record AiUse(AiPurpose Purpose, DateTimeOffset At, int? InputTokens, int? OutputTokens, double? CostUSD);

/// <summary>A conversation with the selected model that sees no screen and can do nothing: words in, words out. UI thread.</summary>
public interface IAiTalk : IDisposable
{
    /// <summary>One question at a time. Throws AiException, or OperationCanceledException also after a full stop.</summary>
    Task<string> AskAsync(string text, CancellationToken cancel);
}
public sealed class AiException(string message) : Exception(message);

public enum TaskEnd { Done, Failed, Stopped }

/// <summary>All a feature may use of the app. UI thread.</summary>
public interface IAssistantHost
{
    AppSettings Settings { get; }
    DateTimeOffset Now { get; }
    bool IsHalted { get; }
    /// <summary>A task, a command or a question to the user is under way.</summary>
    bool IsBusy { get; }
    /// <summary>Nobody is at the PC.</summary>
    bool IsAway { get; }
    TimeSpan Idle { get; }
    /// <summary>A call, a recording, a game or a film in full screen, a conversation: nothing unasked may be shown or said.</summary>
    bool MustBeQuiet { get; }
    /// <summary>Whoever holds the phone may not be the user: nothing private is told, nothing is changed.</summary>
    bool IsOnCall { get; }
    /// <summary>Cancelled by the full stop.</summary>
    CancellationToken Stopping { get; }

    /// <summary>In the bar; and aloud when Jarvis is on. `aloud` is English; null: nothing is said.</summary>
    void Tell(string shown, string? aloud = null, bool failed = false);
    /// <summary>For the phone when nobody is here, with the user's settings for that. `spoken` is English and holds nothing private.</summary>
    void Alert(string key, string title, string body, string spoken, bool call = false);
    /// <summary>The bar's question. False: no, or no answer.</summary>
    Task<bool> ConfirmAsync(string question);
    /// <summary>Hands the assistant a task on the screen as if the user had said it, so only after the user said so. False: he is busy or stopped, or the AI may not start.
    /// It is never an order to send a message without a question.</summary>
    bool StartTask(string instruction);
    /// <summary>Throws AiException when no model may start or the day's limit is reached.</summary>
    IAiTalk OpenTalk(string systemPrompt, AiPurpose purpose);
    void Log(LogKind kind, string text);
    IMailing? Mail { get; }
    bool IsMailReady { get; }
    /// <summary>Null: this app has no phone to ring.</summary>
    Calls.ICallUser? Calls => null;
    Toolbox Tools { get; }
    /// <summary>Of another part of the assistant.</summary>
    T Feature<T>() where T : AssistantFeature;
    /// <summary>Encrypted for this Windows account and part of the copies of the data. The name is one word.</summary>
    FeatureStore<T> Store<T>(string name) where T : class, new();
    /// <summary>The folder of the app's data.</summary>
    string DataFolder { get; }
}
