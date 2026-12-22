using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

/// <summary>Джерело з власним порожнім каталогом <see cref="Root"/>.</summary>
public sealed class VfsSandbox(IFileReader reader, string root) : IAsyncDisposable
{
    public IFileReader Reader { get; } = reader;

    /// <summary>Те саме джерело, якщо воно вміє й змінювати.</summary>
    public IFileProvider Provider => (IFileProvider)Reader;

    public string Root { get; } = root;

    /// <summary>Корінь усього джерела.</summary>
    public string StoreRoot { get; init; } = "/";

    /// <summary>Створює символьне посилання (абсолютні шляхи).</summary>
    public required Func<string, string, Task> Link { get; init; }

    /// <summary>Готує файл для тесту; типово — через сам провайдер.</summary>
    public Func<string, byte[], Task>? Write { get; init; }

    /// <summary>Готує каталог для тесту; типово — через сам провайдер.</summary>
    public Func<string, Task>? MakeDirectory { get; init; }

    public Func<ValueTask>? Cleanup { get; init; }

    public string At(string relative) => Root.TrimEnd('/') + "/" + relative;

    public Task WriteAsync(string name, byte[] data) =>
        Write?.Invoke(At(name), data) ?? Provider.UploadAsync(new MemoryStream(data), At(name), CancellationToken.None);

    public Task MakeDirectoryAsync(string name) =>
        MakeDirectory?.Invoke(At(name)) ?? Provider.CreateDirectoryAsync(At(name), CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        if (Cleanup != null) await Cleanup();
        (Reader as IDisposable)?.Dispose();
    }
}

/// <summary>Вимоги до читання з будь-якого джерела: <see cref="IFileReader"/> (ADR-0028).</summary>
public abstract class VfsReaderContract
{
    protected static CancellationToken None => CancellationToken.None;

    private protected abstract Task<VfsSandbox> OpenAsync();

    protected static Task Upload(VfsSandbox box, string name, string text) => box.WriteAsync(name, Encoding.UTF8.GetBytes(text));

    protected static async Task<byte[]> Bytes(VfsSandbox box, string name)
    {
        var result = new MemoryStream();
        await box.Reader.DownloadAsync(box.At(name), result, None);
        return result.ToArray();
    }

    protected static async Task<string> Text(VfsSandbox box, string name) => Encoding.UTF8.GetString(await Bytes(box, name));

    protected static async Task<List<string>> Names(VfsSandbox box, string name = "") =>
        (await box.Reader.ListAsync(name.Length == 0 ? box.Root : box.At(name), None))
        .Select(e => e.Name).Order(StringComparer.Ordinal).ToList();

    protected static Task<VfsEntry?> Stat(VfsSandbox box, string name) => box.Reader.StatAsync(box.At(name), None);

    protected static async Task<VfsEntry> Listed(VfsSandbox box, string name) =>
        Assert.Single(await box.Reader.ListAsync(box.Root, None), e => e.Name == name);

    protected static async Task Fails(Func<Task> action) => await Assert.ThrowsAnyAsync<IOException>(action);

    [VfsFact]
    public async Task Empty_directory_has_no_entries()
    {
        await using var box = await OpenAsync();
        Assert.Empty(await Names(box));
        await box.MakeDirectoryAsync("empty");
        Assert.Empty(await Names(box, "empty"));
    }

    [VfsFact]
    public async Task Lists_files_and_directories_with_their_attributes()
    {
        await using var box = await OpenAsync();
        await box.MakeDirectoryAsync("dir");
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
        Assert.True((await box.Reader.StatAsync(box.StoreRoot, None))!.IsDirectory);
    }

    /// <summary>Імена, можливі в кожному джерелі.</summary>
    public static TheoryData<string> SpecialNames => new()
    {
        "звіт за рік.txt",
        "a # b.txt",
        "100%20.txt",
        "кома;=&+,.txt",
        "[1] (копія) {x}.txt",
        "it's ~ $HOME.txt",
        "емодзі 🎉.txt",
        "-rf",
    };

    [VfsTheory]
    [MemberData(nameof(SpecialNames))]
    public async Task Reads_special_names_as_they_are(string name)
    {
        await using var box = await OpenAsync();
        await CreateAndRead(box, name);
    }

    [VfsTheory]
    [VfsExactNames]
    [InlineData("  пробіли на початку")]
    public Task Reads_names_that_need_exact_listing(string name) => Reads_special_names_as_they_are(name);

    /// <summary>Створює каталог і в ньому файл з тим самим іменем та перевіряє, як вони читаються.</summary>
    private protected static async Task CreateAndRead(VfsSandbox box, string name)
    {
        await box.MakeDirectoryAsync(name);
        await Upload(box, name + "/" + name, "вміст");
        Assert.Equal([name], await Names(box));
        Assert.Equal([name], await Names(box, name));
        Assert.Equal("вміст", await Text(box, name + "/" + name));
        Assert.Equal(name, (await Stat(box, name + "/" + name))!.Name);
    }

    [VfsFact]
    public async Task Large_file_arrives_unchanged()
    {
        await using var box = await OpenAsync();
        var data = new byte[24 * 1024 * 1024 + 123];
        new Random(42).NextBytes(data);
        await box.WriteAsync("big.bin", data);
        Assert.Equal(data.Length, (await Stat(box, "big.bin"))!.Size);
        Assert.Equal(data, await Bytes(box, "big.bin"));
    }

    [VfsFact]
    public async Task Missing_paths_are_reported_and_reading_goes_on()
    {
        await using var box = await OpenAsync();
        Assert.Null(await Stat(box, "нема"));
        Assert.Null(await Stat(box, "нема/глибше"));
        await Fails(() => box.Reader.ListAsync(box.At("нема"), None));
        await Fails(() => box.Reader.DownloadAsync(box.At("нема"), new MemoryStream(), None));
        await box.MakeDirectoryAsync("d");
        Assert.Equal(["d"], await Names(box));
    }

    [VfsFact]
    public async Task Cancelled_token_stops_listing_and_transfer()
    {
        await using var box = await OpenAsync();
        await Upload(box, "f", "1");
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => box.Reader.ListAsync(box.Root, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => box.Reader.DownloadAsync(box.At("f"), new MemoryStream(), cancelled));
    }

    [VfsFact]
    [VfsNeedsLinks, VfsNeedsFileLinks]
    public async Task Link_to_file_is_shown_as_link()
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
    }

    [VfsFact]
    [VfsNeedsLinks]
    public async Task Link_to_directory_is_a_directory()
    {
        await using var box = await OpenAsync();
        await box.MakeDirectoryAsync("target");
        await Upload(box, "target/f", "1");
        await box.Link(box.At("target"), box.At("link"));
        var listed = await Listed(box, "link");
        Assert.True(listed.IsLink);
        Assert.True(listed.IsDirectory);
        var stat = await Stat(box, "link");
        Assert.True(stat!.IsLink);
        Assert.True(stat.IsDirectory);
        Assert.Equal(["f"], await Names(box, "link"));
    }

    [VfsFact]
    [VfsNeedsLinks, VfsNeedsFileLinks]
    public async Task Broken_link_is_listed_as_a_file()
    {
        await using var box = await OpenAsync();
        await box.Link(box.At("nowhere"), box.At("link"));
        var listed = await Listed(box, "link");
        Assert.True(listed.IsLink);
        Assert.False(listed.IsDirectory);
    }
}
