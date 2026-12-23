using System.Text;
using ByteCommander.Core.Compare;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Порівняння каталогу цього комп’ютера (зліва) із сервером: час, регістр, посилання, обрив і межі.</summary>
public sealed class CompareWithServerTests : IDisposable
{
    static readonly DateTime Noon = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    static readonly VfsPath Address = VfsPath.Parse("sftp://u@one/");

    readonly VfsMemoryProvider local = new();
    readonly Store server = new();
    readonly ConnectionManager connections;
    FolderCompareProgress progress;

    public CompareWithServerTests()
    {
        connections = new ConnectionManager((_, _, _) => Task.FromResult<IFileProvider>(server), new NoSecrets(), new NoPrompts(), []);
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

    sealed class Store : VfsMemoryProvider, IFileProvider, IApproximateTime
    {
        public bool Approximate { get; set; }
        public bool Lost { get; set; }
        public Action<string> Listing { get; set; } = _ => { };
        public Func<string, IReadOnlyList<VfsEntry>?> Fake { get; set; } = _ => null;

        bool IApproximateTime.IsTimeApproximate(string path) => Approximate;

        Task<IReadOnlyList<VfsEntry>> IFileReader.ListAsync(string path, CancellationToken ct)
        {
            Listing(path);
            if (Lost) throw new ConnectionLostException("розрив");
            return Fake(path) is { } fake ? Task.FromResult(fake) : ListAsync(path, ct);
        }
    }

    static void Put(VfsMemoryProvider side, string path, string text = "x", DateTime? time = null)
    {
        side.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), path, default).Wait();
        side.SetModifiedAsync(path, time ?? Noon, default).Wait();
    }

    static void Folder(VfsMemoryProvider side, string path) => side.CreateDirectoryAsync(path, default).Wait();

    async Task<FolderEntry> Compare(bool swapped = false)
    {
        // Локальне джерело складає шляхи роздільником системи, а дерево в пам’яті знає лише «/».
        var here = FileSource.Local(new Reader(local), (_, _) => throw new NotSupportedException(), p => p);
        await using var there = FileSource.Remote(connections, Address, 0, TimeSpan.FromMilliseconds(1));
        var (left, right) = swapped ? (there, here) : (here, there);
        return await FolderComparer.CompareAsync(left, "/", right, "/", new FolderCompareOptions(), StringComparer.Ordinal, p => progress = p, default);
    }

    sealed class Reader(VfsMemoryProvider files) : IFileReader
    {
        public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => files.ListAsync(path.Replace('\\', '/'), ct);
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => files.StatAsync(path.Replace('\\', '/'), ct);
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => throw new NotSupportedException();
    }

    static (string?, string?, EntryStatus)[] Rows(FolderEntry root) =>
        root.Children.Select(e => (e.Left?.Name, e.Right?.Name, e.Status)).ToArray();

    [Fact]
    public async Task Same_tree_is_same_without_reading_contents()
    {
        foreach (var side in new[] { local, server })
        {
            Folder(side, "/d");
            Put(side, "/d/f", time: side == local ? Noon : Noon.AddSeconds(2));
        }
        var root = await Compare();
        Assert.Equal(EntryStatus.Same, root.Status);
        Assert.Equal("/d/f", root.Children[0].Children[0].RightPath);
        Assert.Equal(new FolderCompareProgress("d", 1), progress);
    }

    [Theory]
    [InlineData(false, 10800, 1, EntryStatus.Different, true)]     // точний час: сервер новіший
    [InlineData(true, 10800, 1, EntryStatus.Uncertain, false)]     // ненадійний: «новіший» могло б порадити хибну заміну
    [InlineData(true, 10800, 2, EntryStatus.Different, false)]     // інший розмір — різні за будь-якого часу
    [InlineData(true, 1, 1, EntryStatus.Same, false)]
    public async Task Approximate_time_does_not_prove_a_difference(bool approximate, int later, int size, EntryStatus expected, bool newer)
    {
        server.Approximate = approximate;
        Put(local, "/f");
        Put(server, "/f", new string('x', size), Noon.AddSeconds(later));

        var root = await Compare();
        var file = Assert.Single(root.Children);

        Assert.Equal((expected, false, newer), (file.Status, file.LeftNewer, file.RightNewer));
        Assert.Equal(expected, root.Status);
        Assert.Equal(1, FolderComparer.CountBy(root)[EntryStatusInfo.Of(expected).Bucket]);
    }

    /// <summary>Невідомий час не дорівнює навіть невідомому.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unknown_time_is_never_equal(bool both)
    {
        Put(local, "/f", time: both ? DateTime.UnixEpoch : Noon);
        Put(server, "/f", time: DateTime.UnixEpoch);
        Assert.Equal(EntryStatus.Uncertain, Assert.Single((await Compare()).Children).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_other_case_is_the_same_file(bool swapped)
    {
        Put(local, "/Readme.md");
        Put(server, "/README.md");
        var expected = swapped ? ("README.md", "Readme.md", EntryStatus.Same) : ("Readme.md", "README.md", EntryStatus.Same);
        Assert.Equal([expected], Rows(await Compare(swapped)));
    }

    [Fact]
    public async Task Names_that_differ_only_by_case_are_not_guessed()
    {
        Put(local, "/a.txt");
        Put(local, "/B");
        foreach (var name in new[] { "a.txt", "A.txt", "b", "Б", "б" }) Put(server, "/" + name);
        Folder(server, "/Dir");
        Folder(server, "/dir");
        Put(server, "/dir/inside");

        var root = await Compare();

        Assert.Equal(
        [
            (null, "Dir", EntryStatus.NameConflict), (null, "dir", EntryStatus.NameConflict), (null, "A.txt", EntryStatus.NameConflict),
            ("B", "b", EntryStatus.Same), ("a.txt", "a.txt", EntryStatus.Same), (null, "Б", EntryStatus.NameConflict), (null, "б", EntryStatus.NameConflict),
        ], Rows(root));
        Assert.All(root.Children, e => Assert.Empty(e.Children));
        Assert.Equal(EntryStatus.Different, root.Status);
        Assert.Equal(5, FolderComparer.CountBy(root)[CountBucket.NameConflict]);
    }

    /// <summary>Розмір посилання в різних джерел означає різне, тож ні «однакові», ні «різні» не випливає.</summary>
    [Fact]
    public async Task Links_are_not_compared()
    {
        Put(server, "/target");
        await server.CreateLinkAsync("/target", "/file", default);
        await server.CreateLinkAsync("/", "/loop", default);
        Put(local, "/target");
        Put(local, "/file");
        Folder(local, "/loop");

        var root = await Compare();

        Assert.Equal([("loop", "loop", EntryStatus.NotCompared), ("file", "file", EntryStatus.NotCompared), ("target", "target", EntryStatus.Same)], Rows(root));
        Assert.Equal(EntryStatus.NotCompared, root.Status);
    }

    /// <summary>Обрив не робить бік порожнім: інакше все з іншого боку виглядало б як «лише там».</summary>
    [Fact]
    public async Task Lost_connection_gives_no_tree()
    {
        foreach (var side in new[] { local, server }) Folder(side, "/d");
        Put(local, "/d/f");
        server.Listing = path => server.Lost |= path == "/d";
        await Assert.ThrowsAsync<ConnectionLostException>(() => Compare());
    }

    [Fact]
    public async Task Denied_folder_shows_the_reason_and_no_one_sided_files()
    {
        foreach (var side in new[] { local, server }) { Folder(side, "/d"); Put(side, "/f"); }
        Put(local, "/d/only");
        server.Listing = path => { if (path == "/d") throw new IOException("немає доступу"); };

        var root = await Compare();

        Assert.Equal(("немає доступу", EntryStatus.Different, 0), (root.Children[0].Error, root.Children[0].Status, root.Children[0].Children.Count));
        Assert.Equal(EntryStatus.Same, root.Children[1].Status);
    }

    [Theory]
    [InlineData(true, EntryStatus.Different)]
    [InlineData(false, EntryStatus.RightOnly)]
    public async Task Too_deep_folder_is_an_error(bool both, EntryStatus deepest)
    {
        var path = "";
        for (int i = 0; i < 66; i++)
        {
            Folder(server, path += "/d");
            if (both) Folder(local, path);
        }

        var entry = await Compare();
        int depth = 0;
        while (entry.Children.Count > 0) (entry, depth) = (entry.Children[0], depth + 1);

        Assert.Equal((65, "надто глибоко", deepest), (depth, entry.Error, entry.Status));
    }

    [Theory]
    [InlineData(500_000, false)]
    [InlineData(500_001, true)]
    public async Task Too_many_entries_stop_the_comparison(int count, bool stops)
    {
        var many = Enumerable.Range(0, count).Select(i => new VfsEntry(i.ToString(), false, 1, Noon, false)).ToList();
        server.Fake = _ => many;
        if (stops) Assert.Contains("Забагато елементів", (await Assert.ThrowsAsync<IOException>(() => Compare())).Message);
        else Assert.Equal(count, (await Compare()).Children.Count);
    }
}
