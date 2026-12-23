using ByteCommander.Core.Archives;

namespace ByteCommander.Services;

// Розпакування з архіву будь-якого формату (7z, mdz, rar, tar, zip): той самий клас, окремий файл.
public sealed partial class FileOperation
{
    /// <param name="selected">Шляхи в архіві (файли чи каталоги); порожній список — увесь архів.</param>
    /// <param name="baseDir">Каталог в архіві, відносно якого будуються шляхи в призначенні.</param>
    /// <param name="newName">Нове ім’я, якщо копіюється один файл не в каталог.</param>
    public void Extract(ArchiveSession archives, string archive, IReadOnlyList<string> selected, string baseDir,
        string destDir, CancellationToken ct, string? newName = null)
    {
        st.Phase = "Підрахунок…";
        var index = archives.Open(archive);
        bool Wanted(ArchiveEntry e) => selected.Count == 0
            || selected.Any(s => e.Path == s || e.Path.StartsWith(s + "/", StringComparison.Ordinal));

        var files = index.Files.Where(Wanted).ToList();
        long bytes = files.Sum(f => f.Size);
        st.TotalFiles += files.Count;
        st.TotalBytes += bytes;
        if (selected.Count == 0)
            foreach (var bad in index.Rejected) Errors.Add($"{bad}: небезпечний шлях в архіві — пропущено");

        var password = files.Any(f => f.IsEncrypted) ? archives.PasswordFor(archive, ct) : null;

        var root = Path.GetFullPath(destDir).TrimEnd('\\') + "\\";
        Directory.CreateDirectory(root);
        EnsureFreeSpace(root, bytes);
        st.Phase = "Розпакування";

        string Relative(string path) => baseDir.Length == 0 ? path : path[(baseDir.Length + 1)..];

        // Спершу каталоги: так порожні теж опиняться в призначенні.
        foreach (var dir in Directories(index, selected, baseDir))
            if (SafeTarget(root, Relative(dir), dir, isDirectory: true) is { } target)
                TryEntry(dir, () => Directory.CreateDirectory(target));

        if (files.Count == 0) return;
        var mark = ZoneMark.Read(archive);
        archives.Read(archive, password, Wanted, (e, input) =>
        {
            ExtractEntry(archive, mark, e, input, root, newName ?? Relative(e.Path), ct);
            return true;
        }, ct);
    }

    void ExtractEntry(string archive, byte[]? mark, ArchiveEntry e, Stream input, string root, string relative, CancellationToken ct)
    {
        st.Current = e.Path;
        if (e.IsLink)
        {
            Errors.Add($"{e.Path}: посилання в архіві — пропущено");
            return;
        }
        if (SafeTarget(root, relative, e.Path, isDirectory: false) is not { } target) return;
        if (!TryEntry(e.Path, () => Directory.CreateDirectory(Path.GetDirectoryName(target)!))) return;
        if (!ClaimTarget(archive + " → " + e.Path, ref target, e.Size, out var seen)) return;
        TryEntry(e.Path, () => AtomicWrite.WriteViaTemp(target, tmp =>
        {
            var crc = new Crc32();
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                Pump(input, output, ct, crc, e.Size);
                // Бібліотека цього не перевіряє: пошкоджені дані замінили б справний файл.
                if (output.Length != e.Size || (e.Crc != 0 && crc.Value != e.Crc))
                    throw new InvalidDataException("дані в архіві пошкоджені (не збігається контрольна сума)");
            }
            ZoneMark.Apply(mark, tmp);   // до часу: запис потоку змінює дату файлу
            if (e.Modified.Year >= 1980) File.SetLastWriteTime(tmp, e.Modified);
            EnsureUnchanged(target, seen);
        }));
        st.DoneFiles++; // пропущені через конфлікт уже враховані в SkipProgress
    }

    bool TryEntry(string name, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Errors.Add($"{name}: {ex.Message}");
            return false;
        }
    }

    string? SafeTarget(string root, string relative, string name, bool isDirectory)
    {
        if (EntryTarget(root, relative) is not { } target)
        {
            Errors.Add($"{name}: небезпечне ім’я в архіві — пропущено");
            return null;
        }
        if (LinkOnPath(root, isDirectory ? target : Path.GetDirectoryName(target)!) is { } link)
        {
            Errors.Add($"{name}: «{link}» — посилання / точка з’єднання, пропущено, щоб не писати в її ціль");
            return null;
        }
        return target;
    }

    /// <summary>Імена пристроїв Windows: запис у «NUL» чи «COM1» не створив би файлу.</summary>
    static bool IsReservedName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
               || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³'));
    }

    static IEnumerable<string> Directories(ArchiveIndex index, IReadOnlyList<string> selected, string baseDir)
    {
        var pending = new Stack<string>(selected.Count == 0 ? [baseDir] : selected.Where(s => index.List(s) != null));
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            if (dir != baseDir) yield return dir;
            foreach (var child in index.List(dir) ?? [])
                if (child.IsDirectory) pending.Push(child.Path);
        }
    }

    static void EnsureFreeSpace(string root, long needed)
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return; }
        if (needed > free)
            throw new IOException($"Недостатньо місця: потрібно {SizeFormat.FormatSize(needed)}, вільно {SizeFormat.FormatSize(free)}.");
    }
}
