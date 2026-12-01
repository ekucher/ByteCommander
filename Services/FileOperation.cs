using System.Buffers;
using System.Globalization;
using System.Text;
using static ByteCommander.Util;
using System.IO.Compression;

namespace ByteCommander.Services;

public enum ConflictChoice { Overwrite, OverwriteAll, Skip, SkipAll, Rename, Cancel }

/// <summary>Стан операції; пише робочий потік, читає UI-таймер.</summary>
public sealed class ProgressState
{
    public long TotalBytes;
    public long DoneBytes;
    public int TotalFiles;
    public int DoneFiles;
    public volatile string Phase = "";
    public volatile string Current = "";
}

/// <summary>Копіювання, переміщення, видалення, пакування в ZIP з прогресом і вирішенням конфліктів.</summary>
public sealed class FileOperation
{
    readonly ProgressState st;
    readonly Func<string, string, ConflictChoice> ask;
    ConflictChoice? remembered;

    const FileAttributes CopyableAttrs = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System |
                                         FileAttributes.Archive | FileAttributes.NotContentIndexed;

    static readonly EnumerationOptions Flat = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    public List<string> Errors { get; } = new();

    public FileOperation(ProgressState state, Func<string, string, ConflictChoice> askConflict)
    {
        st = state;
        ask = askConflict;
    }

    // =====================================================================
    // Копіювання / переміщення
    // =====================================================================

    /// <param name="dest">Каталог призначення або (для одного джерела) нове повне ім’я.</param>
    public void Transfer(IReadOnlyList<string> sources, string dest, bool move, CancellationToken ct)
    {
        st.Phase = "Підготовка…";
        bool destIsDir = Directory.Exists(dest) || dest.EndsWith('\\') || dest.EndsWith('/') || sources.Count > 1;
        dest = Path.GetFullPath(dest);

        var plan = new List<(string src, string dst, bool fast)>();
        foreach (var raw in sources)
        {
            var full = Path.GetFullPath(Exact(raw));
            if (string.Equals(Path.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase))
            {
                Errors.Add($"{full}: корінь диска не можна {(move ? "перемістити" : "скопіювати")} цілком");
                continue;
            }
            var s = full.TrimEnd('\\', '/');
            bool isDir = Directory.Exists(s);
            if (!isDir && !File.Exists(s)) { Errors.Add($"{s}: не знайдено"); continue; }

            var d = destIsDir ? Exact(Path.Combine(dest, Path.GetFileName(s))) : dest;
            if (Util.PathEquals(s, d))
            {
                if (move) continue;                 // переміщення «на місце» — нічого робити
                d = UniqueName(d, " - копія");      // копія в той самий каталог
            }
            else if (NativeMethods.IsSameObject(s, d) == true)
            {
                // Той самий об’єкт під іншим шляхом: «перемістити» означало б видалити єдину копію.
                if (move) { Errors.Add(SameObjectError(s, d)); continue; }
                d = UniqueName(d, " - копія");
            }
            // Переміщення посилання в межах тому переносить лише саме посилання, тож його ціль тут не важить.
            bool movesLinkOnly = isDir && move && Util.SameVolume(s, d) && File.GetAttributes(s).HasFlag(FileAttributes.ReparsePoint);
            if (isDir && (Util.IsSubPathOf(d, s) || (!movesLinkOnly && IsInside(d, s))))
                throw new IOException($"Неможливо {(move ? "перемістити" : "скопіювати")} каталог «{Path.GetFileName(s)}» сам у себе.");

            bool fast = move && Util.SameVolume(s, d) && !File.Exists(d) && !Directory.Exists(d);
            plan.Add((s, d, fast));
        }

        Directory.CreateDirectory(destIsDir ? dest : Path.GetDirectoryName(dest)!);

        st.Phase = "Підрахунок…";
        foreach (var p in plan)
        {
            if (p.fast) st.TotalFiles++;
            else Count(p.src, ct);
        }

        st.Phase = move ? "Переміщення" : "Копіювання";
        foreach (var p in plan)
        {
            ct.ThrowIfCancellationRequested();
            if (p.fast)
            {
                st.Current = p.src;
                try
                {
                    if (Directory.Exists(p.src)) Directory.Move(p.src, p.dst);
                    else File.Move(p.src, p.dst);
                    st.DoneFiles++;
                    continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Count(p.src, ct); // не вдалося перейменувати — переходимо на копіювання+видалення
                }
            }

            if (Directory.Exists(p.src)) CopyDir(p.src, p.dst, move, ct, 0);
            else CopyFile(p.src, p.dst, move, ct);
        }
    }

    void Count(string path, CancellationToken ct)
    {
        try
        {
            if (File.Exists(path))
            {
                st.TotalFiles++;
                st.TotalBytes += new FileInfo(path).Length;
                return;
            }
            foreach (var f in Util.ScanFiles(path, ct))
            {
                st.TotalFiles++;
                st.TotalBytes += f.Length;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* підрахунок лише для прогресу */ }
    }

    bool CopyDir(string src, string dst, bool move, CancellationToken ct, int depth)
    {
        ct.ThrowIfCancellationRequested();
        var di = new DirectoryInfo(src);
        if (File.Exists(dst)) { Errors.Add($"{dst}: вже існує файл з таким ім’ям"); return false; }
        // Посилання/з’єднання: вкладені не обходимо ніколи; саме вибране — можна скопіювати вміст,
        // але не переміщувати на інший диск: це видалило б справжні файли цілі посилання.
        if (di.Attributes.HasFlag(FileAttributes.ReparsePoint) && (depth > 0 || move))
        {
            Errors.Add(depth > 0
                ? $"{src}: символьне посилання / точку з’єднання пропущено"
                : $"{src}: це посилання / точка з’єднання — переміщення на інший диск не підтримується (скопіюйте його вміст)");
            return false;
        }

        // Вкладений каталог призначення може бути тим самим, що й джерело (точка з’єднання всередині цілі).
        if (Directory.Exists(dst) && IsUnsafeTarget(src, dst, move)) return false;
        // Запис «крізь» посилання змінив би файли в зовсім іншому місці, ніж бачить користувач.
        if (IsLink(dst))
        {
            Errors.Add($"{dst}: це посилання / точка з’єднання — {src} пропущено, щоб не писати в її ціль");
            return false;
        }

        FileInfo[] files;
        DirectoryInfo[] dirs;
        try
        {
            Directory.CreateDirectory(dst);
            files = di.GetFiles("*", Flat);
            dirs = di.GetDirectories("*", Flat);
        }
        catch (Exception ex)
        {
            Errors.Add($"{src}: {ex.Message}");
            return false;
        }

        bool ok = true;
        foreach (var f in files) ok &= CopyFile(Exact(f.FullName), Exact(Path.Combine(dst, f.Name)), move, ct);
        foreach (var d in dirs) ok &= CopyDir(Exact(d.FullName), Exact(Path.Combine(dst, d.Name)), move, ct, depth + 1);

        // До часових міток: запис потоку змінює дату каталогу.
        try
        {
            var lost = CopyStreams(src, dst, ct);
            if (lost.Count > 0)
            {
                Errors.Add(LostStreamsError(src, lost, move));
                ok = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Errors.Add($"{src}: {ex.Message}");
            ok = false;
        }

        try
        {
            Directory.SetLastWriteTimeUtc(dst, di.LastWriteTimeUtc);
            var target = new DirectoryInfo(dst);
            target.Attributes = FileAttributes.Directory | (di.Attributes & CopyableAttrs & ~FileAttributes.ReadOnly);
        }
        catch { /* атрибути каталогу — не критично */ }

        if (move && ok)
        {
            try
            {
                di.Attributes = FileAttributes.Directory;
                di.Delete(false);
            }
            catch (Exception ex)
            {
                Errors.Add($"{src}: {ex.Message}");
                ok = false;
            }
        }
        return ok;
    }

    bool CopyFile(string src, string dst, bool move, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        st.Current = src;
        long len = 0;
        try { len = new FileInfo(src).Length; } catch { }

        if (Directory.Exists(dst))
        {
            Errors.Add($"{dst}: вже існує каталог з таким ім’ям");
            SkipProgress(len);
            return false;
        }
        if (File.Exists(dst) && IsUnsafeTarget(src, dst, move))
        {
            SkipProgress(len);
            return false;
        }
        if (!ClaimTarget(src, ref dst, len)) return false;

        long before = st.DoneBytes;
        try
        {
            if (move && Util.SameVolume(src, dst))
            {
                // MoveFileEx атомарний: при збої наявний файл призначення лишається цілим.
                WithoutReadOnly(dst, () => File.Move(src, dst, overwrite: true));
                st.DoneBytes += len;
            }
            else
            {
                var lost = new List<string>();
                WriteViaTemp(dst, tmp =>
                {
                    CopyContent(src, tmp, ct);
                    lost = CopyStreams(src, tmp, ct);
                    File.SetCreationTimeUtc(tmp, File.GetCreationTimeUtc(src));
                    File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(src));
                });
                File.SetAttributes(dst, File.GetAttributes(src) & CopyableAttrs);
                if (lost.Count > 0)
                {
                    Errors.Add(LostStreamsError(src, lost, move));
                    st.DoneFiles++;
                    return false;
                }
                if (move) WithoutReadOnly(src, () => File.Delete(src));
            }
            st.DoneFiles++;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Errors.Add($"{src}: {ex.Message}");
            st.DoneBytes = before + len;
            st.DoneFiles++;
            return false;
        }
    }

    void CopyContent(string src, string dst, CancellationToken ct)
    {
        using var input = OpenShared(src, FileOptions.SequentialScan);
        using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1);
        try { output.SetLength(input.Length); } catch { }
        Pump(input, output, ct);
        output.SetLength(output.Position);
    }

    static string LostStreamsError(string src, List<string> lost, bool move) =>
        $"{src}: не вдалося перенести іменовані потоки ({string.Join(", ", lost)})" + (move ? " — джерело не видалено" : "");

    /// <summary>
    /// Перенести іменовані потоки NTFS файлу чи каталогу (позначка «з інтернету», примітки програм тощо).
    /// Наявний у призначенні потік з іншим вмістом (злиття каталогів) не перезаписується.
    /// </summary>
    /// <returns>Назви потоків, які перенести не вдалося (наприклад, на FAT32 їх немає куди записати).</returns>
    List<string> CopyStreams(string src, string dst, CancellationToken ct)
    {
        var lost = new List<string>();
        var names = NativeMethods.AlternateStreams(src);
        if (names.Count == 0) return lost;
        var existing = NativeMethods.AlternateStreams(dst).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            // Позначку «з інтернету» втрачає й Провідник; через неї переміщення не зриваємо.
            bool zone = name.StartsWith(":Zone.Identifier:", StringComparison.OrdinalIgnoreCase);
            try
            {
                if (existing.Contains(name))
                {
                    if (!zone && !FilesEqual(src + name, dst + name, ct)) lost.Add(name.Split(':')[1]);
                    continue;
                }
                using var input = OpenShared(src + name);
                using var output = new FileStream(dst + name, FileMode.Create, FileAccess.Write);
                var buf = new byte[81920];
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buf, 0, n);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                if (!zone) lost.Add(name.Split(':')[1]);
            }
        }
        return lost;
    }

    void Pump(Stream input, Stream output, CancellationToken ct, Crc32? crc = null)
    {
        var buf = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            int n;
            while ((n = input.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buf, 0, n);
                crc?.Append(buf.AsSpan(0, n));
                st.DoneBytes += n;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    // =====================================================================
    // Видалення назавжди
    // =====================================================================

    public void DeletePermanent(IReadOnlyList<string> paths, CancellationToken ct)
    {
        st.Phase = "Підрахунок…";
        paths = paths.Select(Exact).ToList();
        foreach (var p in paths)
        {
            if (File.Exists(p)) st.TotalFiles++;
            else
            {
                try
                {
                    st.TotalFiles += Util.ScanFiles(p, ct).Count();
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }

        st.Phase = "Видалення";
        foreach (var p in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(p)) DeleteDir(p, ct);
            else DeleteFile(p);
        }
    }

    void DeleteFile(string p)
    {
        st.Current = p;
        try
        {
            WithoutReadOnly(p, () => File.Delete(p));
        }
        catch (Exception ex)
        {
            Errors.Add($"{p}: {ex.Message}");
        }
        st.DoneFiles++;
    }

    void DeleteDir(string p, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var di = new DirectoryInfo(p);
        try
        {
            // Посилання/з’єднання видаляємо саме як посилання, не заходячи всередину.
            if (!di.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                foreach (var f in di.GetFiles("*", Flat)) DeleteFile(Exact(f.FullName));
                foreach (var d in di.GetDirectories("*", Flat)) DeleteDir(Exact(d.FullName), ct);
            }
            di.Attributes = FileAttributes.Directory;
            di.Delete(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Errors.Add($"{p}: {ex.Message}");
        }
    }

    // =====================================================================
    // ZIP
    // =====================================================================

    public void Pack(IReadOnlyList<string> sources, string zipPath, CancellationToken ct)
    {
        st.Phase = "Підрахунок…";
        var entries = new List<(string full, string rel, bool dir)>();
        var unread = new List<string>();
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
                    entries.Add((full, Rel(full) + "/", true));
                    if (depth >= DeepScan.MaxRecursionDepth) unread.Add($"{full}: надто глибока вкладеність");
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

        if (!ClaimTarget("", ref zipPath, 0)) return;

        st.Phase = "Пакування";
        bool replacing = File.Exists(zipPath);   // після «Перейменувати» ім’я вже вільне
        // Архів пишеться у тимчасовий файл: при збої/скасуванні наявний архів з тим самим ім’ям не втрачається.
        WriteViaTemp(zipPath, tmp =>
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
                        input = OpenShared(e.full, FileOptions.SequentialScan);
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
        });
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
        st.Phase = "Розпакування";
        foreach (var z in zips)
        {
            ZipArchive archive;
            try { archive = ZipFile.Open(z, ZipArchiveMode.Read, ZipNameEncoding); }
            catch { continue; }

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
                        if (!ClaimTarget(z + " → " + e.FullName, ref target, e.Length)) continue;
                        WriteViaTemp(target, tmp =>
                        {
                            var crc = new Crc32();
                            using (var input = e.Open())
                            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                            {
                                Pump(input, output, ct, crc);
                                // .NET сам цього не перевіряє: пошкоджені дані замінили б справний файл.
                                if (output.Length != e.Length || crc.Value != e.Crc32)
                                    throw new InvalidDataException("дані в архіві пошкоджені (не збігається контрольна сума)");
                            }
                            File.SetLastWriteTime(tmp, e.LastWriteTime.DateTime);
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

    // =====================================================================
    // Допоміжне
    // =====================================================================

    /// <summary>
    /// Куди розпакувати запис архіву; null — запис вказує за межі каталогу <paramref name="root"/> або в іменований потік.
    /// </summary>
    static string? EntryTarget(string root, string name)
    {
        // Нормалізуємо відносно умовного кореня: так «..» і абсолютні шляхи видно незалежно від виду root.
        const string Probe = @"C:\bytecommander-unpack-root\";
        var full = Path.GetFullPath(Path.Combine(Probe, name));
        if (!full.StartsWith(Probe, StringComparison.OrdinalIgnoreCase)) return null;
        var relative = full[Probe.Length..];
        // «файл:назва» — це іменований потік NTFS, а не файл: запис лишив би сторонні дані.
        return relative.Contains(':') ? null : root + relative;
    }

    static string SameObjectError(string src, string dst) =>
        $"{src}: джерело й призначення «{dst}» — той самий об’єкт, пропущено";

    /// <summary>
    /// Чи небезпечно писати з <paramref name="src"/> в наявний <paramref name="dst"/>: це той самий об’єкт або —
    /// під час переміщення, яке видаляє джерело, — перевірити це не вдалося. Причину додає до <see cref="Errors"/>.
    /// </summary>
    bool IsUnsafeTarget(string src, string dst, bool move)
    {
        bool? same = NativeMethods.IsSameObject(src, dst);
        if (same == false || (same == null && !move)) return false;
        Errors.Add(same == true
            ? SameObjectError(src, dst)
            : $"{src}: не вдалося перевірити, що «{dst}» — інший об’єкт, тому не переміщено");
        return true;
    }

    /// <summary>
    /// Чи лежить <paramref name="path"/> (можливо, ще не створений) усередині каталогу <paramref name="dir"/>,
    /// хоч би яким шляхом до нього дісталися.
    /// </summary>
    static bool IsInside(string path, string dir)
    {
        var existing = Path.GetDirectoryName(path);
        while (existing != null && !Directory.Exists(existing)) existing = Path.GetDirectoryName(existing);
        if (existing == null) return false;
        for (var p = NativeMethods.FinalPath(existing) ?? existing; p != null; p = Path.GetDirectoryName(p))
            if (NativeMethods.IsSameObject(p, dir) == true) return true;
        return false;
    }

    /// <summary>Чи є каталог символьним посиланням або точкою з’єднання (хмарні заглушки OneDrive сюди не входять).</summary>
    static bool IsLink(string dir) => new DirectoryInfo(dir) is { Exists: true, LinkTarget: not null };

    /// <summary>Перше посилання на шляху від <paramref name="root"/> (не включно) до <paramref name="dir"/>; null — немає.</summary>
    static string? LinkOnPath(string root, string dir)
    {
        var current = root.TrimEnd('\\');
        var relative = Path.GetRelativePath(root, dir);
        if (relative == ".") return null;
        foreach (var part in relative.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current + "\\" + part;
            if (IsLink(current)) return current;
        }
        return null;
    }

    ConflictChoice Resolve(string src, string dst)
    {
        if (remembered is { } r) return r;
        var c = ask(src, dst);
        switch (c)
        {
            case ConflictChoice.OverwriteAll:
                remembered = ConflictChoice.Overwrite;
                return ConflictChoice.Overwrite;
            case ConflictChoice.SkipAll:
                remembered = ConflictChoice.Skip;
                return ConflictChoice.Skip;
            default:
                return c;
        }
    }

    /// <summary>
    /// Якщо <paramref name="dst"/> вже існує — питає користувача, що робити.
    /// Повертає false, якщо об’єкт пропущено (прогрес враховано); при «Перейменувати» змінює <paramref name="dst"/>;
    /// при «Скасувати» кидає <see cref="OperationCanceledException"/>. При «Замінити» нічого не чіпає — заміну робить запис.
    /// </summary>
    bool ClaimTarget(string src, ref string dst, long skipBytes)
    {
        if (!File.Exists(dst)) return true;
        switch (Resolve(src, dst))
        {
            case ConflictChoice.Skip:
                SkipProgress(skipBytes);
                return false;
            case ConflictChoice.Cancel:
                throw new OperationCanceledException();
            case ConflictChoice.Rename:
                dst = UniqueName(dst);
                return true;
            default:
                return true;
        }
    }

    void SkipProgress(long len)
    {
        st.DoneBytes += len;
        st.DoneFiles++;
    }

    /// <summary>Кодування імен для ZIP без прапорця UTF-8 (Провідник пише їх у OEM-кодуванні, для uk-UA — CP866).</summary>
    static Encoding ZipNameEncoding
    {
        get
        {
            try { return TextEncodings.CodePage(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { return TextEncodings.CodePage(866); }
        }
    }

    /// <summary>"файл.txt" → "файл (2).txt"; із суфіксом: "файл - копія.txt", "файл - копія (2).txt".</summary>
    public static string UniqueName(string path, string suffix = "")
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        bool isDir = Directory.Exists(path);
        var stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
        var ext = isDir ? "" : Path.GetExtension(name);
        for (int i = 1; i < 100000; i++)
        {
            string tag = suffix.Length > 0 ? (i == 1 ? suffix : $"{suffix} ({i})") : $" ({i + 1})";
            var candidate = Path.Combine(dir, stem + tag + ext);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        throw new IOException("Не вдалося підібрати вільне ім’я.");
    }
}
