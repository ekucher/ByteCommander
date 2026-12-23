using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Tests;

/// <summary>Власні іконки файлів: спершу загальна, далі фонове завантаження в одному STA-потоці.</summary>
public sealed class OwnIconTests
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    static ImageSource Image()
    {
        var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4);
        image.Freeze();
        return image;
    }

    static FileItem Item(string path, OwnIconLoader loader, ImageSource? icon = null) =>
        new() { Name = Path.GetFileName(path), FullPath = path, Icon = icon, IconLoader = loader };

    /// <summary>Сигнал про зміну Icon. Без контексту синхронізації подія надходить із потоку завантажувача.</summary>
    static ManualResetEventSlim IconChanged(FileItem item)
    {
        var raised = new ManualResetEventSlim();
        item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FileItem.Icon)) raised.Set(); };
        return raised;
    }

    static T WithoutContext<T>(Func<T> read) => WithContext(null, read);

    static T WithContext<T>(SynchronizationContext? context, Func<T> read)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            return read();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void Icon_IsCommonFirst_ThenOwn_WithNotification()
    {
        ImageSource common = Image(), own = Image();
        using var release = new ManualResetEventSlim();
        var apartment = ApartmentState.Unknown;
        var item = Item(@"Q:\a.exe", new OwnIconLoader(_ =>
        {
            apartment = Thread.CurrentThread.GetApartmentState();
            release.Wait(Limit);
            return own;
        }), common);
        using var raised = IconChanged(item);

        Assert.Same(common, WithoutContext(() => item.Icon));
        Assert.False(raised.IsSet);
        release.Set();

        Assert.True(raised.Wait(Limit));
        Assert.Same(own, item.Icon);
        Assert.Equal(ApartmentState.STA, apartment);
    }

    sealed class RecordingContext : SynchronizationContext
    {
        public readonly BlockingCollection<Action> Posted = [];
        public override void Post(SendOrPostCallback d, object? state) => Posted.Add(() => d(state));
    }

    [Fact]
    public void Notification_IsPostedToTheContextOfTheReader()
    {
        var context = new RecordingContext();
        var item = Item(@"Q:\a.lnk", new OwnIconLoader(_ => Image()));
        using var raised = IconChanged(item);

        WithContext(context, () => item.Icon);

        Assert.True(context.Posted.TryTake(out var notify, Limit));
        Assert.False(raised.IsSet);
        notify();
        Assert.True(raised.IsSet);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedLoad_KeepsCommonIcon_AndIsNotRetried(bool throws)
    {
        var common = Image();
        var loaded = new ConcurrentQueue<string>();
        var loader = new OwnIconLoader(path =>
        {
            loaded.Enqueue(path);
            if (path == @"Q:\good.exe") return Image();
            return throws ? throw new IOException("немає") : null;
        });
        var bad = Item(@"Q:\bad.exe", loader, common);
        var good = Item(@"Q:\good.exe", loader);
        using var badRaised = IconChanged(bad);
        using var goodRaised = IconChanged(good);

        Assert.Same(common, WithoutContext(() => bad.Icon));
        Assert.True(SpinWait.SpinUntil(() => !loaded.IsEmpty, Limit));
        Assert.Same(common, bad.Icon);
        // Потік пережив невдачу й обробив наступний запит, тож невдалий уже завершено.
        WithoutContext(() => good.Icon);
        Assert.True(goodRaised.Wait(Limit));

        Assert.Same(common, bad.Icon);
        Assert.False(badRaised.IsSet);
        Assert.Equal([@"Q:\bad.exe", @"Q:\good.exe"], loaded);
    }

    [Fact]
    public void NewestRequestsGoFirst_AndOverflowDropsTheOldest_WhichCanAskAgain()
    {
        var order = new ConcurrentQueue<string>();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var loader = new OwnIconLoader(path =>
        {
            order.Enqueue(Path.GetFileName(path));
            started.Set();
            release.Wait(Limit);
            return Image();
        }, queueLimit: 2);
        var items = new[] { "0", "1", "2", "3" }.Select(n => Item($@"Q:\{n}.exe", loader)).ToArray();
        var raised = items.Select(IconChanged).ToArray();

        WithoutContext(() => items[0].Icon);
        Assert.True(started.Wait(Limit));
        foreach (var item in items[1..]) WithoutContext(() => item.Icon);
        release.Set();

        Assert.True(raised[2].Wait(Limit));
        Assert.Equal(["0.exe", "3.exe", "2.exe"], order);
        Assert.False(raised[1].IsSet);

        WithoutContext(() => items[1].Icon);
        Assert.True(raised[1].Wait(Limit));
    }

    [Fact]
    public void KnownIcon_IsReturnedAtOnce_AndCacheIsBounded()
    {
        var loads = new ConcurrentQueue<string>();
        var loader = new OwnIconLoader(path =>
        {
            loads.Enqueue(Path.GetFileName(path));
            return Image();
        }, cacheLimit: 1);

        void LoadAndWait(string path)
        {
            var item = Item(path, loader);
            using var raised = IconChanged(item);
            WithoutContext(() => item.Icon);
            Assert.True(raised.Wait(Limit));
        }

        LoadAndWait(@"Q:\a.exe");
        Assert.NotNull(WithoutContext(() => Item(@"Q:\A.EXE", loader).Icon));
        LoadAndWait(@"Q:\b.exe"); // витісняє a.exe
        LoadAndWait(@"Q:\a.exe");

        Assert.Equal(["a.exe", "b.exe", "a.exe"], loads);
    }

    [Fact]
    public void OtherTypes_Folders_AndVirtualFiles_AreNeverLoaded()
    {
        var common = Image();
        var loads = new ConcurrentQueue<string>();
        var loader = new OwnIconLoader(path =>
        {
            loads.Enqueue(path);
            return Image();
        });
        FileItem[] items =
        [
            Item(@"Q:\a.txt", loader, common),
            new() { Name = "dir.exe", FullPath = @"Q:\dir.exe", IsDirectory = true, Icon = common, IconLoader = loader },
            new() { Name = "in.exe", FullPath = @"Q:\a.zip\in.exe", IsArchiveEntry = true, Icon = common, IconLoader = loader },
            new() { Name = "r.exe", FullPath = "sftp://host/r.exe", Icon = common, IconLoader = loader },
        ];

        Assert.All(items, i => Assert.Same(common, WithoutContext(() => i.Icon)));

        var last = Item(@"Q:\last.exe", loader);
        using var raised = IconChanged(last);
        WithoutContext(() => last.Icon);
        Assert.True(raised.Wait(Limit));
        Assert.Equal([@"Q:\last.exe"], loads);
    }

    [Fact]
    public void SharedLoader_ReadsIconOfARealFile_Frozen()
    {
        var item = Item(Path.ChangeExtension(typeof(FileItem).Assembly.Location, ".exe"), OwnIconLoader.Shared);
        Assert.True(File.Exists(item.FullPath));
        using var raised = IconChanged(item);

        // Результату першого звернення не перевіряємо: справжнє завантаження може завершитися ще до повернення з нього.
        WithoutContext(() => item.Icon);

        Assert.True(raised.Wait(Limit));
        Assert.True(item.Icon!.IsFrozen);
    }

    [Theory]
    [InlineData(@"\\server\share\a.exe", true)]
    [InlineData(@"\\?\UNC\server\share\a.exe", true)]
    [InlineData("a.exe", false)]
    public void NetworkPaths_AreRecognisedWithoutTouchingThem(string path, bool network) =>
        Assert.Equal(network, NetworkPath.IsNetwork(path));
}
