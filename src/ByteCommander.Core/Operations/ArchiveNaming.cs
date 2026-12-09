namespace ByteCommander.Core.Operations;

/// <summary>Імена ZIP-архівів: підказка для пакування, обов’язкове розширення, впізнавання архіву для розпакування.</summary>
public static class ArchiveNaming
{
    public const string ZipExtension = ".zip";

    /// <summary>
    /// Основа імені архіву: для однієї цілі — її ім’я (для файлу без розширення), інакше — ім’я поточного каталогу
    /// без кінцевих «:» і «\» (для кореня диска — літера); якщо порожньо — «архів».
    /// </summary>
    public static string SuggestBaseName(IReadOnlyList<(string Name, bool IsDirectory)> targets, string currentDirName)
    {
        var baseName = targets.Count == 1
            ? (targets[0].IsDirectory ? targets[0].Name : Path.GetFileNameWithoutExtension(targets[0].Name))
            : currentDirName.TrimEnd(':', '\\');
        return baseName.Length == 0 ? "архів" : baseName;
    }

    /// <summary>Шлях архіву з розширенням «.zip» (регістр не важливий; наявне розширення не дублюється).</summary>
    public static string WithZipExtension(string path) => IsZip(path) ? path : path + ZipExtension;

    /// <summary>Чи закінчується ім’я на «.zip» (без урахування регістру).</summary>
    public static bool IsZip(string name) => name.EndsWith(ZipExtension, StringComparison.OrdinalIgnoreCase);
}
