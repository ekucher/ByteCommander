namespace ByteCommander.Services;

/// <summary>
/// Архіви, завантажені з серверів, щоб показати в панелі: повторно не завантажуються, поки не змінились,
/// а покинуті видаляються. Екземпляр використовується з UI-потоку; видалення йде у фоні.
/// </summary>
public sealed class DownloadedArchives(TimeSpan keep)
{
    sealed record Copy(string Origin, string LocalPath, long Size, DateTime Modified)
    {
        public DateTime LastUsed { get; set; }
    }

    readonly Dictionary<string, Copy> copies = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string directory, string origin, string localPath, long size, DateTime modified, DateTime now) =>
        copies[directory] = new Copy(origin, localPath, size, modified) { LastUsed = now };

    /// <summary>Наявна копія того самого файлу; null — треба завантажити.</summary>
    public string? Find(string origin, long size, DateTime modified, DateTime now)
    {
        var copy = copies.Values.FirstOrDefault(c => c.Origin == origin && c.Size == size && c.Modified == modified
                                                     && File.Exists(c.LocalPath));
        if (copy == null) return null;
        copy.LastUsed = now;
        return copy.LocalPath;
    }

    /// <summary>Шлях на сервері для архіву з цього тимчасового каталогу.</summary>
    public string? OriginOf(string directory) => copies.GetValueOrDefault(directory)?.Origin;

    /// <summary>Видаляє копії, яких ніхто не показує довше за відведений час.</summary>
    /// <param name="shown">Шляхи, відкриті зараз у вкладках панелей.</param>
    public Task Sweep(IReadOnlyCollection<string> shown, DateTime now)
    {
        var stale = new List<string>();
        foreach (var (directory, copy) in copies)
            if (shown.Any(p => p.StartsWith(directory + @"\", StringComparison.OrdinalIgnoreCase))) copy.LastUsed = now;
            else if (now - copy.LastUsed >= keep) stale.Add(directory);
        foreach (var directory in stale) copies.Remove(directory);
        return stale.Count == 0 ? Task.CompletedTask : Task.Run(() => stale.ForEach(ArchiveTemp.Delete));
    }
}
