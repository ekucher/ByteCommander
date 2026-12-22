using System.Collections.Concurrent;
using ByteCommander.Core.Vfs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Продовження й паралельність на «сервері», який обриває зв’язок і обмежує кількість з’єднань.</summary>
public sealed class RemoteResumeTests : IDisposable
{
    const string A = "sftp://u@a.test";
    static readonly DateTime Stamp = new(2024, 3, 2, 10, 20, 30, DateTimeKind.Utc);

    readonly string temp = Directory.CreateTempSubdirectory("bc-resume-").FullName;
    readonly Server server = new();
    readonly ConnectionManager connections;
    ProgressState state = new();

    public RemoteResumeTests() => connections = new ConnectionManager(
        (_, _, _) => server.Connect(), new NoSecrets(), new NoInteraction(), []);

    public void Dispose()
    {
        connections.Dispose();
        Directory.Delete(temp, true);
    }

    static byte[] Data(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    string Local(string name, byte[]? data = null)
    {
        var path = Path.Combine(temp, name);
        if (data == null) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        File.SetLastWriteTimeUtc(path, Stamp);
        return path;
    }

    FileOperation Run(string source, string dest, int threads = 1, bool move = false, CancellationToken ct = default)
    {
        state = new ProgressState();
        state.Control.Threads = threads;
        var op = new FileOperation(state, (_, _) => throw new InvalidOperationException()) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        op.TransferRemote(connections, [source], dest, move, ct);
        return op;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Broken_connection_is_continued_within_the_same_operation(bool upload)
    {
        var data = Data(6_000_000);
        server.DropAfter = 2_500_000;
        server.Drops = 2;
        string source = A + "/a.bin", dest = Local("b.bin");
        if (upload) (source, dest) = (Local("a.bin", data), A + "/b.bin");
        else server.Files["/a.bin"] = (data, Stamp);

        var op = Run(source, dest);

        Assert.Empty(op.Errors);
        Assert.Equal(data, upload ? server.Files["/b.bin"].Data : File.ReadAllBytes(dest));
        Assert.Equal(0, server.Drops);
        // Кожен байт пройшов мережею раз.
        Assert.Equal((6_000_000L, 6_000_000L), (state.MovedBytes, state.DoneBytes));
        Assert.DoesNotContain(server.Files.Keys, k => k.Contains(".bc"));
        Assert.DoesNotContain(Directory.GetFiles(temp), f => f.Contains(".bc"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Canceled_transfer_is_continued_by_the_next_operation(bool upload)
    {
        var data = Data(6_000_000);
        string source = A + "/a.bin", dest = Local("b.bin");
        if (upload) (source, dest) = (Local("a.bin", data), A + "/b.bin");
        else server.Files["/a.bin"] = (data, Stamp);
        using var cts = new CancellationTokenSource();
        server.OnChunk = () => { if (Interlocked.Read(ref state.MovedBytes) > 3_000_000) cts.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Run(source, dest, ct: cts.Token));
        Assert.Equal(1, state.KeptPartials);
        server.OnChunk = null;
        var op = Run(source, dest);

        Assert.Empty(op.Errors);
        Assert.Equal(data, upload ? server.Files["/b.bin"].Data : File.ReadAllBytes(dest));
        Assert.InRange(state.MovedBytes, 1, 3_100_000);
        Assert.DoesNotContain(server.Files.Keys, k => k.Contains(".bc"));
        Assert.DoesNotContain(Directory.GetFiles(temp), f => f.Contains(".bc"));
    }

    [Fact]
    public void Failure_before_continuing_keeps_what_is_already_on_the_server()
    {
        var source = Local("a.bin", Data(6_000_000));
        using var cts = new CancellationTokenSource();
        server.OnChunk = () => { if (Interlocked.Read(ref state.MovedBytes) > 3_000_000) cts.Cancel(); };
        Assert.ThrowsAny<OperationCanceledException>(() => Run(source, A + "/b.bin", ct: cts.Token));
        server.OnChunk = null;
        var part = Assert.Single(server.Files.Keys, k => k.EndsWith(".bcpart", StringComparison.Ordinal));

        // Збій відкриття джерела — до звернення до сервера.
        using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Single(Run(source, A + "/b.bin").Errors);

        Assert.True(server.Files.ContainsKey(part));
    }

    [Fact]
    public void Changed_file_on_the_server_is_not_glued_to_the_old_part()
    {
        server.Files["/a.bin"] = (Data(6_000_000), Stamp);
        server.DropAfter = 2_500_000;
        server.Drops = 1;
        server.OnDrop = () => server.Files["/a.bin"] = (Data(6_000_000, 2), Stamp.AddDays(1));

        var op = Run(A + "/a.bin", Local("b.bin"));

        Assert.Contains("змінився", Assert.Single(op.Errors));
        Assert.Empty(Directory.GetFiles(temp));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Server_that_is_away_for_a_while_does_not_stop_the_transfer(bool upload)
    {
        var data = Data(6_000_000);
        server.DropAfter = 2_500_000;
        server.Drops = 1;
        server.OnDrop = () => server.Refusals = 2; // дві спроби з’єднатися поспіль не вдаються
        string source = A + "/a.bin", dest = Local("b.bin");
        if (upload) (source, dest) = (Local("a.bin", data), A + "/b.bin");
        else server.Files["/a.bin"] = (data, Stamp);

        var op = Run(source, dest);

        Assert.Empty(op.Errors);
        Assert.Equal(0, server.Refusals);
        Assert.Equal(data, upload ? server.Files["/b.bin"].Data : File.ReadAllBytes(dest));
        Assert.Equal((6_000_000L, 6_000_000L), (state.MovedBytes, state.DoneBytes));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Server_that_does_not_come_back_stops_the_transfer_but_keeps_the_part(bool upload)
    {
        var data = Data(6_000_000);
        server.DropAfter = 2_500_000;
        server.Drops = 1;
        server.OnDrop = () => server.Refusals = int.MaxValue;
        string source = A + "/a.bin", dest = Local("b.bin");
        if (upload) (source, dest) = (Local("a.bin", data), A + "/b.bin");
        else server.Files["/a.bin"] = (data, Stamp);

        Assert.ThrowsAny<Exception>(() => Run(source, dest));

        Assert.Equal(1, state.KeptPartials);
        server.Refusals = 0;
        Assert.Empty(Run(source, dest).Errors);
        Assert.Equal(data, upload ? server.Files["/b.bin"].Data : File.ReadAllBytes(dest));
        Assert.InRange(state.MovedBytes, 1, 3_600_000);
    }

    [Fact]
    public void Local_file_changed_during_the_break_is_sent_from_the_beginning()
    {
        var source = Local("a.bin", Data(6_000_000));
        var changed = Data(6_000_000, 2); // той самий розмір, інший вміст
        server.DropAfter = 2_500_000;
        server.Drops = 1;
        server.OnDrop = () =>
        {
            using (var file = new FileStream(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) file.Write(changed);
            File.SetLastWriteTimeUtc(source, Stamp.AddDays(1));
        };

        var op = Run(source, A + "/b.bin");

        Assert.Empty(op.Errors);
        Assert.Equal(changed, server.Files["/b.bin"].Data);
    }

    [Fact]
    public void Part_of_full_size_is_still_given_to_the_provider_to_check()
    {
        var source = Local("a.bin", Data(6_000_000));
        using var cts = new CancellationTokenSource();
        server.OnChunk = () => { if (Interlocked.Read(ref state.MovedBytes) >= 6_000_000) cts.Cancel(); };
        Assert.ThrowsAny<OperationCanceledException>(() => Run(source, A + "/b.bin", ct: cts.Token));
        server.OnChunk = null;
        server.Appends = 0;

        Assert.Empty(Run(source, A + "/b.bin").Errors);

        // SFTP пише кількома дескрипторами: у файлі повного розміру кінець міг лишитися недописаним.
        Assert.Equal(1, server.Appends);
    }

    [Theory]
    [InlineData(100, 4)]
    [InlineData(1, 1)] // сервер приймає лише одне з’єднання: операція не падає, а йде одним потоком
    [InlineData(3, 3)]
    public void Tree_is_uploaded_and_moved_back_by_several_threads(int allowed, int expected)
    {
        server.MaxConnections = allowed;
        for (int i = 0; i < 30; i++) Local($@"src\d{i % 5}\f{i}.bin", Data(20_000, i));

        var op = Run(Local("src"), A + "/in/", threads: 4);

        Assert.Empty(op.Errors);
        for (int i = 0; i < 30; i++) Assert.Equal(Data(20_000, i), server.Files[$"/in/src/d{i % 5}/f{i}.bin"].Data);
        Assert.InRange(server.MostTransfers, 1, expected);
        if (allowed > 1) Assert.True(server.MostTransfers > 1, "передавання йшло одним потоком");

        op = Run(A + "/in/src", Local("back") + "\\", threads: 4, move: true);

        Assert.Empty(op.Errors);
        for (int i = 0; i < 30; i++) Assert.Equal(Data(20_000, i), File.ReadAllBytes(Local($@"back\src\d{i % 5}\f{i}.bin")));
        Assert.Equal(["/", "/in"], server.Files.Keys.Order());
    }

    sealed class NoSecrets : IRemoteSecretStore
    {
        public string? Read(string key) => null;
        public void Write(string key, string secret) { }
        public void Delete(string key) { }
    }

    sealed class NoInteraction : IRemoteInteraction
    {
        public SecretAnswer? AskSecret(string prompt, bool retry) => throw new InvalidOperationException("пароль не мав питатися");
        public bool Trust(string question) => false;
    }

    /// <summary>Каталоги — записи з Data = null.</summary>
    sealed class Server
    {
        public readonly ConcurrentDictionary<string, (byte[]? Data, DateTime Modified)> Files = new() { ["/"] = (null, Stamp) };
        public int MaxConnections = 100, DropAfter = int.MaxValue, Drops;
        /// <summary>Скільки наступних з’єднань не вдасться встановити.</summary>
        public int Refusals;
        public int Appends;
        public Action? OnChunk, OnDrop;
        public int MostTransfers;
        int open, transfers;

        public Task<IFileProvider> Connect()
        {
            if (Refusals > 0)
            {
                Refusals--;
                return Task.FromException<IFileProvider>(new IOException("сервер недоступний"));
            }
            if (Interlocked.Increment(ref open) <= MaxConnections) return Task.FromResult<IFileProvider>(new Provider(this));
            Interlocked.Decrement(ref open);
            // Так відповідає ProFTPD: код той самий, що й для неправильного пароля.
            return Task.FromException<IFileProvider>(new RemoteAuthException("530 забагато з’єднань", new IOException()));
        }

        sealed class Provider(Server s) : IFileProvider, IResumableDownload, IResumableUpload
        {
            bool closed;
            public bool IsConnected => !closed;

            static string ParentOf(string path) => path[..Math.Max(1, path.LastIndexOf('/'))];

            VfsEntry Entry(string path) => new(path[(path.LastIndexOf('/') + 1)..], s.Files[path].Data == null,
                s.Files[path].Data?.Length ?? 0, s.Files[path].Modified, false);

            public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => Task.FromResult<IReadOnlyList<VfsEntry>>(
                s.Files.Keys.Where(k => k != "/" && ParentOf(k) == path).Select(Entry).ToList());

            public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) =>
                Task.FromResult(s.Files.ContainsKey(path) ? Entry(path) : null);

            async Task Transfer(int length, Func<int, int, Task> chunk)
            {
                int now = Interlocked.Increment(ref s.transfers);
                lock (s) s.MostTransfers = Math.Max(s.MostTransfers, now);
                try
                {
                    await Task.Delay(5);
                    for (int at = 0; at < length; at += 50_000)
                    {
                        if (at >= s.DropAfter && Interlocked.Decrement(ref s.Drops) >= 0)
                        {
                            Dispose();
                            s.OnDrop?.Invoke();
                            throw new IOException("зв’язок обірвано");
                        }
                        await chunk(at, Math.Min(50_000, length - at));
                        s.OnChunk?.Invoke();
                    }
                }
                finally
                {
                    if (s.Drops < 0) s.Drops = 0;
                    Interlocked.Decrement(ref s.transfers);
                }
            }

            public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => DownloadFromAsync(path, 0, destination, ct);

            public Task DownloadFromAsync(string path, long offset, Stream destination, CancellationToken ct)
            {
                if (!s.Files.TryGetValue(path, out var file)) throw new FileNotFoundException(path);
                var data = file.Data!;
                return Transfer(data.Length - (int)offset, (at, n) => destination.WriteAsync(data.AsMemory((int)offset + at, n), ct).AsTask());
            }

            public Task UploadAsync(Stream source, string path, CancellationToken ct)
            {
                s.Files[path] = ([], Stamp);
                return Write(source, path, 0, ct);
            }

            public Task AppendAsync(Stream source, string path, long offset, CancellationToken ct)
            {
                Interlocked.Increment(ref s.Appends);
                return Write(source, path, offset, ct);
            }

            Task Write(Stream source, string path, long offset, CancellationToken ct)
            {
                Assert.Equal(offset, s.Files[path].Data!.Length);
                source.Position = offset;
                return Transfer((int)(source.Length - offset), async (_, n) =>
                {
                    var buffer = new byte[n];
                    await source.ReadExactlyAsync(buffer, ct);
                    s.Files[path] = ([.. s.Files[path].Data!, .. buffer], DateTime.UtcNow);
                });
            }

            public Task CreateDirectoryAsync(string path, CancellationToken ct)
            {
                if (!s.Files.ContainsKey(ParentOf(path)) || !s.Files.TryAdd(path, (null, Stamp))) throw new IOException($"mkdir {path}");
                return Task.CompletedTask;
            }

            public Task DeleteFileAsync(string path, CancellationToken ct) =>
                s.Files.TryRemove(path, out _) ? Task.CompletedTask : throw new IOException($"delete {path}");

            public Task DeleteDirectoryAsync(string path, CancellationToken ct)
            {
                if (s.Files.Keys.Any(k => k.StartsWith(path + "/", StringComparison.Ordinal))) throw new IOException($"rmdir {path}");
                return DeleteFileAsync(path, ct);
            }

            public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct)
            {
                if ((!overwrite && s.Files.ContainsKey(to)) || !s.Files.TryRemove(from, out var file)) throw new IOException($"rename {from}");
                s.Files[to] = file;
                return Task.CompletedTask;
            }

            public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct)
            {
                s.Files[path] = (s.Files[path].Data, utc);
                return Task.CompletedTask;
            }

            public void Dispose()
            {
                if (closed) return;
                closed = true;
                Interlocked.Decrement(ref s.open);
            }
        }
    }
}
