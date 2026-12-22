using ByteCommander.Core.Archives;
using ByteCommander.Models;

namespace ByteCommander.Services;

/// <summary>Каталог усередині архіву як список панелі.</summary>
static class ArchiveListing
{
    /// <summary>
    /// Знаходить каталог в архіві (чекає диск, тож не в UI-потоці). Повернута функція будує записи з пам’яті;
    /// її викликають в UI-потоці, бо вона бере іконки.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">Такого каталогу в архіві немає.</exception>
    public static Func<List<FileItem>> Read(ArchiveSession archives, string archive, string inner)
    {
        var index = archives.Open(archive);
        var entries = index.List(inner) ?? throw new DirectoryNotFoundException("Такого каталогу в архіві немає.");
        return () => Items(index, entries, inner.Length == 0 ? archive : Path.Combine(archive, inner.Replace('/', '\\')));
    }

    static List<FileItem> Items(ArchiveIndex index, IReadOnlyCollection<ArchiveEntry> entries, string current)
    {
        var result = new List<FileItem>
        {
            new() { Name = "..", FullPath = Path.GetDirectoryName(current)!, IsDirectory = true, IsParent = true, Icon = ShellIcons.Get("", true) },
        };
        foreach (var e in entries)
        {
            var item = new FileItem
            {
                Name = e.Name,
                FullPath = Path.Combine(current, e.Name),
                IsDirectory = e.IsDirectory,
                Size = e.IsDirectory ? 0 : e.Size,
                Modified = e.Modified,
                Attributes = e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal,
                Icon = ShellIcons.Get(e.Name, e.IsDirectory),
                IsArchiveEntry = true,
            };
            if (e.IsDirectory) item.DirSize = index.SizeOf(e.Path);
            result.Add(item);
        }
        return result;
    }
}
