using System.Collections.Concurrent;

namespace ByteCommander.Dialogs;

/// <summary>Знайдене у фоні на шляху до списку вікна: додає робочий потік, забирає порціями потік інтерфейсу.</summary>
internal sealed class ResultFeed<T>
{
    /// <summary>Стільки список приймає за раз без помітної затримки вікна.</summary>
    public const int Batch = 2000;

    readonly ConcurrentQueue<T> queue = new();

    public void Enqueue(T item) => queue.Enqueue(item);

    public void Clear() => queue.Clear();

    /// <summary>Переносить не більш як <see cref="Batch"/> елементів у порядку знаходження.</summary>
    /// <returns>true — у черзі ще щось є.</returns>
    public bool MoveTo(ICollection<T> list)
    {
        for (int n = 0; n < Batch && queue.TryDequeue(out var item); n++) list.Add(item);
        return !queue.IsEmpty;
    }
}
