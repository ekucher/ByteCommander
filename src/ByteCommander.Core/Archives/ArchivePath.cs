namespace ByteCommander.Core.Archives;

/// <summary>
/// Шлях усередині архіву: <c>C:\dir\file.mdz\тека</c> — спершу справжній файл архіву, далі шлях у ньому.
/// Такий рядок працює з наявними крихтами, історією й переходом «вгору» без окремої схеми адрес.
/// </summary>
public static class ArchivePath
{
    static readonly string[] Extensions = [".zip", ".7z", ".rar", ".tar", ".mdz", ".tar.gz", ".tgz", ".iso"];

    /// <summary>Чи має ім’я розширення архіву, який можна відкрити як каталог (<c>.mdz</c> — це 7z).</summary>
    public static bool IsArchiveName(string name) =>
        Extensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>Образ диска: читається не SharpCompress, а DiscUtils.</summary>
    internal static bool IsDiscImage(string name) => name.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);

    /// <summary>Стиснутий tar: читається лише послідовно.</summary>
    internal static bool IsCompressedTar(string name) =>
        name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Ділить шлях на файл архіву та шлях усередині (роздільник «/», порожній — корінь архіву).
    /// Справжній каталог (навіть із назвою «x.zip») архівом не вважається.
    /// </summary>
    public static bool TrySplit(string path, Func<string, bool> fileExists, Func<string, bool> directoryExists,
        out string archive, out string inner)
    {
        var parts = new Stack<string>();
        for (var p = Path.TrimEndingDirectorySeparator(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            if (directoryExists(p)) break;
            if (IsArchiveName(p) && fileExists(p))
            {
                archive = p;
                inner = string.Join('/', parts);
                return true;
            }
            parts.Push(Path.GetFileName(p));
        }
        archive = inner = "";
        return false;
    }
}
