using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Провайдер на власному порожньому каталозі <see cref="Root"/>.</summary>
public sealed class VfsSandbox(IFileProvider provider, string root) : IAsyncDisposable
{
    public IFileProvider Provider { get; } = provider;
    public string Root { get; } = root;

    /// <summary>Створює символьне посилання (абсолютні шляхи).</summary>
    public required Func<string, string, Task> Link { get; init; }

    public Func<ValueTask>? Cleanup { get; init; }

    public string At(string relative) => Root.TrimEnd('/') + "/" + relative;

    public async ValueTask DisposeAsync()
    {
        if (Cleanup != null) await Cleanup();
        Provider.Dispose();
    }
}

/// <summary>Вимоги до кожного <see cref="IFileProvider"/> (ADR-0001).</summary>
public abstract class VfsProviderContract
{
    protected static CancellationToken None => CancellationToken.None;

    private protected abstract Task<VfsSandbox> OpenAsync();

    protected static Task Upload(VfsSandbox box, string name, string text) =>
        box.Provider.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), box.At(name), None);

    protected static async Task<byte[]> Bytes(VfsSandbox box, string name)
    {
        var result = new MemoryStream();
        await box.Provider.DownloadAsync(box.At(name), result, None);
        return result.ToArray();
    }

    protected static async Task<string> Text(VfsSandbox box, string name) => Encoding.UTF8.GetString(await Bytes(box, name));

    static async Task<List<string>> Names(VfsSandbox box, string name = "") =>
        (await box.Provider.ListAsync(name.Length == 0 ? box.Root : box.At(name), None))
        .Select(e => e.Name).Order(StringComparer.Ordinal).ToList();

    static Task<VfsEntry?> Stat(VfsSandbox box, string name) => box.Provider.StatAsync(box.At(name), None);

    static async Task<VfsEntry> Listed(VfsSandbox box, string name) =>
        Assert.Single(await box.Provider.ListAsync(box.Root, None), e => e.Name == name);

    static async Task Fails(Func<Task> action) => await Assert.ThrowsAnyAsync<IOException>(action);

    [VfsFact]
    public async Task Empty_directory_has_no_entries()
    {
        await using var box = await OpenAsync();
        Assert.Empty(await Names(box));
        await box.Provider.CreateDirectoryAsync(box.At("empty"), None);
        Assert.Empty(await Names(box, "empty"));
    }

    [VfsFact]
    public async Task Lists_files_and_directories_with_their_attributes()
    {
        await using var box = await OpenAsync();
        await box.Provider.CreateDirectoryAsync(box.At("dir"), None);
        await Upload(box, "file.txt", "12345");
        await Upload(box, ".hidden", "");
        await Upload(box, "dir/inner", "1");
        Assert.Equal([".hidden", "dir", "file.txt"], await Names(box));
        var file = await Listed(box, "file.txt");
        Assert.Equal((false, 5L, false), (file.IsDirectory, file.Size, file.IsLink));
        var dir = await Listed(box, "dir");
        Assert.Equal((true, 0L, false), (dir.IsDirectory, dir.Size, dir.IsLink));
        Assert.Equal(0, (await Listed(box, ".hidden")).Size);
        var stat = await Stat(box, "file.txt");
        Assert.Equal(("file.txt", false, 5L), (stat!.Name, stat.IsDirectory, stat.Size));
        Assert.True((await Stat(box, "dir"))!.IsDirectory);
        Assert.True((await box.Provider.StatAsync("/", None))!.IsDirectory);
    }

    public static TheoryData<string> SpecialNames => new()
    {
        "звіт за рік.txt",
        "a # b.txt",
        "що?.txt",
        "100%20.txt",
        "кома;=&+,.txt",
        "[1] (копія) {x}.txt",
        "it's ~ $HOME.txt",
        "емодзі 🎉.txt",
        "-rf",
    };

    [VfsTheory]
    [MemberData(nameof(SpecialNames))]
    public async Task Keeps_special_names_as_they_are(string name)
    {
        await using var box = await OpenAsync();
        await box.Provider.CreateDirectoryAsync(box.At(name), None);
        await Upload(box, name + "/" + name, "вміст");
        Assert.Equal([name], await Names(box));
        Assert.Equal([name], await Names(box, name));
        Assert.Equal("вміст", await Text(box, name + "/" + name));
        Assert.Equal(name, (await Stat(box, name + "/" + name))!.Name);
        await box.Provider.RenameAsync(box.At(name + "/" + name), box.At(name + "/2 " + name), false, None);
        Assert.Equal(["2 " + name], await Names(box, name));
        await box.Provider.DeleteFileAsync(box.At(name + "/2 " + name), None);
        await box.Provider.DeleteDirectoryAsync(box.At(name), None);
        Assert.Empty(await Names(box));
    }

    [VfsTheory]
    [VfsExactNames]
    [InlineData("  пробіли на початку")]
    [InlineData("a -> b")]
    public Task Keeps_names_that_need_exact_listing(string name) => Keeps_special_names_as_they_are(name);

    [VfsFact]
    public async Task Large_file_arrives_unchanged_and_shorter_upload_truncates()
    {
        await using var box = await OpenAsync();
        var data = new byte[24 * 1024 * 1024 + 123];
        new Random(42).NextBytes(data);
        await box.Provider.UploadAsync(new MemoryStream(data), box.At("big.bin"), None);
        Assert.Equal(data.Length, (await Stat(box, "big.bin"))!.Size);
        Assert.Equal(data, await Bytes(box, "big.bin"));
        await Upload(box, "big.bin", "коротко");
        Assert.Equal("коротко", await Text(box, "big.bin"));
    }

    /// <summary>Необов’язкові можливості: перевіряються в тих провайдерів, що їх мають.</summary>
    [VfsTheory]
    [InlineData(1)]
    [InlineData(3 * 1024 * 1024 + 77)]
    [InlineData(5 * 1024 * 1024 + 122)]
    [InlineData(5 * 1024 * 1024 + 123)] // усе вже на місці
    public async Task Interrupted_transfer_continues_from_the_middle(int offset)
    {
        await using var box = await OpenAsync();
        var data = new byte[5 * 1024 * 1024 + 123];
        new Random(7).NextBytes(data);
        if (box.Provider is IResumableUpload upload)
        {
            await box.Provider.UploadAsync(new MemoryStream(data, 0, offset), box.At("part"), None);
            await upload.AppendAsync(new MemoryStream(data), box.At("part"), offset, None);
            Assert.Equal(data, await Bytes(box, "part"));
        }
        if (offset < data.Length && box.Provider is IResumableDownload download)
        {
            await box.Provider.UploadAsync(new MemoryStream(data), box.At("whole"), None);
            var result = new MemoryStream();
            result.Write(data, 0, offset);
            await download.DownloadFromAsync(box.At("whole"), offset, result, None);
            Assert.Equal(data, result.ToArray());
        }
        Assert.Null(await Stat(box, "nothing")); // з’єднання лишилося придатним
    }

    [VfsFact]
    public async Task Rename_without_overwrite_keeps_both_files()
    {
        await using var box = await OpenAsync();
        await Upload(box, "a", "A");
        await Upload(box, "b", "B");
        await Fails(() => box.Provider.RenameAsync(box.At("a"), box.At("b"), false, None));
        Assert.Equal("A", await Text(box, "a"));
        Assert.Equal("B", await Text(box, "b"));
        await box.Provider.RenameAsync(box.At("a"), box.At("c"), false, None);
        Assert.Equal(["b", "c"], await Names(box));
    }

    [VfsFact]
    public async Task Rename_with_overwrite_replaces_target()
    {
        await using var box = await OpenAsync();
        await Upload(box, "a", "A");
        await Upload(box, "b", "стара довша версія");
        await box.Provider.RenameAsync(box.At("a"), box.At("b"), true, None);
        Assert.Equal(["b"], await Names(box));
        Assert.Equal("A", await Text(box, "b"));
        await box.Provider.RenameAsync(box.At("b"), box.At("new"), true, None);
        Assert.Equal(["new"], await Names(box));
    }

    [VfsFact]
    public async Task Failed_overwrite_does_not_lose_the_target()
    {
        await using var box = await OpenAsync();
        await Upload(box, "b", "B");
        await Fails(() => box.Provider.RenameAsync(box.At("нема"), box.At("b"), true, None));
        Assert.Equal("B", await Text(box, "b"));
    }

    [VfsFact]
    public async Task Renames_and_moves_directory_with_content()
    {
        await using var box = await OpenAsync();
        await box.Provider.CreateDirectoryAsync(box.At("a"), None);
        await box.Provider.CreateDirectoryAsync(box.At("b"), None);
        await Upload(box, "a/f", "1");
        await box.Provider.RenameAsync(box.At("a"), box.At("b/c"), false, None);
        Assert.Equal(["b"], await Names(box));
        Assert.Equal("1", await Text(box, "b/c/f"));
    }

    [VfsFact]
    public async Task Non_empty_directory_is_not_deleted()
    {
        await using var box = await OpenAsync();
        await box.Provider.CreateDirectoryAsync(box.At("d"), None);
        await Upload(box, "d/f", "1");
        await Fails(() => box.Provider.DeleteDirectoryAsync(box.At("d"), None));
        Assert.Equal("1", await Text(box, "d/f"));
        await box.Provider.DeleteFileAsync(box.At("d/f"), None);
        await box.Provider.DeleteDirectoryAsync(box.At("d"), None);
        Assert.Null(await Stat(box, "d"));
    }

    [VfsFact]
    public async Task Missing_paths_are_reported_and_connection_survives()
    {
        await using var box = await OpenAsync();
        Assert.Null(await Stat(box, "нема"));
        Assert.Null(await Stat(box, "нема/глибше"));
        await Fails(() => box.Provider.ListAsync(box.At("нема"), None));
        await Fails(() => box.Provider.DownloadAsync(box.At("нема"), new MemoryStream(), None));
        await Fails(() => box.Provider.DeleteFileAsync(box.At("нема"), None));
        await Fails(() => box.Provider.DeleteDirectoryAsync(box.At("нема"), None));
        await Fails(() => box.Provider.RenameAsync(box.At("нема"), box.At("x"), false, None));
        await Fails(() => Upload(box, "нема/f", "1"));
        await box.Provider.CreateDirectoryAsync(box.At("d"), None);
        await Fails(() => box.Provider.CreateDirectoryAsync(box.At("d"), None));
        Assert.True(box.Provider.IsConnected);
        Assert.Equal(["d"], await Names(box));
    }

    /// <summary>Точність часу в переліку каталогу.</summary>
    private protected virtual TimeSpan TimePrecision => TimeSpan.FromSeconds(1);

    [VfsFact]
    [VfsNeedsTime]
    public async Task Sets_modification_time()
    {
        await using var box = await OpenAsync();
        await Upload(box, "f", "1");
        var time = new DateTime(2020, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        await box.Provider.SetModifiedAsync(box.At("f"), time, None);
        Assert.Equal(time, (await Listed(box, "f")).ModifiedUtc, TimePrecision);
    }

    [VfsFact]
    public async Task Cancelled_token_stops_listing_and_transfer()
    {
        await using var box = await OpenAsync();
        await Upload(box, "f", "1");
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => box.Provider.ListAsync(box.Root, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => box.Provider.DownloadAsync(box.At("f"), new MemoryStream(), cancelled));
    }

    [VfsFact]
    [VfsNeedsLinks]
    public async Task Link_to_file_is_shown_as_link_and_deleting_it_keeps_target()
    {
        await using var box = await OpenAsync();
        await Upload(box, "target", "ціль");
        await box.Link(box.At("target"), box.At("link"));
        var listed = await Listed(box, "link");
        Assert.True(listed.IsLink);
        Assert.False(listed.IsDirectory);
        var stat = await Stat(box, "link");
        Assert.True(stat!.IsLink);
        Assert.False(stat.IsDirectory);
        Assert.Equal("ціль", await Text(box, "link"));
        await box.Provider.DeleteFileAsync(box.At("link"), None);
        Assert.Equal(["target"], await Names(box));
        Assert.Equal("ціль", await Text(box, "target"));
    }

    [VfsFact]
    [VfsNeedsLinks]
    public async Task Link_to_directory_is_a_directory_and_deleting_it_keeps_content()
    {
        await using var box = await OpenAsync();
        await box.Provider.CreateDirectoryAsync(box.At("target"), None);
        await Upload(box, "target/f", "1");
        await box.Link(box.At("target"), box.At("link"));
        var listed = await Listed(box, "link");
        Assert.True(listed.IsLink);
        Assert.True(listed.IsDirectory);
        var stat = await Stat(box, "link");
        Assert.True(stat!.IsLink);
        Assert.True(stat.IsDirectory);
        Assert.Equal(["f"], await Names(box, "link"));
        await box.Provider.DeleteFileAsync(box.At("link"), None);
        Assert.Equal(["target"], await Names(box));
        Assert.Equal(["f"], await Names(box, "target"));
    }

    [VfsFact]
    [VfsNeedsLinks]
    public async Task Removing_directory_through_link_never_touches_target()
    {
        await using var box = await OpenAsync();
        await box.Provider.CreateDirectoryAsync(box.At("target"), None);
        await box.Link(box.At("target"), box.At("link"));
        await Fails(() => box.Provider.DeleteDirectoryAsync(box.At("link"), None));
        Assert.Equal(["link", "target"], await Names(box));
    }

    [VfsFact]
    [VfsNeedsLinks]
    public async Task Broken_link_is_listed_and_can_be_deleted()
    {
        await using var box = await OpenAsync();
        await box.Link(box.At("nowhere"), box.At("link"));
        var listed = await Listed(box, "link");
        Assert.True(listed.IsLink);
        Assert.False(listed.IsDirectory);
        await box.Provider.DeleteFileAsync(box.At("link"), None);
        Assert.Empty(await Names(box));
    }

    [VfsFact]
    [VfsNeedsLinks]
    public async Task Renaming_link_moves_the_link_not_the_target()
    {
        await using var box = await OpenAsync();
        await Upload(box, "target", "ціль");
        await box.Link(box.At("target"), box.At("link"));
        await box.Provider.RenameAsync(box.At("link"), box.At("moved"), false, None);
        Assert.Equal(["moved", "target"], await Names(box));
        Assert.True((await Listed(box, "moved")).IsLink);
        Assert.False((await Listed(box, "target")).IsLink);
    }

    [VfsFact]
    [VfsNeedsLinks]
    public async Task Overwriting_link_replaces_the_link_not_the_target()
    {
        await using var box = await OpenAsync();
        await Upload(box, "target", "ціль");
        await Upload(box, "new", "нове");
        await box.Link(box.At("target"), box.At("link"));
        await box.Provider.RenameAsync(box.At("new"), box.At("link"), true, None);
        Assert.Equal(["link", "target"], await Names(box));
        Assert.False((await Listed(box, "link")).IsLink);
        Assert.Equal("нове", await Text(box, "link"));
        Assert.Equal("ціль", await Text(box, "target"));
    }
}

public sealed class VfsMemoryContractTests : VfsProviderContract
{
    private protected override Task<VfsSandbox> OpenAsync()
    {
        var provider = new VfsMemoryProvider();
        return Task.FromResult(new VfsSandbox(provider, "/")
        {
            Link = (target, link) => provider.CreateLinkAsync(target, link, None),
        });
    }
}
