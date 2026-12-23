using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
namespace Hyperglide.Platform.Tests;

internal static class TestSetup
{
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint value);
#pragma warning disable CA2255
    [ModuleInitializer] internal static void Init()
    {
        SetProcessDpiAwarenessContext(-4); // PerMonitorV2, like the app.
        WindowActivator.MayTouchFront = () => TestWindow.IsTestApp(Win.Foreground);
    }
#pragma warning restore CA2255
}

/// <summary>The test app in its own process: the only window desktop tests read or send input to.</summary>
internal sealed class TestWindow : IDisposable
{
    private readonly Process process;
    public nint Handle { get; }
    public int Pid { get; }

    public TestWindow(string mode = "form")
    {
        process = Process.Start(new ProcessStartInfo(Exe, mode) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
        Pid = process.Id;
        Handle = nint.Parse(process.StandardOutput.ReadLine()!.Split(' ')[1]);
        Thread.Sleep(600);
        if (mode is "web" or "chat") for (int i = 0; i < 100 && Ask("webready") != "yes"; i++) Thread.Sleep(100);
    }

    public static string Exe
    {
        get
        {
            var here = new DirectoryInfo(AppContext.BaseDirectory);
            var bin = here.FullName.Replace("Hyperglide.Platform.Tests", "Hyperglide.Platform.TestApp");
            return Directory.EnumerateFiles(bin, "Hyperglide.Platform.TestApp.exe", SearchOption.AllDirectories).First();
        }
    }

    public string Ask(string line) { process.StandardInput.WriteLine(line); return process.StandardOutput.ReadLine() ?? ""; }
    public string Text(string field = "name") => Encoding.UTF8.GetString(Convert.FromBase64String(Ask("text " + field)));
    public static bool IsTestApp(HWND window) => AppIdentity.Of((int)Win.Pid(window))?.ExeName == "hyperglide.platform.testapp";
    public bool IsFront => Win.Foreground == Handle;

    /// <summary>False when Windows didn't let the window come to the front: then nothing may be typed or clicked.</summary>
    public bool BringToFront()
    {
        // No synthetic input here: another app may be in front. Restoring one's own window is allowed to activate it.
        for (int i = 0; i < 20 && !IsFront; i++)
        {
            if (!PInvoke.SetForegroundWindow((HWND)Handle) && i % 5 == 4) { Ask("minimize"); Thread.Sleep(300); Ask("restore"); Thread.Sleep(500); } // In one step WPF leaves the window blank.
            Thread.Sleep(50);
        }
        return IsFront;
    }

    private bool closed;
    public void Dispose()
    {
        if (closed) return;
        closed = true;
        process.StandardInput.Close();
        if (!process.WaitForExit(5000)) process.Kill();
        process.Dispose();
    }
}

[CollectionDefinition("Desktop", DisableParallelization = true)] public sealed class DesktopCollection;
