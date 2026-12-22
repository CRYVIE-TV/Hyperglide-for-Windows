namespace Hyperglide.Commands.Tests;

public class TargetTests
{
    private int reads;
    private bool barHasKeyboard;
    private CommandTargetTracker Tracker() => new(() => barHasKeyboard, () => { reads++; return new(Task.FromResult<CommandTarget?>(new(reads))); });
    private static int? Pid(CommandTargetReading? r) => r?.Value.Result?.Pid;

    [Fact] public void The_bar_keeps_the_place_from_before_it_took_the_keyboard()
    {
        var t = Tracker();
        t.BarWillTakeKeyboard();
        barHasKeyboard = true;
        Assert.Equal((1, 1), (Pid(t.Target()), Pid(t.Target())));
        t.BarLostKeyboard();
        barHasKeyboard = false;
        Assert.Equal(2, Pid(t.Target()));
        barHasKeyboard = true;
        Assert.Null(t.Target()); // Nobody read it before: unknown, never the old one.
    }

    [Fact] public void A_hold_keeps_the_place_of_its_press_and_no_other_session_gets_it()
    {
        var t = Tracker();
        t.HoldBegan(1);
        t.HoldBegan(2);
        Assert.Null(t.TakeHold(1));
        Assert.Equal(2, Pid(t.TakeHold(2)));
        Assert.Null(t.TakeHold(2));
        t.HoldBegan(3);
        t.HoldEnded();
        Assert.Null(t.TakeHold(3));
    }

    [Fact] public void A_tap_gives_the_bar_the_reading_of_its_press()
    {
        var t = Tracker();
        t.HoldBegan(1);
        t.HoldEnded(opensBar: true);
        t.BarWillTakeKeyboard();
        t.TapEnded();
        barHasKeyboard = true;
        Assert.Equal((1, 1), (Pid(t.Target()), reads));
        t.BarWillTakeKeyboard();
        Assert.Equal(2, Pid(t.Target()));
    }

    [Fact] public async Task A_late_or_failed_reading_is_no_place()
    {
        var late = new TaskCompletionSource<CommandTarget?>();
        Assert.Null(await new CommandTargetReading(late.Task).ValueAsync(TimeSpan.FromMilliseconds(20)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CommandTargetReading(late.Task).ValueAsync(TimeSpan.FromSeconds(9), new(true)));
        late.SetException(new InvalidOperationException());
        Assert.Null(await new CommandTargetReading(late.Task).ValueAsync(TimeSpan.FromSeconds(1)));
        Assert.Equal(5, (await new CommandTargetReading(() => new CommandTarget(5)).ValueAsync(TimeSpan.FromSeconds(5)))!.Pid);
    }

    [Fact] public void The_same_T3_conversation_needs_every_part_of_its_identity()
    {
        var place = new CommandTarget(71) { Window = 5, T3 = FakeT3.Empty };
        Assert.True(place.IsSameT3(FakeT3.Empty));
        Assert.False(place.IsSameT3(FakeT3.Empty with { Pid = 72 }));
        Assert.False(place.IsSameT3(FakeT3.Empty with { Window = 6 }));
        Assert.False(place.IsSameT3(FakeT3.Empty with { DocumentId = "inna" }));
        Assert.Null(place.IsSameT3(FakeT3.Empty with { Window = null }));
        Assert.Null(place.IsSameT3(FakeT3.Empty with { DocumentId = null }));
        Assert.Null((place with { T3 = null }).IsSameT3(FakeT3.Empty));
    }

    [Fact] public void Terminals_are_known_by_app_or_window()
    {
        foreach (var id in new[] { "windowsterminal", "powershell", "pwsh", "cmd", "alacritty" }) Assert.True(new CommandTarget(1) { AppId = id }.IsTerminal, id);
        Assert.True(new CommandTarget(1) { AppId = "dowolna", WindowClass = "ConsoleWindowClass" }.IsTerminal);
        Assert.False(new CommandTarget(1) { AppId = "code", WindowClass = "Chrome_WidgetWin_1" }.IsTerminal);
    }
}
