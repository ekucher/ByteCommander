using System.Diagnostics;
using ByteCommander.Core.Operations;

namespace ByteCommander.Core.Tests;

public sealed class TransferControlTests
{
    static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pause_holds_until_resumed(bool asynchronous)
    {
        var control = new TransferControl { Paused = true };
        var waiting = Task.Run(async () =>
        {
            if (asynchronous) await control.WaitAsync(default);
            else control.Wait(default);
        });
        await Task.Delay(150);
        Assert.False(waiting.IsCompleted);

        control.Paused = false;

        await waiting.WaitAsync(Long);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Paused_transfer_can_be_canceled(bool asynchronous)
    {
        var control = new TransferControl { Paused = true };
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(async () =>
        {
            if (asynchronous) await control.WaitAsync(cts.Token);
            else control.Wait(cts.Token);
        })).WaitAsync(Long);
    }

    [Fact]
    public async Task Speed_limit_is_shared_by_threads()
    {
        var control = new TransferControl { BytesPerSecond = 1_000_000 };
        var watch = Stopwatch.StartNew();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 5; i++)
            {
                control.Spend(50_000);
                control.Wait(default);
            }
        }))).WaitAsync(Long);

        // 1 МБ за 1 МБ/с; запас таймера — до 0,1 с.
        Assert.True(watch.Elapsed > TimeSpan.FromSeconds(0.8), $"минуло {watch.Elapsed}");
    }

    [Fact]
    public async Task Removing_the_limit_releases_a_waiting_transfer()
    {
        var control = new TransferControl { BytesPerSecond = 10 };
        control.Spend(1_000_000);
        var waiting = Task.Run(() => control.Wait(default));

        control.BytesPerSecond = 0;

        await waiting.WaitAsync(Long);
    }

    [Fact]
    public void Chunks_shrink_with_the_limit_and_threads_are_clamped()
    {
        var control = new TransferControl();
        Assert.Equal(1 << 20, control.Chunk(1 << 20));
        control.BytesPerSecond = 800_000;
        Assert.Equal(100_000, control.Chunk(1 << 20));
        control.BytesPerSecond = 1;
        Assert.Equal((4096, 100), (control.Chunk(1 << 20), control.Chunk(100)));

        control.Threads = 0;
        Assert.Equal(1, control.Threads);
        control.Threads = 1000;
        Assert.Equal(TransferControl.MaxThreads, control.Threads);
    }
}

public sealed class TransferPoolTests
{
    static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    [Fact]
    public void Runs_as_many_jobs_at_once_as_allowed()
    {
        using var pool = new TransferPool(new TransferControl { Threads = 3 }, default);
        using var together = new Barrier(3);
        int running = 0, most = 0, done = 0;

        pool.Run(() =>
        {
            for (int i = 0; i < 9; i++)
            {
                Assert.True(pool.WaitSlot());
                pool.Start("f" + i, () =>
                {
                    int now = Interlocked.Increment(ref running);
                    lock (together) most = Math.Max(most, now);
                    Assert.True(together.SignalAndWait(Long));
                    Interlocked.Decrement(ref running);
                    Interlocked.Increment(ref done);
                });
            }
        });

        Assert.Equal((3, 9, 0), (most, done, pool.Active));
    }

    [Fact]
    public void Single_thread_waits_for_everything_started_before()
    {
        var control = new TransferControl { Threads = 2 };
        using var pool = new TransferPool(control, default);
        bool finished = false;
        pool.Run(() =>
        {
            Assert.True(pool.WaitSlot());
            pool.Start("A", () => { Thread.Sleep(100); finished = true; });
            Assert.True(pool.IsBusy("a"));
            control.Threads = 1;
            Assert.False(pool.WaitSlot());
            Assert.True(finished);
        });
    }

    [Fact]
    public void Failure_of_a_job_stops_the_others_and_is_reported_itself()
    {
        using var pool = new TransferPool(new TransferControl { Threads = 2 }, default);
        bool stopped = false;

        var error = Assert.Throws<InvalidOperationException>(() => pool.Run(() =>
        {
            pool.WaitSlot();
            pool.Start("a", () => stopped = pool.Token.WaitHandle.WaitOne(Long));
            pool.WaitSlot();
            pool.Start("b", () => throw new InvalidOperationException("збій"));
            pool.Drain();
        }));

        Assert.Equal("збій", error.Message);
        Assert.True(stopped);
    }
}
