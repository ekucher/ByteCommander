namespace ByteCommander.Core.Archives;

/// <summary>Запис архіву. <paramref name="Path"/> — нормалізований шлях усередині з роздільником «/».</summary>
/// <param name="Crc">CRC32 вмісту; 0 — архів його не зберігає (tar, AES-zip).</param>
/// <param name="IsLink">Символічне чи жорстке посилання: вмісту не має і не розпаковується.</param>
public sealed record ArchiveEntry(string Path, bool IsDirectory, long Size, DateTime Modified, bool IsEncrypted, uint Crc, bool IsLink)
{
    /// <summary>Ім’я — останній компонент шляху.</summary>
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>Дерево вмісту архіву: діти каталогу, відсутні у файлі проміжні каталоги добудовуються.</summary>
public sealed class ArchiveIndex
{
    readonly Dictionary<string, Dictionary<string, ArchiveEntry>> children = new(StringComparer.Ordinal) { [""] = new(StringComparer.Ordinal) };
    readonly Dictionary<string, long> sizes = new(StringComparer.Ordinal);
    readonly List<ArchiveEntry> files = [];
    readonly List<string> rejected = [];

    internal ArchiveIndex(IEnumerable<(string Key, ArchiveEntry Entry)> entries)
    {
        foreach (var (key, raw) in entries)
        {
            if (Normalize(key) is not { } path) { rejected.Add(key); continue; }
            if (path.Length == 0) continue;
            var entry = raw with { Path = path };
            var parent = ParentOf(path);
            var dir = Ensure(parent, entry.Modified);
            if (entry.IsDirectory)
            {
                dir[entry.Name] = entry;
                if (!children.ContainsKey(path)) children[path] = new(StringComparer.Ordinal);
            }
            else
            {
                dir[entry.Name] = entry;
                files.Add(entry);
                for (var p = parent; p.Length > 0; p = ParentOf(p)) sizes[p] = sizes.GetValueOrDefault(p) + entry.Size;
            }
        }
    }

    /// <summary>Усі файли архіву в порядку запису.</summary>
    public IReadOnlyList<ArchiveEntry> Files => files;

    /// <summary>Записи з небезпечними іменами («..», потоки NTFS): їх не показано й не буде розпаковано.</summary>
    public IReadOnlyList<string> Rejected => rejected;

    /// <summary>Безпосередні діти каталогу; null — такого каталогу в архіві немає.</summary>
    public IReadOnlyCollection<ArchiveEntry>? List(string directory) =>
        children.TryGetValue(directory, out var d) ? d.Values : null;

    /// <summary>Сумарний розмір файлів каталогу.</summary>
    public long SizeOf(string directory) => sizes.GetValueOrDefault(directory);

    /// <summary>Нормалізований шлях; "" — корінь; null — ім’я небезпечне.</summary>
    internal static string? Normalize(string key)
    {
        var parts = key.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        return parts.Any(p => p == ".." || p.Contains(':')) ? null : string.Join('/', parts);
    }

    static string ParentOf(string path) => path[..Math.Max(0, path.LastIndexOf('/'))];

    Dictionary<string, ArchiveEntry> Ensure(string directory, DateTime modified)
    {
        if (children.TryGetValue(directory, out var found)) return found;
        var entry = new ArchiveEntry(directory, true, 0, modified, false, 0, false);
        Ensure(ParentOf(directory), modified)[entry.Name] = entry;
        return children[directory] = new(StringComparer.Ordinal);
    }
}
