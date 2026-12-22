using ByteCommander.Core.Archives;
using ByteCommander.Models;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Вміст каталогу Windows: читання переліку (<see cref="Read"/>, не в UI-потоці) і побудова записів панелі з нього
/// (<see cref="Items"/>, в UI-потоці, бо бере іконки). Панель поєднує їх через <see cref="FolderBrowser"/>. Тимчасовий адаптер
/// до майбутнього Vfs.Local (G5): після появи провайдера завантаження переходить на нього.
/// </summary>
public static class DirectoryListing
{
    /// <summary>
    /// Каталог або архів одним синхронним викликом: чекає диск, тож не для UI-потоку.
    /// Шляхи записів — точні (ExactPath) для імен з крапкою/пробілом у кінці.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">Каталог не існує.</exception>
    public static List<FileItem> Load(string path, bool showHidden, ArchiveSession? archives = null) =>
        archives != null && LocalPaths.TrySplitArchive(path, out var archive, out var inner)
            ? ArchiveListing.Read(archives, archive, inner)()
            : Items(path, Read(path), showHidden, ownIcons: !Drives.IsNetwork(path));

    /// <summary>Перелік каталогу або шар сервера («\\nas»). Чекає диск чи мережу.</summary>
    /// <exception cref="DirectoryNotFoundException">Каталог не існує.</exception>
    public static IReadOnlyList<DirectoryEntry> Read(string path)
    {
        if (UncPath.ServerOf(path) is { } server)
            return NetworkShares.Enumerate(server)
                .Select(s => new DirectoryEntry(s.Name, $@"\\{server}\{s.Name}", IsDirectory: true, ShareType: s.Type))
                .ToList();

        var di = new DirectoryInfo(path);
        // На мережі відсутність каталогу не відрізнити від потреби увійти, тож там лишається помилка самого читання.
        if (!Drives.IsNetwork(path) && !di.Exists) throw new DirectoryNotFoundException("Каталог не існує.");

        // Перевірка доступу (EnumerationOptions.IgnoreInaccessible приховав би помилку для самого каталогу).
        using (var probe = Directory.EnumerateFileSystemEntries(path).GetEnumerator()) probe.MoveNext();

        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        return di.EnumerateFileSystemInfos("*", opts).Select(fsi =>
        {
            bool isDir = (fsi.Attributes & FileAttributes.Directory) != 0;
            return new DirectoryEntry(fsi.Name, ExactPath.Exact(fsi.FullName), isDir, isDir ? 0 : ((FileInfo)fsi).Length,
                fsi.LastWriteTime, fsi.Attributes);
        }).ToList();
    }

    /// <summary>Записи панелі: «..» (крім кореня), далі перелік без прихованих і системних, якщо <paramref name="showHidden"/> = false.</summary>
    /// <param name="ownIcons">
    /// Власні іконки .exe, .lnk тощо; для мережі — false: вони читали б файл із сервера в UI-потоці.
    /// </param>
    public static List<FileItem> Items(string path, IReadOnlyList<DirectoryEntry> entries, bool showHidden, bool ownIcons)
    {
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
                Icon = ownIcons ? ShellIcons.Get(e.FullPath, e.IsDirectory)
                    : ShellIcons.Get(e.IsDirectory ? "" : "x" + SharedIconExtension(e.Name), e.IsDirectory),
            });
        }
        return result;
    }

    static string SharedIconExtension(string name)
    {
        var ext = Path.GetExtension(name);
        return ShellIcons.IsPerFile(ext) ? "" : ext;
    }
}
