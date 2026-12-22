using System.Diagnostics;

namespace ByteCommander.Services;

/// <summary>
/// Спостерігач за вмістом одного каталогу (типово без підкаталогів). Подія <see cref="Changed"/> надходить із потоку пулу.
/// Каталог відкривається й закривається у фоні, тож повільний диск не затримує викликача.
/// Шляхи, що не підтримують спостереження (мережеві/віртуальні) або не існують, мовчки ігноруються.
/// </summary>
/// <param name="open">Відкриває каталог і викликає передану дію на кожну зміну; типово — <see cref="FileSystemWatcher"/>.</param>
/// <param name="slowOpen">Після довшого відкриття зміни вважаються можливими й без перевірки; типово 1 с.</param>
public sealed class DirectoryWatcher(bool recursive = false, Func<string, Action, IDisposable>? open = null, TimeSpan? slowOpen = null) : IDisposable
{
    /// <summary>Запас на грубий годинник файлової системи (FAT — 2 с).</summary>
    static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(2);

    readonly TimeSpan slowOpen = slowOpen ?? TimeSpan.FromSeconds(1);
    readonly Func<string, Action, IDisposable> open = open ?? ((path, changed) => Open(path, changed, recursive));
    Session? current;

    /// <summary>У спостережуваному каталозі щось створено, видалено, змінено чи перейменовано (потік пулу).</summary>
    public event Action? Changed;

    /// <summary>
    /// Починає стежити за каталогом замість попереднього й одразу повертається. Події попереднього каталогу відтоді
    /// відкидаються. Якщо каталог міг змінитися, доки спостереження запускалося, <see cref="Changed"/> надійде один раз.
    /// </summary>
    public void Watch(string path)
    {
        var session = new Session();
        Replace(session);
        var since = DateTime.UtcNow;
        var elapsed = Stopwatch.StartNew();
        // Кожен запуск окремо: завислий диск не затримує спостереження за наступним каталогом.
        Task.Run(() => Start(session, path, since, elapsed));
    }

    /// <summary>Припиняє спостереження; <see cref="Watch"/> може почати нове.</summary>
    public void Dispose() => Replace(null);

    void Replace(Session? next)
    {
        if (Interlocked.Exchange(ref current, next) is { } old) Task.Run(old.Stop);
    }

    void Start(Session session, string path, DateTime since, Stopwatch elapsed)
    {
        if (!IsCurrent(session)) return;
        try
        {
            session.Attach(open(path, () => Raise(session)));
            if (recursive || elapsed.Elapsed > slowOpen || ChangedSince(path, since)) Raise(session);
        }
        catch
        {
            // мережеві/віртуальні шляхи можуть не підтримувати спостереження
        }
    }

    bool IsCurrent(Session session) => ReferenceEquals(Volatile.Read(ref current), session);

    void Raise(Session session)
    {
        if (IsCurrent(session)) Changed?.Invoke();
    }

    /// <summary>
    /// Чи створювали, видаляли або записували щось у самому каталозі після <paramref name="since"/>. Дати з майбутнього
    /// не враховуються. За мережею записи не перелічуються: видно лише створення й видалення.
    /// </summary>
    internal static bool ChangedSince(string path, DateTime since)
    {
        DateTime from = since - ClockTolerance, to = DateTime.UtcNow + ClockTolerance;
        bool Recent(FileSystemInfo e) => e.LastWriteTimeUtc is var time && time >= from && time <= to;

        var directory = new DirectoryInfo(path);
        return Recent(directory) || (!NetworkPath.IsNetwork(path) && directory.EnumerateFileSystemInfos().Any(Recent));
    }

    static FileSystemWatcher Open(string path, Action changed, bool recursive)
    {
        var w = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = recursive,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size |
                           NotifyFilters.LastWrite | NotifyFilters.Attributes,
        };
        try
        {
            w.Created += (_, _) => changed();
            w.Deleted += (_, _) => changed();
            w.Changed += (_, _) => changed();
            w.Renamed += (_, _) => changed();
            // У дереві подій буває багато: переповнення буфера теж означає зміну.
            if (recursive) w.Error += (_, _) => changed();
            w.EnableRaisingEvents = true;
            return w;
        }
        catch
        {
            w.Dispose();
            throw;
        }
    }

    /// <summary>Одне спостереження. Зупинене до завершення запуску звільняє каталог, щойно той відкриється.</summary>
    sealed class Session
    {
        readonly object gate = new();
        IDisposable? handle;
        bool stopped;

        public void Attach(IDisposable opened)
        {
            lock (gate)
            {
                if (!stopped)
                {
                    handle = opened;
                    return;
                }
            }
            opened.Dispose();
        }

        public void Stop()
        {
            IDisposable? opened;
            lock (gate)
            {
                stopped = true;
                (opened, handle) = (handle, null);
            }
            opened?.Dispose();
        }
    }
}
