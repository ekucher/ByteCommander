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
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Чи залежить іконка цього типу від конкретного файлу (тоді його доводиться читати).</summary>
    public static bool IsPerFile(string extension) => SmallIcons.IsPerFile(extension);

    /// <summary>Загальна іконка каталогу або типу файлу; самого файлу не читає.</summary>
    public static ImageSource? Get(string path, bool isDirectory)
    {
        if (isDirectory) return Cache.GetOrAdd("<dir>", _ => SmallIcons.OfFolder());
        var ext = Path.GetExtension(path);
        return Cache.GetOrAdd(ext.Length == 0 ? "<noext>" : ext, _ => SmallIcons.OfExtension(ext));
    }

    /// <summary>Стандартна іконка диска за типом: не звертається до диска, тож не чекає сплячого носія чи офлайн-шари.</summary>
    public static ImageSource? GetDrive(DriveType type) => Cache.GetOrAdd($"<drive:{type}>", _ => SmallIcons.ToImage(StockIcons.Drive(type)));
}
