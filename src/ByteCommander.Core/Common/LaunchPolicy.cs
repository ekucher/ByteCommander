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
        ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".aac", ".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv",
        ".pdf",
    };

    /// <summary>
    /// true — перед запуском із віддаленого чи архівного джерела спитати користувача. Файл без розширення,
    /// з порожнім розширенням («a.vbe.») чи з пробілом наприкінці («a.txt ») вважається небезпечним.
    /// </summary>
    public static bool NeedsConfirmation(string fileName) => !Safe.Contains(Path.GetExtension(fileName));
}
