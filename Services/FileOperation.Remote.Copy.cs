using ByteCommander.Core.Vfs;

namespace ByteCommander.Services;

// Копіювання окремих елементів між локальним диском і серверами.
public sealed partial class FileOperation
{
    /// <summary>Межа рекурсії: захист від циклів із посилань, яких сервер не позначив.</summary>
    const int MaxDepth = 64;

    bool CopyEntry(RemoteRun run, Node src, VfsEntry entry, Node dir, string name, int depth)
    {
        run.Ct.ThrowIfCancellationRequested();
        st.Current = src.Display;
        if (!IsSafeName(name, dir))
        {
            Errors.Add($"{src.Display}: небезпечне або недопустиме ім’я «{name}» — пропущено");
            SkipProgress(entry.Size);
            return false;
        }
        try
        {
            bool sameStore = src.SameStore(dir);
            var existing = Existing(run, dir, name);
            if (run.Move && sameStore && !(entry.IsDirectory && existing?.IsDirectory == true)
                && TryRename(run, src, entry, dir, name, existing) is { } renamed)
                return renamed;

            // Вибране посилання копіюється вмістом цілі; знайдене всередині дерева не обходиться.
            if (entry.IsLink && (run.Move || depth > 0))
            {
                Errors.Add(run.Move ? LinkMoveError(src) : $"{src.Display}: символьне посилання пропущено");
                return false;
            }
            return entry.IsDirectory
                ? CopyDirectory(run, src, entry, dir, name, existing, depth)
                : CopyOneFile(run, src, entry, dir, name, existing);
        }
        catch (SelfCopyException)
        {
            Errors.Add($"{src.Display}: призначення — це саме джерело або лежить усередині нього — пропущено");
            return false;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            run.Ct.ThrowIfCancellationRequested();
            Errors.Add($"{src.Display}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Переміщення в межах сервера. null — перейменувати не вдалося, треба копіювати.</summary>
    bool? TryRename(RemoteRun run, Node src, VfsEntry entry, Node dir, string name, VfsEntry? existing)
    {
        var target = dir.Child(name);
        if (existing != null)
        {
            // Посилання поверх наявного могло б замінити власну ціль посиланням на себе.
            if (entry.IsDirectory || existing.IsDirectory || entry.IsLink)
            {
                Errors.Add($"{target.Display}: вже існує — {src.Display} не переміщено");
                SkipProgress(entry.Size);
                return false;
            }
            if (!ClaimRemote(run, src, dir, ref name, existing, entry.Size)) return false;
            target = dir.Child(name);
        }
        bool replace = existing != null && Existing(run, dir, name) != null;
        try
        {
            var at = target.Remote!;
            run.Session.Run(at, p => p.RenameAsync(src.Remote!.Path, at.Path, replace, run.Ct), run.Ct);
        }
        catch (IOException)
        {
            run.Ct.ThrowIfCancellationRequested();
            if (existing != null) throw;
            return null; // наприклад, інша файлова система на сервері
        }
        Remember(run, dir, name, entry);
        st.DoneFiles++;
        st.DoneBytes += entry.Size;
        return true;
    }

    bool CopyDirectory(RemoteRun run, Node src, VfsEntry entry, Node dir, string name, VfsEntry? existing, int depth)
    {
        var target = dir.Child(name);
        if (depth >= MaxDepth) throw new IOException("занадто глибока вкладеність");
        if (existing is { IsDirectory: false }) throw new IOException($"{target.Display}: вже існує файл з таким ім’ям");
        if (existing is { IsLink: true })
            throw new IOException($"{target.Display}: це посилання — пропущено, щоб не писати в його ціль");

        var children = run.Move && existing != null ? ListSourceInto(run, src, target) : ListSource(run, src);
        if (existing == null)
        {
            CreateDirectoryAt(run, target);
            Remember(run, dir, name, entry);
        }

        bool ok = true;
        foreach (var child in children)
        {
            if (IsTraversal(child.Name))
            {
                Errors.Add($"{src.Display}: небезпечне ім’я «{child.Name}» — пропущено");
                ok = false;
            }
            else ok &= CopyEntry(run, src.Child(child.Name), child, target, child.Name, depth + 1);
        }

        // Після вмісту: запис у каталог змінює його дату.
        SetDirectoryTime(run, target, entry.ModifiedUtc);

        if (run.Move && src.Remote == null && NamedStreams(src) is { Length: > 0 } streams)
        {
            Errors.Add($"{src.Display}: іменовані потоки ({streams}) не переносяться — джерело не видалено");
            ok = false;
        }
        if (run.Move && ok) DeleteSourceDirectory(run, src);
        return ok;
    }

    bool CopyOneFile(RemoteRun run, Node src, VfsEntry entry, Node dir, string name, VfsEntry? existing)
    {
        long size = entry.Size;
        var modified = entry.ModifiedUtc;
        if (entry.IsLink)
        {
            var real = LinkTarget(run, src);
            size = real?.Size ?? -1;
            modified = real?.ModifiedUtc ?? modified;
        }
        long len = Math.Max(0, size);
        if (existing is { IsDirectory: true })
        {
            Errors.Add($"{dir.Child(name).Display}: вже існує каталог з таким ім’ям");
            SkipProgress(len);
            return false;
        }
        if (existing != null && !ClaimRemote(run, src, dir, ref name, existing, len)) return false;

        var target = dir.Child(name);
        long before = st.DoneBytes;
        try
        {
            CopyContent(run, src, target, size, modified);
            Remember(run, dir, name, entry);
            if (run.Move) DeleteSourceFile(run, src, entry);
            return true;
        }
        finally
        {
            st.DoneBytes = before + len;
            st.DoneFiles++;
        }
    }

    /// <param name="size">Очікуваний розмір джерела; -1 — невідомий (посилання).</param>
    void CopyContent(RemoteRun run, Node src, Node target, long size, DateTime modified)
    {
        if (src.Remote == null)
        {
            Upload(run, () => SharedFile.OpenShared(src.Local, FileOptions.SequentialScan), target, modified,
                n => st.DoneBytes += n);
        }
        else if (target.Remote == null)
        {
            AtomicWrite.WriteViaTemp(target.Local, tmp =>
            {
                Download(run, src, tmp, size, n => st.DoneBytes += n);
                if (IsRealDate(modified)) File.SetLastWriteTimeUtc(tmp, modified);
            });
        }
        else
        {
            // Між серверами (або копія на тому самому): через тимчасовий файл на цьому ПК.
            var relay = Path.Combine(Path.GetTempPath(), $"ByteCommander-{Guid.NewGuid():N}.bctmp");
            try
            {
                long before = st.DoneBytes, moved = 0;
                void Half(int n) => st.DoneBytes = before + (moved += n) / 2;
                Download(run, src, relay, size, Half);
                Upload(run, () => SharedFile.OpenShared(relay, FileOptions.SequentialScan), target, modified, Half);
            }
            finally
            {
                AtomicWrite.TryDelete(relay);
            }
        }
    }

    static void Download(RemoteRun run, Node src, string file, long size, Action<int> count)
    {
        var at = src.Remote!;
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var counting = new CountingStream(output, count, run.Ct);
        run.Session.Transfer(at, p => p.DownloadAsync(at.Path, counting, run.Ct), run.Ct);
        output.Flush();
        if (size >= 0 && output.Length != size)
            throw new IOException($"отримано {output.Length} байт із {size} — файл не збережено");
    }

    /// <summary>Запис на сервер: тимчасовий файл поруч, перевірка розміру, заміна перейменуванням.</summary>
    void Upload(RemoteRun run, Func<Stream> open, Node target, DateTime modified, Action<int> count, bool overwrite = true)
    {
        var at = target.Remote!;
        // Не розрізати сурогатну пару: половинка в UTF-8 стала б іншим іменем, і тимчасовий файл загубився б.
        int cut = at.Name.Length > 60 ? (char.IsHighSurrogate(at.Name[59]) ? 59 : 60) : at.Name.Length;
        var name = at.Name[..cut];
        var tmp = target.Parent!.Child($".{name}.{Guid.NewGuid():N}.bctmp").Remote!;
        bool renaming = false;
        try
        {
            long sent;
            using (var input = open())
            {
                var counting = new CountingStream(input, count, run.Ct);
                run.Session.Transfer(tmp, p => p.UploadAsync(counting, tmp.Path, run.Ct), run.Ct);
                sent = input.Length;
            }
            var stat = run.Session.Read(tmp, p => p.StatAsync(tmp.Path, run.Ct), run.Ct);
            if (stat == null || stat.Size != sent)
                throw new IOException($"{target.Display}: на сервері {stat?.Size ?? 0} байт із {sent} — файл не замінено");
            if (IsRealDate(modified)) SetRemoteTime(run, tmp, modified);
            run.Ct.ThrowIfCancellationRequested();
            renaming = true;
            run.Session.Run(at, p => p.RenameAsync(tmp.Path, at.Path, overwrite, run.Ct), run.Ct);
        }
        catch
        {
            CleanUp(run, tmp, at, renaming);
            throw;
        }
    }

    void CleanUp(RemoteRun run, VfsPath tmp, VfsPath target, bool renaming)
    {
        try
        {
            if (run.Session.Read(tmp, p => p.StatAsync(tmp.Path, CancellationToken.None), CancellationToken.None) == null) return;
            // Сервер без атомарної заміни міг уже видалити старий файл: тоді тимчасовий — єдина копія.
            if (renaming && run.Session.Read(target,
                    p => p.StatAsync(target.Path, CancellationToken.None), CancellationToken.None) == null)
            {
                Errors.Add($"{target}: заміна не вдалася, новий вміст залишено у файлі {tmp}");
                return;
            }
            run.Session.Run(tmp, p => p.DeleteFileAsync(tmp.Path, CancellationToken.None), CancellationToken.None);
        }
        catch (Exception ex)
        {
            Errors.Add($"{tmp}: тимчасовий файл не прибрано ({ex.Message})");
        }
    }

    // =====================================================================
    // Видалення джерела після переміщення
    // =====================================================================

    static void DeleteSourceFile(RemoteRun run, Node src, VfsEntry copied)
    {
        if (src.Remote is { } at)
        {
            var now = run.Session.Read(at, p => p.StatAsync(at.Path, run.Ct), run.Ct);
            if (now == null || now.Size != copied.Size || now.ModifiedUtc != copied.ModifiedUtc)
                throw new IOException("файл змінився під час передавання — джерело не видалено");
            run.Session.Run(at, p => p.DeleteFileAsync(at.Path, run.Ct), run.Ct);
            return;
        }
        if (NamedStreams(src) is { Length: > 0 } streams)
            throw new IOException($"іменовані потоки ({streams}) не переносяться — джерело не видалено");
        var info = new FileInfo(src.Local);
        if (info.Length != copied.Size || info.LastWriteTimeUtc != copied.ModifiedUtc)
            throw new IOException("файл змінився під час передавання — джерело не видалено");
        AtomicWrite.WithoutReadOnly(src.Local, () => File.Delete(src.Local));
    }

    static void DeleteSourceDirectory(RemoteRun run, Node src)
    {
        if (src.Remote is { } at)
        {
            run.Session.Run(at, p => p.DeleteDirectoryAsync(at.Path, run.Ct), run.Ct);
            return;
        }
        var di = new DirectoryInfo(src.Local);
        di.Attributes = FileAttributes.Directory;
        di.Delete(false);
    }

    /// <summary>Потоки NTFS, які сервер не прийме; позначка «з інтернету» не рахується.</summary>
    static string NamedStreams(Node src) => string.Join(", ", NativeMethods.AlternateStreams(src.Local)
        .Where(n => !n.StartsWith(":Zone.Identifier:", StringComparison.OrdinalIgnoreCase))
        .Select(n => n.Split(':')[1]));

    // =====================================================================
    // Конфлікти та імена
    // =====================================================================

    /// <summary>
    /// Те саме, що <see cref="ClaimTarget"/>, для призначення віддаленої операції. Записане цією ж операцією
    /// не замінюється ніколи: інакше «a» і «A» із сервера на диску Windows стали б одним файлом.
    /// </summary>
    bool ClaimRemote(RemoteRun run, Node src, Node dir, ref string name, VfsEntry existing, long skipBytes)
    {
        if (run.Written.Contains(Key(dir.Child(existing.Name))))
        {
            name = FreeName(run, dir, name, false, "");
            return true;
        }
        switch (Resolve(src.Display, dir.Child(existing.Name).Display))
        {
            case ConflictChoice.Skip:
                SkipProgress(skipBytes);
                return false;
            case ConflictChoice.Cancel:
                throw new OperationCanceledException();
            case ConflictChoice.Rename:
                name = FreeName(run, dir, name, false, "");
                return true;
            default:
                return true;
        }
    }

    static string Key(Node node) => node.Remote != null ? node.Display : node.Display.ToUpperInvariant();

    static void Remember(RemoteRun run, Node dir, string name, VfsEntry entry)
    {
        run.Written.Add(Key(dir.Child(name)));
        if (run.Targets.TryGetValue(Key(dir), out var names))
            names[name] = entry with { Name = name, IsLink = false };
    }

    /// <summary>"файл.txt" → "файл (2).txt"; із суфіксом: "файл - копія.txt".</summary>
    static string FreeName(RemoteRun run, Node dir, string name, bool isDir, string suffix)
    {
        int dot = isDir ? -1 : name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var ext = dot > 0 ? name[dot..] : "";
        for (int i = 1; i < 10000; i++)
        {
            var tag = suffix.Length > 0 ? (i == 1 ? suffix : $"{suffix} ({i})") : $" ({i + 1})";
            var candidate = stem + tag + ext;
            bool taken = dir.Remote == null
                ? Path.Exists(dir.Child(candidate).Local)
                : TargetNames(run, dir).Keys.Any(n => n.Equals(candidate, StringComparison.OrdinalIgnoreCase));
            if (!taken) return candidate;
        }
        throw new IOException("Не вдалося підібрати вільне ім’я.");
    }

    /// <summary>Ім’я, здатне вивести за межі каталогу.</summary>
    static bool IsTraversal(string name) =>
        name is "" or "." or ".." || name.Contains('/') || name.Any(char.IsControl) || name.Split('\\').Contains("..");

    static bool IsSafeName(string name, Node dir)
    {
        if (IsTraversal(name) || name.Contains('\\')) return false;
        if (dir.Remote != null) return true;
        // Крапку чи пробіл у кінці Windows відкинула б, і запис пішов би в сусідній файл.
        return name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name[^1] is not ('.' or ' ') && !IsReservedName(name);
    }

    static string LinkMoveError(Node src) =>
        $"{src.Display}: це посилання — переміщення між різними місцями не підтримується (скопіюйте вміст)";

    static bool IsFileError(Exception ex) => ex is not (OperationCanceledException or RemoteLostException);

    static bool IsRealDate(DateTime utc) => utc.Year >= 1980;
}
