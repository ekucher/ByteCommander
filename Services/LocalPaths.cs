using ByteCommander.Core.Vfs;

namespace ByteCommander.Services;

/// <summary>
/// Перевірки локальної файлової системи для UI. Тимчасовий адаптер до майбутнього Vfs.Local (G5):
/// після появи провайдера виклики переходять на нього, а цей клас зникає.
/// </summary>
public static class LocalPaths
{
    public static bool DirectoryExists(string? path) => Directory.Exists(path);

    public static bool FileExists(string? path) => File.Exists(path);

    /// <summary>Чи вдається перелічити каталог (доступ є, носій чи сервер відповідає).</summary>
    public static bool CanList(string path)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Чи веде шлях в архів (його корінь або глибше); <paramref name="inner"/> — шлях усередині.</summary>
    public static bool TrySplitArchive(string path, out string archive, out string inner)
    {
        archive = inner = "";
        return !VfsPath.IsRemote(path) && path.Split('\\', '/').Any(Core.Archives.ArchivePath.IsArchiveName)
               && Core.Archives.ArchivePath.TrySplit(path, File.Exists, Directory.Exists, out archive, out inner);
    }

    /// <summary>
    /// Введений користувачем шлях відносно поточного каталогу панелі. На сервері відносний шлях
    /// і шлях із «/» на початку належать серверу; повний шлях Windows — цьому комп’ютеру.
    /// </summary>
    public static string Combine(string current, string text)
    {
        if (VfsPath.IsRemote(text)) return text;
        if (!VfsPath.IsRemote(current) || Path.IsPathFullyQualified(text)) return Path.Combine(current, text);
        var relative = text.Replace('\\', '/');
        var full = VfsPath.Parse(current).Combine(relative).ToString();
        return relative.EndsWith('/') ? ExactPath.AsDirTarget(full) : full;
    }

    public static bool InArchive(string path) => TrySplitArchive(path, out _, out _);

    /// <summary>Звичайний локальний шлях: не на сервері й не всередині архіву (сам файл архіву — звичайний), тож його читають <c>File</c> і <c>FileInfo</c>.</summary>
    public static bool IsPlainLocal(string path) =>
        !VfsPath.IsRemote(path) && !(TrySplitArchive(path, out _, out var inner) && inner.Length > 0);

    /// <summary>Найближчий існуючий каталог: сам шлях або перший існуючий предок; null, якщо такого немає.</summary>
    public static string? NearestExistingDirectory(string? path)
    {
        string? p = path;
        while (p != null && !Directory.Exists(p)) p = Path.GetDirectoryName(p);
        return p;
    }
}
