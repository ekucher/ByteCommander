using ByteCommander.Dialogs;

namespace ByteCommander.Tests;

/// <summary>Вікно пошуку показує все знайдене, скільки б його не було.</summary>
public sealed class ResultFeedTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2000, 1)]
    [InlineData(2001, 2)]
    [InlineData(7000, 4)]
    public void Everything_arrives_in_order_batch_by_batch(int count, int batches)
    {
        var feed = new ResultFeed<int>();
        for (int i = 0; i < count; i++) feed.Enqueue(i);

        var list = new List<int>();
        int moves = 1;
        while (feed.MoveTo(list))
        {
            Assert.Equal(moves * ResultFeed<int>.Batch, list.Count);
            moves++;
        }

        Assert.Equal(Enumerable.Range(0, count), list);
        Assert.Equal(batches, moves);
    }

    /// <summary>Після завершення пошуку показувалася лише одна порція, решта губилася.</summary>
    [Theory]
    [InlineData(false, 7000)]
    [InlineData(true, 4000)]
    public async Task The_rest_is_shown_after_the_search_until_stopped(bool stop, int shown)
    {
        var feed = new ResultFeed<int>();
        for (int i = 0; i < 7000; i++) feed.Enqueue(i);
        var list = new List<int>();
        using var cts = new CancellationTokenSource();

        await ResultFeed<int>.DrainAsync(() => feed.MoveTo(list), () =>
        {
            if (stop) cts.Cancel();
            return Task.CompletedTask;
        }, cts.Token);

        Assert.Equal(shown, list.Count);
    }
}
