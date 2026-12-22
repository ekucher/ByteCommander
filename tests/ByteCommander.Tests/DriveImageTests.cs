using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ByteCommander.Controls;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Іконка диска: стандартна одразу, власна з фону — лише якщо показано той самий диск.</summary>
public sealed class DriveImageTests
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>Черга сповіщень замість диспетчера: тест сам вирішує, коли їх виконати.</summary>
    sealed class ManualContext : SynchronizationContext
    {
        readonly BlockingCollection<Action> posted = [];
        public override void Post(SendOrPostCallback d, object? state) => posted.Add(() => d(state));

        public void RunNext()
        {
            Assert.True(posted.TryTake(out var action, Limit));
            action();
        }
    }

    static void OnSta(Action<ManualContext> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var context = new ManualContext();
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                test(context);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    static ImageSource Picture()
    {
        var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4);
        image.Freeze();
        return image;
    }

    [Fact]
    public void StockIconFirst_ThenTheDrivesOwn() => OnSta(context =>
    {
        var own = Picture();
        using var release = new ManualResetEventSlim();
        var loader = new OwnIconLoader(_ => release.Wait(Limit) ? own : null);
        var image = new Image();

        DriveImage.Show(image, @"Q:\", DriveType.Fixed, loader);
        Assert.NotNull(image.Source);
        Assert.Same(ShellIcons.GetDrive(DriveType.Fixed), image.Source);

        release.Set();
        context.RunNext();
        Assert.Same(own, image.Source);
    });

    [Fact]
    public void AnswerOfThePreviousDrive_IsIgnored() => OnSta(context =>
    {
        ImageSource first = Picture(), second = Picture();
        using var release = new ManualResetEventSlim();
        var loader = new OwnIconLoader(root => !release.Wait(Limit) ? null : root == @"Q:\" ? first : second);
        var image = new Image();
        DriveImage.Show(image, @"Q:\", DriveType.Fixed, loader);
        DriveImage.Show(image, @"R:\", DriveType.Removable, loader);
        release.Set();

        // Порядок відповідей залежить від того, чи встиг потік узяти перший запит; підсумок — ні.
        context.RunNext();
        Assert.NotSame(first, image.Source);
        context.RunNext();
        Assert.Same(second, image.Source);

        DriveImage.Show(image, @"\\server\share", DriveType.Network, loader);
        Assert.Same(ShellIcons.GetDrive(DriveType.Network), image.Source);
        DriveImage.Clear(image);
        Assert.Null(image.Source);
    });

    [Theory]
    [InlineData(@"\\server\share\dir", DriveType.Network)]
    [InlineData("", DriveType.Unknown)]
    public void TypeOf_PathsWithoutALocalDrive(string path, DriveType expected) => Assert.Equal(expected, Drives.TypeOf(path));
}
