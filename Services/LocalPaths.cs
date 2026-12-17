namespace ByteCommander.Services;

/// <summary>
/// Перевірки локальної файлової системи для UI. Тимчасовий адаптер до майбутнього Vfs.Local (G5):
/// після появи провайдера виклики переходять на нього, а цей клас зникає.
/// </summary>
public static class LocalPaths
{
    public static bool DirectoryExists(string? path) => Directory.Exists(path);

    public static bool FileExists(string? path) => File.Exists(path);

    /// <summary>Чи веде шлях в архів (його корінь або глибше); <paramref name="inner"/> — шлях усередині.</summary>
    public static bool TrySplitArchive(string path, out string archive, out string inner) =>
        Core.Archives.ArchivePath.TrySplit(path, File.Exists, Directory.Exists, out archive, out inner);

    public static bool InArchive(string path) => TrySplitArchive(path, out _, out _);

    /// <summary>Найближчий існуючий каталог: сам шлях або перший існуючий предок; null, якщо такого немає.</summary>
    public static string? NearestExistingDirectory(string? path)
    {
        string? p = path;
        while (p != null && !Directory.Exists(p)) p = Path.GetDirectoryName(p);
        return p;
    }
}
