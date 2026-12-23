using System.Windows;
namespace Hyperglide.Bar.Demo;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--snapshots", var folder]) { Snapshots.Run(folder); return 0; }
            if (args is ["--icon", var icon]) { AppIcon.Write(icon); return 0; }
            if (args is ["--check", var report]) { Live.Check(report); return 0; }
            if (args is ["--motion", var motion]) { Motion.Run(motion); return 0; }
            if (args.Length == 0) { Live.Interactive(); return 0; }
            return 2;
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "hyperglide-bar-demo.txt"), e.ToString()); return 1; }
    }
}
