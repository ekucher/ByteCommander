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
    /// <summary>Скільком наступним з’єднанням сервер відмовить.</summary>
    int refuse;
    /// <summary>Поведінка дії з’єднання: (з’єднання, дія, шлях) → збій.</summary>
    Func<Connection, string, string, Exception?> fail = (_, _, _) => null;
    /// <summary>FluentFTP вважає завантаження вдалим, якщо сервер устиг надіслати «226», хоч записати вміст не вдалося.</summary>
    bool swallowWriteErrors;
    Func<CancellationToken, Task> hang = _ => Task.CompletedTask;

    public FileSourceRemoteTests()
    {
        connections = new ConnectionManager((_, _, _) =>
        {
            if (refuse-- > 0 || accepts-- <= 0) throw new RemoteAuthException("забагато з’єднань");
            var connection = new Connection(this);
            opened.Add(connection);
            return Task.FromResult<IFileProvider>(connection);
        }, new NoSecrets(), prompts, []);
        connections.Use(new ConnectionProfile { Protocol = RemoteProtocol.Sftp, Host = "one", Port = 22, User = "u" }, "s");
        source = FileSource.Remote(connections, Server, 1000, TimeSpan.FromMilliseconds(1));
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
            if (Dead) throw new ConnectionLostException("з’єднання розірвано");
            return await run();
        }

        public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => Do("list", path, async () =>
        {
            await test.hang(ct);
            return await test.store.ListAsync(path, ct);
        });
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => Do("stat", path, () => test.store.StatAsync(path, ct));
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => Do("get", path, async () =>
        {
            try { await test.store.DownloadAsync(path, destination, ct); }
            catch (IOException) when (test.swallowWriteErrors) { }
            await test.hang(ct);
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
        fail = (_, _, _) => new ConnectionLostException("розрив");

        var error = await Assert.ThrowsAsync<ConnectionLostException>(() => source.ListAsync("/d", None));

        Assert.Equal("Зв’язок із sftp://u@one втрачено.", error.Message);
        Assert.All(opened, c => Assert.True(c.Disposed));
        Assert.Equal(7, opened.Count);   // шість спроб і перевірка, чи живий сервер
        // Кожен наступний шлях не чекає на сервер знову.
        Assert.Same(error, await Assert.ThrowsAsync<ConnectionLostException>(() => source.ListAsync("/", None)));
        Assert.Equal(7, opened.Count);
    }

    /// <summary>Сервер щоразу рве зв’язок на одному шляху: завеликий каталог, пошкоджений файл.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_path_that_always_breaks_does_not_lose_the_server(bool rootDenied)
    {
        await source.ListAsync("/", None);
        fail = (_, _, path) => path == "/d" ? new ConnectionLostException("розрив") : path == "/" && rootDenied ? new IOException("відмова") : null;

        var error = await Assert.ThrowsAsync<IOException>(() => source.ListAsync("/d", None));

        Assert.Equal("розрив", error.Message);
        int before = opened.Count;
        Assert.Equal("вміст", await Text("/d/f"));
        Assert.Equal(before, opened.Count);
    }

    /// <summary>Сервер перезапускається або ще не звільнив місця розірваного з’єднання.</summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task Reconnecting_is_tried_three_times(int refusals, bool isLost)
    {
        await source.ListAsync("/", None);
        opened[0].Dead = true;
        refuse = refusals;
        if (isLost) await Assert.ThrowsAsync<ConnectionLostException>(() => source.ListAsync("/d", None));
        else Assert.Single(await source.ListAsync("/d", None));
    }

    [Fact]
    public async Task A_denied_folder_is_not_a_lost_connection()
    {
        var denied = new IOException("немає доступу");
        fail = (_, _, _) => denied;
        Assert.Same(denied, await Assert.ThrowsAsync<IOException>(() => source.ListAsync("/", None)));
        fail = (_, _, _) => null;
        await source.ListAsync("/d", None);
        Assert.Single(opened);
    }

    [Fact]
    public async Task The_reason_is_kept_when_nothing_could_be_read()
    {
        fail = (_, _, _) => new ConnectionLostException("сервер мовчить");
        Assert.Equal("сервер мовчить", (await Assert.ThrowsAsync<ConnectionLostException>(() => source.ListAsync("/", None))).Message);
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

        await Closed(opened[0]);
        fail = (_, _, _) => null;
        Assert.Equal("вміст", await Text("/d/f"));
    }

    [Fact]
    public async Task A_timeout_inside_the_library_is_not_a_cancellation()
    {
        await source.ListAsync("/", None);
        fail = (connection, _, _) => connection == opened[0] ? new TaskCanceledException() : null;
        Assert.Single(await source.ListAsync("/d", None));
        Assert.Equal(2, opened.Count);
    }

    /// <summary>Бібліотека може не слухати скасування, поки сервер мовчить.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_does_not_wait_for_a_silent_server(bool download)
    {
        await source.ListAsync("/", None);
        var silence = new TaskCompletionSource();
        var reached = new TaskCompletionSource();
        hang = _ =>
        {
            reached.TrySetResult();
            return silence.Task;
        };
        using var cancel = new CancellationTokenSource();
        Task reading = download ? source.OpenReadAsync("/d/f", cancel.Token) : source.ListAsync("/d", cancel.Token);
        await reached.Task;
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(2)));
        await source.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        silence.SetResult();
        await Closed(opened[0]);
    }

    /// <summary>Після скасування з’єднання закривається у фоні.</summary>
    static async Task Closed(Connection connection)
    {
        for (int i = 0; i < 200 && !connection.Disposed; i++) await Task.Delay(10);
        Assert.True(connection.Disposed);
    }

    /// <summary>Файл, що не дочитується, — біда цього файлу, але з’єднанням після нього не користуються.</summary>
    [Fact]
    public async Task A_file_broken_halfway_is_reported_and_its_connection_dropped()
    {
        await source.ListAsync("/", None);
        fail = (_, action, _) => action == "got" ? new IOException("збійний сектор") : null;
        Assert.Equal("збійний сектор", (await Assert.ThrowsAsync<IOException>(() => source.OpenReadAsync("/d/f", None))).Message);
        await Closed(opened[0]);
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
            return new ConnectionLostException("розрив");
        };
        Assert.Equal("вміст", await Text("/d/f"));
        Assert.Equal(2, opened.Count);
    }

    [Theory]
    [InlineData(1000, false, false)]
    [InlineData(1001, true, false)]
    [InlineData(1001, true, true)]
    public async Task Content_is_limited(int size, bool tooBig, bool swallowed)
    {
        swallowWriteErrors = swallowed;
        await store.UploadAsync(new MemoryStream(new byte[size]), "/big", None);
        if (!tooBig)
        {
            Assert.Equal(size, (await source.OpenReadAsync("/big", None)).Length);
            return;
        }
        var error = await Assert.ThrowsAsync<RemoteFileTooLargeException>(() => source.OpenReadAsync("/big", None));
        Assert.Equal("/big: файл завеликий.", error.Message);
        Assert.Single(opened);
        await Closed(opened[0]);
    }
}
