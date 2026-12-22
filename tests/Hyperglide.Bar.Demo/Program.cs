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
            return 2;
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "hyperglide-bar-demo.txt"), e.ToString()); return 1; }
    }
}
