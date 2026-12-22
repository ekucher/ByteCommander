using ByteCommander.Controls;
using ByteCommander.Core.Navigation;
using ByteCommander.Services;

namespace ByteCommander.Tests;

// Історія й оновлення під час гонок: що лишається після невдалих, покинутих і скасованих переходів.
public sealed partial class PanelNavigationLocalTests
{
    /// <summary>Крок історією й показаний після нього каталог.</summary>
    static async Task<string> AfterAsync(Run run, Action<PanelNavigation> step)
    {
        int shown = run.Panel.Shown.Count;
        run.Do(step);
        await run.SettleAsync(() => run.Panel.Shown.Count > shown);
        return run.Panel.Shown[^1];
    }

    static async Task<Run> VisitedAsync(Disk disk, params string[] folders)
    {
        var run = new Run(false, disk);
        foreach (var f in folders) await run.OpenAsync(@"Q:\" + f);
        return run;
    }

    [Fact]
    public async Task ReplacedNavigation_DoesNotEnterTheHistory()
    {
        using var disk = new Disk();
        var run = await VisitedAsync(disk, "start");
        disk.Hang("slow");

        run.Do(n => n.Navigate(@"Q:\slow"));
        await run.OpenAsync(@"Q:\two");

        Assert.Equal(@"Q:\start", await AfterAsync(run, n => n.Back()));
        Assert.Equal(@"Q:\two", await AfterAsync(run, n => n.Forward()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedNavigation_LeavesTheHistoryAlone(bool slow)
    {
        using var disk = new Disk();
        var run = await VisitedAsync(disk, "one", "two", "three");
        await AfterAsync(run, n => n.Back());
        disk.Remove("gone");
        if (slow) disk.Hang("gone");

        run.Do(n => n.Navigate(@"Q:\gone"));
        disk.Answer();
        await run.SettleAsync(() => run.Panel.Errors.Count == 1 && !run.IsBusy);

        Assert.Equal(@"Q:\two", run.Panel.ActiveTab.Location);
        Assert.Equal(@"Q:\three", await AfterAsync(run, n => n.Forward()));
        Assert.Equal(@"Q:\two", await AfterAsync(run, n => n.Back()));
        Assert.Equal(@"Q:\one", await AfterAsync(run, n => n.Back()));
    }

    [Fact]
    public async Task Back_EveryEntryDead_ReportsEach_AndStays()
    {
        using var disk = new Disk();
        var run = await VisitedAsync(disk, "gone1", "gone2", "three");
        disk.Remove("gone");

        run.Do(n => n.Back());
        await run.SettleAsync(() => run.Panel.Errors.Count == 2 && !run.IsBusy);

        Assert.Contains("gone2", run.Panel.Errors[0]);
        Assert.Contains("gone1", run.Panel.Errors[1]);
        Assert.Equal(@"Q:\three", run.Panel.ActiveTab.Location);
        Assert.Equal(3, run.Panel.Shown.Count);
        run.Do(n => n.Back());
        run.Do(n => n.Forward());
        Assert.False(run.IsBusy);
    }

    [Fact]
    public async Task Esc_AfterADeadEntry_KeepsTheEntryBeingRead()
    {
        using var disk = new Disk();
        var run = await VisitedAsync(disk, "one", "gone", "three");
        disk.Remove("gone");
        disk.Hang("one");

        run.Do(n => n.Back());
        await disk.WaitForReaderAsync();
        run.Do(n => Assert.True(n.CancelNavigation()));
        await run.SettleAsync(() => !run.IsBusy);
        Assert.Equal(3, run.Panel.Shown.Count);
        disk.Answer();

        Assert.Equal(@"Q:\one", await AfterAsync(run, n => n.Back()));
        Assert.Equal(@"Q:\three", await AfterAsync(run, n => n.Forward()));
        Assert.Single(run.Panel.Errors);
    }

    [Fact]
    public async Task ReplacedBack_FailingLater_KeepsItsEntry()
    {
        using var disk = new Disk();
        var run = await VisitedAsync(disk, "one", "two");
        disk.Hang("one");
        disk.Remove("one");

        run.Do(n => n.Back());
        await disk.WaitForReaderAsync();
        await run.OpenAsync(@"Q:\three");
        await disk.AnswerAndFinishAsync();
        run.Do(_ => { });
        disk.Remove("nothing");

        Assert.Empty(run.Panel.Errors);
        Assert.Equal(@"Q:\two", await AfterAsync(run, n => n.Back()));
        Assert.Equal(@"Q:\one", await AfterAsync(run, n => n.Back()));
    }

    [Fact]
    public async Task Up_EntersTheHistory_AndDoesNothingInTheRoot()
    {
        using var disk = new Disk();
        var run = await VisitedAsync(disk, "one");

        Assert.Equal(@"Q:\", await AfterAsync(run, n => n.Up()));
        Assert.Equal("one", run.Panel.Selected);
        int reads = disk.Reads;
        run.Do(n => n.Up());
        Assert.False(run.IsBusy);
        Assert.Equal(reads, disk.Reads);

        Assert.Equal(@"Q:\one", await AfterAsync(run, n => n.Back()));
    }

    [Fact]
    public async Task Refresh_DuringANavigation_DoesNotInterruptIt()
    {
        using var disk = new Disk();
        var run = await VisitedAsync(disk, "one");
        disk.Hang("slow");
        run.Do(n => n.Navigate(@"Q:\slow"));
        await disk.WaitForReaderAsync();
        int reads = disk.Reads;

        run.Do(n => n.Refresh());
        Assert.True(run.IsNavigating);
        Assert.Equal(reads, disk.Reads);
        disk.Answer();
        await run.SettleAsync(() => !run.IsBusy);

        Assert.Equal([@"Q:\one", @"Q:\slow"], run.Panel.Shown);
    }

    [Fact]
    public async Task Refresh_KeepsTheCursorMovedWhileReading()
    {
        using var disk = new Disk { Files = ["a.txt", "b.txt"] };
        var run = await VisitedAsync(disk, "one");
        run.Panel.Selected = "a.txt";
        disk.Hang("one");

        run.Do(n => n.Refresh());
        await disk.WaitForReaderAsync();
        run.Panel.Selected = "b.txt";
        disk.Files = ["a.txt", "b.txt", "new.txt"];
        disk.Answer();
        await run.SettleAsync(() => run.Panel.Names.Contains("new.txt"));

        Assert.Equal("b.txt", run.Panel.Selected);
    }

    [Fact]
    public async Task FailedRefresh_KeepsTheListWithoutADialog()
    {
        using var disk = new Disk();
        var run = await VisitedAsync(disk, "one");
        disk.FailOnce = true;

        run.Do(n => n.Refresh());
        await run.SettleAsync(() => !run.IsBusy);

        Assert.StartsWith("Не вдалося оновити", run.Panel.Status);
        Assert.Equal(["..", "a.txt"], run.Panel.Names);
        Assert.Empty(run.Panel.Errors);
    }

    [Fact]
    public async Task HiddenEntries_FollowTheOptionAtEachReading()
    {
        using var disk = new Disk { Files = ["a.txt", "hidden.sys"] };
        var options = new PanelOptions();
        var run = new Run(false, disk, options: options);
        await run.OpenAsync(@"Q:\one");
        Assert.Equal(["..", "a.txt"], run.Panel.Names);

        options.ShowHidden = true;
        run.Do(n => n.Refresh());
        await run.SettleAsync(() => !run.IsBusy);

        Assert.Equal(["..", "a.txt", "hidden.sys"], run.Panel.Names);
    }
}
