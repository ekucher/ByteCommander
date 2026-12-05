using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>Диск для меню вибору: корінь і тип. Отримання не звертається до самого диска.</summary>
public sealed record DriveEntry(string Root, DriveType Type)
{
    public bool IsNetwork => Type == DriveType.Network;
    public string TypeName => Type switch
    {
        DriveType.Fixed => "Локальний диск",
        DriveType.Removable => "Знімний диск",
        DriveType.Network => "Мережевий диск",
        DriveType.CDRom => "Оптичний привід",
        DriveType.Ram => "RAM-диск",
        _ => "Диск",
    };
}

/// <summary>Мітка й вільне місце диска для меню.</summary>
public sealed record DriveDetails(string Label, string Extra);

/// <summary>Список дисків і стандартних місць для меню вибору диска.</summary>
public static class DriveList
{
    /// <summary>Швидко: лише літери й типи дисків, без звернення до носія чи мережі.</summary>
    public static List<DriveEntry> Enumerate() =>
        DriveInfo.GetDrives().Select(d => new DriveEntry(d.Name, d.DriveType)).ToList();

    /// <summary>
    /// Мітка, вільне місце й (для мережевого диска) UNC-шлях. Може чекати носій або мережу десятки секунд,
    /// тому викликається лише у фоні.
    /// </summary>
    public static DriveDetails Describe(DriveEntry entry)
    {
        var remote = entry.IsNetwork ? NetworkShares.GetMappedRemote(entry.Root) : null;
        string suffix = remote is null ? "" : $"  ({remote})";
        try
        {
            var d = new DriveInfo(entry.Root);
            if (!d.IsReady) return new(entry.TypeName + " — не готовий" + suffix, "");
            var label = string.IsNullOrEmpty(d.VolumeLabel) ? entry.TypeName : d.VolumeLabel;
            return new(label + suffix, $"{Util.FormatSize(d.AvailableFreeSpace)} з {Util.FormatSize(d.TotalSize)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(entry.TypeName + suffix, "");
        }
    }

    /// <summary>Стандартні каталоги користувача, що існують: (гліф, назва, шлях).</summary>
    public static List<(string Glyph, string Title, string Path)> Places()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        (string, string, string?)[] all =
        [
            ("\uE80F", "Домашній каталог", home),
            ("\uE7F4", "Робочий стіл", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            ("\uE8A5", "Документи", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("\uE896", "Завантаження", Path.Combine(home, "Downloads")),
            ("\uE91B", "Зображення", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("\uE753", "OneDrive", Environment.GetEnvironmentVariable("OneDrive")),
            ("\uE912", "Тимчасові файли", Path.GetTempPath()),
        ];
        return all.Where(p => !string.IsNullOrEmpty(p.Item3) && Directory.Exists(p.Item3))
                  .Select(p => (p.Item1, p.Item2, p.Item3!))
                  .ToList();
    }
}
