using System.Collections.Concurrent;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>Запис мережевого каталогу або шара сервера, прочитані у фоні.</summary>
public sealed record NetworkEntry(string Name, string FullPath, bool IsDirectory, long Size = 0, DateTime Modified = default,
    FileAttributes Attributes = default, uint? ShareType = null);

/// <summary>
/// Мережеві каталоги (UNC і підключені мережеві диски) для панелей, так само як <see cref="RemoteBrowser"/> для серверів: перелік спершу
/// читається асинхронно (<see cref="FetchAsync"/>), а панель показує його з пам’яті (<see cref="Load"/>).
/// </summary>
/// <param name="read">Читання переліку з мережі; виконується в пулі потоків.</param>
/// <param name="isFile">Чи шлях веде до файлу; теж у пулі потоків.</param>
/// <param name="isNetwork">Чи лежить шлях за мережею; без звернення до сервера.</param>
public sealed class NetworkBrowser(NetworkLogon logon, Func<string, IReadOnlyList<NetworkEntry>>? read = null,
    Func<string, bool>? isFile = null, Func<string, bool>? isNetwork = null)
{
    readonly Func<string, bool> isNetwork = isNetwork ?? Drives.IsNetwork;
    readonly Func<string, bool> isFile = isFile ?? LocalPaths.FileExists;
    readonly Func<string, IReadOnlyList<NetworkEntry>> read = read ?? Read;
    readonly ConcurrentDictionary<string, IReadOnlyList<NetworkEntry>> listings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Чи читає каталог цей клас, а не звичайне синхронне завантаження.</summary>
    public bool Covers(string path) => isNetwork(path);

    /// <summary>
    /// Читає каталог. Скасування відпускає лише чекання: системний виклик доходить до кінця у фоні.
    /// </summary>
    /// <param name="interactive">Перехід користувача: після помилки входу показати вікно входу.</param>
    public async Task FetchAsync(string path, bool interactive, CancellationToken ct)
    {
        path = Key(path);
        try
        {
            listings[path] = await Run(path, ct);
        }
        catch (Exception ex) when (interactive && ex is not OperationCanceledException)
        {
            if (!await logon.TryAsync(path, ex, ct)) throw;
            listings[path] = await Run(path, ct);
        }
    }

    /// <summary>Шлях із налаштувань може мати кінцевий «\»: читання й показ мають знаходити той самий запис.</summary>
    static string Key(string path) => ExactPath.NormalizeDir(path);

    public Task<bool> IsFileAsync(string path, CancellationToken ct) => Task.Run(() => isFile(path), ct).WaitAsync(ct);

    Task<IReadOnlyList<NetworkEntry>> Run(string path, CancellationToken ct) => Task.Run(() => read(path), ct).WaitAsync(ct);

    /// <summary>Прочитаний каталог: «..», далі записи без прихованих, якщо <paramref name="showHidden"/> = false.</summary>
    /// <exception cref="IOException">Каталог ще не завантажено.</exception>
    public List<FileItem> Load(string path, bool showHidden)
    {
        path = Key(path);
        if (!listings.TryGetValue(path, out var entries)) throw new IOException("Каталог ще не завантажено.");

        var result = new List<FileItem>();
        if ((ExactPath.ParentOf(path) ?? UncPath.ServerRootOf(path)) is { } parent)
            result.Add(new FileItem { Name = "..", FullPath = parent, IsDirectory = true, IsParent = true, Icon = ShellIcons.Get("", true) });

        var shares = entries.Where(e => e.ShareType != null).Select(e => (e.Name, e.ShareType!.Value));
        var visibleShares = UncPath.VisibleShares(shares, showHidden).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (e.ShareType != null ? !visibleShares.Contains(e.Name)
                : !showHidden && (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            result.Add(new FileItem
            {
                Name = e.Name,
                FullPath = e.FullPath,
                IsDirectory = e.IsDirectory,
                Size = e.Size,
                Modified = e.Modified,
                Attributes = e.Attributes,
                // Іконка за розширенням: власна іконка .exe чи .lnk читала б файл із мережі в UI-потоці.
                Icon = ShellIcons.Get(e.IsDirectory ? "" : "x" + NetworkIconExtension(e.Name), e.IsDirectory),
            });
        }
        return result;
    }

    static string NetworkIconExtension(string name)
    {
        var ext = Path.GetExtension(name);
        return ShellIcons.IsPerFile(ext) ? "" : ext;
    }

    static IReadOnlyList<NetworkEntry> Read(string path)
    {
        if (UncPath.ServerOf(path) is { } server)
            return NetworkShares.Enumerate(server)
                .Select(s => new NetworkEntry(s.Name, $@"\\{server}\{s.Name}", IsDirectory: true, ShareType: s.Type))
                .ToList();

        var di = new DirectoryInfo(path);
        // Перевірка доступу (EnumerationOptions.IgnoreInaccessible приховав би помилку для самого каталогу).
        using (var probe = Directory.EnumerateFileSystemEntries(path).GetEnumerator()) probe.MoveNext();

        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        return di.EnumerateFileSystemInfos("*", opts).Select(fsi =>
        {
            bool isDir = (fsi.Attributes & FileAttributes.Directory) != 0;
            return new NetworkEntry(fsi.Name, ExactPath.Exact(fsi.FullName), isDir, isDir ? 0 : ((FileInfo)fsi).Length,
                fsi.LastWriteTime, fsi.Attributes);
        }).ToList();
    }
}
