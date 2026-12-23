using System.Text;
using ByteCommander.Compare;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Tests;
using ByteCommander.Core.Vfs;
using ByteCommander.Dialogs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Копіювання з порівняння між справжнім каталогом і сервером: що й під яким іменем пишеться, а чого не чіпають.</summary>
public sealed class CompareCopyWithServerTests : IDisposable
{
    static readonly DateTime Old = new(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc), New = Old.AddDays(30);
    static readonly VfsPath Address = VfsPath.Parse("sftp://u@one/www");

    readonly string local = Directory.CreateTempSubdirectory("bc-ccs-").FullName;
    readonly Store server = new();
    readonly ConnectionManager connections;
    readonly FileSources files;
    /// <summary>Скільки ще з’єднань прийме сервер.</summary>
    int accepts = int.MaxValue;

    public CompareCopyWithServerTests()
    {
        connections = new ConnectionManager((_, _, _) => server.Lost ? Task.FromException<IFileProvider>(new IOException("сервер недоступний")) : accepts-- > 0
            ? Task.FromResult<IFileProvider>(new Connection(server))
            : Task.FromException<IFileProvider>(new RemoteAuthException("забагато з’єднань")), new NoSecrets(), new NoPrompts(), []);
        connections.Use(new ConnectionProfile { Protocol = RemoteProtocol.Sftp, Host = "one", Port = 22, User = "u" }, "s");
        files = new FileSources(connections);
        Folder("/www");
    }

    public void Dispose()
    {
        connections.Dispose();
        Directory.Delete(local, true);
    }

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

    /// <summary>Спільне дерево сервера; <see cref="Uploads"/> — файли, вміст яких на нього передано.</summary>
    sealed class Store : VfsMemoryProvider
    {
        public List<string> Uploads { get; } = [];
        public List<string> Downloads { get; } = [];
        public bool Lost { get; set; }
        public Action<string> Uploading { get; set; } = _ => { };
    }

    sealed class Connection(Store store) : IFileProvider
    {
        bool disposed;
        public bool IsConnected => !disposed && !store.Lost;
        public void Dispose() => disposed = true;

        Store Alive => store.Lost ? throw new ConnectionLostException("розрив") : store;

        public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => Alive.ListAsync(path, ct);
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => Alive.StatAsync(path, ct);

        public Task DownloadAsync(string path, Stream destination, CancellationToken ct)
        {
            if (!path.Contains(".bcprobe", StringComparison.OrdinalIgnoreCase)) lock (store.Downloads) store.Downloads.Add(path);
            return Alive.DownloadAsync(path, destination, ct);
        }

        public Task UploadAsync(Stream source, string path, CancellationToken ct)
        {
            if (!path.Contains(".bcprobe", StringComparison.OrdinalIgnoreCase))
            {
                store.Uploading(path);
                lock (store.Uploads) store.Uploads.Add(path);
            }
            return Alive.UploadAsync(source, path, ct);
        }

        public Task CreateDirectoryAsync(string path, CancellationToken ct) => Alive.CreateDirectoryAsync(path, ct);
        public Task DeleteFileAsync(string path, CancellationToken ct) => Alive.DeleteFileAsync(path, ct);
        public Task DeleteDirectoryAsync(string path, CancellationToken ct) => Alive.DeleteDirectoryAsync(path, ct);
        public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct) => Alive.RenameAsync(from, to, overwrite, ct);
        public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => Alive.SetModifiedAsync(path, utc, ct);
    }

    void Folder(string path)
    {
        if (path.Length == 0 || server.StatAsync(path, default).Result != null) return;
        Folder(path[..path.LastIndexOf('/')]);
        server.CreateDirectoryAsync(path, default).Wait();
    }

    void Remote(string name, string text, DateTime? time = null)
    {
        var path = "/www/" + name;
        Folder(path[..path.LastIndexOf('/')]);
        server.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), path, default).Wait();
        server.SetModifiedAsync(path, time ?? Old, default).Wait();
    }

    void Local(string name, string text, DateTime? time = null)
    {
        var path = Path.Combine(local, name.Replace('/', '\\'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, time ?? Old);
    }

    string? OnServer(string name)
    {
        if (server.StatAsync("/www/" + name, default).Result == null) return null;
        var content = new MemoryStream();
        server.DownloadAsync("/www/" + name, content, default).Wait();
        return Encoding.UTF8.GetString(content.ToArray());
    }

    string? Here(string name) => File.Exists(Path.Combine(local, name)) ? File.ReadAllText(Path.Combine(local, name)) : null;

    string[] Names(string folder = "/www") => server.ListAsync(folder, default).Result.Select(e => e.Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Локальний каталог — зліва.</summary>
    async Task<FolderEntry> Tree()
    {
        await using var remote = files.Server(Address, 0);
        return await Task.Run(() => FolderComparer.CompareAsync(files.Local, local, remote, "/www", new FolderCompareOptions(), new NaturalNameComparer(), null, default));
    }

    async Task<CompareCopy> Compare(bool toServer, params string[] names)
    {
        var tree = await Tree();
        return new CompareCopy(files, tree, names.Length == 0 ? tree.Children : tree.Children.Where(c => names.Contains(c.Name)), toServer, null, Address);
    }

    static string[] Run(CompareCopy copy, bool includeNewer = false)
    {
        var op = new FileOperation(new ProgressState(), copy.Confirm) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        copy.Run(copy.Plan(includeNewer), op, default);
        return op.Errors.ToArray();
    }

    [Fact]
    public async Task Only_differences_go_to_the_server_and_then_the_folders_are_same()
    {
        for (int i = 0; i < 100; i++)
        {
            Local($"d/{i}.txt", "same");
            Remote($"d/{i}.txt", "same");
        }
        Local("d/changed.txt", "нове", New);
        Remote("d/changed.txt", "старе");
        Local("n/sub/new.txt", "новий");
        Remote("theirs.txt", "лишається");

        Assert.Empty(Run(await Compare(toServer: true)));

        Assert.Equal(2, server.Uploads.Count);
        Assert.Equal(("нове", "новий", "лишається"), (OnServer("d/changed.txt"), OnServer("n/sub/new.txt"), OnServer("theirs.txt")));
        Assert.Equal(["d", "n", "theirs.txt"], Names());
        Assert.All((await Tree()).Children, e => Assert.Equal(e.IsDirectory ? EntryStatus.Same : EntryStatus.RightOnly, e.Status));
    }

    [Fact]
    public async Task Differences_come_from_the_server()
    {
        Remote("d/a.txt", "нове", New);
        Local("d/a.txt", "старе");
        Remote("n/b.txt", "b");
        Remote("same.txt", "s");
        Local("same.txt", "s");

        Assert.Empty(Run(await Compare(toServer: false)));

        Assert.Equal(("нове", "b"), (Here(@"d\a.txt"), Here(@"n\b.txt")));
        Assert.Equal(2, server.Downloads.Count);
        Assert.Equal(EntryStatus.Same, (await Tree()).Status);
    }

    [Theory]
    [InlineData(false, "новіше")]
    [InlineData(true, "моє")]
    public async Task Newer_file_on_the_server_is_replaced_only_when_allowed(bool includeNewer, string expected)
    {
        Local("a.txt", "моє");
        Remote("a.txt", "новіше", New);
        Assert.Empty(Run(await Compare(toServer: true), includeNewer));
        Assert.Equal(expected, OnServer("a.txt"));
    }

    /// <summary>Інакше на сервері лишилося б два файли, і правки розійшлися б.</summary>
    [Fact]
    public async Task Other_case_on_the_server_is_written_under_its_name()
    {
        Local("Docs/Readme.md", "нове", New);
        Remote("docs/README.md", "старе");
        Local("Docs/new.txt", "n");
        Local("Docs/Sub/x.txt", "x");

        Assert.Empty(Run(await Compare(toServer: true)));

        Assert.Equal(["docs"], Names());
        Assert.Equal(["README.md", "Sub", "new.txt"], Names("/www/docs"));
        Assert.Equal(("нове", "n", "x"), (OnServer("docs/README.md"), OnServer("docs/new.txt"), OnServer("docs/Sub/x.txt")));
    }

    [Fact]
    public async Task Other_case_here_is_written_under_its_name()
    {
        Remote("docs/README.md", "нове", New);
        Local("Docs/Readme.md", "старе");

        Assert.Empty(Run(await Compare(toServer: false)));

        Assert.Equal("Readme.md", Path.GetFileName(Assert.Single(Directory.GetFiles(Path.Combine(local, "Docs")))));
        Assert.Equal("нове", Here(@"Docs\Readme.md"));
    }

    /// <summary>Інакше «A.txt» став би «A (2).txt» або затер би «a.txt».</summary>
    [Fact]
    public async Task Names_impossible_here_are_skipped_and_the_rest_is_copied()
    {
        foreach (var name in new[] { "a.txt", "A.txt", "con", "x:y", @"b\c", "end.", "movie.iso.0123.bcpart", "good.txt" }) Remote("n/" + name, name);
        Remote("n/aux/inside", "x");
        foreach (var name in new[] { "a", "A", "ok" }) Remote("m/" + name, name);   // єдина причина не копіювати теку цілком
        await server.CreateLinkAsync("/www/n/good.txt", "/www/n/link", default);

        var copy = await Compare(toServer: false);
        var skipped = copy.Plan(false).Skipped;
        Assert.Empty(Run(copy));

        Assert.Equal(["good.txt"], Directory.GetFileSystemEntries(Path.Combine(local, "n")).Select(Path.GetFileName));
        Assert.Equal(["ok"], Directory.GetFileSystemEntries(Path.Combine(local, "m")).Select(Path.GetFileName));
        Assert.Equal(11, skipped.Count);
    }

    /// <summary>Вибрано лише файл, а копіювати не можна через ім’я каталогу над ним.</summary>
    [Fact]
    public async Task File_under_an_impossible_folder_is_skipped()
    {
        Remote("n/aux/inside", "x");
        Remote(@"a\b/c.txt", "чужий", New);
        Remote("a/b/c.txt", "старий");
        Local("a/b/c.txt", "новіший", New);
        Remote("ok.txt", "нове", New);
        Local("ok.txt", "старе");
        var tree = await Tree();
        FolderEntry Of(FolderEntry dir, string name) => dir.Children.Single(c => c.Name == name);
        var copy = new CompareCopy(files, tree, [Of(Of(Of(tree, "n"), "aux"), "inside"), Of(Of(tree, @"a\b"), "c.txt"), Of(tree, "ok.txt")],
            toRight: false, null, Address);

        Assert.Equal(2, copy.Plan(true).Skipped.Count);
        Assert.Empty(Run(copy, includeNewer: true));

        Assert.Equal(("новіший", "нове"), (Here(@"a\b\c.txt"), Here("ok.txt")));
        Assert.False(Directory.Exists(Path.Combine(local, "n")));
    }

    [Fact]
    public async Task File_that_appears_on_the_server_during_the_copy_is_kept()
    {
        Local("a.txt", "моє");
        var copy = await Compare(toServer: true);
        server.Uploading = _ => Remote("a.txt", "чуже");

        Assert.Single(Run(copy));

        Assert.Equal(("чуже", 1), (OnServer("a.txt"), Names().Length));
    }

    [Fact]
    public async Task Uncertain_file_selected_together_with_its_folder_is_copied()
    {
        Local("d/f.txt", "нове", New);
        Remote("d/f.txt", "стар", DateTime.UnixEpoch);
        var tree = await Tree();
        var folder = Assert.Single(tree.Children);
        Assert.Empty(Run(new CompareCopy(files, tree, [folder, Assert.Single(folder.Children)], toRight: true, null, Address)));
        Assert.Equal("нове", OnServer("d/f.txt"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task File_changed_after_the_comparison_is_not_replaced(bool toServer)
    {
        foreach (var name in new[] { "here.txt", "there.txt", "ok.txt" })
        {
            Local(name, "ліве", toServer ? New : Old);
            Remote(name, "праве", toServer ? Old : New);
        }
        var copy = await Compare(toServer);
        Local("here.txt", "чужа робота", New.AddHours(1));
        Remote("there.txt", "чужа робота", New.AddHours(1));

        var errors = Run(copy);

        Assert.Equal(2, copy.Changed.Count);
        Assert.All(errors, e => Assert.Contains("змінився чи з’явився після порівняння — пропущено", e));
        Assert.Equal(toServer ? ("праве", "чужа робота", "ліве") : (OnServer("here.txt"), OnServer("there.txt"), OnServer("ok.txt")),
            (OnServer("here.txt"), OnServer("there.txt"), OnServer("ok.txt")));
        if (!toServer) Assert.Equal(("чужа робота", "ліве", "праве"), (Here("here.txt"), Here("there.txt"), Here("ok.txt")));
    }

    /// <summary>Без окремого з’єднання заміни не звірити, тож не копіюється нічого.</summary>
    [Fact]
    public async Task Refused_check_connection_copies_nothing()
    {
        Local("a.txt", "нове", New);
        Remote("a.txt", "старе");
        Local("b.txt", "b");
        var copy = await Compare(toServer: true);
        var plan = copy.Plan(false);
        accepts = 0;
        server.Lost = true;   // і вільне з’єднання з пулу вже мертве

        Assert.Throws<ConnectionLostException>(() => Run(copy));

        server.Lost = false;
        Assert.Equal(("старе", null), (OnServer("a.txt"), OnServer("b.txt")));
        Assert.StartsWith("Копіювання перервано", copy.Summary(plan, new(false, false, new ProgressState())));
    }

    [Fact]
    public async Task Server_lost_midway_stops_and_keeps_the_old_file()
    {
        foreach (var folder in new[] { "a", "b", "c" })
        {
            Local(folder + "/f.txt", "нове", New);
            Remote(folder + "/f.txt", "старе");
        }
        var copy = await Compare(toServer: true);
        server.Uploading = path => { if (path.StartsWith("/www/b/", StringComparison.Ordinal)) server.Lost = true; };
        var plan = copy.Plan(false);

        Assert.ThrowsAny<Exception>(() => Run(copy));

        server.Lost = false;
        Assert.Equal(("нове", "старе", "старе"), (OnServer("a/f.txt"), OnServer("b/f.txt"), OnServer("c/f.txt")));
        Assert.StartsWith("Копіювання перервано", copy.Summary(plan, new(false, false, new ProgressState())));
    }

    /// <summary>«≈» копіюється, лише коли вибрано сам файл.</summary>
    [Theory]
    [InlineData("d", "старе")]
    [InlineData("f.txt", "інше?")]
    public async Task Uncertain_file_is_copied_only_when_picked_itself(string picked, string expected)
    {
        var name = picked == "d" ? "d/f.txt" : "f.txt";
        Local(name, picked == "d" ? "нове!" : "інше?", New);
        Remote(name, "старе", DateTime.UnixEpoch);
        if (picked == "d") Local("d/f.txt", "новеє", New);
        var copy = await Compare(toServer: true, picked);

        var plan = copy.Plan(false);
        Assert.Equal(picked == "d" ? 0 : 1, plan.Replaced.Count);
        Assert.Equal(plan.Replaced.Count, copy.CountUnknownAge(plan));
        Assert.Empty(Run(copy));

        Assert.Equal(expected, OnServer(name));
    }

    [Fact]
    public void Message_warns_about_unreliable_time()
    {
        var plan = new FileCopyPlan { Groups = [], NewFiles = 0, NewFolders = 0, Replaced = ["a", "b"], NewerOnTarget = [], Skipped = ["d"] };
        var text = CompareCopyPrompt.Message("l", "r", plan, withServer: true, unknownAge: 1);
        Assert.Contains("З них із ненадійним часом: 1 — можливо, новіші з того боку", text);
        Assert.Contains("Пропущено: 1 (імена, недопередане, помилки читання, посилання)", text);
    }
}
