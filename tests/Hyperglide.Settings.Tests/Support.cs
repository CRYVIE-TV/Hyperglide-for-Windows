using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Hyperglide.Backends;
using Hyperglide.Settings.Testing;
[assembly: CollectionBehavior(DisableTestParallelization = true)] // One interface language and one UI thread.
namespace Hyperglide.Settings.Tests;

/// <summary>The one UI thread of the tests: everything here belongs to it, as in the app.</summary>
internal static class Ui
{
    private static readonly Dispatcher Thread = Start();
#pragma warning disable CA2255
    [ModuleInitializer] internal static void Setup()
    {
        Environment.SetEnvironmentVariable("HYPERGLIDE_DATA", Path.Combine(Path.GetTempPath(), "Hyperglide.Settings.Tests"));
        L10n.SetSelection(InterfaceLanguage.English);
    }
#pragma warning restore CA2255
    private static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new Thread(() =>
        {
            var d = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
            d.BeginInvoke(() => ready.SetResult(d));
            Dispatcher.Run();
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ready.Task.Result;
    }
    public static void Run(Func<Bench, Task> body)
    {
        var done = new TaskCompletionSource();
        Thread.BeginInvoke(async () =>
        {
            try { await body(new Bench()); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
            finally { L10n.SetSelection(InterfaceLanguage.English); }
        });
        if (!((IAsyncResult)done.Task).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(30))) throw new TimeoutException();
        if (done.Task.Exception is { } e) ExceptionDispatchInfo.Throw(e.InnerException!);
    }
    public static void Run(Action<Bench> body) => Run(b => { body(b); return Task.CompletedTask; });
    /// <summary>Lets everything queued on the UI thread run.</summary>
    public static async Task Settle() { for (int i = 0; i < 3; i++) await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); }
}

/// <summary>An answer that comes when the test says.</summary>
internal sealed class Gate<T>
{
    private readonly TaskCompletionSource<T> source = new();
    public int Asked;
    public CancellationToken Cancel;
    public Task<T> Wait(CancellationToken cancel) { Asked++; Cancel = cancel; return source.Task; }
    public void Answer(T value) => source.TrySetResult(value);
    public void Fail(Exception e) => source.TrySetException(e);
}

internal static class Samples
{
    public static readonly ClaudeStatus Ready = new("claude.exe", "2.1.0", true, "claude.ai"), SignedOut = new("claude.exe", "2.1.0"), Missing = new();
    public const string Astra = AppSettings.AstraClipModelId, OpenAI = "openai/gpt-5.4-mini";
    public static Uri Url(string s) => new(s);
}
