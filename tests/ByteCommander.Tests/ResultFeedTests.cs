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
}
