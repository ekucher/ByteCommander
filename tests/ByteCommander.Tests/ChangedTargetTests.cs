using System.IO.Compression;
using System.Text;
using ByteCommander.Core.Archives;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Файл призначення, який змінила інша програма, поки тривала операція, не замінюється.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class ChangedTargetTests(TestWorkspace ws)
{
    /// <summary>За обмеження 1 Б/с передається понад хвилину — досить, щоб устигнути змінити призначення.</summary>
    static readonly string Mine = new('m', 100);

    static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static string Zip(string path, string name, string text)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(text);
        return path;
    }

    /// <summary>Виконує операцію, зупинивши її посеред передавання на час <paramref name="meanwhile"/>.</summary>
    static async Task<FileOperation> Run(string folder, Action<FileOperation> start, Action meanwhile, bool copy = false, int threads = 1)
    {
        var state = new ProgressState();
        var op = new FileOperation(state, (_, _) => ConflictChoice.Overwrite);
        state.Control.Threads = threads;
        // Пауза від початку не дала б копіюванню й відкрити файл; розпакування ж швидкістю не обмежується.
        if (copy) state.Control.BytesPerSecond = 1;
        else state.Control.Paused = true;
        var running = Task.Run(() => start(op));
        try
        {
            // Тимчасовий файл уже є, отже рішення про заміну ухвалено, а вміст ще не передано.
            for (int i = 0; i < 1000 && !running.IsCompleted && Directory.GetFiles(folder, "*.bctmp").Length == 0; i++) await Task.Delay(10);
            Assert.False(running.IsCompleted);
            Assert.Single(Directory.GetFiles(folder, "*.bctmp"));
            meanwhile();
        }
        finally
        {
            state.Control.Paused = false;
            state.Control.BytesPerSecond = 0;
        }
        await running;
        return op;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Copy_keeps_the_changed_file(int threads)
    {
        var d = ws.Fresh("changed-copy");
        var src = Write(Path.Combine(d, "a.txt"), Mine);
        var dst = Write(Path.Combine(d, "out", "a.txt"), "old");
        File.SetLastWriteTimeUtc(dst, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var op = await Run(Path.GetDirectoryName(dst)!, o => o.Transfer([src], dst, false, default),
            () => File.WriteAllText(dst, "new"), copy: true, threads);

        Assert.Contains("змінився під час операції", Assert.Single(op.Errors));
        Assert.Equal("new", File.ReadAllText(dst));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(dst)!, "*.bctmp"));
    }

    [Fact]
    public async Task Copy_replaces_the_file_that_did_not_change()
    {
        var d = ws.Fresh("unchanged-copy");
        var src = Write(Path.Combine(d, "a.txt"), Mine);
        var dst = Write(Path.Combine(d, "out", "a.txt"), "old");

        var op = await Run(Path.GetDirectoryName(dst)!, o => o.Transfer([src], dst, false, default), () => File.ReadAllText(dst), copy: true);

        Assert.Empty(op.Errors);
        Assert.Equal(Mine, File.ReadAllText(dst));
    }

    [Fact]
    public void Move_on_the_same_disk_keeps_the_changed_file()
    {
        var d = ws.Fresh("changed-move");
        var src = Write(Path.Combine(d, "a.txt"), Mine);
        var dst = Write(Path.Combine(d, "out", "a.txt"), "old");
        var op = new FileOperation(new ProgressState(), (_, _) =>
        {
            File.WriteAllText(dst, "theirs!");
            return ConflictChoice.Overwrite;
        });

        op.Transfer([src], Path.GetDirectoryName(dst)! + "\\", true, default);

        Assert.Contains("змінився під час операції", Assert.Single(op.Errors));
        Assert.Equal((Mine, "theirs!"), (File.ReadAllText(src), File.ReadAllText(dst)));
    }

    /// <param name="existed">false — файл з’явився вже під час розпакування.</param>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Unpacking_keeps_the_changed_file(bool zipOnly, bool existed)
    {
        var d = ws.Fresh("changed-unpack");
        var archive = Zip(Path.Combine(d, "a.zip"), "a.txt", Mine);
        var output = Directory.CreateDirectory(Path.Combine(d, "out")).FullName;
        var dst = Path.Combine(output, "a.txt");
        if (existed) File.WriteAllText(dst, "old");
        var archives = new ArchiveSession(Encoding.UTF8, new NoStore(), (_, _) => null);

        var op = await Run(output, o =>
        {
            if (zipOnly) o.Unpack([archive], output, default);
            else o.Extract(archives, archive, [], "", output, default);
        }, () => File.WriteAllText(dst, "theirs!"));

        Assert.Contains(existed ? "змінився під час операції" : "з’явився під час операції", Assert.Single(op.Errors));
        Assert.Equal("theirs!", File.ReadAllText(dst));
    }

    [Fact]
    public async Task Packing_does_not_replace_an_archive_that_appeared_meanwhile()
    {
        var d = ws.Fresh("changed-pack");
        var src = Write(Path.Combine(d, "a.txt"), Mine);
        var output = Directory.CreateDirectory(Path.Combine(d, "out")).FullName;
        var zip = Path.Combine(output, "a.zip");

        var error = await Assert.ThrowsAsync<IOException>(() =>
            Run(output, o => o.Pack([src], zip, default), () => File.WriteAllText(zip, "theirs!")));

        Assert.Contains("з’явився під час операції", error.Message);
        Assert.Equal("theirs!", File.ReadAllText(zip));
    }

    sealed class NoStore : IArchivePasswordStore
    {
        public IReadOnlyList<string> Load() => [];
        public void Add(string password) { }
    }
}
