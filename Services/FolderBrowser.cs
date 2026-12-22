using System.Collections.Concurrent;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>Запис каталогу Windows або шара сервера, прочитані у фоні.</summary>
public sealed record DirectoryEntry(string Name, string FullPath, bool IsDirectory, long Size = 0, DateTime Modified = default,
    FileAttributes Attributes = default, uint? ShareType = null);

/// <summary>
/// Каталоги Windows (локальні, UNC і підключені мережеві диски) для панелей, так само як <see cref="RemoteBrowser"/> для
/// серверів: перелік читається в пулі потоків (<see cref="FetchAsync"/>), а записи з іконками будуються з пам’яті
/// (<see cref="Items"/>). Прочитані мережеві каталоги лишаються в пам’яті, щоб «назад» показувало їх одразу
/// (<see cref="Load"/>); локальні не зберігаються: їх дешевше перечитати, ніж накопичувати.
/// </summary>
/// <param name="logon">Вхід на шару; лише для мережі. null — без входу.</param>
/// <param name="read">Читання переліку; виконується в пулі потоків.</param>
/// <param name="isFile">Чи шлях веде до файлу; теж у пулі потоків.</param>
/// <param name="isNetwork">Чи лежить шлях за мережею; без звернення до сервера.</param>
public sealed class FolderBrowser(NetworkLogon? logon = null, Func<string, IReadOnlyList<DirectoryEntry>>? read = null,
    Func<string, bool>? isFile = null, Func<string, bool>? isNetwork = null)
{
    readonly Func<string, bool> isNetwork = isNetwork ?? Drives.IsNetwork;
    readonly Func<string, bool> isFile = isFile ?? LocalPaths.FileExists;
    readonly Func<string, IReadOnlyList<DirectoryEntry>> read = read ?? DirectoryListing.Read;
    readonly ConcurrentDictionary<string, IReadOnlyList<DirectoryEntry>> listings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>UNC або підключений мережевий диск; диск і сервер не опитуються.</summary>
    public bool IsNetwork(string path) => isNetwork(path);

    /// <summary>
    /// Читає каталог. Скасування відпускає лише чекання: системний виклик доходить до кінця у фоні.
    /// </summary>
    /// <param name="interactive">Перехід користувача: після помилки входу на шару показати вікно входу.</param>
    public async Task<IReadOnlyList<DirectoryEntry>> FetchAsync(string path, bool interactive, CancellationToken ct)
    {
        path = Key(path);
        if (!isNetwork(path)) return await Run(path, ct);

        IReadOnlyList<DirectoryEntry> entries;
        try
        {
            entries = await Run(path, ct);
        }
        catch (Exception ex) when (interactive && logon != null && ex is not OperationCanceledException)
        {
            if (!await logon.TryAsync(path, ex, ct)) throw;
            entries = await Run(path, ct);
        }
        return listings[path] = entries;
    }

    /// <summary>Шлях із налаштувань може мати кінцевий «\»: читання й показ мають знаходити той самий запис.</summary>
    static string Key(string path) => ExactPath.NormalizeDir(path);

    public Task<bool> IsFileAsync(string path, CancellationToken ct) => Task.Run(() => isFile(path), ct).WaitAsync(ct);

    Task<IReadOnlyList<DirectoryEntry>> Run(string path, CancellationToken ct) => Task.Run(() => read(path), ct).WaitAsync(ct);

    /// <summary>Чи є мережевий каталог у пам’яті.</summary>
    public bool IsLoaded(string path) => listings.ContainsKey(Key(path));

    /// <summary>Уже прочитаний мережевий каталог із пам’яті.</summary>
    /// <exception cref="IOException">Каталог ще не завантажено.</exception>
    public List<FileItem> Load(string path, bool showHidden) =>
        listings.TryGetValue(Key(path), out var entries) ? Items(path, entries, showHidden) : throw new IOException("Каталог ще не завантажено.");

    /// <summary>Записи панелі для прочитаного переліку; диск не читається, крім власних іконок локальних .exe, .lnk тощо.</summary>
    public List<FileItem> Items(string path, IReadOnlyList<DirectoryEntry> entries, bool showHidden) =>
        DirectoryListing.Items(Key(path), entries, showHidden, ownIcons: !isNetwork(path));
}
