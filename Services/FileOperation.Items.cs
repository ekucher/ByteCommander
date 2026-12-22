using ByteCommander.Core.Operations;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Операції над одним елементом: перейменування, створення каталогу чи файлу, кошик.
/// Rename і Create* при помилці кидають винятки; Recycle повертає код Windows (0 — успіх,
/// <see cref="RecycleCanceled"/>, <see cref="NativeMethods.RecycleUnsupportedName"/>).
/// </summary>
public sealed partial class FileOperation
{
    /// <summary>Код <see cref="Recycle"/>: користувач скасував операцію в системному діалозі (не помилка).</summary>
    public const int RecycleCanceled = 0x4C7;

    /// <summary>
    /// Перейменовує файл чи каталог; повертає новий повний шлях. Зміну лише регістру каталогу виконує через тимчасове ім’я.
    /// Ранній вихід, коли <paramref name="newName"/> збігається з поточним ім’ям (Ordinal), лишається обов’язком викликача:
    /// для такого каталогу сервіс зробить два зайві переміщення через тимчасове ім’я.
    /// </summary>
    /// <exception cref="ArgumentException">Ім’я недопустиме: шлях, «..», іменований потік, назва пристрою.</exception>
    public static string Rename(string path, string newName)
    {
        RequireName(newName, NameKind.Segment);
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        var dst = Path.Combine(ExactPath.ParentForNewName(path), newName);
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
    /// <exception cref="ArgumentException">Шлях веде за межі <paramref name="parent"/> або має недопустиме ім’я.</exception>
    public static string CreateDirectory(string parent, string relative)
    {
        RequireName(relative, NameKind.RelativePath);
        var full = Path.Combine(parent, relative);
        Directory.CreateDirectory(full);
        return full;
    }

    /// <summary>Створює порожній файл (разом із проміжними каталогами), наявний не чіпає; повертає його повний шлях.</summary>
    /// <exception cref="ArgumentException">Шлях веде за межі <paramref name="parent"/> або має недопустиме ім’я.</exception>
    public static string CreateEmptyFile(string parent, string relative)
    {
        RequireName(relative, NameKind.RelativePath);
        var full = Path.Combine(parent, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (!File.Exists(full)) File.WriteAllBytes(full, Array.Empty<byte>());
        return full;
    }

    /// <summary>Перевірка до звернення до диска: Path.Combine з «..\x» чи «D:\x» переніс би об’єкт в інший каталог (F-06).</summary>
    static void RequireName(string name, NameKind kind)
    {
        if (NameValidator.Validate(name, kind) is { Ok: false, Error: var error }) throw new ArgumentException(error);
    }

    /// <summary>
    /// Переміщує до кошика. Повертає 0 — успіх, <see cref="RecycleCanceled"/> — скасовано користувачем (UI мовчить),
    /// <see cref="NativeMethods.RecycleUnsupportedName"/> — кошик не приймає ім’я, інше — код помилки Windows.
    /// </summary>
    public static int Recycle(IReadOnlyList<string> paths) => NativeMethods.Recycle(paths);
}
