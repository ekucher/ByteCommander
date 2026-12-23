using System.Text;
using ByteCommander.Core.Search;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Чого на справжньому диску не відтворити: зникнення каталогу посеред обходу, помилки носія, застарілий перелік.</summary>
public sealed class SearchSourceTests
{
    readonly Fake disk = new();
    readonly List<SearchSkip> skips = [];

    Task<List<SearchHit>> Run(string text = "") =>
        new SearchEngine([]).SearchAsync(FileSource.Local(disk, disk.Open, p => p), new SearchQuery("r", ["*"], text, true, 10), _ => { }, skips.Add, default).ToListAsync().AsTask();

    static VfsEntry Dir(string name) => new(name, true, 0, DateTime.UnixEpoch, false);
    static VfsEntry File(string name, DateTime modified = default) => new(name, false, 0, modified, false);

    static string At(params string[] parts) => Path.Join(parts);

    [Fact]
    public async Task Folder_that_disappears_during_the_walk_is_skipped()
    {
        disk.Folders["r"] = () => [Dir("gone"), Dir("d")];
        disk.Folders[At("r", "gone")] = () => throw new DirectoryNotFoundException();
        disk.Folders[At("r", "d")] = () => [File("f")];
        Assert.Equal(["gone", "d", "f"], (await Run()).Select(h => h.Name));
    }

    [Fact]
    public async Task Link_to_a_folder_is_reported_as_skipped()
    {
        disk.Folders["r"] = () => [Dir("link") with { IsLink = true }, Dir("d")];
        disk.Folders[At("r", "d")] = () => [File("f")];
        Assert.Equal(["link", "d", "f"], (await Run()).Select(h => h.Name));
        Assert.Equal([new SearchSkip(At("r", "link"), SearchSkipReason.Link)], skips);
    }

    [Fact]
    public async Task Failing_folder_stops_the_search_but_keeps_what_was_found()
    {
        var failure = new IOException("мережа зникла");
        disk.Folders["r"] = () => [Dir("bad"), Dir("d")];
        disk.Folders[At("r", "bad")] = () => throw failure;
        var hits = new List<string>();
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var hit in new SearchEngine([]).SearchAsync(FileSource.Local(disk, disk.Open, p => p), new SearchQuery("r", ["*"], "", true), _ => { }, skips.Add, default))
                hits.Add(hit.Name);
        }));
        Assert.Equal(["bad", "d"], hits);
    }

    [Fact]
    public async Task Unknown_time_is_shown_as_the_zero_time_of_Windows()
    {
        disk.Folders["r"] = () => [File("f")];
        Assert.Equal(DateTime.FromFileTime(0), Assert.Single(await Run()).Modified);
    }

    /// <summary>Поки файл пишуть, перелік може показувати старий розмір; межу звіряють за свіжим.</summary>
    [Theory]
    [InlineData(10, 1)]
    [InlineData(11, 0)]
    public async Task Content_limit_uses_the_current_size(long size, int found)
    {
        disk.Folders["r"] = () => [File("f")];
        disk.Size = size;
        Assert.Equal(found, (await Run("голка")).Count);
    }

    sealed class Fake : IFileReader
    {
        public Dictionary<string, Func<IReadOnlyList<VfsEntry>>> Folders { get; } = [];
        public long Size { get; set; }

        public async Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct)
        {
            await Task.Yield();
            return Folders[path]();
        }

        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => Task.FromResult<VfsEntry?>(File("f") with { Size = Size });
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> Open(string path, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes("голка")));
    }
}
