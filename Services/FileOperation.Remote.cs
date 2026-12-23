using ByteCommander.Core.Operations;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Services;

// Операції з віддаленими (SFTP, FTP, FTPS) файлами: той самий клас. Копіювання окремих елементів —
// у FileOperation.Remote.Copy.cs. Кожен аргумент-шлях — локальний Windows або віддалений (VfsPath.IsRemote).
public sealed partial class FileOperation
{
    // =====================================================================
    // Копіювання / переміщення
    // =====================================================================

    /// <param name="dest">Каталог призначення або (для одного джерела) нове повне ім’я.</param>
    public void TransferRemote(ConnectionManager connections, IReadOnlyList<string> sources, string dest, bool move,
        CancellationToken ct)
    {
        if (!VfsPath.IsRemote(dest) && !sources.Any(VfsPath.IsRemote))
        {
            Transfer(sources, dest, move, ct);
            return;
        }

        st.IsTransfer = true;
        st.Phase = "Підготовка…";
        using var pool = new TransferPool(st.Control, ct);
        using var run = new RemoteRun(connections, move, pool.Token) { Pool = pool };
        var target = Node.Parse(dest);
        bool destIsDir = dest.EndsWith('/') || (target.Remote == null && dest.EndsWith('\\')) || sources.Count > 1
                         || IsDirectory(run, target);
        var dir = destIsDir ? target : target.Parent ?? throw new IOException($"{dest}: некоректне призначення");
        var newName = destIsDir ? null : target.Name;

        var nodes = new List<Node>();
        foreach (var path in sources)
        {
            try
            {
                nodes.Add(Node.Parse(path));
            }
            catch (FormatException ex)
            {
                // Ім’я, яке не передати серверу; решту це не стосується.
                Errors.Add($"{path}: {ex.Message} — пропущено");
            }
        }
        if (nodes.Count == 0) return;
        foreach (var src in nodes)
            if (dir.IsWithin(src))
                throw new IOException($"Неможливо {(move ? "перемістити" : "скопіювати")} каталог «{src.Name}» сам у себе.");

        EnsureDirectory(run, dir);
        // Позначка в призначенні: якщо вона з’являється в переліку джерела, це той самий каталог під іншим шляхом.
        CreateProbe(run, dir);
        try
        {
            var plan = Plan(run, nodes, dir, newName);
            st.Phase = move ? "Переміщення" : "Копіювання";
            pool.Run(() =>
            {
                foreach (var item in plan) CopyEntry(run, item.Source, item.Entry, dir, item.Name, 0, null);
            });
        }
        catch (RemoteLostException ex) when (Errors.Count > 0)
        {
            throw new IOException($"{ex.Message}\n\nПомилок до цього: {Errors.Count}\n{string.Join("\n", Errors.Take(5))}", ex);
        }
        finally
        {
            RemoveProbe(run);
        }
    }

    List<(Node Source, VfsEntry Entry, string Name)> Plan(RemoteRun run, List<Node> sources, Node dir, string? newName)
    {
        var plan = new List<(Node, VfsEntry, string)>();
        var parents = new Dictionary<string, IReadOnlyList<VfsEntry>>(StringComparer.Ordinal);
        st.Phase = "Підрахунок…";
        foreach (var src in sources)
        {
            run.Ct.ThrowIfCancellationRequested();
            if (src.Parent is not { } parent)
            {
                Errors.Add($"{src.Display}: корінь не можна {(run.Move ? "перемістити" : "скопіювати")} цілком");
                continue;
            }
            try
            {
                if (!parents.TryGetValue(parent.Display, out var siblings)) parents[parent.Display] = siblings = List(run, parent);
                bool sameDir = siblings.Any(e => e.Name == run.Probe);
                var entry = src.Remote != null ? siblings.FirstOrDefault(e => e.Name == src.Name) : LocalEntry(src);
                if (entry == null) { Errors.Add($"{src.Display}: не знайдено"); continue; }

                var name = newName ?? src.Name;
                // Той самий каталог і те саме ім’я: на сервері з чутливими до регістру назвами «a» і «A» — різні файли.
                bool self = sameDir && (name == src.Name
                    || (name.Equals(src.Name, StringComparison.OrdinalIgnoreCase) && !siblings.Any(e => e.Name == name)));
                if (self)
                {
                    bool lexical = src.SameStore(dir) && (src.Remote == null || src.Remote.Path == dir.Child(name).Remote!.Path);
                    if (run.Move)
                    {
                        if (!lexical) Errors.Add(SameObjectError(src.Display, dir.Child(name).Display));
                        continue;
                    }
                    name = FreeName(run, dir, name, entry.IsDirectory, " - копія");
                }

                if (run.Move && entry.IsLink && !src.SameStore(dir))
                {
                    Errors.Add(LinkMoveError(src));
                    continue;
                }

                if (run.Move && src.SameStore(dir) && Existing(run, dir, name) == null) st.TotalFiles++;
                else Scan(run, src, entry, 0);
                plan.Add((src, entry, name));
            }
            catch (SelfCopyException)
            {
                Errors.Add($"{src.Display}: не можна {(run.Move ? "перемістити" : "скопіювати")} каталог сам у себе");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Errors.Add($"{src.Display}: {ex.Message}");
            }
        }
        return plan;
    }

    /// <summary>Підрахунок для прогресу; водночас виявляє призначення всередині джерела.</summary>
    void Scan(RemoteRun run, Node node, VfsEntry entry, int depth)
    {
        if (depth > 0 && entry.IsLink) return; // посилання всередині дерева не копіюються
        if (!entry.IsDirectory)
        {
            st.TotalFiles++;
            st.TotalBytes += entry.IsLink ? LinkTarget(run, node)?.Size ?? entry.Size : entry.Size;
            return;
        }
        if (depth >= MaxDepth) return;
        IReadOnlyList<VfsEntry> children;
        try
        {
            children = ListSource(run, node);
        }
        catch (IOException)
        {
            return; // копіювання перелічить каталог знову й повідомить про помилку
        }
        foreach (var child in children)
            if (!IsTraversal(child.Name)) Scan(run, node.Child(child.Name), child, depth + 1);
    }

    // =====================================================================
    // Видалення, перейменування, створення
    // =====================================================================

    public void DeleteRemote(ConnectionManager connections, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var local = paths.Where(p => !VfsPath.IsRemote(p)).ToList();
        if (local.Count > 0) DeletePermanent(local, ct);

        using var run = new RemoteRun(connections, false, ct);
        st.Phase = "Видалення";
        foreach (var path in paths.Where(VfsPath.IsRemote))
        {
            ct.ThrowIfCancellationRequested();
            var node = Node.Parse(path);
            if (node.Parent is not { } parent)
            {
                Errors.Add($"{path}: корінь сервера не видаляється");
                continue;
            }
            try
            {
                // Чи це посилання, надійно видно лише з переліку: StatAsync може перейти за ним.
                if (List(run, parent).FirstOrDefault(e => e.Name == node.Name) is not { } entry)
                    Errors.Add($"{path}: не знайдено");
                else
                    DeleteEntry(run, node, entry, 0);
            }
            catch (IOException ex)
            {
                ct.ThrowIfCancellationRequested();
                Errors.Add($"{path}: {ex.Message}");
            }
        }
    }

    bool DeleteEntry(RemoteRun run, Node node, VfsEntry entry, int depth)
    {
        st.Control.Wait(run.Ct);
        st.Current = node.Display;
        bool isDir = entry.IsDirectory && !entry.IsLink;
        try
        {
            if (!isDir) st.TotalFiles++;
            else
            {
                if (depth >= MaxDepth) throw new IOException("занадто глибока вкладеність");
                bool all = true;
                foreach (var child in List(run, node))
                {
                    if (IsTraversal(child.Name))
                    {
                        Errors.Add($"{node.Display}: небезпечне ім’я «{child.Name}» — пропущено");
                        all = false;
                    }
                    else all &= DeleteEntry(run, node.Child(child.Name), child, depth + 1);
                }
                if (!all) return false;
            }
            var at = node.Remote!;
            run.Session.Run(at, p => isDir ? p.DeleteDirectoryAsync(at.Path, run.Ct) : p.DeleteFileAsync(at.Path, run.Ct), run.Ct);
            if (!isDir) st.DoneFiles++;
            return true;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            run.Ct.ThrowIfCancellationRequested();
            Errors.Add($"{node.Display}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Перейменовує на сервері; наявне не перезаписує.</summary>
    public static void RenameRemote(ConnectionManager connections, string path, string newName, CancellationToken ct)
    {
        var node = Node.Parse(path);
        if (IsTraversal(newName) || newName.Contains('\\')) throw new IOException($"Некоректне ім’я: «{newName}»");
        var parent = node.Parent ?? throw new IOException("Корінь сервера не перейменовується.");
        if (newName == node.Name) return;
        using var run = new RemoteRun(connections, true, ct);
        var target = parent.Child(newName).Remote!;
        if (List(run, parent).Any(e => e.Name == newName)) throw new IOException($"{target}: вже існує.");
        run.Session.Run(target, p => p.RenameAsync(node.Remote!.Path, target.Path, false, ct), ct);
    }

    /// <summary>Створює каталог (можна вкладені a/b/c).</summary>
    public static void CreateRemoteDirectory(ConnectionManager connections, string parent, string relative, CancellationToken ct)
    {
        var parts = RelativeParts(relative);
        using var run = new RemoteRun(connections, false, ct);
        var node = Node.Parse(parent);
        foreach (var part in parts) node = node.Child(part);
        EnsureDirectory(run, node);
    }

    /// <summary>Створює порожній файл (разом із проміжними каталогами); наявний не чіпає.</summary>
    public void CreateRemoteFile(ConnectionManager connections, string parent, string name, CancellationToken ct)
    {
        var parts = RelativeParts(name);
        using var run = new RemoteRun(connections, false, ct);
        var dir = Node.Parse(parent);
        foreach (var part in parts[..^1]) dir = dir.Child(part);
        EnsureDirectory(run, dir);
        var target = dir.Child(parts[^1]);
        if (List(run, dir).FirstOrDefault(e => e.Name == parts[^1]) is { } existing)
        {
            if (existing.IsDirectory) throw new IOException($"{target.Display}: вже існує каталог з таким ім’ям.");
            return;
        }
        Upload(run, () => new MemoryStream(), target, default, new FileProgress(st, 0), replaces: null);
    }

    /// <summary>Замінює віддалений файл вмістом локального без запиту (збереження після редагування).</summary>
    public void UploadReplace(ConnectionManager connections, string localFile, string remotePath, CancellationToken ct)
    {
        using var run = new RemoteRun(connections, false, ct);
        var target = Node.Parse(remotePath);
        var parent = target.Parent ?? throw new IOException($"{remotePath}: це не файл.");
        var existing = List(run, parent).FirstOrDefault(e => e.Name == target.Name);
        if (existing?.IsDirectory == true) throw new IOException($"{remotePath}: це каталог.");
        // Заміна зруйнувала б посилання, а його ціль лишилася б зі старим вмістом.
        if (existing?.IsLink == true)
            throw new IOException($"{remotePath}: це символьне посилання — відкрийте й збережіть сам файл, на який воно веде.");

        var source = Node.Parse(localFile).Local;
        st.IsTransfer = true;
        st.Phase = "Передавання";
        st.Current = remotePath;
        st.TotalFiles++;
        var progress = new FileProgress(st, new FileInfo(source).Length);
        st.TotalBytes += new FileInfo(source).Length;
        Upload(run, () => SharedFile.OpenShared(source, FileOptions.SequentialScan), target,
            File.GetLastWriteTimeUtc(source), progress, existing);
        progress.Finish();
    }

    static string[] RelativeParts(string relative)
    {
        var parts = relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(IsTraversal)) throw new IOException($"Некоректне ім’я: «{relative}»");
        return parts;
    }
}
