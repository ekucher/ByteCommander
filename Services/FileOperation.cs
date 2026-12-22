using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using static ByteCommander.Platform.Windows.ExactPath;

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
public sealed partial class FileOperation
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
            if (PathEquals(s, d))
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
            bool movesLinkOnly = isDir && move && SameVolume(s, d) && File.GetAttributes(s).HasFlag(FileAttributes.ReparsePoint);
            if (isDir && (IsSubPathOf(d, s) || (!movesLinkOnly && IsInside(d, s))))
                throw new IOException($"Неможливо {(move ? "перемістити" : "скопіювати")} каталог «{Path.GetFileName(s)}» сам у себе.");

            bool fast = move && SameVolume(s, d) && !File.Exists(d) && !Directory.Exists(d);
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
            foreach (var f in SharedFile.ScanFiles(path, ct))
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
            if (move && SameVolume(src, dst))
            {
                // MoveFileEx атомарний: при збої наявний файл призначення лишається цілим.
                AtomicWrite.WithoutReadOnly(dst, () => File.Move(src, dst, overwrite: true));
                st.DoneBytes += len;
            }
            else
            {
                var lost = new List<string>();
                AtomicWrite.WriteViaTemp(dst, tmp =>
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
                if (move) AtomicWrite.WithoutReadOnly(src, () => File.Delete(src));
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
        using var input = SharedFile.OpenShared(src, FileOptions.SequentialScan);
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
                    if (!zone && !SharedFile.FilesEqual(src + name, dst + name, ct)) lost.Add(name.Split(':')[1]);
                    continue;
                }
                using var input = SharedFile.OpenShared(src + name);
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

    /// <param name="limit">Скільки байтів дозволено записати: розмір, заявлений в архіві. Більше — «бомба» або пошкодження.</param>
    void Pump(Stream input, Stream output, CancellationToken ct, Crc32? crc = null, long limit = long.MaxValue)
    {
        var buf = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            int n;
            while ((n = input.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (n > limit) throw new InvalidDataException("даних більше, ніж заявлено в архіві — розпакування зупинено");
                limit -= n;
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
                    st.TotalFiles += SharedFile.ScanFiles(p, ct).Count();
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
            AtomicWrite.WithoutReadOnly(p, () => File.Delete(p));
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
    // Допоміжне
    // =====================================================================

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
