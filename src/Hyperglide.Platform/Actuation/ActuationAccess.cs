using Hyperglide.Core;
namespace Hyperglide.Platform;

/// <summary>A live element: its UI Automation object and what tells it from others.</summary>
internal sealed record ElementRef(object? Native, string Key, int Pid)
{
    public bool IsSame(ElementRef? other) => other is not null && (Key.Length > 0 ? Key == other.Key : ReferenceEquals(Native ?? this, other.Native ?? other));
}

/// <summary>Unknown: the focus couldn't be read (the app didn't answer), so it may be a password field.</summary>
internal enum FieldSecurity { Secure, NotSecure, Unknown }

/// <summary>The keyboard focus at one moment. Element is null when nothing is focused, the focus is in Hyperglide, or it couldn't be read.</summary>
/// <param name="Labels">Every name the field has: its own, its label's, its placeholder.</param>
internal sealed record FocusedField(ElementRef? Element, string? Role, FieldSecurity Security, IReadOnlyList<string> Labels)
{
    public static readonly FocusedField None = new(null, null, FieldSecurity.NotSecure, []), Unreadable = new(null, null, FieldSecurity.Unknown, []);

    /// <summary>A password field, by its kind or by its label (a password shown as plain text is an ordinary field). The label doesn't count on
    /// something that clearly takes no text, such as a "Forgot password?" button. A label that was read counts even when the rest wasn't.</summary>
    public bool IsPassword => Security == FieldSecurity.Secure || (Role is null || !SetFocusCheck.NeverTakesText(Role)) && Labels.Any(ConsentGuard.IsPasswordLabel);
    /// <summary>Both readings name the same (known) element.</summary>
    public bool IsSameElement(FocusedField other) => Element is not null && Element.IsSame(other.Element);
}

/// <summary>An element's role, name and state as they are now. Null: it doesn't say.</summary>
internal sealed record LiveIdentity(string? Role, string? Label, bool? Enabled);

internal enum CoverageKind { Clear, App, Window, Dialog, Unknown }
/// <summary>What is on top at the point of a click compared with the element about to be clicked.</summary>
internal sealed record Coverage(CoverageKind Kind, string? Name = null)
{
    public static readonly Coverage Clear = new(CoverageKind.Clear), Unknown = new(CoverageKind.Unknown), Dialog = new(CoverageKind.Dialog);
}

internal enum FrameState { Known, Gone, Unavailable }
internal readonly record struct FrameReading(FrameState State, RectD Frame = default);

/// <summary>A text element's length (UTF-16 units) and selection, read together.</summary>
internal sealed record TextState(int? Length, int? Start, int? Selected)
{
    /// <summary>Whether exactly `count` units were inserted since `before`: the length and the caret must be known in both and agree.</summary>
    public bool Shows(int count, TextState before) => Length is { } length && before.Length is { } old && Start is { } start && before.Start is { } oldStart
        && length == old - (before.Selected ?? 0) + count && start == oldStart + count && (Selected ?? 0) == 0;
}

/// <summary>What is under a point.</summary>
internal sealed record HitElement(ElementRef Element, UIElementInfo Info, FocusedField? Field);

internal enum PressOutcome { Performed, Unsupported, Failed }
internal sealed record FrontApp(int Pid, string Name, string? AppId);

/// <summary>What a ConsentSnapshot is read for. Reused, with the same salt, to check it again before the effect.</summary>
internal sealed record ConsentRequest(ConsentOperation Operation, string Payload, bool IsRisky)
{
    public byte[] Salt { get; init; } = ConsentGuard.NewSalt();
    public string? Detail { get; init; }
    public int? ElementId { get; init; }
    public object? Element { get; init; }
    public PointD? Point { get; init; }
    public string? TypedText { get; init; }
    public bool TypedTextIsSensitive { get; init; }
    public FrontApp? ExpectedApp { get; init; }
    public bool IsKeyAction { get; init; }
    public string? KeyName { get; init; }
    /// <summary>Return without modifiers: in a list it opens what is highlighted.</summary>
    public bool IsPlainReturn { get; init; }
    public bool AllowMissingWindow { get; init; }
}

/// <summary>Everything the executor asks of the live screen. Elements are ElementRef or what ResolvedElement.NativeElement holds.</summary>
internal interface IActuationAccess
{
    /// <summary>The app the agent works in: the one in front, or the last one before Hyperglide's own window.</summary>
    FrontApp? Front { get; }
    int OwnPid { get; }
    IReadOnlyList<RectD> Screens { get; }
    /// <summary>The app at the point (or in front) when it runs as administrator and Hyperglide doesn't: Windows drops input for it without an error.</summary>
    string? BlockedApp(PointD? point);
    /// <summary>Seconds.</summary>
    double Uptime { get; }
    /// <summary>Gives the keyboard back when one of Hyperglide's windows has it. False when that failed.</summary>
    Task<bool> ReleaseKeyboardAsync();
    /// <summary>While the result lives, Hyperglide's windows at these points let the mouse through. Null when there are none.</summary>
    IDisposable? LetMouseThrough(IReadOnlyList<PointD> points);
    Task WaitAsync(TimeSpan time, CancellationToken cancel);

    Task<ConsentRead> CaptureAsync(ConsentRequest request);
    Task<HitElement?> HitAsync(PointD point);
    /// <summary>Whether the element, or something inside it, is what a click at the point reaches.</summary>
    Task<bool> HitsAsync(object element, PointD point);
    Task<FocusedField> FocusedFieldAsync();
    Task<FocusedField> DescribeAsync(object element);
    /// <summary>Null when focus or the default button could not be verified: the key must not be pressed.</summary>
    Task<LiveKeyTarget?> KeyTargetAsync(string key);
    Task<LiveIdentity?> IdentityAsync(object element);
    Task<string?> DialogTextAsync(object element);
    Task<Coverage> CoverageAsync(PointD point, object element);
    Task<FrameReading> FrameAsync(object element);
    Task<TextState?> TextStateAsync(object element);
    /// <summary>Moves the keyboard focus without a click; false when the app refuses.</summary>
    Task<bool> SetFocusAsync(object element);
    Task<FocusRelation> RelationAsync(ElementRef? focused, object target);
    Task<PressOutcome> PressAsync(object element);
    /// <summary>Null when that couldn't be found out.</summary>
    Task<bool?> IsInsideWebPageAsync(object element);
    /// <summary>Whether a double-click at the point, or Return where the keyboard is, starts a program from File Explorer or the desktop, whatever
    /// its name looks like. Null: it is a file there, but which can't be told.</summary>
    Task<bool?> StartsProgramAsync(PointD? point);
}
