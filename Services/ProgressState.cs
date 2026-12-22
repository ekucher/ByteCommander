using System.Collections.ObjectModel;
using ByteCommander.Core.Operations;

namespace ByteCommander.Services;

/// <summary>Стан операції; пишуть робочі потоки, читає UI-таймер.</summary>
public sealed class ProgressState
{
    public long TotalBytes;
    public long DoneBytes;
    public int TotalFiles;
    public int DoneFiles;
    /// <summary>Справді передані цією операцією байти: без пропущених і тих, що вже були до продовження.</summary>
    internal long MovedBytes;
    /// <summary>Скільки недопереданих файлів залишено для продовження.</summary>
    internal int KeptPartials;
    public volatile string Phase = "";
    public volatile string Current = "";
    /// <summary>Копіювання чи переміщення: діють обмеження швидкості й кількість потоків.</summary>
    internal volatile bool IsTransfer;

    public TransferControl Control { get; } = new();

    /// <summary>Частина файлу без окремого обліку (архіви, контрольні суми).</summary>
    public void Moved(int bytes)
    {
        Interlocked.Add(ref DoneBytes, bytes);
        Interlocked.Add(ref MovedBytes, bytes);
    }
}

/// <summary>
/// Внесок одного файлу в загальний прогрес. Після повтору чи збою загальний лічильник виправляється лише на частку
/// цього файлу, бо поруч передаються інші.
/// </summary>
sealed class FileProgress(ProgressState st, long expected)
{
    long position, reported;
    int stage, stages = 1;

    /// <summary>Файл проходить кілька етапів (сервер — цей ПК — інший сервер).</summary>
    public void Stage(int number, int count)
    {
        (stage, stages) = (number, count);
        Reset(0);
    }

    /// <summary>Передавання починається з цього місця файлу.</summary>
    public void Reset(long from)
    {
        position = from;
        Report();
    }

    public void Moved(int bytes)
    {
        position += bytes;
        Interlocked.Add(ref st.MovedBytes, Report());
    }

    /// <summary>Файл оброблено (вдало чи ні): його частка врахована повністю.</summary>
    public void Finish()
    {
        Interlocked.Add(ref st.DoneBytes, expected - reported);
        reported = expected;
        Interlocked.Increment(ref st.DoneFiles);
    }

    long Report()
    {
        long now = stage * expected / stages + position / stages, delta = now - reported;
        reported = now;
        Interlocked.Add(ref st.DoneBytes, delta);
        return delta;
    }
}

/// <summary>Помилки операції; додавати можна з кількох потоків.</summary>
public sealed class ErrorLog : Collection<string>
{
    protected override void InsertItem(int index, string item)
    {
        lock (Items) base.InsertItem(Count, item);
    }

    public void AddRange(IEnumerable<string> items)
    {
        foreach (var item in items) Add(item);
    }
}

/// <summary>
/// Завершення каталогу (час, іменовані потоки, видалення джерела) після всього вмісту, хоч у якому потоці він
/// закінчився. Лічильник починається з одиниці — її тримає обхід, поки перелічує вміст.
/// </summary>
/// <typeparam name="T">Те, чим користується потік, що завершує (з’єднання).</typeparam>
sealed class DirectoryEnd<T>
{
    readonly DirectoryEnd<T>? parent;
    readonly Func<T, bool, bool> finish;
    int left = 1;
    volatile bool ok = true;

    /// <param name="finish">Отримує, чи вдався весь вміст; повертає, чи вдався каталог.</param>
    public DirectoryEnd(DirectoryEnd<T>? parent, Func<T, bool, bool> finish)
    {
        this.parent = parent;
        this.finish = finish;
        parent?.Add();
    }

    public void Add() => Interlocked.Increment(ref left);

    /// <summary>Елемент, який навіть не почали, не вдався.</summary>
    public void Fail() => ok = false;

    public void Done(T context, bool success)
    {
        if (!success) ok = false;
        if (Interlocked.Decrement(ref left) == 0)
        {
            bool all = finish(context, ok);
            parent?.Done(context, all);
        }
    }
}
