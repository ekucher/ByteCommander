using System.Text;
using ByteCommander.Core.Vfs;
using ByteCommander.Core.Vfs.Local;

namespace ByteCommander.Core.Tests;

public sealed class FileSourceTests : IDisposable
{
    static CancellationToken None => CancellationToken.None;

    readonly LocalTemp temp = new();
    readonly FileSource source = FileSource.Local(new LocalFileProvider(), LocalFileProvider.OpenReadAsync, p => $"<{p}>");

    public void Dispose() => temp.Dispose();

    async Task<string> Text(string path)
    {
        using var text = new StreamReader(await source.OpenReadAsync(path, None), Encoding.UTF8);
        return await text.ReadToEndAsync();
    }

    /// <summary>Так ходитимуть пошук і порівняння: шляхи складаються лише з кореня й імен переліку.</summary>
    [Fact]
    public async Task Tree_is_walked_by_combining_listed_names()
    {
        temp.Folder("a.");
        temp.File(Path.Join("a.", "f "), "точний");
        temp.Folder("a");
        temp.File(Path.Join("a", "f"), "сусідній");

        var found = new List<string>();
        var queue = new Queue<string>([temp.Root]);
        while (queue.TryDequeue(out var folder))
            foreach (var entry in await source.ListAsync(folder, None))
            {
                var path = source.Combine(folder, entry.Name);
                var details = (await source.StatAsync(path, None))!;   // час не звіряється: NTFS оновлює його в переліку із запізненням
                Assert.Equal((entry.Name, entry.IsDirectory), (details.Name, details.IsDirectory));
                if (entry.IsDirectory) queue.Enqueue(path);
                else found.Add(entry.Name + ":" + await Text(path));
            }
        Assert.Equal(["f :точний", "f:сусідній"], found.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Name_never_leaves_its_folder()
    {
        char s = Path.DirectorySeparatorChar;
        Assert.Equal($"r{s}n", source.Combine("r", "n"));
        Assert.Equal($"r{s}n", source.Combine($"r{s}", "n"));
        Assert.Equal($"r{s}n", source.Combine("r", $"{s}n"));
        Assert.Equal($"r{s}f:x", source.Combine("r", "f:x"));
        Assert.Equal($"r{s}a{s}n", source.Combine("r", $"a{s}n"));
        Assert.Equal("r", source.Combine("r", ""));
    }

    [Fact]
    public void Display_uses_the_given_rule() => Assert.Equal("<p>", source.Display("p"));

    [Fact]
    public async Task Missing_object_is_null_and_reading_it_fails()
    {
        var path = temp.At("none");
        Assert.Null(await source.StatAsync(path, None));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => source.ListAsync(path, None));
        await Assert.ThrowsAsync<FileNotFoundException>(() => source.OpenReadAsync(path, None));
    }

    /// <summary>За типом винятку споживач вирішує, пропустити каталог чи зупинитися, тож обгортати його не можна.</summary>
    [Fact]
    public async Task Exceptions_and_the_token_pass_through_unchanged()
    {
        using var cancel = new CancellationTokenSource();
        var failure = new UnauthorizedAccessException("немає доступу");
        var failing = new Failing(failure);
        var broken = FileSource.Local(failing, failing.Open, p => p);

        foreach (var call in new Func<Task>[]
                 {
                     () => broken.ListAsync("p", cancel.Token), () => broken.StatAsync("p", cancel.Token), () => broken.OpenReadAsync("p", cancel.Token),
                 })
            Assert.Same(failure, await Assert.ThrowsAsync<UnauthorizedAccessException>(call));
        Assert.Equal(Enumerable.Repeat(("p", cancel.Token), 3), failing.Calls);
    }

    sealed class Failing(Exception failure) : IFileReader
    {
        public List<(string, CancellationToken)> Calls { get; } = [];

        Task<T> Fail<T>(string path, CancellationToken ct)
        {
            Calls.Add((path, ct));
            return Task.FromException<T>(failure);
        }

        public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => Fail<IReadOnlyList<VfsEntry>>(path, ct);
        public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => Fail<VfsEntry?>(path, ct);
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => Fail<object>(path, ct);
        public Task<Stream> Open(string path, CancellationToken ct) => Fail<Stream>(path, ct);
    }
}
