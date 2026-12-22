using ByteCommander.Controls;
using ByteCommander.Models;

namespace ByteCommander.Tests;

/// <summary>Підрахунок розмірів каталогів у панелі: скасування й оновлення списку під час підрахунку.</summary>
public sealed class FolderSizesTests
{
    static FileItem Folder() => new() { Name = "d", FullPath = @"C:\x\d", IsDirectory = true };

    [Fact]
    public async Task Refresh_DuringTheCount_ResultGoesToTheNewItem()
    {
        using var answer = new ManualResetEventSlim();
        var finished = new TaskCompletionSource();
        List<FileItem> shown = [Folder()];
        using var sizes = new FolderSizes(() => shown, finished.SetResult, (_, _) => { answer.Wait(TimeSpan.FromSeconds(10)); return 42; });

        sizes.Start(shown[0]);
        shown = [Folder()];
        sizes.Reattach();
        Assert.True(shown[0].IsSizeCalculating);
        answer.Set();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(42, shown[0].DirSize);
        Assert.False(shown[0].IsSizeCalculating);
    }

    [Fact]
    public async Task Cancel_StopsTheScanAndAllowsANewOne()
    {
        var stopped = new TaskCompletionSource();
        var finished = new TaskCompletionSource();
        using var started = new ManualResetEventSlim();
        int calls = 0;
        List<FileItem> shown = [Folder()];
        using var sizes = new FolderSizes(() => shown, finished.SetResult, (_, ct) =>
        {
            if (Interlocked.Increment(ref calls) > 1) return 7;
            started.Set();
            if (SpinWait.SpinUntil(() => ct.IsCancellationRequested, TimeSpan.FromSeconds(10))) stopped.SetResult();
            ct.ThrowIfCancellationRequested();
            return 1;
        });
        Assert.False(sizes.Cancel());

        sizes.Start(shown[0]);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(sizes.Cancel());
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(shown[0].IsSizeCalculating);
        Assert.Null(shown[0].DirSize);

        sizes.Start(shown[0]);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(7, shown[0].DirSize);
    }
}
