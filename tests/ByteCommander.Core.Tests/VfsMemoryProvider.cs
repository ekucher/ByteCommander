using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Еталонна реалізація <see cref="IFileProvider"/> у пам’яті: на ній перевіряється сам contract-набір.</summary>
internal class VfsMemoryProvider : IFileProvider, IResumableDownload, IResumableUpload
{
    sealed class Node
    {
        public byte[] Data = [];
        public Dictionary<string, Node>? Children;
        public string? Target;
        public DateTime Modified = DateTime.UtcNow;
    }

    readonly Node root = new() { Children = new(StringComparer.Ordinal) };

    public virtual bool IsConnected => true;

    public virtual void Dispose() { }

    static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    static string ParentOf(string path) => path[..Math.Max(1, path.LastIndexOf('/'))];

    /// <summary>Вузол за шляхом: проміжні посилання проходяться завжди, останнє — за вимогою.</summary>
    Node? Find(string path, bool follow = true, int depth = 0)
    {
        if (depth > 8) return null;
        var node = root;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (node.Children == null || !node.Children.TryGetValue(parts[i], out var next)) return null;
            if (next.Target != null && (follow || i < parts.Length - 1))
            {
                next = Find(next.Target, true, depth + 1);
                if (next == null) return null;
            }
            node = next;
        }
        return node;
    }

    Dictionary<string, Node> Directory(string path) =>
        Find(path)?.Children ?? throw new DirectoryNotFoundException($"{path}: каталог не існує.");

    Node Existing(string path) => Find(path, false) ?? throw new FileNotFoundException($"{path}: не існує.");

    VfsEntry Entry(string name, Node node)
    {
        var target = node.Target == null ? node : Find(node.Target);
        bool isDir = target?.Children != null;
        return new VfsEntry(name, isDir, isDir ? 0 : target?.Data.Length ?? 0, (target ?? node).Modified, node.Target != null);
    }

    static readonly Lock Gate = new();

    static Task<T> Run<T>(CancellationToken ct, Func<T> action)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
        // Одне дерево можуть читати й писати кілька з’єднань одразу.
        try { lock (Gate) return Task.FromResult(action()); }
        catch (IOException ex) { return Task.FromException<T>(ex); }
    }

    static Task Run(CancellationToken ct, Action action) => Run(ct, () =>
    {
        action();
        return true;
    });

    public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) =>
        Run<IReadOnlyList<VfsEntry>>(ct, () => Directory(path).Select(p => Entry(p.Key, p.Value)).ToList());

    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) =>
        Run(ct, () => Find(path, false) is { } node ? Entry(Name(path), node) : null);

    public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => Run(ct, () =>
    {
        var node = Find(path);
        if (node == null || node.Children != null) throw new FileNotFoundException($"{path}: не файл.");
        destination.Write(node.Data);
    });

    public Task UploadAsync(Stream source, string path, CancellationToken ct) => Run(ct, () =>
    {
        var parent = Directory(ParentOf(path));
        var node = Find(path);
        if (node?.Children != null) throw new IOException($"{path}: це каталог.");
        if (node == null) parent[Name(path)] = node = new Node();
        var copy = new MemoryStream();
        source.CopyTo(copy);
        node.Data = copy.ToArray();
        node.Modified = DateTime.UtcNow;
    });

    public Task DownloadFromAsync(string path, long offset, Stream destination, CancellationToken ct) => Run(ct, () =>
        destination.Write((Find(path) ?? throw new FileNotFoundException(path)).Data.AsSpan((int)offset)));

    public Task AppendAsync(Stream source, string path, long offset, CancellationToken ct) => Run(ct, () =>
    {
        var node = Existing(path);
        source.Position = offset;
        var rest = new MemoryStream();
        source.CopyTo(rest);
        node.Data = [.. node.Data, .. rest.ToArray()];
    });

    public Task CreateDirectoryAsync(string path, CancellationToken ct) => Run(ct, () =>
    {
        if (!Directory(ParentOf(path)).TryAdd(Name(path), new Node { Children = new(StringComparer.Ordinal) }))
            throw new IOException($"{path}: вже існує.");
    });

    public Task CreateLinkAsync(string target, string path, CancellationToken ct) => Run(ct, () =>
    {
        if (!Directory(ParentOf(path)).TryAdd(Name(path), new Node { Target = target }))
            throw new IOException($"{path}: вже існує.");
    });

    public Task DeleteFileAsync(string path, CancellationToken ct) => Run(ct, () =>
    {
        if (Existing(path).Children != null) throw new IOException($"{path}: це каталог.");
        Directory(ParentOf(path)).Remove(Name(path));
    });

    public Task DeleteDirectoryAsync(string path, CancellationToken ct) => Run(ct, () =>
    {
        var node = Existing(path);
        if (node.Children is not { Count: 0 }) throw new IOException($"{path}: не порожній каталог.");
        Directory(ParentOf(path)).Remove(Name(path));
    });

    public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct) => Run(ct, () =>
    {
        var node = Existing(from);
        var target = Directory(ParentOf(to));
        if (target.TryGetValue(Name(to), out var old) && (!overwrite || old.Children != null))
            throw new IOException($"{to}: вже існує.");
        Directory(ParentOf(from)).Remove(Name(from));
        target[Name(to)] = node;
    });

    public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => Run(ct, () =>
    {
        if (Find(path) is { } node) node.Modified = utc;
    });
}
