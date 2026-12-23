using System.Security.Cryptography;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>«За вмістом» із сервером: що завантажується, що рахує сам сервер і про що питають.</summary>
public sealed class CompareContentWithServerTests : IDisposable
{
    static readonly DateTime Noon = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    readonly VfsMemoryProvider local = new();
    readonly Store server = new();
    readonly ConnectionManager connections;
    readonly List<(int Files, long Bytes)> asked = [];
    Func<string, Stream> opening;
    bool hashes, agree = true, vague;
    int connected;
    FolderCompareProgress progress;

    public CompareContentWithServerTests()
    {
        opening = OpenLocal;
        connections = new ConnectionManager((_, _, _) =>
        {
            connected++;
            return Task.FromResult<IFileProvider>(hashes ? new HashingConnection(server) : vague ? new VagueConnection(server) : new Connection(server));
        }, new NoSecrets(), new NoPrompts(), []);
        connections.Use(new ConnectionProfile { Protocol = RemoteProtocol.Sftp, Host = "one", Port = 22, User = "u" }, "s");
    }

    public void Dispose() => connections.Dispose();

    sealed class NoSecrets : IRemoteSecretStore
    {
        public string? Read(string key) => null;
        public void Write(string key, string secret) { }
        public void Delete(string key) { }
    }

    sealed class NoPrompts : IRemoteInteraction
    {
        public SecretAnswer? AskSecret(string prompt, bool retry) => null;
        public bool Trust(string question) => false;
    }

    sealed class Store : VfsMemoryProvider
    {
        public List<string> Downloads { get; } = [];
        public List<string> Hashed { get; } = [];
        public Func<string, byte[], Stream, Task>? Sending { get; set; }
        public Func<string, string, string?> Hash { get; set; } = (_, real) => real;
        public Func<VfsEntry, VfsEntry> Shown { get; set; } = e => e;

        public byte[] Content(string path)
        {
            var content = new MemoryStream();
            DownloadAsync(path, content, default).Wait();
            return content.ToArray();
        }
    }

    class Connection(Store store) : IFileProvider
    {
        protected Store Store => store;
        bool disposed;
        public bool IsConnected => !disposed;
        public void Dispose() => disposed = true;
        public async Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => (await store.ListAsync(path, ct)).Select(store.Shown).ToList();
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => store.StatAsync(path, ct);

        public async Task DownloadAsync(string path, Stream destination, CancellationToken ct)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            store.Downloads.Add(path);
            var data = store.Content(path);
            if (store.Sending is { } send) await send(path, data, destination);
            else
                foreach (var part in data.Chunk(100_000)) await destination.WriteAsync(part, ct);
        }

        public Task UploadAsync(Stream source, string path, CancellationToken ct) => throw new NotSupportedException();
        public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteFileAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct) => throw new NotSupportedException();
        public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => throw new NotSupportedException();
    }

    sealed class VagueConnection(Store store) : Connection(store), IApproximateTime
    {
        public bool IsTimeApproximate(string path) => true;
    }

    sealed class HashingConnection(Store store) : Connection(store), IRemoteHasher
    {
        public Task<string?> HashAsync(string path, HashAlgorithmName algorithm, CancellationToken ct)
        {
            Assert.Equal(HashAlgorithmName.SHA256, algorithm);
            Store.Hashed.Add(path);
            return Task.FromResult(Store.Hash(path, Convert.ToHexString(SHA256.HashData(Store.Content(path)))));
        }
    }

    static void Put(VfsMemoryProvider side, string path, byte[] data, DateTime? time = null)
    {
        side.UploadAsync(new MemoryStream(data), path, default).Wait();
        side.SetModifiedAsync(path, time ?? Noon, default).Wait();
    }

    Stream OpenLocal(string path)
    {
        var content = new MemoryStream();
        local.DownloadAsync(path.Replace('\\', '/'), content, default).Wait();
        content.Position = 0;
        return content;
    }

    static byte[] Data(int length, int changedAt = -1)
    {
        var data = new byte[length];
        new Random(1).NextBytes(data);
        if (changedAt >= 0) data[changedAt] ^= 1;
        return data;
    }

    void Both(string path, byte[] here, byte[] there, DateTime? thereTime = null)
    {
        Put(local, path, here);
        Put(server, path, there, thereTime);
    }

    async Task<FolderEntry> Compare(bool swapped = false, CancellationToken ct = default)
    {
        var here = FileSource.Local(new Reader(local), (path, _) => Task.FromResult(opening(path)), p => p);
        await using var there = FileSource.Remote(connections, VfsPath.Parse("sftp://u@one/"), 0, TimeSpan.FromMilliseconds(1));
        var (left, right) = swapped ? (there, here) : (here, there);
        return await FolderComparer.CompareAsync(left, "/", right, "/", new FolderCompareOptions(ByContent: true)
        {
            ConfirmRead = (files, bytes) =>
            {
                asked.Add((files, bytes));
                return agree;
            },
        }, StringComparer.Ordinal, p => progress = p, ct);
    }

    sealed class Reader(VfsMemoryProvider files) : IFileReader
    {
        public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => files.ListAsync(path.Replace('\\', '/'), ct);
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => files.StatAsync(path.Replace('\\', '/'), ct);
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => throw new NotSupportedException();
    }

    static string Rows(FolderEntry root) => string.Join(" ", root.Children.Select(e => $"{e.Name}:{e.Status}"));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Contents_decide_and_only_equal_sizes_are_read(bool hashing, bool swapped)
    {
        hashes = hashing;
        Both("/same", Data(300_000), Data(300_000), Noon.AddDays(1));
        Both("/other", Data(300_000), Data(300_000, changedAt: 299_999));   // той самий час і розмір
        Both("/size", Data(10), Data(11));
        Both("/empty", [], []);
        Put(server, "/only", Data(5));

        var root = await Compare(swapped);

        Assert.Equal($"empty:Same only:{(swapped ? "LeftOnly" : "RightOnly")} other:Different same:Same size:Different", Rows(root));
        Assert.Equal((false, false), (root.Children[3].LeftNewer, root.Children[3].RightNewer));
        Assert.Equal(["/empty", "/other", "/same"], (hashing ? server.Hashed : server.Downloads).Order(StringComparer.Ordinal));
        Assert.Empty(hashing ? server.Downloads : server.Hashed);
        Assert.Equal((hashing ? 0 : 600_000, 5), (progress.Read, progress.Compared));
        Assert.Empty(asked);
    }

    [Fact]
    public async Task Folders_get_the_status_of_the_checked_contents()
    {
        foreach (var side in new[] { local, server })
            foreach (var path in new[] { "/a", "/a/b", "/c" }) await side.CreateDirectoryAsync(path, default);
        Both("/a/b/f", Data(10), Data(10, 3));
        Both("/c/f", Data(10), Data(10), Noon.AddDays(1));

        var root = await Compare();

        Assert.Equal("a:Different c:Same", Rows(root));
        Assert.Equal((EntryStatus.Different, EntryStatus.Different), (root.Status, root.Children[0].Children[0].Status));
    }

    /// <summary>Сервер порахував лише один файл: решта читається.</summary>
    [Fact]
    public async Task File_the_server_cannot_hash_is_read()
    {
        hashes = true;
        server.Hash = (path, real) => path switch { "/a" => real, "/b" => null, _ => throw new IOException("збій") };
        foreach (var name in new[] { "/a", "/b", "/c" }) Both(name, Data(10), Data(10));
        Assert.Equal("a:Same b:Same c:Same", Rows(await Compare()));
        Assert.Equal(["/b", "/c"], server.Downloads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Large_volume_needs_consent(bool allowed)
    {
        agree = allowed;
        Both("/a", Data(10), Data(10), Noon.AddDays(1));
        Both("/b", Data(10), Data(10, 1));
        const long Big = 600L << 20;
        server.Shown = e => e with { Size = Big };
        // Розміри вигадані з обох боків: справжніх 1,2 ГБ тест не потребує.
        var root = await CompareShown(Big);

        Assert.Equal([(2, 2 * Big)], asked);
        Assert.Equal(allowed ? "a:Same b:Different" : "a:Different b:Same", Rows(root));   // без читання — лише розмір і час
        Assert.Equal(allowed ? 2 : 0, server.Downloads.Count);
    }

    async Task<FolderEntry> CompareShown(long size)
    {
        var here = FileSource.Local(new Shown(local, size), (path, _) => Task.FromResult(opening(path)), p => p);
        await using var there = FileSource.Remote(connections, VfsPath.Parse("sftp://u@one/"), 0, TimeSpan.FromMilliseconds(1));
        return await FolderComparer.CompareAsync(here, "/", there, "/", new FolderCompareOptions(ByContent: true)
        {
            ConfirmRead = (files, bytes) =>
            {
                asked.Add((files, bytes));
                return agree;
            },
        }, StringComparer.Ordinal, null, default);
    }

    sealed class Shown(VfsMemoryProvider files, long size) : IFileReader
    {
        public async Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) =>
            (await files.ListAsync(path, ct)).Select(e => e with { Size = size }).ToList();
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => files.StatAsync(path, ct);
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>Перша ж відмінність у великому файлі спиняє завантаження, а наступний файл читається новим з’єднанням.</summary>
    [Fact]
    public async Task Difference_at_the_start_stops_the_download()
    {
        long sent = 0;
        server.Sending = async (_, data, destination) =>
        {
            foreach (var part in data.Chunk(50_000))
            {
                await destination.WriteAsync(part);
                sent += part.Length;
            }
        };
        Both("/a", Data(5_000_000), Data(5_000_000, changedAt: 0));
        Both("/b", Data(10), Data(10));

        Assert.Equal("a:Different b:Same", Rows(await Compare()));

        Assert.Equal((10, 2), (sent, connected));
    }

    /// <summary>Після обриву файл читається спочатку й звіряється теж спочатку.</summary>
    [Fact]
    public async Task Broken_download_is_repeated_from_the_start()
    {
        int left = 1;
        server.Sending = async (_, data, destination) =>
        {
            await destination.WriteAsync(data.AsMemory(0, 1000));
            if (left-- > 0) throw new ConnectionLostException("розрив");
            await destination.WriteAsync(data.AsMemory(1000));
        };
        Both("/a", Data(2000), Data(2000));
        Assert.Equal("a:Same", Rows(await Compare()));
    }

    /// <summary>Коротший чи довший за показане вміст — не збіг.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task Truncated_or_grown_file_is_different(int extra)
    {
        server.Sending = (_, data, destination) => destination.WriteAsync(extra < 0 ? data[..^1] : [.. data, 7]).AsTask();
        Both("/a", Data(2000), Data(2000));
        Assert.Equal("a:Different", Rows(await Compare()));
    }

    [Fact]
    public async Task Unreadable_file_has_the_reason()
    {
        server.Sending = (path, data, destination) => path == "/a" ? throw new IOException("немає доступу") : destination.WriteAsync(data).AsTask();
        Both("/a", Data(10), Data(10));
        Both("/b", Data(10), Data(10));
        var root = await Compare();
        Assert.Equal("a:Different b:Same", Rows(root));
        Assert.Equal("немає доступу", root.Children[0].Error);
    }

    [Fact]
    public async Task Cancel_during_a_download_ends_at_once()
    {
        using var cts = new CancellationTokenSource();
        var never = new TaskCompletionSource();
        server.Sending = (_, _, _) =>
        {
            cts.Cancel();
            return never.Task;
        };
        Both("/a", Data(10), Data(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Compare(ct: cts.Token)).WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>Питають лише про те, чого сервер не порахував; відмова решти сум не скасовує.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_files_without_a_hash_are_asked_about(bool allowed)
    {
        (hashes, agree) = (true, allowed);
        server.Hash = (path, real) => path == "/a" ? null : real;
        const long Big = 1100L << 20;
        server.Shown = e => e with { Size = Big };
        Both("/a", Data(10), Data(10, 1));
        Both("/b", Data(10), Data(10, 1));
        Both("/c", Data(10), Data(10), Noon.AddDays(1));

        var root = await CompareShown(Big);

        Assert.Equal([(1, Big)], asked);
        Assert.Equal($"a:{(allowed ? "Different" : "Same")} b:Different c:Same", Rows(root));
        Assert.Equal(allowed ? ["/a"] : [], server.Downloads);
    }

    [Fact]
    public async Task Approximate_time_is_settled_by_the_contents()
    {
        vague = true;
        Both("/a", Data(10), Data(10), Noon.AddDays(1));
        Both("/b", Data(10), Data(10, 1), Noon.AddDays(1));
        Assert.Equal("a:Same b:Different", Rows(await Compare()));
    }

    /// <summary>Бібліотека, що приймає відмову запису за вдале завершення.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Swallowed_write_error_is_never_a_match(bool broken)
    {
        server.Sending = async (_, data, destination) =>
        {
            try
            {
                foreach (var part in data.Chunk(50_000)) await destination.WriteAsync(part);
            }
            catch (IOException) when (data.Length > 10) { }
        };
        if (broken) opening = path => path.EndsWith('a') ? new BrokenStream(Data(5_000_000)) : OpenLocal(path);
        Both("/a", Data(5_000_000), Data(5_000_000, broken ? -1 : 0));
        Both("/b", Data(10), Data(10));

        var root = await Compare();

        Assert.Equal("a:Different b:Same", Rows(root));
        Assert.Equal(broken ? "збійний сектор" : null, root.Children[0].Error);
    }

    sealed class BrokenStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(Span<byte> buffer) => Position > 1_000_000 ? throw new IOException("збійний сектор") : base.Read(buffer);
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Закритий локальний файл — не привід входити на сервер наново.</summary>
    [Fact]
    public async Task Denied_local_file_keeps_the_connection()
    {
        opening = path => path.EndsWith('a') ? throw new UnauthorizedAccessException("немає доступу") : OpenLocal(path);
        Both("/a", Data(10), Data(10));
        Both("/b", Data(10), Data(10));

        var root = await Compare();

        Assert.Equal("a:Different b:Same", Rows(root));
        Assert.Equal(("немає доступу", 1), (root.Children[0].Error, connected));
    }
}
