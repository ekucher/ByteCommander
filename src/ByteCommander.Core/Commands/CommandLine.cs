using System.Text.RegularExpressions;

namespace ByteCommander.Core.Commands;

/// <summary>Що означає рядок, введений у командному рядку під панелями.</summary>
public abstract record CommandLineIntent
{
    private CommandLineIntent() { }

    /// <summary>Лише літера диска («C:») — перейти в корінь диска.</summary>
    /// <param name="Root">Корінь диска з кінцевим «\», напр. <c>C:\</c>.</param>
    public sealed record Drive(string Root) : CommandLineIntent;

    /// <summary>Команда <c>cd</c>; аргумент ще без розкриття %ЗМІННИХ% і без зняття лапок.</summary>
    public sealed record ChangeDir(string RawArg) : CommandLineIntent;

    /// <summary>Будь-що інше: шлях до каталогу/файла або команда для cmd.</summary>
    public sealed record Other(string Text) : CommandLineIntent;
}

/// <summary>Розбір рядка командного рядка й вставка імені файлу. Без доступу до диска.</summary>
public static class CommandLineParser
{
    /// <param name="line">Рядок, уже обрізаний по краях (<c>Trim()</c>), не порожній.</param>
    public static CommandLineIntent Parse(string line)
    {
        if (Regex.IsMatch(line, @"^[a-zA-Z]:$"))
            return new CommandLineIntent.Drive(line + "\\");
        var cd = Regex.Match(line, @"^cd(?:\s+/d)?(?:\s+|(?=[\\./]))(.+)$", RegexOptions.IgnoreCase);
        if (cd.Success)
            return new CommandLineIntent.ChangeDir(cd.Groups[1].Value);
        return new CommandLineIntent.Other(line);
    }

    /// <summary>
    /// Додає ім'я файлу в кінець рядка: ім'я з пробілом береться в лапки, перед ним — пробіл (якщо рядок не порожній
    /// і не закінчується пробілом), після нього завжди пробіл.
    /// </summary>
    public static string AppendName(string line, string name)
    {
        var quoted = name.Contains(' ') ? $"\"{name}\"" : name;
        if (line.Length > 0 && !line.EndsWith(' ')) line += " ";
        return line + quoted + " ";
    }
}

/// <summary>
/// Історія командного рядка поверх списку (той самий список зберігається в налаштуваннях) і поточний
/// індекс перегляду стрілками Up/Down.
/// </summary>
public sealed class CommandHistory
{
    readonly List<string> entries;
    int index;

    public CommandHistory(List<string> entries)
    {
        this.entries = entries;
        index = entries.Count;
    }

    public int Count => entries.Count;

    /// <summary>Команда стає останньою (дубль прибирається), індекс перегляду — за кінець історії.</summary>
    public void Add(string command)
    {
        entries.Remove(command);
        entries.Add(command);
        index = entries.Count;
    }

    /// <summary>Крок назад (до початку не далі за перший запис). Лише при <see cref="Count"/> &gt; 0.</summary>
    public string Older()
    {
        index = Math.Max(0, index - 1);
        return entries[index];
    }

    /// <summary>Крок уперед; за останнім записом повертає порожній рядок. Лише при <see cref="Count"/> &gt; 0.</summary>
    public string Newer()
    {
        index = Math.Min(entries.Count, index + 1);
        return index < entries.Count ? entries[index] : "";
    }

    /// <returns>Той самий список, якщо він не довший за <paramref name="max"/>, інакше — копія з останніх <paramref name="max"/> записів.</returns>
    public static List<string> Trim(List<string> list, int max)
        => list.Count > max ? list.Skip(list.Count - max).ToList() : list;
}
