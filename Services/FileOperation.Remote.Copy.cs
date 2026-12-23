using ByteCommander.Core.Vfs;

namespace ByteCommander.Services;

// Копіювання окремих елементів між локальним диском і серверами.
public sealed partial class FileOperation
{
    /// <summary>Межа рекурсії: захист від циклів із посилань, яких сервер не позначив.</summary>
    const int MaxDepth = 64;

    /// <param name="parent">Каталог, який завершиться після цього елемента; null — вибраний користувачем.</param>
    void CopyEntry(RemoteRun run, Node src, VfsEntry entry, Node dir, string name, int depth, DirectoryEnd<RemoteRun>? parent)
    {
        st.Control.Wait(run.Ct);
        if (!IsSafeName(name, dir))
        {
            Errors.Add($"{src.Display}: небезпечне або недопустиме ім’я «{name}» — пропущено");
            SkipProgress(entry.Size);
            parent?.Fail();
            return;
        }
        // Далі — вже після попереднього файлу, якщо потік один.
        bool parallel = !entry.IsDirectory && run.Pool!.WaitSlot();
        if (run.Pool!.IsBusy(Key(dir.Child(name)))) run.Pool.Drain();
        st.Current = src.Display;
        bool ok = Guarded(run, src, () =>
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
                ? CopyDirectory(run, src, entry, dir, name, existing, depth, parent)
                : CopyOneFile(run, src, entry, dir, name, existing, parallel, parent);
        });
        if (!ok) parent?.Fail();
    }

    /// <summary>Помилка одного елемента не зупиняє операцію.</summary>
    bool Guarded(RemoteRun run, Node src, Func<bool> action)
    {
        try
        {
            return action();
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
        if (replace && ToReplace(run, dir, existing!) is { } seen) EnsureUnchanged(run, dir, seen);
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
        Remember(run, src, dir, name, entry);
        SkipProgress(entry.Size);
        return true;
    }

    /// <returns>false — каталог навіть не почато; вміст, який не вдався, врахує його завершення.</returns>
    bool CopyDirectory(RemoteRun run, Node src, VfsEntry entry, Node dir, string name, VfsEntry? existing, int depth,
        DirectoryEnd<RemoteRun>? parent)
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
            Remember(run, src, dir, name, entry);
        }

        var end = new DirectoryEnd<RemoteRun>(parent, (worker, ok) => FinishDirectory(worker, src, target, entry.ModifiedUtc, ok));
        foreach (var child in children)
        {
            if (IsTraversal(child.Name))
            {
                Errors.Add($"{src.Display}: небезпечне ім’я «{child.Name}» — пропущено");
                end.Fail();
            }
            else CopyEntry(run, src.Child(child.Name), child, target, child.Name, depth + 1, end);
        }
        end.Done(run, true);
        return true;
    }

    /// <summary>Каталог, увесь вміст якого вже оброблено; виконується з’єднанням того потоку, що закінчив останнім.</summary>
    bool FinishDirectory(RemoteRun run, Node src, Node target, DateTime modified, bool ok) => Guarded(run, src, () =>
    {
        // Після вмісту: запис у каталог змінює його дату.
        SetDirectoryTime(run, target, modified);

        if (run.Move && src.Remote == null && NamedStreams(src) is { Length: > 0 } streams)
        {
            Errors.Add($"{src.Display}: іменовані потоки ({streams}) не переносяться — джерело не видалено");
            ok = false;
        }
        if (run.Move && ok) DeleteSourceDirectory(run, src);
        return ok;
    });

    /// <summary>Вирішує, куди писати, і передає файл тут або в робочому потоці з власним з’єднанням.</summary>
    /// <returns>false — файл пропущено.</returns>
    bool CopyOneFile(RemoteRun run, Node src, VfsEntry entry, Node dir, string name, VfsEntry? existing, bool parallel,
        DirectoryEnd<RemoteRun>? parent)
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
        var wanted = name;
        if (existing != null && !ClaimRemote(run, src, dir, ref name, existing, len)) return false;

        var target = dir.Child(name);
        var key = new PartialKey(src.Display, size, modified);
        // Недопередане на сервері видно в переліку каталогу, тож зайвий запит не потрібен.
        long have = target.Remote != null && src.Remote == null && key.Usable
            && TargetNames(run, dir).TryGetValue(key.NameFor(name, PartialKey.Extension), out var left) && left is { IsDirectory: false, IsLink: false }
            ? left.Size : 0;
        var replaces = existing != null && name == wanted ? ToReplace(run, dir, existing) : null;
        // Ім’я зайняте вже зараз: наступний файл з таким самим не повинен його переписати.
        Remember(run, src, dir, name, entry);

        parent?.Add();
        void Transfer(RemoteRun worker)
        {
            var progress = new FileProgress(st, len);
            bool ok = Guarded(worker, src, () =>
            {
                CopyContent(worker, src, target, key, replaces, have, progress);
                if (worker.Move) DeleteSourceFile(worker, src, entry);
                return true;
            });
            progress.Finish();
            parent?.Done(worker, ok);
        }

        if (parallel && run.TryFork(src, target) is { } fork)
        {
            run.Pool!.Start(Key(target), () =>
            {
                try { Transfer(fork); }
                finally { run.Return(fork); }
            });
        }
        else Transfer(run);
        return true;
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
    /// з того самого каталогу не замінюється ніколи: інакше «a» і «A» із сервера на диску Windows стали б одним файлом.
    /// Однойменне з іншого каталогу (знайдене пошуком) — звичайний конфлікт.
    /// </summary>
    bool ClaimRemote(RemoteRun run, Node src, Node dir, ref string name, VfsEntry existing, long skipBytes)
    {
        if (run.Written.TryGetValue(Key(dir.Child(existing.Name)), out var from))
        {
            if (from == SourceFolder(src))
            {
                name = FreeName(run, dir, name, false, "");
                return true;
            }
            run.Pool?.Drain();   // попередній однойменний може ще писатися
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

    static string SourceFolder(Node src) => src.Parent is { } parent ? Key(parent) : "";

    static void Remember(RemoteRun run, Node src, Node dir, string name, VfsEntry entry)
    {
        run.Written[Key(dir.Child(name))] = SourceFolder(src);
        if (run.Targets.TryGetValue(Key(dir), out var names))
            names[name] = entry with { Name = name, IsLink = false };
    }

    /// <summary>"файл.txt" → "файл (2).txt"; із суфіксом: "файл - копія.txt".</summary>
    static string FreeName(RemoteRun run, Node dir, string name, bool isDir, string suffix)
    {
        // На диску видно лише готові файли, а ті, що ще пишуться, теж займуть імена.
        if (dir.Remote == null) run.Pool?.Drain();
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
        return dir.Remote != null || IsLocalName(name);
    }

    /// <summary>Чи може файл із таким іменем існувати на цьому комп’ютері.</summary>
    internal static bool IsLocalName(string name)
    {
        if (IsTraversal(name)) return false;
        // Крапку чи пробіл у кінці Windows відкинула б, і запис пішов би в сусідній файл.
        return name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name[^1] is not ('.' or ' ') && !IsReservedName(name);
    }

    static string LinkMoveError(Node src) =>
        $"{src.Display}: це посилання — переміщення між різними місцями не підтримується (скопіюйте вміст)";

    static bool IsFileError(Exception ex) => ex is not (OperationCanceledException or RemoteLostException);

    static bool IsRealDate(DateTime utc) => utc.Year >= 1980;
}
