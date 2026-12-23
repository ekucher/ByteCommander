namespace ByteCommander.Core.Vfs;

/// <summary>
/// Запис каталогу. <see cref="IsDirectory"/> посилання описує його ціль; <see cref="Size"/> і <see cref="ModifiedUtc"/> —
/// ціль, а якщо джерело її не опитує (локальний диск) — саме посилання. Невідомий час — <c>default</c>.
/// </summary>
public sealed record VfsEntry(string Name, bool IsDirectory, long Size, DateTime ModifiedUtc, bool IsLink)
{
    /// <summary>Атрибути файлу Windows; 0 — джерело їх не має (сервери).</summary>
    public FileAttributes Attributes { get; init; }
}

/// <summary>
/// Читання з джерела файлів — локального чи віддаленого (ADR-0028). Шляхи — повні, у власному записі джерела: на сервері
/// від «/», локально — як у системі. Помилки — <see cref="IOException"/>, а немає доступу до локального файлу —
/// <see cref="UnauthorizedAccessException"/>; скасування — <see cref="OperationCanceledException"/>.
/// </summary>
public interface IFileReader
{
    /// <summary>Вміст одного каталогу без «.» і «..»; каталог, який не вдалося прочитати, — виняток, а не порожній перелік.</summary>
    Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct);

    /// <summary>Відомості про файл чи каталог; null — такого немає.</summary>
    Task<VfsEntry?> StatAsync(string path, CancellationToken ct);

    Task DownloadAsync(string path, Stream destination, CancellationToken ct);
}

/// <summary>
/// Віддалене джерело файлів (ADR-0001): один екземпляр — одне з’єднання, виклики по черзі.
/// Шляхи — абсолютні шляхи на сервері з «/». Помилки — <see cref="IOException"/>, а коли це не відповідь сервера, а збій
/// зв’язку з ним, — <see cref="ConnectionLostException"/>.
/// </summary>
public interface IFileProvider : IFileReader, IDisposable
{
    bool IsConnected { get; }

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
