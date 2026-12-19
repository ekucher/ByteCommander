using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Спостерігач каталогу на реальній ФС у тимчасовому каталозі.</summary>
public sealed class DirectoryWatcherTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "bc-watch-" + Guid.NewGuid().ToString("N"));

    public DirectoryWatcherTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(dir, true);
        }
        catch (IOException)
        {
            // тимчасовий каталог: залишок не впливає на результат тесту
        }
    }

    [Fact]
    public void CreatingFile_RaisesChanged()
    {
        using var w = new DirectoryWatcher();
        using var raised = new ManualResetEventSlim();
        w.Changed += raised.Set;
        w.Watch(dir);

        File.WriteAllText(Path.Combine(dir, "a.txt"), "x");

        Assert.True(raised.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void MissingPath_DoesNotThrow()
    {
        using var w = new DirectoryWatcher();

        w.Watch(Path.Combine(dir, "немає"));
    }

    [Fact]
    public void AfterDispose_NoEvents()
    {
        var w = new DirectoryWatcher();
        using var raised = new ManualResetEventSlim();
        w.Changed += raised.Set;
        w.Watch(dir);
        w.Dispose();

        File.WriteAllText(Path.Combine(dir, "a.txt"), "x");

        Assert.False(raised.Wait(TimeSpan.FromMilliseconds(700)));
    }

    [Fact]
    public void Recursive_watcher_reports_changes_in_subfolders()
    {
        var sub = Directory.CreateDirectory(Path.Combine(dir, "sub")).FullName;
        using var changed = new ManualResetEventSlim();
        using var w = new DirectoryWatcher(recursive: true);
        w.Changed += changed.Set;
        w.Watch(dir);

        File.WriteAllText(Path.Combine(sub, "a.txt"), "x");

        Assert.True(changed.Wait(TimeSpan.FromSeconds(10)));
    }
}
