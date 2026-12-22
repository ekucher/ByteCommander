using System.Windows.Media;

namespace ByteCommander.Platform.Windows;

/// <summary>
/// Власна іконка одного файлу (.exe, .lnk…). Перше звернення до <see cref="Image"/> замовляє її у фоні;
/// <paramref name="changed"/> викликається, коли вона готова, — у контексті потоку, що звернувся.
/// </summary>
public sealed class OwnIcon(string path, Action changed, OwnIconLoader loader)
{
    volatile ImageSource? image;
    volatile bool requested;
    SynchronizationContext? context;

    /// <summary>Готова іконка; null — ще не завантажена або файл не вдалося прочитати (показуйте загальну).</summary>
    public ImageSource? Image
    {
        get
        {
            if (image != null || requested) return image;
            context = SynchronizationContext.Current;
            requested = true;
            // Уже відома іконка — одразу, щоб оновлення панелі не блимало загальною.
            if (loader.Cached(path) is { } known) image = known;
            else loader.Enqueue(path, Complete, Dropped);
            return image;
        }
    }

    /// <summary>Результат завантаження (потік завантажувача). Невдача лишає загальну іконку без повторних спроб.</summary>
    void Complete(ImageSource? loaded)
    {
        if (loaded == null) return;
        image = loaded;
        if (context == null) changed();
        else context.Post(_ => changed(), null);
    }

    /// <summary>Запит витіснили новіші: наступне звернення (рядок знову на екрані) замовить іконку ще раз.</summary>
    void Dropped() => requested = false;
}

/// <summary>
/// Завантажує власні іконки файлів по одній в окремому фоновому STA-потоці (вимога COM-розширень оболонки).
/// Найновіші запити — першими: рядки, які вже прогорнули, не затримують показаних. Черга й кеш обмежені.
/// </summary>
/// <param name="load">Читає іконку з диска; null або виняток — іконки немає.</param>
public sealed class OwnIconLoader(Func<string, ImageSource?> load, int queueLimit = 500, int cacheLimit = 1000)
{
    /// <summary>Спільний завантажувач застосунку. Файли за мережею не читає: для них лишається загальна іконка.</summary>
    // Свідомо статичний стан (черга, кеш, потік): перенесений борг AV-07 з ShellIcons.Cache. Рядки списку (FileItem)
    // створюються без контейнера, а потік і кеш мають бути одні на всі панелі. Увесь стан — під gate.
    public static readonly OwnIconLoader Shared = new(path => NetworkPath.IsNetwork(path) ? null : SmallIcons.OfPath(path));

    readonly object gate = new();
    readonly LinkedList<(string Path, Action<ImageSource?> Complete, Action Dropped)> queue = new();
    readonly Dictionary<string, ImageSource> cache = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<string> cacheOrder = new();
    bool started;

    internal ImageSource? Cached(string path)
    {
        lock (gate) return cache.GetValueOrDefault(path);
    }

    /// <param name="complete">Результат (null — невдача); викликається в потоці завантажувача.</param>
    /// <param name="dropped">Запит витіснено з черги без завантаження.</param>
    internal void Enqueue(string path, Action<ImageSource?> complete, Action dropped)
    {
        lock (gate)
        {
            queue.AddLast((path, complete, dropped));
            if (queue.Count > queueLimit)
            {
                queue.First!.Value.Dropped();
                queue.RemoveFirst();
            }
            if (started)
            {
                Monitor.Pulse(gate);
                return;
            }
            started = true;
        }
        var thread = new Thread(Run) { IsBackground = true, Name = "OwnIcons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    void Run()
    {
        while (true)
        {
            var (path, complete) = Next();
            var image = Cached(path) ?? TryLoad(path);
            if (image != null) Remember(path, image);
            complete(image);
        }
    }

    (string Path, Action<ImageSource?> Complete) Next()
    {
        lock (gate)
        {
            while (queue.Count == 0) Monitor.Wait(gate);
            var newest = queue.Last!.Value;
            queue.RemoveLast();
            return (newest.Path, newest.Complete);
        }
    }

    ImageSource? TryLoad(string path)
    {
        try
        {
            return load(path);
        }
        catch (Exception)
        {
            return null; // недоступний файл чи сторонній обробник значків: лишається загальна іконка
        }
    }

    void Remember(string path, ImageSource image)
    {
        lock (gate)
        {
            if (!cache.TryAdd(path, image)) return;
            cacheOrder.Enqueue(path);
            if (cache.Count > cacheLimit) cache.Remove(cacheOrder.Dequeue());
        }
    }
}
