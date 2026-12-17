using System.Collections.Concurrent;
using ByteCommander.Core.Vfs;
using ByteCommander.Models;

namespace ByteCommander.Services;

/// <summary>
/// Віддалені каталоги для панелей. Перелік спершу завантажується асинхронно (<see cref="FetchAsync"/>),
/// а панель показує його з пам’яті (<see cref="Load"/>): мережа ніколи не чекає в UI-потоці.
/// </summary>
public sealed class RemoteBrowser(ConnectionManager connections)
{
    readonly ConcurrentDictionary<string, IReadOnlyList<VfsEntry>> listings = new(StringComparer.Ordinal);

    public ConnectionManager Connections => connections;

    static string Key(string path) => VfsPath.Parse(path).ToString();

    public bool IsLoaded(string path) => listings.ContainsKey(Key(path));

    public async Task FetchAsync(string path, CancellationToken ct)
    {
        var target = VfsPath.Parse(path);
        // Увесь обмін — поза UI-потоком, навіть та частина, яку бібліотеки роблять синхронно.
        listings[target.ToString()] = await Task.Run(
            () => connections.RunAsync(target, p => p.ListAsync(target.Path, ct), ct), ct);
    }

    /// <exception cref="IOException">Каталог ще не завантажено.</exception>
    public List<FileItem> Load(string path, bool showHidden)
    {
        var current = VfsPath.Parse(path);
        if (!listings.TryGetValue(current.ToString(), out var entries)) throw new IOException("Каталог ще не завантажено.");

        var result = new List<FileItem>();
        if (current.Parent is { } parent)
            result.Add(new FileItem { Name = "..", FullPath = parent.ToString(), IsDirectory = true, IsParent = true, Icon = ShellIcons.Get("", true) });
        foreach (var e in entries)
        {
            bool hidden = e.Name.StartsWith('.');
            if (hidden && !showHidden) continue;
            var attributes = (e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal)
                             | (hidden ? FileAttributes.Hidden : 0) | (e.IsLink ? FileAttributes.ReparsePoint : 0);
            result.Add(new FileItem
            {
                Name = e.Name,
                FullPath = current.Combine(e.Name).ToString(),
                IsDirectory = e.IsDirectory,
                Size = e.Size,
                Modified = e.ModifiedUtc == default ? default : e.ModifiedUtc.ToLocalTime(),
                Attributes = attributes,
                Icon = ShellIcons.Get(e.IsDirectory ? "" : "x" + Extension(e.Name), e.IsDirectory),
            });
        }
        return result;
    }

    /// <summary>Розширення для іконки: ім’я з сервера не повинно потрапити в системний виклик як шлях.</summary>
    static string Extension(string name)
    {
        int dot = name.LastIndexOf('.');
        var ext = dot < 0 ? "" : name[dot..];
        return ext.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? ext : "";
    }
}
