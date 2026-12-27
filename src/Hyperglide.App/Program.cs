using System.Windows;
using System.Windows.Threading;
using Hyperglide.Core;
using Hyperglide.Voice;
namespace Hyperglide.App;

internal static class Program
{
    /// <summary>One instance per user session and data folder; a second start shows the first one's bar.</summary>
    private static string InstanceName => "Hyperglide-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(ProductName.DataFolder.ToUpperInvariant())))[..16];

    [STAThread]
    private static int Main(string[] args)
    {
        // A file still held by a backup or an antivirus must not keep the app from starting, or Setup from closing it.
        if (!args.Contains("--quit"))
            try { L10n.SetSelection(new AppSettings(AppSettings.DefaultPath).InterfaceLanguage); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Error("Language", e); }
        AppNotes.LoadCustom();
        if (DebugModes.Requested(args) is { } mode)
        {
#if DEBUG
            return DebugModes.Run(mode, args);
#else
            // They act with the app's own rights and saved keys: no other program may start a release build that way.
            Console.Error.WriteLine($"{mode} is only available in debug builds.");
            return 2;
#endif
        }

        using var instance = new Mutex(false, @"Local\" + InstanceName);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + InstanceName + "-show");
        using var quit = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\" + InstanceName + "-quit");
        if (args.Contains("--quit")) // Setup, before it replaces or removes the files.
        {
            quit.Set();
            try { if (!instance.WaitOne(TimeSpan.FromSeconds(15))) return 1; } catch (AbandonedMutexException) { }
            instance.ReleaseMutex();
            return 0;
        }
        bool owned;
        // After "restart as administrator" the old instance is still closing.
        try { owned = instance.WaitOne(args.Contains("--restarted") ? TimeSpan.FromSeconds(15) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            if (!args.Contains("--login")) show.Set();
            return 0;
        }

        try
        {
            quit.Reset(); // From here on it is meant for this instance.
            // Before anything reads the settings or the memory.
            if (Hyperglide.NewCopies().RestoreIfAsked() is { } restored)
            {
                AppLog.Write(restored ? "An earlier copy of the settings and the memory is back." : "The earlier copy couldn't be put back; everything stayed as it was.");
                L10n.SetSelection(new AppSettings(AppSettings.DefaultPath).InterfaceLanguage);
            }
            // For graphics drivers or remote displays that leave WPF windows blank.
            if (args.Contains("--software-rendering")) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Hyperglide? running = null;
            var errors = new RepeatedErrors(() => Environment.TickCount64 / 1000.0);
            app.DispatcherUnhandledException += (_, e) =>
            {
                e.Handled = true;
                switch (errors.Report(e.Exception))
                {
                    case RepeatedErrors.Verdict.Log: AppLog.Error("Unhandled", e.Exception); break;
                    case RepeatedErrors.Verdict.Break:
                        AppLog.Write("Unhandled, again and again: " + e.Exception.Message);
                        running?.KeepsFailing(e.Exception);
                        break;
                }
            };
            VoiceLog.Written += AppLog.Write;
            AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Error("Fatal", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Error("Unobserved", e.Exception); e.SetObserved(); };
            app.Startup += (_, _) =>
            {
                try { running = new Hyperglide(); running.Launch(args.Contains("--login")); }
                catch (Exception e)
                {
                    AppLog.Error("Launch", e);
                    MessageBox.Show(e.Message, Brand.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                    app.Shutdown(1);
                }
            };
            app.SessionEnding += (_, _) => running?.Dispose();
            app.Exit += (_, _) => running?.Dispose();
            var waiting = ThreadPool.RegisterWaitForSingleObject(show,
                (_, _) => app.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => running?.ShowPanel()), null, Timeout.Infinite, false);
            var quitting = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => app.Dispatcher.BeginInvoke(() => app.Shutdown()), null, Timeout.Infinite, true);
            int code = app.Run();
            waiting.Unregister(null);
            quitting.Unregister(null);
            return code;
        }
        finally { instance.ReleaseMutex(); }
    }
}

/// <summary>%LOCALAPPDATA%\Hyperglide\Logs\app.log: errors only, never what was said, typed or seen.</summary>
internal static class AppLog
{
    private const long MaxBytes = 1_000_000;
    private static readonly Lock Gate = new();
    public static string File => Path.Combine(ProductName.DataFolder, "Logs", "app.log");

    public static void Error(string where, Exception? e) => Write($"{where}: {e}");
    public static void Write(string line)
    {
        lock (Gate)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                if (new FileInfo(File) is { Exists: true, Length: > MaxBytes }) System.IO.File.Move(File, File + ".old", true);
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}
