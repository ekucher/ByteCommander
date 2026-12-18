using DiscUtils;
using DiscUtils.Iso9660;
using DiscUtils.Udf;

namespace ByteCommander.Core.Archives;

/// <summary>Читання образів дисків (UDF, ISO 9660/Joliet) через DiscUtils; типи бібліотеки за межі файлу не виходять.</summary>
static class IsoReading
{
    const int MaxPath = 1024;

    public static List<(string, ArchiveEntry)> ReadIndex(string image, int maxEntries)
    {
        var result = new List<(string, ArchiveEntry)>();
        Walk(image, (_, _, entry) =>
        {
            if (result.Count >= maxEntries) throw new InvalidDataException($"в образі понад {maxEntries} записів");
            result.Add((entry.Path, entry));
            return true;
        }, CancellationToken.None);
        return result;
    }

    public static void Read(string image, Func<ArchiveEntry, bool> wanted, Func<ArchiveEntry, Stream, bool> consume,
        CancellationToken ct) =>
        Walk(image, (disc, path, entry) =>
        {
            if (entry.IsDirectory || ArchiveIndex.Normalize(entry.Path) is not { Length: > 0 } normalized) return true;
            var found = entry with { Path = normalized };
            if (!wanted(found)) return true;
            using var s = disc.OpenFile(path, FileMode.Open, FileAccess.Read);
            return consume(found, s);
        }, ct);

    static void Walk(string image, Func<DiscFileSystem, string, ArchiveEntry, bool> visit, CancellationToken ct)
    {
        using var file = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
        // Спершу UDF: в інсталяційних образах Windows частина ISO 9660 містить лише README.
        bool udf = UdfReader.Detect(file);
        file.Position = 0;
        try
        {
            using DiscFileSystem disc = udf ? new UdfReader(file) : new CDReader(file, joliet: true, hideVersions: true);

            var pending = new Stack<string>([""]);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (pending.TryPop(out var directory))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var info in disc.GetDirectoryInfo(directory).GetFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    bool isDirectory = (info.Attributes & FileAttributes.Directory) != 0;
                    var path = directory.Length == 0 ? info.Name : directory + "\\" + info.Name;
                    // Пошкоджений образ може замикати каталоги на себе: глибина й повтори обмежені.
                    if (!seen.Add(path) || path.Length > MaxPath) continue;
                    var entry = new ArchiveEntry(path.Replace('\\', '/'), isDirectory, isDirectory ? 0 : disc.GetFileLength(path),
                        info.LastWriteTimeUtc.ToLocalTime(), false, 0, false);
                    if (!visit(disc, path, entry)) return;
                    if (isDirectory) pending.Push(path);
                }
            }
        }
        // Так бібліотека реагує на порожні чи зіпсовані ділянки образу.
        catch (Exception ex) when (ex is NotImplementedException or IndexOutOfRangeException or ArgumentException or InvalidCastException)
        {
            throw new InvalidDataException("образ пошкоджений (можливо, завантажений не повністю) або має непідтримувану будову", ex);
        }
    }
}
