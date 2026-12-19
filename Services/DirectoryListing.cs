using ByteCommander.Models;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Читання вмісту локального каталогу в список <see cref="FileItem"/>. Тимчасовий адаптер до майбутнього
/// Vfs.Local (G5): після появи провайдера завантаження переходить на нього.
/// </summary>
public static class DirectoryListing
{
    /// <summary>
    /// Завантажує каталог: першим іде «..» (крім кореня диска), далі записи без прихованих/системних,
    /// якщо <paramref name="showHidden"/> = false. Шляхи записів — точні (ExactPath) для імен з крапкою/пробілом у кінці.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">Каталог не існує.</exception>
    public static List<FileItem> Load(string path, bool showHidden, Core.Archives.ArchiveSession? archives = null, RemoteBrowser? remote = null)
    {
        if (remote != null && Core.Vfs.VfsPath.IsRemote(path)) return remote.Load(path, showHidden);

        if (archives != null && LocalPaths.TrySplitArchive(path, out var archive, out var inner))
            return ArchiveListing.Load(archives, archive, inner);

        if (UncPath.ServerOf(path) is { } server) return ShareList.Load(server, showHidden);

        var di = new DirectoryInfo(path);
        // Для UNC справжню помилку (зокрема «потрібен вхід») дасть перевірка доступу нижче, а не Exists.
        if (!di.Exists && UncPath.ShareRootOf(path) is null) throw new DirectoryNotFoundException("Каталог не існує.");

        // Перевірка доступу (EnumerationOptions.IgnoreInaccessible приховав би помилку для самого каталогу).
        using (var probe = Directory.EnumerateFileSystemEntries(path).GetEnumerator()) probe.MoveNext();

        var result = new List<FileItem>();
        if ((di.Parent?.FullName ?? UncPath.ServerRootOf(path)) is { } parentPath)
            result.Add(new FileItem { Name = "..", FullPath = parentPath, IsDirectory = true, IsParent = true, Icon = ShellIcons.Get("", true) });

        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        foreach (var fsi in di.EnumerateFileSystemInfos("*", opts))
        {
            var attrs = fsi.Attributes;
            if (!showHidden && (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            bool isDir = (attrs & FileAttributes.Directory) != 0;
            result.Add(new FileItem
            {
                Name = fsi.Name,
                FullPath = ExactPath.Exact(fsi.FullName),
                IsDirectory = isDir,
                Size = isDir ? 0 : ((FileInfo)fsi).Length,
                Modified = fsi.LastWriteTime,
                Attributes = attrs,
                Icon = ShellIcons.Get(fsi.FullName, isDir),
            });
        }
        return result;
    }
}
