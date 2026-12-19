namespace ByteCommander.Services;

/// <summary>
/// Спостерігач за вмістом одного каталогу (типово без підкаталогів). Подія <see cref="Changed"/> надходить із потоку пулу.
/// Шляхи, що не підтримують спостереження (мережеві/віртуальні) або не існують, мовчки ігноруються.
/// </summary>
public sealed class DirectoryWatcher(bool recursive = false) : IDisposable
{
    FileSystemWatcher? watcher;

    /// <summary>У спостережуваному каталозі щось створено, видалено, змінено чи перейменовано (потік пулу).</summary>
    public event Action? Changed;

    /// <summary>Починає стежити за каталогом, попередньо припинивши стеження за попереднім.</summary>
    public void Watch(string path)
    {
        watcher?.Dispose();
        watcher = null;
        try
        {
            var w = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = recursive,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size |
                               NotifyFilters.LastWrite | NotifyFilters.Attributes,
            };
            void Raise() => Changed?.Invoke();
            w.Created += (_, _) => Raise();
            w.Deleted += (_, _) => Raise();
            w.Changed += (_, _) => Raise();
            w.Renamed += (_, _) => Raise();
            // У дереві подій буває багато: переповнення буфера теж означає зміну.
            if (recursive) w.Error += (_, _) => Raise();
            w.EnableRaisingEvents = true;
            watcher = w;
        }
        catch
        {
            // мережеві/віртуальні шляхи можуть не підтримувати спостереження
        }
    }

    public void Dispose()
    {
        watcher?.Dispose();
        watcher = null;
    }
}
