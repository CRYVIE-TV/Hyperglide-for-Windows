using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Hyperglide.Backends;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace Hyperglide.Backends.Tests;

internal static class Setup
{
    /// <summary>Nothing here reads or writes the user's data folder.</summary>
    [ModuleInitializer]
    internal static void Run()
    {
        ProductName.DataFolder = Path.Combine(Path.GetTempPath(), "hyperglide-backends-tests", Environment.ProcessId.ToString());
        L10n.SetSelection(InterfaceLanguage.English);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(ProductName.DataFolder, true); } catch (Exception) { } };
    }
}

/// <summary>Runs a test on one thread with a message loop, as the app's UI thread does.</summary>
internal sealed class Pump : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback, object?)> work = [];
    public override void Post(SendOrPostCallback d, object? state) { try { work.Add((d, state)); } catch (InvalidOperationException) { } }
    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public static void Run(Func<Task> body)
    {
        var before = Current;
        var pump = new Pump();
        SetSynchronizationContext(pump);
        try
        {
            var task = body();
            task.ContinueWith(_ => pump.work.CompleteAdding(), TaskScheduler.Default);
            foreach (var (d, state) in pump.work.GetConsumingEnumerable()) d(state);
            task.GetAwaiter().GetResult();
        }
        finally { SetSynchronizationContext(before); }
    }
}

internal static class Wait
{
    public static async Task Until(string what, Func<bool> condition, int seconds = 20)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > seconds) Assert.Fail("timed out waiting for " + what);
            await Task.Delay(5);
        }
    }
    /// <summary>Time for something that must not happen.</summary>
    public static Task Settle(int ms = 60) => Task.Delay(ms);
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(ProductName.DataFolder, "t-" + Guid.NewGuid().ToString("N"))).FullName;
    public string this[string name] => System.IO.Path.Combine(Path, name);
    /// <summary>A new file every time, as programs that replace files atomically make.</summary>
    public string Write(string name, string text)
    {
        var file = this[name];
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        var draft = file + ".new";
        File.WriteAllText(draft, text);
        FileRetry.Replace(draft, file);
        return file;
    }
    public void Dispose() { try { Directory.Delete(Path, true); } catch (Exception) { } }
}

internal static class Fake
{
    public static string Cli => System.IO.Path.Combine(AppContext.BaseDirectory, "fake-cli.exe");
    public static bool IsAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }
    public static void Kill(int pid) { using var p = Process.GetProcessById(pid); Assert.Equal("fake-cli", p.ProcessName); p.Kill(); }
}
