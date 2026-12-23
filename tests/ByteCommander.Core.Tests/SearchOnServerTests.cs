using System.Text;
using ByteCommander.Core.Search;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Пошук на сервері: що завантажується, що пропускається і що зупиняє обхід.</summary>
public sealed class SearchOnServerTests : IDisposable
{
    const long Limit = 1000;
    static readonly VfsPath Server = VfsPath.Parse("sftp://u@one/");

    readonly Store store = new();
    readonly ConnectionManager connections;
    readonly List<SearchSkip> skips = [];
    SearchProgress progress;

    public SearchOnServerTests()
    {
        connections = new ConnectionManager((_, _, _) => Task.FromResult<IFileProvider>(store), new NoSecrets(), new NoPrompts(), []);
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

    sealed class Store : VfsMemoryProvider, IFileProvider
    {
        public List<string> Downloads { get; } = [];
        public Dictionary<string, IOException> Failures { get; } = [];
        public bool Lost { get; set; }
        public Action<string> Listing { get; set; } = _ => { };
        public Action<string> Downloading { get; set; } = _ => { };

        public bool HideSizes { get; set; }

        async Task<IReadOnlyList<VfsEntry>> WithoutSizes(string path, CancellationToken ct) =>
            (await ListAsync(path, ct)).Select(e => e with { Size = 0 }).ToList();

        void Check(string path)
        {
            if (Lost) throw new ConnectionLostException("розрив");
            if (Failures.TryGetValue(path, out var failure)) throw failure;
        }

        Task<IReadOnlyList<VfsEntry>> IFileReader.ListAsync(string path, CancellationToken ct)
        {
            Listing(path);
            Check(path);
            return HideSizes ? WithoutSizes(path, ct) : ListAsync(path, ct);
        }

        Task<VfsEntry?> IFileReader.StatAsync(string path, CancellationToken ct)
        {
            Check(path);
            return StatAsync(path, ct);
        }

        Task IFileReader.DownloadAsync(string path, Stream destination, CancellationToken ct)
        {
            Downloads.Add(path);
            Downloading(path);
            Check(path);
            return DownloadAsync(path, destination, ct);
        }

        public void Folder(string path) => CreateDirectoryAsync(path, default).Wait();
        public void File(string path, byte[] data) => UploadAsync(new MemoryStream(data), path, default).Wait();
        public void File(string path, string text = "") => File(path, Encoding.UTF8.GetBytes(text));
    }

    async Task<string[]> Run(string text = "", string mask = "*", List<string>? found = null)
    {
        found ??= [];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        await using var source = FileSource.Remote(connections, Server, Limit);
        await foreach (var hit in new SearchEngine([Encoding.GetEncoding(1251), Encoding.GetEncoding(866)])
                           .SearchAsync(source, new SearchQuery("/", [mask], text, true, Limit), p => progress = p, skips.Add, default))
            found.Add(hit.FullPath);
        return [.. found];
    }

    [Fact]
    public async Task Search_by_name_downloads_nothing()
    {
        store.Folder("/d");
        store.File("/d/a.txt", "вміст");
        store.File("/b.log", "вміст");
        Assert.Equal(["/d/a.txt"], await Run(mask: "*.TXT"));
        Assert.Empty(store.Downloads);
        Assert.Empty(skips);
        Assert.Equal(new SearchProgress(3, "/d", 0), progress);
    }

    /// <summary>Файл перевіряється в усіх кодуваннях за одне завантаження; завеликий не завантажується.</summary>
    [Fact]
    public async Task Content_is_downloaded_once_and_only_when_it_can_match()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cyrillic = Encoding.GetEncoding(866).GetBytes("шукана голка");
        store.File("/1", cyrillic);
        store.File("/2");
        store.File("/3", new byte[Limit + 1]);
        store.File("/4", "інше");

        Assert.Equal(["/1"], await Run("ГОЛКА"));

        Assert.Equal(["/1", "/2", "/4"], store.Downloads);   // нульовий розмір може означати невідомий
        Assert.Equal([new SearchSkip("/3", SearchSkipReason.TooLarge)], skips);
        Assert.Equal(cyrillic.Length + "інше"u8.Length, progress.Downloaded);
    }

    /// <summary>WebDAV може не повідомити довжини, а посилання на недоступне має нульову.</summary>
    [Fact]
    public async Task File_of_unknown_size_is_not_silently_missed()
    {
        store.File("/f", "голка");
        store.File("/link", "голка");
        store.Failures["/link"] = new IOException("немає доступу");
        store.HideSizes = true;

        Assert.Equal(["/f"], await Run("голка"));

        Assert.Equal([new SearchSkip("/link", SearchSkipReason.Unreadable, "немає доступу")], skips);
    }

    /// <summary>Перерваний раз перелік повторюється цілком: ні пропусків, ні дублів.</summary>
    [Fact]
    public async Task A_folder_broken_once_is_read_again()
    {
        store.Folder("/d");
        store.File("/d/f");
        int left = 1;
        store.Listing = path => { if (path == "/d" && left-- > 0) throw new ConnectionLostException("розрив"); };

        Assert.Equal(["/d", "/d/f"], await Run());
        Assert.Empty(skips);
    }

    /// <summary>Сервер розміру не повідомив, тож про завеликий файл стає відомо посеред завантаження; його байти теж рахуються.</summary>
    [Fact]
    public async Task Too_large_file_of_unknown_size_is_named_and_counted()
    {
        store.File("/f", new string('x', (int)Limit + 1));
        store.File("/g", "голка");
        store.HideSizes = true;

        Assert.Equal(["/g"], await Run("голка"));

        var skip = Assert.Single(skips);
        Assert.Equal(("/f", SearchSkipReason.TooLarge), (skip.Path, skip.Reason));
        Assert.True(progress.Downloaded > Limit, $"{progress.Downloaded}");
    }

    [Fact]
    public async Task Denied_folder_and_file_are_named_so()
    {
        store.Folder("/closed");
        store.File("/f", "голка");
        store.Failures["/closed"] = store.Failures["/f"] = new RemoteAccessDeniedException("550");

        Assert.Empty(await Run("голка"));

        Assert.Equal([SearchSkipReason.NoAccess, SearchSkipReason.NoAccess], skips.Select(s => s.Reason));
    }

    [Fact]
    public async Task Unreadable_folder_and_file_are_skipped_and_reported()
    {
        store.Folder("/closed");
        store.Folder("/open");
        store.File("/closed/f", "голка");
        store.File("/open/bad", "голка");
        store.File("/open/good", "голка");
        store.Failures["/closed"] = new IOException("немає доступу");
        store.Failures["/open/bad"] = new IOException("збій");

        Assert.Equal(["/open/good"], await Run("голка"));

        Assert.Equal([new("/closed", SearchSkipReason.Unreadable, "немає доступу"), new("/open/bad", SearchSkipReason.Unreadable, "збій")], skips);
    }

    [Fact]
    public async Task Unreadable_root_is_an_error()
    {
        store.Failures["/"] = new IOException("немає доступу");
        Assert.Equal("немає доступу", (await Assert.ThrowsAsync<IOException>(() => Run())).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("голка")]
    public async Task Lost_connection_stops_the_search_but_keeps_what_was_found(string text)
    {
        store.File("/f", "голка");
        store.Folder("/d");
        store.File("/d/g", "голка");
        store.Listing = path => store.Lost |= path == "/d";
        var found = new List<string>();

        await Assert.ThrowsAsync<ConnectionLostException>(() => Run(text, "?", found));

        Assert.Contains("/f", found);
        Assert.DoesNotContain("/d/g", found);
        Assert.Empty(skips);
    }

    /// <summary>Обрив під час завантаження вмісту — не «файл не містить тексту».</summary>
    [Fact]
    public async Task Connection_lost_during_a_download_is_not_a_miss()
    {
        store.File("/f", "голка");
        store.Downloading = path => store.Lost |= path == "/f";
        await Assert.ThrowsAsync<ConnectionLostException>(() => Run("голка"));
    }

    /// <summary>Сервер рве зв’язок щоразу на тому самому файлі, а решту віддає: пропуск, а не кінець пошуку.</summary>
    [Fact]
    public async Task File_that_always_breaks_is_skipped_and_reported()
    {
        store.File("/f", "голка");
        store.File("/g", "голка");
        store.Failures["/f"] = new ConnectionLostException("розрив");

        Assert.Equal(["/g"], await Run("голка"));

        Assert.Equal([new SearchSkip("/f", SearchSkipReason.Unreadable, "розрив")], skips);
    }

    [Fact]
    public async Task Links_to_folders_are_found_but_not_entered()
    {
        store.Folder("/d");
        store.File("/d/f");
        await store.CreateLinkAsync("/", "/d/up", default);
        Assert.Equal(["/d", "/d/f", "/d/up"], await Run());
        Assert.Equal([new SearchSkip("/d/up", SearchSkipReason.Link)], skips);
    }

    [Fact]
    public async Task Too_deep_folders_are_reported()
    {
        var path = "";
        for (int i = 0; i < 70; i++) store.Folder(path += "/d");
        Assert.Equal(65, (await Run()).Length);
        var skip = Assert.Single(skips);
        Assert.Equal((SearchSkipReason.TooDeep, 65 * 2), (skip.Reason, skip.Path.Length));
    }
}
