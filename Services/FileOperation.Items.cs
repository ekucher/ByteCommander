using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>Операції над одним елементом: перейменування, створення каталогу чи файлу, кошик. Помилки — винятки.</summary>
public sealed partial class FileOperation
{
    /// <summary>Код <see cref="Recycle"/>: користувач скасував операцію в системному діалозі (не помилка).</summary>
    public const int RecycleCanceled = 0x4C7;

    /// <summary>Перейменовує файл чи каталог; повертає новий повний шлях. Зміну лише регістру каталогу виконує через тимчасове ім’я.</summary>
    public static string Rename(string path, string newName)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        var dst = Path.Combine(ParentForNewName(path), newName);
        if (Directory.Exists(path))
        {
            if (string.Equals(name, newName, StringComparison.OrdinalIgnoreCase))
            {
                var tmp = path + ".~" + Guid.NewGuid().ToString("N")[..6];
                Directory.Move(path, tmp);
                Directory.Move(tmp, dst);
            }
            else Directory.Move(path, dst);
        }
        else File.Move(path, dst);
        return dst;
    }

    /// <summary>Створює каталог (можна вкладені a\b\c); повертає його повний шлях.</summary>
    public static string CreateDirectory(string parent, string relative)
    {
        var full = Path.Combine(parent, relative);
        Directory.CreateDirectory(full);
        return full;
    }

    /// <summary>Створює порожній файл (разом із проміжними каталогами), наявний не чіпає; повертає його повний шлях.</summary>
    public static string CreateEmptyFile(string parent, string relative)
    {
        var full = Path.Combine(parent, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (!File.Exists(full)) File.WriteAllBytes(full, Array.Empty<byte>());
        return full;
    }

    /// <summary>
    /// Переміщує до кошика. Повертає 0 — успіх, <see cref="RecycleCanceled"/> — скасовано користувачем (UI мовчить),
    /// <see cref="NativeMethods.RecycleUnsupportedName"/> — кошик не приймає ім’я, інше — код помилки Windows.
    /// </summary>
    public static int Recycle(IReadOnlyList<string> paths) => NativeMethods.Recycle(paths);

    /// <summary>Каталог, у якому лежить <paramref name="path"/>, у вигляді, придатному для побудови нового імені.</summary>
    static string ParentForNewName(string path)
    {
        var parent = Path.GetDirectoryName(path)!;
        return ExactPath.NeedsExact(parent) ? parent : ExactPath.Plain(parent);
    }
}
