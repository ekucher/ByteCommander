namespace ByteCommander.Core.Vfs;

/// <summary>Запис віддаленого каталогу. <see cref="IsDirectory"/> посилання описує його ціль.</summary>
public sealed record VfsEntry(string Name, bool IsDirectory, long Size, DateTime ModifiedUtc, bool IsLink);

/// <summary>
/// Віддалене джерело файлів (ADR-0001): один екземпляр — одне з’єднання, виклики по черзі.
/// Шляхи — абсолютні шляхи на сервері з «/». Помилки — <see cref="IOException"/>.
/// </summary>
public interface IFileProvider : IDisposable
{
    bool IsConnected { get; }

    /// <summary>Вміст каталогу без «.» і «..».</summary>
    Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct);

    /// <summary>Відомості про файл чи каталог; null — такого немає.</summary>
    Task<VfsEntry?> StatAsync(string path, CancellationToken ct);

    Task DownloadAsync(string path, Stream destination, CancellationToken ct);

    /// <summary>Створює або перезаписує файл.</summary>
    Task UploadAsync(Stream source, string path, CancellationToken ct);

    Task CreateDirectoryAsync(string path, CancellationToken ct);

    /// <summary>Видаляє файл або саме посилання (не його ціль).</summary>
    Task DeleteFileAsync(string path, CancellationToken ct);

    /// <summary>Видаляє лише порожній каталог.</summary>
    Task DeleteDirectoryAsync(string path, CancellationToken ct);

    /// <param name="overwrite">Замінити наявний файл призначення (права старого файлу зберігаються, де це можливо).</param>
    Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct);

    /// <summary>Встановлює час зміни; сервер може цього не вміти — тоді нічого не відбувається.</summary>
    Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct);
}
