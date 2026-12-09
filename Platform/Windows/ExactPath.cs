namespace ByteCommander.Platform.Windows;

/// <summary>Рядкові операції зі шляхами: точні шляхи (<c>\\?\</c>), нормалізація, порівняння.</summary>
public static class ExactPath
{
    const string DevicePrefix = @"\\?\", UncDevicePrefix = @"\\?\UNC\";

    /// <summary>
    /// Чи має якась частина шляху крапку або пробіл у кінці. Звичайні виклики Windows такі символи відкидають,
    /// тож «a.» без префікса <c>\\?\</c> означало б сусідній файл «a».
    /// </summary>
    public static bool NeedsExact(string path)
    {
        foreach (var part in Plain(path).Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            if (part is not ("." or "..") && part[^1] is '.' or ' ') return true;
        return false;
    }

    /// <summary>
    /// Шлях, отриманий із файлової системи, у вигляді, який веде саме до цього об’єкта: за потреби з префіксом
    /// <c>\\?\</c>. Не застосовувати до того, що набрав користувач: там зайва крапка — це описка.
    /// </summary>
    public static string Exact(string path)
    {
        if (path.StartsWith(DevicePrefix) || !NeedsExact(path) || !Path.IsPathFullyQualified(path)) return path;
        var p = path.Replace('/', '\\');
        return p.StartsWith(@"\\") ? UncDevicePrefix + p[2..] : DevicePrefix + p;
    }

    /// <summary>Той самий шлях без префікса <c>\\?\</c> — для показу й порівняння рядків.</summary>
    public static string Plain(string path) =>
        path.StartsWith(UncDevicePrefix) ? @"\\" + path[UncDevicePrefix.Length..]
        : path.StartsWith(DevicePrefix) ? path[DevicePrefix.Length..]
        : path;

    /// <summary>Каталог, у якому лежить <paramref name="path"/>, у вигляді, придатному для побудови нового імені.</summary>
    public static string ParentForNewName(string path)
    {
        var parent = Path.GetDirectoryName(path)!;
        return NeedsExact(parent) ? parent : Plain(parent);
    }

    public static string NormalizeDir(string path)
    {
        if (path.StartsWith(DevicePrefix))
        {
            // Точний шлях із панелі: пробіл у кінці — частина імені, а не зайвий символ.
            if (NeedsExact(path)) return path.TrimEnd('\\', '/');
            path = Plain(path);
        }
        path = path.Trim().Trim('"');
        if (path.Length == 2 && path[1] == ':') path += "\\";
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            full = full.TrimEnd('\\', '/');
        return full;
    }

    static string Canon(string p) => Plain(Path.GetFullPath(p)).TrimEnd('\\', '/');

    public static bool PathEquals(string a, string b) =>
        string.Equals(Canon(a), Canon(b), StringComparison.OrdinalIgnoreCase);

    public static bool IsSubPathOf(string child, string parent) =>
        (Canon(child) + "\\").StartsWith(Canon(parent) + "\\", StringComparison.OrdinalIgnoreCase);

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Plain(Path.GetFullPath(a))), Path.GetPathRoot(Plain(Path.GetFullPath(b))), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Ім’я останнього компонента шляху як у <see cref="DirectoryInfo.Name"/>: для кореня диска — «C:\»
    /// (на відміну від <see cref="Path.GetFileName(string)"/>, що дає порожній рядок).
    /// </summary>
    public static string DirectoryName(string path) => new DirectoryInfo(path).Name;

    /// <summary>"C:\a" → "C:\a\": шлях, який операції сприймають як каталог призначення.</summary>
    public static string AsDirTarget(string path) => path.TrimEnd('\\', '/') + "\\";

    /// <summary>Той самий елемент переліку, але з точним шляхом (див. <see cref="Exact(string)"/>).</summary>
    public static FileSystemInfo Exact(FileSystemInfo item)
    {
        var path = Exact(item.FullName);
        if (path == item.FullName) return item;
        return item is DirectoryInfo ? new DirectoryInfo(path) : new FileInfo(path);
    }
}
