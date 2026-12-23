using System.Diagnostics;
namespace Hyperglide.Avatar.Tests;

public class SphereStateTests
{
    [Fact]
    public void What_matters_most_is_shown()
    {
        Assert.Equal(AvatarMood.Waiting, new SphereState().Mood);
        Assert.Equal(AvatarMood.Listening, new SphereState { Listening = true }.Mood);
        Assert.Equal(AvatarMood.Working, new SphereState { Listening = true, Working = true, Thinking = true }.Mood); // An open conversation goes on meanwhile.
        Assert.Equal(AvatarMood.Listening, new SphereState { Hearing = true, Working = true }.Mood);
        Assert.Equal(AvatarMood.Speaking, new SphereState { Audible = true, Working = true, Listening = true }.Mood);
        Assert.Equal(AvatarMood.Asking, new SphereState { Audible = true, Asking = true }.Mood); // The question is read aloud.
        Assert.Equal(AvatarMood.Phone, new SphereState { OnPhone = true, Audible = true, Asking = true }.Mood);
    }

    [Fact]
    public void An_end_is_shown_for_a_moment()
    {
        Assert.Equal(AvatarMood.Failed, new SphereState { SinceFailed = 1, Listening = true }.Mood);
        Assert.Equal(AvatarMood.Listening, new SphereState { SinceFailed = 5, Listening = true }.Mood);
        Assert.Equal(AvatarMood.Done, new SphereState { SinceDone = 1 }.Mood);
        Assert.Equal(AvatarMood.Waiting, new SphereState { SinceDone = 3 }.Mood);
    }

    [Fact]
    public void He_comes_back_ten_seconds_after_a_game()
    {
        var absence = new SphereAbsence();
        Assert.False(absence.Look(false, 0));
        Assert.True(absence.Look(true, 1));
        Assert.True(absence.Look(true, 100));
        Assert.True(absence.Look(false, 109)); // A loading screen.
        Assert.False(absence.Look(false, 111));
    }

    [Fact]
    public void Programs_by_any_way_of_writing_them() =>
        Assert.Equal(["Terraria", "My Game", "cs2"], SphereAbsence.Programs(@" Terraria.exe, My Game;""C:\Games\cs2.EXE"",,terraria"));
}

/// <summary>The real program, with nothing to show: no window is seen.</summary>
public class SphereProcessTests
{
    private static ProcessStartInfo Real() => new(Path.Combine(AppContext.BaseDirectory, "Hyperglide.Avatar.exe"))
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, ArgumentList = { "--sphere" },
    };
    private static async Task Until(Func<bool> so, double seconds = 20)
    {
        var w = Stopwatch.StartNew();
        while (!so()) { Assert.True(w.Elapsed.TotalSeconds < seconds, "too long"); await Task.Delay(20); }
    }
    private static bool Lives(int pid) { try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch (ArgumentException) { return false; } }

    [Fact]
    public async Task Killed_he_comes_back_and_unwanted_he_ends()
    {
        int ready = 0, failed = 0;
        using var sphere = new SphereProcess(Real, [TimeSpan.FromMilliseconds(50)]);
        sphere.Received += m => { if (m.Kind == "ready") Interlocked.Increment(ref ready); };
        sphere.Failed += _ => Interlocked.Increment(ref failed);
        sphere.Send(new() { Kind = "look", Visible = false });
        Assert.False(sphere.IsRunning);
        sphere.Want(true);
        await Until(() => ready == 1);
        int first = sphere.ProcessId!.Value;
        using (var p = Process.GetProcessById(first)) p.Kill(); // As a crash would.
        await Until(() => ready == 2);
        int second = sphere.ProcessId!.Value;
        Assert.NotEqual(first, second);
        Assert.Equal(1, failed);
        // Any number of messages never stops the one who sends them.
        var w = Stopwatch.StartNew();
        for (int i = 0; i < 20_000; i++) sphere.Send(new() { Kind = "clock", Sound = 1, At = i });
        Assert.True(w.Elapsed.TotalSeconds < 2);
        sphere.Want(false);
        Assert.False(sphere.IsRunning);
        await Until(() => !Lives(second), 5);
        Assert.Equal(1, failed);
    }

    [Fact]
    public async Task One_that_always_fails_is_given_up()
    {
        int starts = 0;
        using var sphere = new SphereProcess(() => { Interlocked.Increment(ref starts); var info = Real(); info.ArgumentList.Clear(); return info; }, [TimeSpan.Zero, TimeSpan.Zero]);
        sphere.Want(true);
        await Until(() => starts == 3 && !sphere.IsRunning);
        await Task.Delay(300);
        Assert.Equal(3, starts);
        sphere.Want(false);
        sphere.Want(true); // After a game he stays given up.
        await Task.Delay(300);
        Assert.Equal(3, starts);
        sphere.Want(false);
        sphere.TryAnew(); // Switched on by the user he is tried anew.
        sphere.Want(true);
        await Until(() => starts > 3);
    }

    [Fact]
    public async Task Without_the_program_nothing_happens()
    {
        using var sphere = new SphereProcess(() => new(@"C:\nowhere\none.exe") { UseShellExecute = false }, [TimeSpan.Zero]);
        int told = 0;
        sphere.Failed += _ => Interlocked.Increment(ref told);
        sphere.Want(true);
        sphere.Send(new() { Kind = "mood", Mood = AvatarMood.Speaking });
        await Until(() => told == 2); // The log says why he isn't there.
        Assert.False(sphere.IsRunning);
    }
}
