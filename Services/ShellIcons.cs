using System.Collections.Concurrent;
using System.Windows.Media;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Системні іконки з кешем за розширенням; можна викликати з будь-якого потоку. Власні іконки файлів
/// (.exe, .lnk…) довантажує у фоні <see cref="OwnIcon"/>.
/// </summary>
public static class ShellIcons
{
    static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Чи залежить іконка цього типу від конкретного файлу (тоді його доводиться читати).</summary>
    public static bool IsPerFile(string extension) => SmallIcons.IsPerFile(extension);

    /// <summary>Загальна іконка каталогу або типу файлу; самого файлу не читає.</summary>
    public static ImageSource? Get(string path, bool isDirectory)
    {
        if (isDirectory) return Cached("<dir>", SmallIcons.OfFolder);
        var ext = Path.GetExtension(path);
        return Cached(ext.Length == 0 ? "<noext>" : ext, () => SmallIcons.OfExtension(ext));
    }

    /// <summary>Стандартна іконка диска за типом: не звертається до диска, тож не чекає сплячого носія чи офлайн-шари.</summary>
    public static ImageSource? GetDrive(DriveType type) => Cached($"<drive:{type}>", () => SmallIcons.ToImage(StockIcons.Drive(type)));

    /// <summary>Відмову оболонки не запам'ятовуємо: інакше іконки не було б до перезапуску.</summary>
    static ImageSource? Cached(string key, Func<ImageSource?> load)
    {
        if (Cache.TryGetValue(key, out var known)) return known;
        return load() is { } image ? Cache.GetOrAdd(key, image) : null;
    }
}
