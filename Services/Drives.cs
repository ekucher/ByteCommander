using ByteCommander.Core.Common;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>Запис про диск для меню дисків: корінь і тип. Отримання не звертається до самого диска.</summary>
public readonly record struct DriveEntry(string Root, DriveType Type);

/// <summary>Підпис диска в меню і (для готового диска) «вільно з усього».</summary>
public readonly record struct DriveDetails(string Label, string Extra);

/// <summary>
/// Відомості про диски й типові місця для UI. Виклики синхронні (асинхронність — G4);
/// тимчасовий адаптер до майбутнього Vfs.Local (G5).
/// </summary>
public static class Drives
{
    /// <summary>Підпис тому, вільне місце й розмір диска, на якому лежить <paramref name="path"/>; null, якщо дізнатися не вдалося.</summary>
    public static (string Label, long Free, long Total)? Free(string path)
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(path)!);
            return (d.VolumeLabel, d.AvailableFreeSpace, d.TotalSize);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Чи лежить шлях за мережею: UNC або буква підключеного мережевого диска. Тип диска відомий системі,
    /// тож недоступний сервер відповіді не затримує.
    /// </summary>
    public static bool IsNetwork(string path) => NetworkPath.IsNetwork(path);

    /// <summary>Тип диска, на якому лежить шлях; відомий системі, тож носій чи сервер не опитується.</summary>
    public static DriveType TypeOf(string path) =>
        IsNetwork(path) ? DriveType.Network
        : ExactPath.Plain(path) is [var letter, ':', ..] plain && char.IsAsciiLetter(letter) ? new DriveInfo(plain[..2]).DriveType
        : DriveType.Unknown;

    /// <summary>Корені всіх дисків системи («C:\»…), без опитування стану тому.</summary>
    public static IReadOnlyList<string> Roots() => DriveInfo.GetDrives().Select(d => d.Name).ToList();

    /// <summary>Усі диски системи: лише літери й типи, без звернення до носія чи мережі.</summary>
    public static IReadOnlyList<DriveEntry> List() => DriveInfo.GetDrives().Select(d => new DriveEntry(d.Name, d.DriveType)).ToList();

    /// <summary>
    /// Куди веде вибір диска: у каталог сусідньої панелі, якщо вона на цьому ж диску, інакше в корінь.
    /// Якщо панель уже в тому самому каталозі, що й сусідня, — теж у корінь.
    /// </summary>
    public static string Target(string root, string current, string other)
    {
        static string Bare(string path) => ExactPath.Plain(path).TrimEnd('\\');
        bool sameDrive = string.Equals(Path.GetPathRoot(ExactPath.Plain(other)), root, StringComparison.OrdinalIgnoreCase);
        return sameDrive && !string.Equals(Bare(other), Bare(current), StringComparison.OrdinalIgnoreCase) ? other : root;
    }

    /// <summary>
    /// Мітка, вільне місце й (для мережевого диска) UNC-шлях. Може чекати носій або мережу десятки секунд,
    /// тому викликається лише у фоні. Для неготового чи недоступного диска підпис містить тип (і «не готовий»).
    /// </summary>
    public static DriveDetails Describe(DriveEntry entry)
    {
        var type = TypeName(entry.Type);
        var suffix = "";
        try
        {
            if (entry.Type == DriveType.Network && NetworkShares.GetMappedRemote(entry.Root) is { } remote) suffix = $"  ({remote})";
            var d = new DriveInfo(entry.Root);
            if (!d.IsReady) return new(type + " — не готовий" + suffix, "");
            var label = string.IsNullOrEmpty(d.VolumeLabel) ? type : d.VolumeLabel;
            return new(label + suffix, $"{SizeFormat.FormatSize(d.AvailableFreeSpace)} з {SizeFormat.FormatSize(d.TotalSize)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(type + suffix, "");
        }
    }

    /// <summary>Типові місця (домашній каталог, стіл, документи…), що існують на диску, у фіксованому порядку.</summary>
    public static IReadOnlyList<(string Glyph, string Title, string Path)> Places() => Places(CloudFolders.Nextcloud());

    internal static IReadOnlyList<(string Glyph, string Title, string Path)> Places(IReadOnlyList<(string Title, string Path)> clouds)
    {
        var result = new List<(string Glyph, string Title, string Path)>();
        void Add(string glyph, string title, string? path)
        {
            // Тека профілю може бути перенаправлена на сервер, а меню не повинно на нього чекати.
            if (string.IsNullOrEmpty(path) || (!IsNetwork(path) && !LocalPaths.DirectoryExists(path))) return;
            result.Add((glyph, title, path));
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add("", "Домашній каталог", home);
        Add("", "Робочий стіл", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add("", "Документи", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add("", "Завантаження", Path.Combine(home, "Downloads"));
        Add("", "Зображення", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        Add("", "OneDrive", Environment.GetEnvironmentVariable("OneDrive"));
        // Без перевірки диска: тека клієнта може лежати на недоступному носії, а меню не повинно на нього чекати.
        foreach (var (title, path) in clouds) result.Add(("\uE753", title, path));
        Add("", "Тимчасові файли", Path.GetTempPath());
        return result;
    }

    public static string TypeName(DriveType t) => t switch
    {
        DriveType.Fixed => "Локальний диск",
        DriveType.Removable => "Знімний диск",
        DriveType.Network => "Мережевий диск",
        DriveType.CDRom => "Оптичний привід",
        DriveType.Ram => "RAM-диск",
        _ => "Диск",
    };
}