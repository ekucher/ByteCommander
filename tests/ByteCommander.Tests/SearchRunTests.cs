using ByteCommander.Core.Search;
using ByteCommander.Core.Vfs;
using ByteCommander.Dialogs;

namespace ByteCommander.Tests;

public sealed class SearchRunTests
{
    /// <summary>Дерево, яке ніде не зберігається: перелік каталогу складається на запит.</summary>
    sealed class Generated(Func<string, IReadOnlyList<VfsEntry>> list) : IFileProvider
    {
        public bool IsConnected => true;
        public void Dispose() { }
        public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => Task.FromResult(list(path));
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) =>
            Task.FromResult(list(Path.GetDirectoryName(path)!).FirstOrDefault(e => e.Name == Path.GetFileName(path)));
        public List<string> Downloads { get; } = [];
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct)
        {
            Downloads.Add(path);
            return destination.WriteAsync(new byte[400], ct).AsTask();
        }
        public Task UploadAsync(Stream source, string path, CancellationToken ct) => throw new NotSupportedException();
        public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteFileAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct) => throw new NotSupportedException();
        public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => throw new NotSupportedException();
    }

    static readonly DateTime Time = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    static VfsEntry Folder(string name) => new(name, true, 0, Time, false);
    static VfsEntry File(string name, long size = 1) => new(name, false, size, Time, false);

    static SearchRun Run(Func<string, IReadOnlyList<VfsEntry>> list, string mask = "*", string text = "", long limit = 16 << 20,
        Func<string, CancellationToken, Task<Stream>>? read = null, Action<long>? overBudget = null) =>
        new(new SearchEngine([]), FileSource.Local(new Generated(list), read ?? ((_, _) => throw new IOException("збій")), p => p),
            new SearchQuery(@"X:\r", [mask], text, true, limit), overBudget ?? (_ => Assert.Fail("Питати немає про що.")));

    /// <summary>1000 каталогів по 1000 файлів.</summary>
    static IReadOnlyList<VfsEntry> Million(string path) => path == @"X:\r"
        ? Enumerable.Range(0, 1000).Select(i => Folder("d" + i)).ToList()
        : Enumerable.Range(0, 1000).Select(i => File(i == 7 ? "7.txt" : i + ".bin")).ToList();

    static List<Dialogs.SearchHit> Hits(SearchRun run)
    {
        var list = new List<Dialogs.SearchHit>();
        while (run.Found.MoveTo(list)) { }
        return list;
    }

    [Fact]
    public async Task Huge_result_stops_at_the_limit()
    {
        var run = Run(Million);
        await run.RunAsync(default);
        Assert.True(run.Limited);
        Assert.Equal(SearchRun.MaxHits, Hits(run).Count);
        Assert.Equal(SearchRun.MaxHits + 1, run.Scanned);
    }

    [Fact]
    public async Task Huge_tree_is_searched_to_the_end()
    {
        var run = Run(Million, "*.txt");
        await run.RunAsync(default);
        Assert.False(run.Limited);
        Assert.Equal((1000, 1_001_000), (Hits(run).Count, run.Scanned));
    }

    [Fact]
    public async Task Exactly_the_limit_is_not_reported_as_cut()
    {
        var files = Enumerable.Range(0, SearchRun.MaxHits).Select(i => File(i + ".txt")).ToList();
        var run = Run(_ => files);
        await run.RunAsync(default);
        Assert.False(run.Limited);
        Assert.Equal(SearchRun.MaxHits, Hits(run).Count);
    }

    [Fact]
    public async Task Skipped_are_listed_with_reasons()
    {
        var run = Run(path => path switch
        {
            @"X:\r" => [Folder("closed"), File("big", (16 << 20) + 1), File("bad")],
            _ => throw new UnauthorizedAccessException("Access is denied"),
        }, text: "x");
        await run.RunAsync(default);
        Assert.Equal(3, run.Skipped);
        Assert.Equal([new(@"X:\r\big", "більший за 16 МБ"), new(@"X:\r\bad", "не вдалося прочитати: збій"), new(@"X:\r\closed", "немає доступу")], run.Skips());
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

    /// <summary>Файли по 400 байтів, межа 1000: питання — перед четвертим і сьомим, а після останнього файлу питати нема про що.</summary>
    [Theory]
    [InlineData(int.MaxValue, new[] { 1200L, 2400L }, 9)]
    [InlineData(1, new[] { 1200L, 2400L }, 6)]
    [InlineData(0, new[] { 1200L }, 3)]
    public async Task Every_budget_step_needs_consent(int agree, long[] asked, int downloads)
    {
        var server = new Generated(_ => Enumerable.Range(0, 9).Select(i => File(i + ".txt", 400)).ToList());
        using var connections = new ConnectionManager((_, _, _) => Task.FromResult<IFileProvider>(server), new NoSecrets(), new NoPrompts(), []);
        connections.Use(new ConnectionProfile { Protocol = RemoteProtocol.Sftp, Host = "one", Port = 22, User = "u" }, "s");
        await using var source = FileSource.Remote(connections, VfsPath.Parse("sftp://u@one/"), 1000);
        using var cts = new CancellationTokenSource();
        var questions = new List<long>();
        var run = new SearchRun(new SearchEngine([]), source, new SearchQuery("/", ["*"], "x", true, 1000), bytes =>
        {
            questions.Add(bytes);
            if (questions.Count > agree) cts.Cancel();
        }, budgetStep: 1000);

        var error = await Record.ExceptionAsync(() => run.RunAsync(cts.Token));

        Assert.Equal(agree < 2, error is OperationCanceledException);
        Assert.Equal(asked, questions);
        Assert.Equal(downloads, server.Downloads.Count);
    }

    [Fact]
    public async Task Skipped_are_counted_beyond_the_list()
    {
        int total = SearchRun.MaxSkips + 5;
        var run = Run(_ => Enumerable.Range(0, total).Select(i => File(i + ".bin", 2)).ToList(), text: "x", limit: 1);
        await run.RunAsync(default);
        Assert.Equal((total, SearchRun.MaxSkips), (run.Skipped, run.Skips().Count));
        Assert.Equal($"Показано перші {10_000:N0} із {10_005:N0}", SkippedWindow.Note(run.Skips().Count, run.Skipped));
        Assert.Equal($"Усього: {3:N0}", SkippedWindow.Note(3, 3));
    }
}
