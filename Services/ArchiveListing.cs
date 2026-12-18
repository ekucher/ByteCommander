using ByteCommander.Core.Archives;
using ByteCommander.Models;

namespace ByteCommander.Services;

/// <summary>Каталог усередині архіву як список панелі.</summary>
static class ArchiveListing
{
    public static List<FileItem> Load(ArchiveSession archives, string archive, string inner)
    {
        var index = archives.Open(archive);
        var entries = index.List(inner) ?? throw new DirectoryNotFoundException("Такого каталогу в архіві немає.");
        var current = inner.Length == 0 ? archive : Path.Combine(archive, inner.Replace('/', '\\'));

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
