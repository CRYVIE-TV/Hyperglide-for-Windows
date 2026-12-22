global using Hyperglide.Core;
global using static Hyperglide.AgentAction;
global using static Hyperglide.Core.Tests.Make;
using System.Runtime.CompilerServices;

// The interface language, AppNotes.Custom and PerfTrace.Enabled are process-wide.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Hyperglide.Core.Tests;

internal static class Setup
{
    [ModuleInitializer]
    internal static void Run()
    {
        ProductName.DataFolder = Path.Combine(Path.GetTempPath(), "hyperglide-core-tests-" + Environment.ProcessId);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { if (Directory.Exists(ProductName.DataFolder)) Directory.Delete(ProductName.DataFolder, true); };
        L10n.SetSelection(InterfaceLanguage.English);
    }
}

internal static class Make
{
    public const KeyModifiers Ctrl = KeyModifiers.Control, Shift = KeyModifiers.Shift, Alt = KeyModifiers.Alt, Win = KeyModifiers.Win;

    /// <summary>1:1 canvas so points are easy to read.</summary>
    public static readonly Canvas Plain = new(new(0, 0, 1280, 800), new(1280, 800));

    public static Target El(int id) => new Target.Element(id);
    public static Target At(double x, double y) => new Target.Point(new(x, y));
    public static AgentAction Click(Target t, MouseButton button = MouseButton.Left, int count = 1, KeyModifiers mods = 0) => new Click(t, button, count, mods);
    public static AgentAction Click(int id) => Click(El(id));
    public static AgentAction Keys(params KeyCombo[] combos) => new Key(combos.ToValueList());
    public static AgentAction Press(string key, KeyModifiers mods = 0) => Keys(new KeyCombo(mods, key));
    public static AgentAction Scrolled(int dy, int dx = 0, Target? at = null) => new Scroll(at, dx, dy);
    public static AgentAction TypeText(string text) => new AgentAction.Type(text);

    public static UIElementInfo Element(int id, string label = "", string role = "AXButton", RectD? frame = null) =>
        new() { Id = id, Role = role, Label = label, Frame = frame ?? new(0, 0, 60, 20) };

    public static ScreenObservation Screen(string app, string? appId, params UIElementInfo[] elements) =>
        new() { AppName = app, AppId = appId, Canvas = Plain, Elements = elements };

    public static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);
}
