using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Обхід сервера: власне з’єднання, обриви, відмови й межа розміру.</summary>
public sealed class FileSourceRemoteTests : IDisposable
{
    static CancellationToken None => CancellationToken.None;
    static readonly VfsPath Server = VfsPath.Parse("sftp://u@one/x");

    /// <summary>Спільний вміст «сервера»; з’єднання — окремі.</summary>
    readonly VfsMemoryProvider store = new();
    readonly List<Connection> opened = [];
    readonly Prompts prompts = new();
    readonly ConnectionManager connections;
    readonly FileSource source;
    /// <summary>Скільки ще з’єднань сервер прийме.</summary>
    int accepts = int.MaxValue;
    /// <summary>Поведінка дії з’єднання: (з’єднання, дія, шлях) → збій.</summary>
    Func<Connection, string, string, Exception?> fail = (_, _, _) => null;

    public FileSourceRemoteTests()
    {
        connections = new ConnectionManager((_, _, _) =>
        {
            if (accepts-- <= 0) throw new RemoteAuthException("забагато з’єднань");
            var connection = new Connection(this);
            opened.Add(connection);
            return Task.FromResult<IFileProvider>(connection);
        }, new NoSecrets(), prompts, []);
        connections.Use(new ConnectionProfile { Protocol = RemoteProtocol.Sftp, Host = "one", Port = 22, User = "u" }, "s");
        source = FileSource.Remote(connections, Server, 1000);
        store.CreateDirectoryAsync("/d", None).Wait();
        store.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes("вміст")), "/d/f", None).Wait();
    }

    public void Dispose() => connections.Dispose();

    sealed class NoSecrets : IRemoteSecretStore
    {
        public string? Read(string key) => null;
        public void Write(string key, string secret) { }
        public void Delete(string key) { }
    }

    sealed class Prompts : IRemoteInteraction
    {
        public int Asked { get; private set; }

        public SecretAnswer? AskSecret(string prompt, bool retry)
        {
            Asked++;
            return null;
        }

        public bool Trust(string question) => true;
    }

    sealed class Connection(FileSourceRemoteTests test) : IFileProvider
    {
        public bool Dead { get; set; }
        public bool Disposed { get; private set; }
        public List<string> Calls { get; } = [];
        // Як справжнє: про обрив дізнаються лише з наступної дії.
        public bool IsConnected => !Disposed;
        public void Dispose() => Disposed = true;

        async Task<T> Do<T>(string action, string path, Func<Task<T>> run)
        {
            Calls.Add(action + " " + path);
            if (test.fail(this, action, path) is { } error) throw error;
            if (Dead) throw new IOException("з’єднання розірвано");
            return await run();
        }

        public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => Do("list", path, () => test.store.ListAsync(path, ct));
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => Do("stat", path, () => test.store.StatAsync(path, ct));
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => Do("get", path, async () =>
        {
            await test.store.DownloadAsync(path, destination, ct);
            return test.fail(this, "got", path) is { } error ? throw error : true;
        });
        public Task UploadAsync(Stream s, string path, CancellationToken ct) => throw new NotSupportedException();
        public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteFileAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct) => throw new NotSupportedException();
        public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>Панель уже входила на сервер, її з’єднання вільне в пулі.</summary>
    async Task SignIn(int idle = 1)
    {
        var leases = new List<ConnectionLease>();
        for (int i = 0; i < idle; i++) leases.Add(await connections.RentAsync(Server, None));
        leases.ForEach(l => l.Dispose());
    }

    async Task<string> Text(string path)
    {
        using var text = new StreamReader(await source.OpenReadAsync(path, None), Encoding.UTF8);
        return await text.ReadToEndAsync();
    }

    [Fact]
    public async Task One_connection_reads_everything_and_returns_to_the_pool()
    {
        Assert.Empty(opened);   // без читання з’єднання не береться
        Assert.Equal("d", Assert.Single(await source.ListAsync("/", None)).Name);
        Assert.Equal("f", Assert.Single(await source.ListAsync("/d", None)).Name);
        Assert.Equal(5 * 2, (await source.StatAsync("/d/f", None))!.Size);
        Assert.Equal("вміст", await Text("/d/f"));

        // Доки триває обхід, іншим дістається інше з’єднання.
        using (var other = await connections.RentAsync(Server, None)) Assert.NotSame(opened[0], other.Provider);
        await source.DisposeAsync();
        Assert.False(opened[0].Disposed);
        Assert.Equal(2, opened.Count);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => source.ListAsync("/", None));
    }

    [Theory]
    [InlineData("/", "a", "/a")]
    [InlineData("/d", "a", "/d/a")]
    [InlineData("/d/", "/a", "/d/a")]
    [InlineData("/d", @"a\b", @"/d/a\b")]
    [InlineData("/d", "a/b", "/d/a/b")]
    public void Paths_are_server_paths(string directory, string name, string expected)
    {
        Assert.Equal(expected, source.Combine(directory, name));
        Assert.Equal("sftp://u@one" + expected, source.Display(expected));
    }

    [Fact]
    public async Task Connections_closed_by_the_server_while_idle_are_replaced()
    {
        await SignIn(3);
        opened.ForEach(c => c.Dead = true);

        Assert.Single(await source.ListAsync("/d", None));

        Assert.Equal(4, opened.Count);
        Assert.All(opened.Take(3), c => Assert.True(c.Disposed));
    }

    [Fact]
    public async Task A_broken_read_is_repeated_on_a_new_connection()
    {
        await source.ListAsync("/", None);
        opened[0].Dead = true;
        Assert.Equal("вміст", await Text("/d/f"));
        Assert.True(opened[0].Disposed);
        Assert.Equal(2, opened.Count);
    }

    [Fact]
    public async Task A_connection_that_always_breaks_is_lost()
    {
        await source.ListAsync("/", None);
        fail = (_, _, _) => new IOException("розрив");

        var error = await Assert.ThrowsAsync<ConnectionLostException>(() => source.ListAsync("/d", None));

        Assert.Equal("Зв’язок із sftp://u@one втрачено.", error.Message);
        Assert.All(opened, c => Assert.True(c.Disposed));
        Assert.InRange(opened.Count, 3, 10);
    }

    /// <summary>Немає доступу до одного каталогу — не обрив, навіть якщо й корінь сервера закритий.</summary>
    [Fact]
    public async Task A_denied_folder_is_not_a_lost_connection()
    {
        await source.ListAsync("/d", None);
        var denied = new IOException("немає доступу");
        fail = (_, _, path) => path.StartsWith("/d/", StringComparison.Ordinal) && !path.EndsWith("/secret", StringComparison.Ordinal) ? null : denied;

        Assert.Same(denied, await Assert.ThrowsAsync<IOException>(() => source.ListAsync("/d/secret", None)));

        fail = (_, _, _) => null;
        await source.ListAsync("/d", None);
        Assert.Single(opened);
    }

    [Fact]
    public async Task The_reason_is_kept_when_nothing_could_be_read()
    {
        fail = (_, _, _) => new IOException("немає доступу");
        Assert.Equal("немає доступу", (await Assert.ThrowsAsync<IOException>(() => source.ListAsync("/", None))).Message);
    }

    [Fact]
    public async Task A_refused_extra_connection_is_explained_without_asking_for_a_password()
    {
        await SignIn();
        using var busy = await connections.RentAsync(Server, None);
        accepts = 0;

        var error = await Assert.ThrowsAsync<ConnectionLostException>(() => source.ListAsync("/", None));

        Assert.StartsWith("Сервер не приймає ще одне з’єднання.", error.Message);
        Assert.Equal(0, prompts.Asked);
        Assert.False(((Connection)busy.Provider).Disposed);
    }

    /// <summary>«Відключитися» забуває пароль: обхід дочитує своїм з’єднанням, але нового вже не просить.</summary>
    [Fact]
    public async Task Disconnecting_does_not_interrupt_and_never_asks()
    {
        await source.ListAsync("/", None);
        connections.Disconnect(Server);
        Assert.Single(await source.ListAsync("/d", None));

        opened[0].Dead = true;
        await Assert.ThrowsAsync<ConnectionLostException>(() => source.ListAsync("/d", None));
        Assert.Equal(0, prompts.Asked);
        Assert.Single(opened);
    }

    [Fact]
    public async Task Connection_of_a_disconnected_server_is_closed_afterwards()
    {
        await source.ListAsync("/", None);
        connections.Disconnect(Server);
        Assert.False(opened[0].Disposed);
        await source.DisposeAsync();
        Assert.True(opened[0].Disposed);
    }

    [Fact]
    public async Task A_cancelled_read_does_not_return_its_connection()
    {
        using var cancel = new CancellationTokenSource();
        await source.ListAsync("/", None);
        fail = (_, action, _) =>
        {
            if (action != "got") return null;
            cancel.Cancel();
            return new OperationCanceledException(cancel.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.OpenReadAsync("/d/f", cancel.Token));

        Assert.True(opened[0].Disposed);
        fail = (_, _, _) => null;
        Assert.Equal("вміст", await Text("/d/f"));
    }

    [Fact]
    public async Task A_timeout_inside_the_library_is_not_a_cancellation()
    {
        await source.ListAsync("/", None);
        fail = (_, action, _) => action == "list" ? new TaskCanceledException() : null;
        Assert.Equal("Сервер не відповідає.", (await Assert.ThrowsAsync<IOException>(() => source.ListAsync("/d", None))).Message);
    }

    /// <summary>Файл, що не дочитується, — біда цього файлу, але з’єднанням після нього не користуються.</summary>
    [Fact]
    public async Task A_file_broken_halfway_is_reported_and_its_connection_dropped()
    {
        await source.ListAsync("/", None);
        fail = (_, action, _) => action == "got" ? new IOException("збійний сектор") : null;
        Assert.Equal("збійний сектор", (await Assert.ThrowsAsync<IOException>(() => source.OpenReadAsync("/d/f", None))).Message);
        Assert.True(opened[0].Disposed);
        Assert.Single(opened);
    }

    [Fact]
    public async Task A_download_broken_halfway_starts_again_from_nothing()
    {
        await source.ListAsync("/", None);
        fail = (connection, action, _) =>
        {
            if (action != "got" || connection != opened[0]) return null;
            connection.Dead = true;
            return new IOException("розрив");
        };
        Assert.Equal("вміст", await Text("/d/f"));
        Assert.Equal(2, opened.Count);
    }

    [Theory]
    [InlineData(1000, false)]
    [InlineData(1001, true)]
    public async Task Content_is_limited(int size, bool tooBig)
    {
        await store.UploadAsync(new MemoryStream(new byte[size]), "/big", None);
        if (!tooBig)
        {
            Assert.Equal(size, (await source.OpenReadAsync("/big", None)).Length);
            return;
        }
        var error = await Assert.ThrowsAsync<IOException>(() => source.OpenReadAsync("/big", None));
        Assert.Equal("/big: файл завеликий.", error.Message);
        Assert.Single(opened);
        Assert.True(opened[0].Disposed);
    }
}
