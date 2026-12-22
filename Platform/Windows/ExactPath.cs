using ByteCommander.Core.Vfs;

namespace ByteCommander.Platform.Windows;

/// <summary>
/// Рядкові операції зі шляхами: точні шляхи (<c>\\?\</c>), нормалізація, порівняння.
/// Віддалені шляхи («sftp://…») порівнюються з урахуванням регістру й розбираються <see cref="VfsPath"/>.
/// </summary>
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
        if (path.StartsWith(DevicePrefix, StringComparison.Ordinal) || !NeedsExact(path) || !Path.IsPathFullyQualified(path)) return path;
        var p = path.Replace('/', '\\');
        return p.StartsWith(@"\\", StringComparison.Ordinal) ? UncDevicePrefix + p[2..] : DevicePrefix + p;
    }

    /// <summary>Той самий шлях без префікса <c>\\?\</c> — для показу й порівняння рядків.</summary>
    public static string Plain(string path) =>
        path.StartsWith(UncDevicePrefix, StringComparison.Ordinal) ? @"\\" + path[UncDevicePrefix.Length..]
        : path.StartsWith(DevicePrefix, StringComparison.Ordinal) ? path[DevicePrefix.Length..]
        : path;

    /// <summary>Текст помилки системи без префікса <c>\\?\</c> у шляхах, які вона назвала: користувач такого шляху не вводив.</summary>
    public static string PlainMessage(string message) =>
        message.Replace(UncDevicePrefix, @"\\", StringComparison.OrdinalIgnoreCase).Replace(DevicePrefix, "", StringComparison.Ordinal);

    /// <summary>Каталог, у якому лежить <paramref name="path"/>, у вигляді, придатному для побудови нового імені.</summary>
    public static string ParentForNewName(string path)
    {
        var parent = Path.GetDirectoryName(path)!;
        return NeedsExact(parent) ? parent : Plain(parent);
    }

    public static string NormalizeDir(string path)
    {
        // Пробіл у кінці віддаленого імені — частина імені, тому прибираємо лише початкові.
        if (VfsPath.IsRemote(path)) return VfsPath.Parse(path.TrimStart()).ToString();
        if (path.StartsWith(DevicePrefix, StringComparison.Ordinal))
        {
            // Точний шлях із панелі: пробіл у кінці — частина імені, а не зайвий символ.
            if (NeedsExact(path)) return path.TrimEnd('\\', '/');
            path = Plain(path);
        }
        path = path.Trim().Trim('"');
        // Корінь сервера — без кінцевого «\», щоб «\\nas» і «\\nas\» були тим самим каталогом.
        if (UncPath.ServerOf(path) is { } server) return @"\\" + server;
        if (path.Length == 2 && path[1] == ':') path += "\\";
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            full = full.TrimEnd('\\', '/');
        return full;
    }

    static string Canon(string p) => Plain(Path.GetFullPath(p)).TrimEnd('\\', '/');

    public static bool PathEquals(string a, string b) =>
        VfsPath.IsRemote(a) || VfsPath.IsRemote(b) ? RemoteCanon(a) == RemoteCanon(b) : string.Equals(Canon(a), Canon(b), StringComparison.OrdinalIgnoreCase);

    static string RemoteCanon(string p) => VfsPath.IsRemote(p) ? VfsPath.Parse(p).ToString().TrimEnd('/') : p;

    public static bool IsSubPathOf(string child, string parent) =>
        VfsPath.IsRemote(child) || VfsPath.IsRemote(parent)
            ? (RemoteCanon(child) + "/").StartsWith(RemoteCanon(parent) + "/", StringComparison.Ordinal)
            : (Canon(child) + "\\").StartsWith(Canon(parent) + "\\", StringComparison.OrdinalIgnoreCase);

    public static bool SameVolume(string a, string b) =>
        VfsPath.IsRemote(a) || VfsPath.IsRemote(b)
            ? VfsPath.IsRemote(a) && VfsPath.IsRemote(b) && VfsPath.Parse(a).Endpoint == VfsPath.Parse(b).Endpoint
            : string.Equals(Path.GetPathRoot(Plain(Path.GetFullPath(a))), Path.GetPathRoot(Plain(Path.GetFullPath(b))), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Ім’я останнього компонента шляху як у <see cref="DirectoryInfo.Name"/>: для кореня диска — «C:\»
    /// (на відміну від <see cref="Path.GetFileName(string)"/>, що дає порожній рядок).
    /// </summary>
    public static string DirectoryName(string path)
    {
        if (!VfsPath.IsRemote(path)) return new DirectoryInfo(path).Name;
        var remote = VfsPath.Parse(path);
        return remote.IsRoot ? remote.Host : remote.Name;
    }

    /// <summary>
    /// Батьківський каталог без звернення до диска; null для кореня (<c>C:\</c>, <c>\\srv\sh</c>, <c>\\?\C:\</c>).
    /// Звичайний шлях спершу доповнюється до повного, <c>\\?\</c>-шлях лишається як є.
    /// </summary>
    public static string? ParentOf(string path)
    {
        if (VfsPath.IsRemote(path)) return VfsPath.Parse(path).Parent?.ToString();
        var (trimmed, root) = Split(path);
        return trimmed.Length <= root.Length ? null : Path.GetDirectoryName(trimmed);
    }

    /// <summary>
    /// Ланцюжок від кореня до <paramref name="path"/> для хлібних крихт: ім'я сегмента й повний шлях до нього.
    /// Ім'я кореня — без <c>\?\</c> і кінцевого «\» («C:», «\\srv\sh»). Диск не читається.
    /// </summary>
    public static IReadOnlyList<(string Name, string Path)> Segments(string path)
    {
        var result = new List<(string Name, string Path)>();
        if (VfsPath.IsRemote(path))
        {
            for (var p = VfsPath.Parse(path); ; p = p.Parent!)
            {
                result.Insert(0, (p.IsRoot ? p.Endpoint[(p.Endpoint.IndexOf("://", StringComparison.Ordinal) + 3)..] : p.Name, p.ToString()));
                if (p.IsRoot) return result;
            }
        }
        var (cur, root) = Split(path);
        while (cur.Length > root.Length)
        {
            result.Insert(0, (Path.GetFileName(cur), cur));
            cur = Path.GetDirectoryName(cur)!;
        }
        result.Insert(0, (Plain(cur).TrimEnd('\\'), cur));
        return result;
    }

    /// <summary>Повний шлях без кінцевих роздільників (корінь лишається) і його корінь.</summary>
    static (string Trimmed, string Root) Split(string path)
    {
        var full = path.StartsWith(DevicePrefix, StringComparison.Ordinal) ? path : Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        if (full.Length <= root.Length) return (full, root);
        var trimmed = full.TrimEnd('\\', '/');
        return (trimmed.Length < root.Length ? root : trimmed, root);
    }

    /// <summary>"C:\a" → "C:\a\": шлях, який операції сприймають як каталог призначення.</summary>
    public static string AsDirTarget(string path) =>
        VfsPath.IsRemote(path) ? path.TrimEnd('/') + "/" : path.TrimEnd('\\', '/') + "\\";

    /// <summary>Той самий елемент переліку, але з точним шляхом (див. <see cref="Exact(string)"/>).</summary>
    public static FileSystemInfo Exact(FileSystemInfo item)
    {
        var path = Exact(item.FullName);
        if (path == item.FullName) return item;
        return item is DirectoryInfo ? new DirectoryInfo(path) : new FileInfo(path);
    }
}
