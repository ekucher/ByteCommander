using System.Text;
using ByteCommander.Core.Search;

namespace ByteCommander.Core.Tests;

/// <summary>Рушій пошуку з ByteCommander.Core.Search на реальній файловій системі в тимчасовій теці.</summary>
public abstract class SearchEngineTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-search-" + Guid.NewGuid().ToString("N"));

    readonly SearchRunner engine;

    protected SearchEngineTests(SearchRunner engine)
    {
        this.engine = engine;
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    string Write(string rel, string content, Encoding? enc = null)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content, enc ?? new UTF8Encoding(false));
        return p;
    }

    async Task<string[]> Names(string text, string[] masks, bool recurse, long max = SearchEngine.DefaultMaxContentBytes) =>
        await engine.Search(new SearchQuery(root, masks, text, recurse, max), _ => { }, default)
            .Select(h => h.Name).OrderBy(n => n, StringComparer.Ordinal).ToArrayAsync();

    [Theory]
    [InlineData("u8.txt", "СВІТ")]
    [InlineData("w1251.txt", "світ")]
    [InlineData("cp866.txt", "мир")]
    public async Task FileContains_FindsTextInEncoding(string file, string query)
    {
        Write("u8.txt", "початок Привіт світ кінець");
        File.WriteAllBytes(Path.Combine(root, "w1251.txt"), Encoding.GetEncoding(1251).GetBytes("початок Привіт світ кінець"));
        File.WriteAllBytes(Path.Combine(root, "cp866.txt"), Encoding.GetEncoding(866).GetBytes("начало Привет мир"));
        Assert.True(await engine.FileContains(Path.Combine(root, file), query, default));
    }

    [Theory]
    [InlineData("other.txt", "світ")]
    [InlineData("w1251.txt", "zzz")]
    public async Task FileContains_NoFalsePositives(string file, string query)
    {
        Write("other.txt", "nothing here");
        File.WriteAllBytes(Path.Combine(root, "w1251.txt"), Encoding.GetEncoding(1251).GetBytes("початок Привіт світ кінець"));
        Assert.False(await engine.FileContains(Path.Combine(root, file), query, default));
    }

    [Fact]
    public async Task FileContains_BomFileIsNotReadAsLegacy()
    {
        var p = Write("bom.txt", "Привіт", new UTF8Encoding(true));
        Assert.True(await engine.FileContains(p, "привіт", default));
        Assert.False(await engine.FileContains(p, "zzz", default));
    }

    [Fact]
    public async Task FileContains_TextAcrossBufferBoundary()
    {
        const string needle = "ГРАНИЦЯ";
        var p = Write("big.txt", new string('a', (1 << 16) - 3) + needle + new string('b', 100));
        Assert.True(await engine.FileContains(p, needle.ToLowerInvariant(), default));
    }

    [Fact]
    public async Task FileContains_Windows1251_TextAcrossBufferBoundary()
    {
        // Однобайтове кодування: кордон буфера (65536 символів) припадає рівно на байт 65536 - 3.
        var enc = Encoding.GetEncoding(1251);
        var p = Path.Combine(root, "w1251-big.txt");
        File.WriteAllBytes(p, enc.GetBytes(new string('я', (1 << 16) - 3) + "ГРАНИЦЯ" + new string('ю', 100)));
        Assert.True(await engine.FileContains(p, "границя", default));
        Assert.False(await engine.FileContains(p, "границю", default));
    }

    [Fact]
    public async Task FileContains_MissingFileIsFalse() =>
        Assert.False(await engine.FileContains(Path.Combine(root, "nope.txt"), "x", default));

    [Fact]
    public async Task FileContains_Cancelled_Throws()
    {
        var p = Write("a.txt", "hello");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.FileContains(p, "hello", cts.Token));
    }

    [Fact]
    public async Task Search_Masks()
    {
        Write("a.cs", ""); Write("b.xaml", ""); Write("c.txt", "");
        Assert.Equal(["a.cs", "b.xaml"], await Names("", ["*.cs", "*.xaml"], false));
        Assert.Equal(["a.cs", "b.xaml", "c.txt"], await Names("", ["*"], false));
    }

    [Fact]
    public async Task Search_RecurseVersusFlat()
    {
        Write("top.txt", ""); Write("sub/deep.txt", "");
        Assert.Equal(["sub", "top.txt"], await Names("", ["*"], false));
        Assert.Equal(["deep.txt", "sub", "top.txt"], await Names("", ["*"], true));
    }

    [Fact]
    public async Task Search_HitFields()
    {
        var p = Path.GetFullPath(Write("sub/f.txt", "12345"));
        var hit = await engine.Search(new SearchQuery(root, ["f.txt"], "", true), _ => { }, default).SingleAsync();
        Assert.Equal(p, hit.FullPath);
        Assert.Equal(Path.Combine(root, "sub"), hit.Folder);
        Assert.False(hit.IsDirectory);
        Assert.Equal(5, hit.Size);
    }

    [Fact]
    public async Task Search_DirectoriesAreNotCheckedForContent()
    {
        Write("docs/readme.txt", "needle");
        Assert.Equal(["readme.txt"], await Names("needle", ["*"], true));
    }

    [Fact]
    public async Task Search_SkipsFilesOverMaxContentBytes()
    {
        Write("small.txt", "needle"); Write("large.txt", "needle" + new string('x', 100));
        Assert.Equal(["small.txt"], await Names("needle", ["*"], false, max: 50));
    }

    [Fact]
    public async Task Search_ReportsScannedCount()
    {
        Write("a.txt", ""); Write("b.txt", ""); Write("c.log", "");
        int last = 0;
        _ = await engine.Search(new SearchQuery(root, ["*.txt"], "", false), n => last = n, default).ToListAsync();
        Assert.Equal(3, last);
    }

    [Fact]
    public async Task Search_CancelledMidway_Throws()
    {
        for (int i = 0; i < 5; i++) Write($"f{i}.txt", "");
        using var cts = new CancellationTokenSource();
        var found = new List<SearchHit>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var h in engine.Search(new SearchQuery(root, ["*"], "", false), _ => { }, cts.Token))
            {
                found.Add(h);
                cts.Cancel();
            }
        });
        Assert.Single(found);
    }

    [Fact]
    public async Task Search_LockedFileDoesNotBreakSearch()
    {
        var locked = Write("locked.txt", "needle");
        Write("ok.txt", "needle");
        using var fs = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(["ok.txt"], await Names("needle", ["*"], false));
    }
}
