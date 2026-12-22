using System.Windows;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>What the sections of one window share.</summary>
internal sealed class SettingsContext(SettingsServices services)
{
    public SettingsServices Services => services;
    public AppSettings Settings => services.Settings;
    public required Action RequestRefresh { get; init; }
    public required Action<SettingsSection, SettingsAITarget?> Navigate { get; init; }
    /// <summary>Title, message, what the first button says, whether it destroys something. False = the other button, or Esc.</summary>
    public required Func<string, string, string, bool, Task<bool>> Ask { get; init; }
    public required Action<string> Announce { get; init; }
    /// <summary>An editor over the content: its body, title and what Esc does. The result takes it away.</summary>
    public required Func<FrameworkElement, string, Action, double, Action> ShowCard { get; init; }
}

internal abstract class Section(SettingsContext context) : IDisposable
{
    protected SettingsContext Context => context;
    protected SettingsServices Services => context.Services;
    protected AppSettings Settings => context.Settings;
    protected void Refresh() => context.RequestRefresh();
    public abstract FrameworkElement Build(Live l);
    /// <summary>The pill beside the title.</summary>
    public virtual (string Text, Tone Tone)? Badge => null;
    /// <summary>A short confirmation at the bottom of the window.</summary>
    public virtual string? Toast => null;
    public virtual void Dispose() { }
}
