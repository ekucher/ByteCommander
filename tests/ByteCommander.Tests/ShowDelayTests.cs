using ByteCommander.Dialogs;

namespace ByteCommander.Tests;

/// <summary>Вікно прогресу не з'являється поверх запитання.</summary>
public sealed class ShowDelayTests
{
    static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void Quick_operation_shows_no_window()
    {
        var delay = new ShowDelay();
        Assert.False(delay.IsOver(Ms(150), asking: false));
        Assert.False(delay.IsOver(Ms(400), asking: false));
        Assert.True(delay.IsOver(Ms(450), asking: false));
    }

    [Fact]
    public void Question_holds_the_window_back_and_restarts_the_delay()
    {
        var delay = new ShowDelay();
        Assert.False(delay.IsOver(Ms(450), asking: true));
        Assert.False(delay.IsOver(Ms(60_000), asking: true));
        Assert.False(delay.IsOver(Ms(60_300), asking: false));
        Assert.True(delay.IsOver(Ms(60_450), asking: false));
    }
}
