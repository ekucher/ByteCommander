using ByteCommander.Core.Operations;
using ByteCommander.Core.Vfs;
using static ByteCommander.Platform.Windows.ExactPath;

namespace ByteCommander.Services;

// Однаковий доступ до локального каталогу й каталогу на сервері.
public sealed partial class FileOperation
{
    sealed class RemoteRun(ConnectionManager connections, bool move, CancellationToken ct) : IDisposable
    {
        readonly Stack<RemoteRun> idle = new();
        /// <summary>З’єднання одного потоку; решта полів потрібна лише обходу.</summary>
        public RemoteSession Session { get; private set; } = new(connections);
        /// <summary>null — операція без передавання вмісту.</summary>
        public TransferPool? Pool { get; init; }
        public readonly bool Move = move;
        public readonly CancellationToken Ct = ct;
        public readonly string Probe = $".bcprobe.{Guid.NewGuid():N}.bctmp";
        public Node? ProbeDir;
        /// <summary>Записане цією операцією → каталог, з якого воно взяте.</summary>
        public readonly Dictionary<string, string> Written = new(StringComparer.Ordinal);
        /// <summary>Вміст віддалених каталогів призначення: щоб не перелічувати їх для кожного файлу.</summary>
        public readonly Dictionary<string, Dictionary<string, VfsEntry>> Targets = new(StringComparer.Ordinal);
        public readonly Dictionary<string, bool> IgnoresCase = new(StringComparer.Ordinal);

        /// <summary>
        /// Копія для робочого потоку з власним з’єднанням. null — сервер більше з’єднань не приймає: далі потоків
        /// не більшає, а цей файл передає сам обхід.
        /// </summary>
        public RemoteRun? TryFork(Node source, Node target)
        {
            RemoteRun? fork;
            lock (idle)
                if (!idle.TryPop(out fork))
                {
                    fork = (RemoteRun)MemberwiseClone();
                    fork.Session = new RemoteSession(connections);
                }
            bool connected = false;
            try
            {
                connected = new[] { source, target }.All(n => n.Remote == null || fork.Session.TryOpen(n.Remote, Ct));
            }
            finally
            {
                if (!connected) Return(fork);
            }
            if (connected) return fork;
            Pool!.LimitTo(Pool.Active);
            return null;
        }

        public void Return(RemoteRun fork)
        {
            lock (idle) idle.Push(fork);
        }

        /// <summary>Лише після завершення всіх робочих потоків.</summary>
        public void Dispose()
        {
            foreach (var fork in idle) fork.Session.Dispose();
            Session.Dispose();
        }
    }

    sealed class SelfCopyException : Exception;

    static IReadOnlyList<VfsEntry> List(RemoteRun run, Node dir)
    {
        if (dir.Remote is { } at) return run.Session.Read(at, p => p.ListAsync(at.Path, run.Ct), run.Ct);
        return new DirectoryInfo(dir.Local).GetFileSystemInfos("*", Flat).Select(ToEntry).ToList();
    }

    /// <summary>Перелік каталогу-джерела; кидає <see cref="SelfCopyException"/>, якщо це каталог призначення.</summary>
    static IReadOnlyList<VfsEntry> ListSource(RemoteRun run, Node dir)
    {
        IReadOnlyList<VfsEntry> entries;
        try
        {
            entries = List(run, dir);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(ex.Message, ex);
        }
        if (entries.Any(e => e.Name == run.Probe)) throw new SelfCopyException();
        return entries;
    }

    static VfsEntry ToEntry(FileSystemInfo info) => new(info.Name, info is DirectoryInfo,
        info is FileInfo file ? file.Length : 0, info.LastWriteTimeUtc, info.LinkTarget != null);

    static VfsEntry? LocalEntry(Node node)
    {
        if (Directory.Exists(node.Local)) return ToEntry(new DirectoryInfo(node.Local));
        return File.Exists(node.Local) ? ToEntry(new FileInfo(node.Local)) : null;
    }

    static VfsEntry? Stat(RemoteRun run, VfsPath at)
    {
        try
        {
            return run.Session.Read(at, p => p.StatAsync(at.Path, run.Ct), run.Ct);
        }
        catch (DirectoryNotFoundException)
        {
            return null; // немає й батьківського каталогу
        }
    }

    static bool IsDirectory(RemoteRun run, Node node) =>
        node.Remote is { } at ? Stat(run, at)?.IsDirectory == true : Directory.Exists(node.Local);

    static void EnsureDirectory(RemoteRun run, Node dir)
    {
        if (dir.Remote is not { } at)
        {
            Directory.CreateDirectory(dir.Local);
            return;
        }
        if (at.IsRoot) return;
        if (Stat(run, at) is { } entry)
        {
            if (!entry.IsDirectory) throw new IOException($"{at}: вже існує файл з таким ім’ям");
            return;
        }
        EnsureDirectory(run, dir.Parent!);
        CreateDirectoryAt(run, dir);
    }

    static void CreateDirectoryAt(RemoteRun run, Node dir)
    {
        if (dir.Remote is not { } at)
        {
            Directory.CreateDirectory(dir.Local);
            return;
        }
        run.Session.Run(at, p => p.CreateDirectoryAsync(at.Path, run.Ct), run.Ct);
        run.Targets[Key(dir)] = new(StringComparer.Ordinal);
    }

    static Dictionary<string, VfsEntry> TargetNames(RemoteRun run, Node dir)
    {
        if (!run.Targets.TryGetValue(Key(dir), out var names))
            run.Targets[Key(dir)] = names = List(run, dir).ToDictionary(e => e.Name, StringComparer.Ordinal);
        return names;
    }

    /// <summary>Те, що вже є в призначенні під цим іменем (з урахуванням регістру, як його бачить сховище).</summary>
    static VfsEntry? Existing(RemoteRun run, Node dir, string name)
    {
        if (!IsSafeName(name, dir)) return null;
        if (dir.Remote == null) return LocalExisting(dir, name);
        var names = TargetNames(run, dir);
        if (names.TryGetValue(name, out var exact)) return exact;
        var other = names.Values.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return other != null && IgnoresCase(run, dir) ? other : null;
    }

    /// <summary>
    /// Наявний локальний об’єкт під справжнім іменем: «LONGFI~1.TXT» (ім’я 8.3) чи інший регістр ведуть до файлу
    /// з іншим іменем, і перевірка «записане цією ж операцією» має бачити саме його.
    /// </summary>
    static VfsEntry? LocalExisting(Node dir, string name)
    {
        var node = dir.Child(name);
        if (LocalEntry(node) is not { } entry) return null;
        if (NativeMethods.FinalPath(node.Local) is { } real && NativeMethods.FinalPath(dir.Local) is { } realDir
            && string.Equals(Path.GetDirectoryName(real)?.TrimEnd('\\'), realDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return entry with { Name = Path.GetFileName(real) };
        return entry; // посилання кудись інде або ім’я не з’ясувати
    }

    /// <summary>Чи не розрізняє сервер регістр: перевіряється читанням позначки під іншим написанням.</summary>
    static bool IgnoresCase(RemoteRun run, Node dir)
    {
        if (run.ProbeDir?.Remote is not { } probeDir || !run.ProbeDir.SameStore(dir)) return false;
        if (run.IgnoresCase.TryGetValue(probeDir.Endpoint, out var known)) return known;
        var upper = probeDir.Combine(run.Probe.ToUpperInvariant());
        bool ignores;
        try
        {
            run.Session.Transfer(upper, p => p.DownloadAsync(upper.Path, Stream.Null, run.Ct), run.Ct);
            ignores = true;
        }
        catch (IOException)
        {
            ignores = false;
        }
        return run.IgnoresCase[probeDir.Endpoint] = ignores;
    }

    static void CreateProbe(RemoteRun run, Node dir)
    {
        WriteProbe(run, dir.Child(run.Probe));
        run.ProbeDir = dir;
    }

    static void WriteProbe(RemoteRun run, Node probe)
    {
        if (probe.Remote is { } at)
            run.Session.Transfer(at, p => p.UploadAsync(new MemoryStream(), at.Path, run.Ct), run.Ct);
        else
            File.WriteAllBytes(probe.Local, []);
    }

    void RemoveProbe(RemoteRun run)
    {
        if (run.ProbeDir != null) DeleteProbe(run, run.ProbeDir.Child(run.Probe));
    }

    /// <summary>
    /// Перелік каталогу-джерела, вміст якого зливається з наявним <paramref name="target"/> під час переміщення.
    /// Позначка в <paramref name="target"/> виявляє, що це той самий каталог під іншим шляхом (посилання, якого
    /// сервер не позначив, bind mount, інша адреса сервера): інакше «перезапис» файлу самим собою й видалення
    /// джерела знищили б єдину копію.
    /// </summary>
    IReadOnlyList<VfsEntry> ListSourceInto(RemoteRun run, Node src, Node target)
    {
        if (target == run.ProbeDir) return ListSource(run, src);
        var probe = target.Child(run.Probe);
        WriteProbe(run, probe);
        try
        {
            return ListSource(run, src);
        }
        finally
        {
            DeleteProbe(run, probe);
        }
    }

    void DeleteProbe(RemoteRun run, Node probe)
    {
        try
        {
            if (probe.Remote is { } at)
                run.Session.Run(at, p => p.DeleteFileAsync(at.Path, CancellationToken.None), CancellationToken.None);
            else
                File.Delete(probe.Local);
        }
        catch (Exception ex)
        {
            Errors.Add($"{probe.Display}: службовий файл не прибрано ({ex.Message})");
        }
    }

    /// <summary>Файл, на який веде вибране посилання; null — дізнатися неможливо.</summary>
    static VfsEntry? LinkTarget(RemoteRun run, Node link)
    {
        if (link.Remote is { } at) return Stat(run, at) is { IsLink: false } target ? target : null;
        return File.ResolveLinkTarget(link.Local, returnFinalTarget: true) is FileInfo { Exists: true } file
            ? ToEntry(file)
            : null;
    }

    static void SetRemoteTime(RemoteRun run, VfsPath at, DateTime utc)
    {
        try
        {
            run.Session.Run(at, p => p.SetModifiedAsync(at.Path, utc, run.Ct), run.Ct);
        }
        catch (IOException)
        {
            run.Ct.ThrowIfCancellationRequested(); // сама дата не варта помилки
        }
    }

    static void SetDirectoryTime(RemoteRun run, Node dir, DateTime utc)
    {
        if (!IsRealDate(utc)) return;
        if (dir.Remote is { } at)
        {
            SetRemoteTime(run, at, utc);
            return;
        }
        try
        {
            Directory.SetLastWriteTimeUtc(Exact(dir.Local), utc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // дата каталогу — не критично
        }
    }
}
