using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Спостерігач каталогу на реальній ФС у тимчасовому каталозі.</summary>
public sealed class DirectoryWatcherTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "bc-watch-" + Guid.NewGuid().ToString("N"));

    public DirectoryWatcherTests()
    {
        Directory.CreateDirectory(dir);
        // Щойно створений каталог дав би стартову подію ще до дій тесту.
        Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow.AddDays(-1));
    }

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

    static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>Підмінне відкриття каталогу: тест сам вирішує, коли воно завершиться і коли надійде подія.</summary>
    sealed class FakeOpen
    {
        public sealed class Handle(Action raise) : IDisposable
        {
            public readonly ManualResetEventSlim Release = new(), Disposed = new();
            public void Raise() => raise();
            public void Dispose() => Disposed.Set();
        }

        readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<Handle>> handles = new();

        TaskCompletionSource<Handle> Slot(string path) => handles.GetOrAdd(path, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

        public IDisposable Open(string path, Action raise)
        {
            var handle = new Handle(raise);
            Slot(path).SetResult(handle);
            // Watch, що чекає відкриття, не дав би тесту дійти до Release: тоді каталог не відкриється й тест упаде.
            if (!handle.Release.Wait(Limit)) throw new TimeoutException("Відкриття каталогу не відпустили.");
            return handle;
        }

        /// <summary>Чекає, доки спостерігач почне відкривати каталог.</summary>
        public Task<Handle> Opened(string path) => Slot(path).Task.WaitAsync(Limit);
    }

    string OldFolder(string name)
    {
        var path = Directory.CreateDirectory(Path.Combine(dir, name)).FullName;
        Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
        return path;
    }

    [Fact]
    public async Task LastWatchWins_EvenWhenTheEarlierFolderOpensLater()
    {
        string first = OldFolder("first"), second = OldFolder("second");
        var fake = new FakeOpen();
        int raised = 0;
        using var w = new DirectoryWatcher(open: fake.Open);
        w.Changed += () => Interlocked.Increment(ref raised);

        w.Watch(first); // повертається, хоч каталог ще відкривається
        var slow = await fake.Opened(first);
        w.Watch(second); // завислий перший не затримує другого
        var active = await fake.Opened(second);
        slow.Release.Set();

        Assert.True(slow.Disposed.Wait(Limit));
        slow.Raise();
        Assert.Equal(0, raised);
        active.Raise();
        Assert.Equal(1, raised);
        Assert.False(active.Disposed.IsSet);
        active.Release.Set();
    }

    [Fact]
    public async Task Dispose_ReleasesTheFolder_ThatIsStillOpening_AndWatchCanStartAgain()
    {
        string first = OldFolder("first"), second = OldFolder("second");
        var fake = new FakeOpen();
        int raised = 0;
        var w = new DirectoryWatcher(open: fake.Open);
        w.Changed += () => Interlocked.Increment(ref raised);

        w.Watch(first);
        var opening = await fake.Opened(first);
        w.Dispose();
        opening.Raise();
        opening.Release.Set();
        Assert.True(opening.Disposed.Wait(Limit));
        Assert.Equal(0, raised);

        w.Watch(second);
        var again = await fake.Opened(second);
        again.Raise();
        Assert.Equal(1, raised);
        again.Release.Set();
        w.Dispose();
        Assert.True(again.Disposed.Wait(Limit));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RealWatcher_KeepsReporting_AfterTheStartNotification(bool recursive)
    {
        var target = recursive ? Directory.CreateDirectory(Path.Combine(dir, "sub")).FullName : dir;
        using var raised = new AutoResetEvent(false);
        // Нульовий поріг: стартова подія надходить завжди, тож за нею видно, що спостереження вже почалося.
        using var w = new DirectoryWatcher(recursive, slowOpen: TimeSpan.Zero);
        w.Changed += () => raised.Set();
        w.Watch(dir);
        Assert.True(raised.WaitOne(Limit));

        File.WriteAllText(Path.Combine(target, "a.txt"), "x");

        Assert.True(raised.WaitOne(Limit));
    }

    [Fact]
    public async Task SlowOpen_IsReported_EvenWhenNothingLooksChanged()
    {
        var folder = OldFolder("slow");
        Assert.False(DirectoryWatcher.ChangedSince(folder, DateTime.UtcNow));
        var fake = new FakeOpen();
        using var raised = new ManualResetEventSlim();
        using var w = new DirectoryWatcher(open: fake.Open, slowOpen: TimeSpan.Zero);
        w.Changed += raised.Set;

        w.Watch(folder);
        var opening = await fake.Opened(folder);
        Assert.False(raised.IsSet);
        opening.Release.Set();

        Assert.True(raised.Wait(Limit));
    }

    [Theory]
    [InlineData(-24, false)]
    [InlineData(0, true)]
    [InlineData(24, false)]
    public void ChangedSince_CountsRecentTimes_OfTheFolderAndItsEntries_ButNotFutureOnes(int hours, bool expected)
    {
        var now = DateTime.UtcNow;
        var self = OldFolder("self");
        Directory.SetLastWriteTimeUtc(self, now.AddHours(hours));
        var parent = OldFolder("parent");
        var file = Path.Combine(parent, "a.txt");
        File.WriteAllText(file, "x");
        File.SetLastWriteTimeUtc(file, now.AddHours(hours));
        Directory.SetLastWriteTimeUtc(parent, now.AddDays(-1));

        Assert.Equal(expected, DirectoryWatcher.ChangedSince(self, now));
        Assert.Equal(expected, DirectoryWatcher.ChangedSince(parent, now));
    }

    [Fact]
    public async Task ChangeWhileTheFolderIsOpening_IsReported()
    {
        var folder = OldFolder("gap");
        var fake = new FakeOpen();
        using var raised = new ManualResetEventSlim();
        using var w = new DirectoryWatcher(open: fake.Open);
        w.Changed += raised.Set;

        w.Watch(folder);
        var opening = await fake.Opened(folder);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "x");
        Assert.False(raised.IsSet);
        opening.Release.Set();

        Assert.True(raised.Wait(Limit));
    }
}
