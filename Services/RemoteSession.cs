using ByteCommander.Core.Vfs;
using static ByteCommander.Platform.Windows.ExactPath;

namespace ByteCommander.Services;

/// <summary>Місце операції: локальний шлях Windows або віддалений.</summary>
sealed record Node
{
    Node(VfsPath? remote, string local)
    {
        Remote = remote;
        Local = local;
    }

    public VfsPath? Remote { get; }
    public string Local { get; }

    public static Node Parse(string text)
    {
        if (VfsPath.IsRemote(text)) return new Node(VfsPath.Parse(text), "");
        var full = Path.GetFullPath(Exact(text));
        if (!string.Equals(Path.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase)) full = full.TrimEnd('\\', '/');
        return new Node(null, full);
    }

    /// <summary>Елемент каталогу; <paramref name="name"/> уже перевірене, без роздільників.</summary>
    public Node Child(string name) => Remote != null
        ? new Node(Remote.Combine(name), "")
        : new Node(null, Exact(Path.Combine(Local, name)));

    public Node? Parent => Remote != null
        ? Remote.Parent is { } p ? new Node(p, "") : null
        : Path.GetDirectoryName(Local) is { } d ? new Node(null, d) : null;

    public string Name => Remote?.Name ?? Path.GetFileName(Local);

    public string Display => Remote?.ToString() ?? Plain(Local);

    public bool SameStore(Node other) => Remote?.Endpoint == other.Remote?.Endpoint;

    /// <summary>Чи це той самий каталог, що й <paramref name="dir"/>, або щось усередині нього (за рядком шляху).</summary>
    public bool IsWithin(Node dir)
    {
        if (!SameStore(dir)) return false;
        if (Remote == null) return IsSubPathOf(Local, dir.Local);
        return (Remote.Path.TrimEnd('/') + "/").StartsWith(dir.Remote!.Path.TrimEnd('/') + "/", StringComparison.Ordinal);
    }
}

/// <summary>Сервер став недоступним: операцію припинено, решта файлів не оброблялась.</summary>
sealed class RemoteLostException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// З’єднання однієї операції: по одному на сервер. Після збою передавання чи мертвого з’єднання воно
/// не повертається в пул — наступний виклик орендує нове.
/// </summary>
sealed class RemoteSession(ConnectionManager connections) : IDisposable
{
    readonly Dictionary<string, ConnectionLease> leases = new(StringComparer.Ordinal);
    readonly Dictionary<string, RemoteLostException> lost = new(StringComparer.Ordinal);

    IFileProvider Provider(VfsPath path, CancellationToken ct)
    {
        if (leases.TryGetValue(path.Endpoint, out var held)) return held.Provider;
        if (lost.TryGetValue(path.Endpoint, out var dead)) throw dead;
        try
        {
            var lease = connections.RentAsync(path, ct).GetAwaiter().GetResult();
            leases[path.Endpoint] = lease;
            return lease.Provider;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            var failure = new RemoteLostException($"Немає з’єднання з {path.Endpoint}: {ex.Message}", ex);
            lost[path.Endpoint] = failure;
            throw failure;
        }
    }

    void Discard(VfsPath path)
    {
        // Lease не повертаємо: зламане з’єднання не має потрапити в пул.
        if (leases.Remove(path.Endpoint, out var lease)) lease.Provider.Dispose();
    }

    static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(5);

    static bool Alive(IFileProvider provider)
    {
        try
        {
            if (!provider.IsConnected) return false;
            using var timeout = new CancellationTokenSource(PingTimeout);
            provider.StatAsync("/.bytecommander-ping", timeout.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Команда, яка щось змінює: не повторюється.</summary>
    public void Run(VfsPath path, Func<IFileProvider, Task> action, CancellationToken ct)
    {
        var provider = Provider(path, ct);
        try
        {
            action(provider).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            if (ct.IsCancellationRequested || !Alive(provider)) Discard(path);
            throw;
        }
    }

    /// <summary>Передавання вмісту: після збою стан з’єднання невідомий.</summary>
    public void Transfer(VfsPath path, Func<IFileProvider, Task> action, CancellationToken ct)
    {
        var provider = Provider(path, ct);
        try
        {
            action(provider).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            Discard(path);
            throw;
        }
    }

    /// <summary>Читання: повтор на новому з’єднанні (вільне з пулу міг уже закрити сервер).</summary>
    public T Read<T>(VfsPath path, Func<IFileProvider, Task<T>> action, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            var provider = Provider(path, ct);
            try
            {
                return action(provider).GetAwaiter().GetResult();
            }
            catch (IOException) when (attempt < 3 && !ct.IsCancellationRequested && !Alive(provider))
            {
                Discard(path);
            }
        }
    }

    public void Dispose()
    {
        foreach (var lease in leases.Values) lease.Dispose();
        leases.Clear();
    }
}

/// <summary>Обгортка потоку: рахує передані байти й перериває передавання при скасуванні.</summary>
sealed class CountingStream(Stream inner, Action<int> count, CancellationToken ct) : Stream
{
    int Counted(int n)
    {
        ct.ThrowIfCancellationRequested();
        count(n);
        return n;
    }

    public override int Read(byte[] buffer, int offset, int size) => Read(buffer.AsSpan(offset, size));

    public override int Read(Span<byte> buffer)
    {
        ct.ThrowIfCancellationRequested();
        return Counted(inner.Read(buffer));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int size, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, size), token).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        ct.ThrowIfCancellationRequested();
        return Counted(await inner.ReadAsync(buffer, token).ConfigureAwait(false));
    }

    public override void Write(byte[] buffer, int offset, int size) => Write(buffer.AsSpan(offset, size));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ct.ThrowIfCancellationRequested();
        inner.Write(buffer);
        count(buffer.Length);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int size, CancellationToken token) =>
        WriteAsync(buffer.AsMemory(offset, size), token).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        ct.ThrowIfCancellationRequested();
        await inner.WriteAsync(buffer, token).ConfigureAwait(false);
        count(buffer.Length);
    }

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => inner.SetLength(value);
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken token) => inner.FlushAsync(token);
}
