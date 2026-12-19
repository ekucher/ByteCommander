namespace ByteCommander.Core.Common;

/// <summary>
/// Коли файл із архіву чи сервера можна відкрити без підтвердження. Білий список: підтвердження потрібне для всього,
/// що не є явно безпечним типом (зображення, текст, звук, відео, PDF). Чорний список виконуваних розширень
/// неминуче неповний — оболонка Windows запускає ще й .vbe, .wsh, .msc, .pif, .application, .settingcontent-ms тощо.
/// </summary>
public static class LaunchPolicy
{
    static readonly HashSet<string> Safe = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff",
        ".txt", ".md", ".log", ".csv", ".json", ".xml", ".ini", ".yaml", ".yml", ".toml",
        ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".aac", ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".mpg", ".mpeg",
        ".pdf",
    };

    /// <summary>
    /// true — перед запуском із віддаленого чи архівного джерела спитати користувача. Перевіряється лише останнє
    /// розширення імені, вміст файлу не аналізується. Ім'я без розширення, з кінцевою крапкою («a.vbe.» — розширення
    /// порожнє), з пробілом наприкінці («a.txt » — розширення «.txt » не збігається зі списком) чи з небезпечним
    /// останнім розширенням («a.txt.vbe») вважається небезпечним.
    /// </summary>
    public static bool NeedsConfirmation(string fileName) => !Safe.Contains(Path.GetExtension(fileName));
}
