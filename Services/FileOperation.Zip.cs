using System.IO.Compression;
using System.Text;
using static ByteCommander.Platform.Windows.ExactPath;

namespace ByteCommander.Services;

// Пакування й розпакування ZIP: той самий клас, окремий файл (див. Services/FileOperation.cs).
public sealed partial class FileOperation
{
    public void Pack(IReadOnlyList<string> sources, string zipPath, CancellationToken ct)
    {
        st.Phase = "Підрахунок…";
        var entries = new List<(string full, string rel, bool dir)>();
        var unread = new List<string>();
        var links = new List<string>();
        foreach (var raw in sources)
        {
            var s = Path.GetFullPath(Exact(raw)).TrimEnd('\\');
            int baseLength = Plain(Path.GetDirectoryName(s)!).TrimEnd('\\').Length + 1;
            string Rel(string p) => Plain(p)[baseLength..].Replace('\\', '/');

            void AddFile(FileInfo f)
            {
                var full = Exact(f.FullName);
                entries.Add((full, Rel(full), false));
                st.TotalBytes += f.Length;
                st.TotalFiles++;
            }

            // Власний обхід замість DeepScan: усе, що не вдалося прочитати, має бути названо, а не пропущено мовчки.
            void Walk(DirectoryInfo dir, int depth)
            {
                ct.ThrowIfCancellationRequested();
                FileInfo[] files;
                DirectoryInfo[] dirs;
                try
                {
                    files = dir.GetFiles("*", Flat);
                    dirs = dir.GetDirectories("*", Flat);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unread.Add($"{dir.FullName}: {ex.Message}");
                    return;
                }
                foreach (var f in files) AddFile(f);
                foreach (var d in dirs)
                {
                    var full = Exact(d.FullName);
                    // Як і під час копіювання: вкладене посилання може вести на інший диск або назад у цей самий каталог.
                    if (IsLink(full))
                    {
                        links.Add($"{full}: символьне посилання / точку з’єднання пропущено");
                        continue;
                    }
                    entries.Add((full, Rel(full) + "/", true));
                    if (depth >= SharedFile.DeepScan.MaxRecursionDepth) unread.Add($"{full}: надто глибока вкладеність");
                    else Walk(new DirectoryInfo(full), depth + 1);
                }
            }

            if (Directory.Exists(s))
            {
                entries.Add((s, Rel(s) + "/", true));
                Walk(new DirectoryInfo(s), 0);
            }
            else if (File.Exists(s)) AddFile(new FileInfo(s));
            else unread.Add($"{s}: не знайдено");
        }

        if (!ClaimTarget("", ref zipPath, 0, out var seen)) return;

        st.Phase = "Пакування";
        bool replacing = File.Exists(zipPath);   // після «Перейменувати» ім’я вже вільне
        // Архів пишеться у тимчасовий файл: при збої/скасуванні наявний архів з тим самим ім’ям не втрачається.
        AtomicWrite.WriteViaTemp(zipPath, tmp =>
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var e in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    st.Current = e.full;
                    if (e.dir)
                    {
                        zip.CreateEntry(e.rel);
                        continue;
                    }
                    // Спершу відкрити джерело: інакше в архіві лишився б порожній запис замість файлу.
                    FileStream input;
                    try
                    {
                        input = SharedFile.OpenShared(e.full, FileOptions.SequentialScan);
                    }
                    catch (Exception ex)
                    {
                        unread.Add($"{e.full}: {ex.Message}");
                        st.DoneFiles++;
                        continue;
                    }
                    // Збій посеред читання зриває все пакування: обрізаний запис з архіву вже не прибрати.
                    using (input)
                    {
                        var entry = zip.CreateEntry(e.rel, CompressionLevel.Optimal);
                        var t = File.GetLastWriteTime(e.full);
                        if (t.Year >= 1980 && t.Year <= 2107) entry.LastWriteTime = t;
                        using var output = entry.Open();
                        Pump(input, output, ct);
                    }
                    st.DoneFiles++;
                }
            }
            if (replacing && unread.Count > 0)
                throw new IOException("Архів не замінено, бо не всі файли вдалося прочитати. Попередній архів залишено.\n\n"
                                      + string.Join("\n", unread.Take(15)));
            EnsureUnchanged(zipPath, seen);
        });
        Errors.AddRange(links);
        Errors.AddRange(unread);
    }

    public void Unpack(IReadOnlyList<string> zips, string destDir, CancellationToken ct)
    {
        st.Phase = "Підрахунок…";
        foreach (var z in zips)
        {
            try
            {
                using var a = ZipFile.Open(z, ZipArchiveMode.Read, ZipNameEncoding);
                foreach (var e in a.Entries)
                {
                    st.TotalBytes += e.Length;
                    st.TotalFiles++;
                }
            }
            catch (Exception ex)
            {
                Errors.Add($"{z}: {ex.Message}");
            }
        }

        var root = Path.GetFullPath(destDir).TrimEnd('\\') + "\\";
        Directory.CreateDirectory(root);
        EnsureFreeSpace(root, st.TotalBytes);
        st.Phase = "Розпакування";
        foreach (var z in zips)
        {
            ZipArchive archive;
            try { archive = ZipFile.Open(z, ZipArchiveMode.Read, ZipNameEncoding); }
            catch { continue; }

            var mark = ZoneMark.Read(z);
            using (archive)
            {
                foreach (var e in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    st.Current = e.FullName;
                    if (EntryTarget(root, e.FullName) is not { } target)
                    {
                        Errors.Add($"{e.FullName}: небезпечний шлях в архіві — пропущено");
                        continue;
                    }
                    bool isDirEntry = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\') || e.Name.Length == 0;
                    if (LinkOnPath(root, isDirEntry ? target : Path.GetDirectoryName(target)!) is { } link)
                    {
                        Errors.Add($"{e.FullName}: «{link}» — посилання / точка з’єднання, пропущено, щоб не писати в її ціль");
                        st.DoneFiles++;
                        continue;
                    }
                    try
                    {
                        if (isDirEntry)
                        {
                            Directory.CreateDirectory(target);
                            st.DoneFiles++;
                            continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        if (!ClaimTarget(z + " → " + e.FullName, ref target, e.Length, out var seen)) continue;
                        AtomicWrite.WriteViaTemp(target, tmp =>
                        {
                            var crc = new Crc32();
                            using (var input = e.Open())
                            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                            {
                                Pump(input, output, ct, crc, e.Length);
                                // .NET сам цього не перевіряє: пошкоджені дані замінили б справний файл.
                                if (output.Length != e.Length || crc.Value != e.Crc32)
                                    throw new InvalidDataException("дані в архіві пошкоджені (не збігається контрольна сума)");
                            }
                            ZoneMark.Apply(mark, tmp);   // до часу: запис потоку змінює дату файлу
                            File.SetLastWriteTime(tmp, e.LastWriteTime.DateTime);
                            EnsureUnchanged(target, seen);
                        });
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Errors.Add($"{e.FullName}: {ex.Message}");
                    }
                    st.DoneFiles++;
                }
            }
        }
    }

    /// <summary>
    /// Куди розпакувати запис архіву; null — запис вказує за межі каталогу <paramref name="root"/>, в іменований потік
    /// або на пристрій (NUL, COM1).
    /// </summary>
    static string? EntryTarget(string root, string name)
    {
        // Чи перетворить GetFullPath «NUL» на пристрій, залежить від версії Windows, тому перевіряємо самі.
        if (name.Split('/', '\\').Any(IsReservedName)) return null;
        // Нормалізуємо відносно умовного кореня: так «..» і абсолютні шляхи видно незалежно від виду root.
        const string Probe = @"C:\bytecommander-unpack-root\";
        var full = Path.GetFullPath(Path.Combine(Probe, name));
        if (!full.StartsWith(Probe, StringComparison.OrdinalIgnoreCase)) return null;
        var relative = full[Probe.Length..];
        // «файл:назва» — це іменований потік NTFS, а не файл: запис лишив би сторонні дані.
        return relative.Contains(':') ? null : root + relative;
    }

    static Encoding ZipNameEncoding => TextEncodings.OemCodePage();
}
