using System.ComponentModel;
using System.Diagnostics;
using System.Text;
namespace Hyperglide.Platform.Tests;

/// <summary>The helper that starts programs with ordinary rights, run from ordinary rights.</summary>
public class ProgramStartTests
{
    private static readonly string Shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
    private static Process Run(string script, params string[] more)
    {
        var info = new ProcessStartInfo(Shell) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(), StandardOutputEncoding = Encoding.UTF8, RedirectStandardOutput = true };
        foreach (var a in (string[])["-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script, .. more]) info.ArgumentList.Add(a);
        info.Environment["HG_TEST"] = "zażółć";
        return Process.Start(Lowered(info))!;
    }
    private static ProcessStartInfo Lowered(ProcessStartInfo info)
    {
        ProgramStart.Lowers = true;
        try { return ProgramStart.Lowered(info); } finally { ProgramStart.Lowers = false; }
    }

    [Fact]
    public async Task InputOutputEnvironmentFolderAndExitCodeComeThrough()
    {
        using var p = Run("$in=[Console]::In.ReadToEnd(); $me=Get-CimInstance Win32_Process -Filter \"ProcessId=$PID\"; $in; $env:HG_TEST; (Get-Location).Path; (Get-Process -Id $me.ParentProcessId).Name; [Console]::Error.WriteLine('err'); 'a \"b\" c\\'; exit 7");
        await p.StandardInput.WriteAsync("hello"); p.StandardInput.Close();
        var error = p.StandardError.ReadToEndAsync();
        var lines = (await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(30))).ReplaceLineEndings("\n").Trim().Split('\n');
        await p.WaitForExitAsync();
        Assert.Equal(["hello", "zażółć", Path.GetTempPath().TrimEnd('\\'), "explorer", "a \"b\" c\\"], lines.Select(l => l.TrimEnd()).Select((l, i) => i == 2 ? l.TrimEnd('\\') : l));
        Assert.Contains("err", await error);
        Assert.Equal(7, p.ExitCode);
    }

    [Fact]
    public async Task EndingTheHelperEndsTheProgram()
    {
        using var p = Run("$PID; Start-Sleep 60");
        int id = int.Parse((await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)))!);
        using var program = Process.GetProcessById(id);
        p.Kill();
        Assert.True(program.WaitForExit(5000));
    }

    [Fact]
    public void WhatCantBeStartedIsReported()
    {
        ProgramStart.Lowers = true;
        try
        {
            Assert.Throws<Win32Exception>(() => ProgramStart.Lowered(new(@"C:\no\such.exe")));
            Assert.Equal(2, Assert.Throws<Win32Exception>(() => ProgramStart.Start(new(@"C:\no\such.exe") { UseShellExecute = true })).NativeErrorCode);
        }
        finally { ProgramStart.Lowers = false; }
    }

    [Fact]
    public void ThroughTheShellTooWithArgumentsAsTheyAre()
    {
        var file = Path.Combine(Path.GetTempPath(), $"hg start {Guid.NewGuid():N}.txt");
        ProgramStart.Lowers = true;
        try
        {
            var info = new ProcessStartInfo(Shell) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, ArgumentList = { "-NoProfile", "-WindowStyle", "Hidden", "-Command", $"Set-Content -LiteralPath '{file}' -Value \"it's here\"" } };
            Assert.Null(ProgramStart.Start(info));
            Assert.True(SpinWait.SpinUntil(() => { try { return File.Exists(file) && File.ReadAllText(file).Trim() == "it's here"; } catch (IOException) { return false; } }, 20000));
        }
        finally { ProgramStart.Lowers = false; File.Delete(file); }
    }
}
