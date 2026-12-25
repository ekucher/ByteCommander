using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Переміщення на інший диск не видаляє джерело, яке змінила інша програма, поки тривало копіювання.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class ChangedSourceTests(TestWorkspace ws)
{
    static readonly string Mine = new('m', 100);
    static readonly string Theirs = new('t', 100);
    static readonly DateTime Stamp = new(2024, 3, 2, 10, 20, 30, DateTimeKind.Utc);

    static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, Stamp);
        return path;
    }

    /// <summary>Переміщує на інший том і посеред копіювання виконує <paramref name="meanwhile"/>.</summary>
    async Task<FileOperation> Move(string source, string output, Action meanwhile)
    {
        var folder = Directory.CreateDirectory(output).FullName;
        var state = new ProgressState();
        var op = new FileOperation(state, (_, _) => throw new InvalidOperationException());
        // Перші байти вже передано, решта чекає: за 1 Б/с копіювання тривало б понад хвилину.
        state.Control.BytesPerSecond = 1;
        var running = Task.Run(() => op.Transfer([source], ws.ViaOtherVolume(folder) + "\\", true, default));
        try
        {
            for (int i = 0; i < 1000 && !running.IsCompleted && Parts().Length == 0; i++) await Task.Delay(10);
            Assert.False(running.IsCompleted);
            Assert.Single(Parts());
            meanwhile();
        }
        finally
        {
            state.Control.BytesPerSecond = 0;
        }
        await running;
        return op;

        string[] Parts() => Directory.GetFiles(folder, "*.bctmp", SearchOption.AllDirectories);
    }

    [Fact]
    public async Task Source_overwritten_in_place_is_kept()
    {
        var d = ws.Fresh("source-overwritten");
        var src = Write(Path.Combine(d, "a.txt"), Mine);

        var op = await Move(src, Path.Combine(d, "out"), () => File.WriteAllText(src, Theirs));

        Assert.Contains("джерело не видалено", Assert.Single(op.Errors));
        Assert.Equal(Theirs, File.ReadAllText(src));
    }

    /// <summary>Розмір і дата нового файлу ті самі: відрізняється лише сам файл.</summary>
    [Fact]
    public async Task Source_replaced_by_renaming_is_kept()
    {
        var d = ws.Fresh("source-replaced");
        var src = Write(Path.Combine(d, "a.txt"), Mine);

        var op = await Move(src, Path.Combine(d, "out"), () =>
        {
            File.Move(src, Path.Combine(d, "a.bak"));
            Write(src, Theirs);
        });

        Assert.Contains("джерело не видалено", Assert.Single(op.Errors));
        Assert.Equal(Theirs, File.ReadAllText(src));
    }

    [Fact]
    public async Task Source_open_for_writing_is_kept()
    {
        var d = ws.Fresh("source-open");
        var src = Write(Path.Combine(d, "a.txt"), Mine);
        FileStream? writer = null;
        try
        {
            var op = await Move(src, Path.Combine(d, "out"),
                () => writer = new FileStream(src, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));

            Assert.Contains("відкритий на запис", Assert.Single(op.Errors));
            writer!.Dispose();
            Assert.Equal(Mine, File.ReadAllText(src));
            Assert.Equal(Mine, File.ReadAllText(Path.Combine(d, "out", "a.txt")));
        }
        finally
        {
            writer?.Dispose();
        }
    }

    [Fact]
    public async Task Moved_folder_keeps_only_the_changed_file()
    {
        var d = ws.Fresh("source-folder");
        var src = Path.Combine(d, "src");
        var untouched = Write(Path.Combine(src, "sub", "a.txt"), Mine);
        var changed = Write(Path.Combine(src, "b.txt"), Mine);
        // Злиття з наявним каталогом.
        Write(Path.Combine(d, "out", "src", "sub", "c.txt"), "old");

        // Файли кореня копіюються раніше за підкаталоги, тож посеред копіювання саме b.txt.
        var op = await Move(src, Path.Combine(d, "out"), () => File.WriteAllText(changed, Theirs));

        Assert.Contains("джерело не видалено", Assert.Single(op.Errors));
        Assert.Equal(Theirs, File.ReadAllText(changed));
        Assert.False(Directory.Exists(Path.Combine(src, "sub")));
        Assert.False(File.Exists(untouched));
        Assert.Equal(Mine, File.ReadAllText(Path.Combine(d, "out", "src", "sub", "a.txt")));
    }

    /// <summary>Поки відкрито запит «замінити?», джерело дописали: копіюється вже новий вміст.</summary>
    [Fact]
    public void Source_changed_before_copying_is_moved_whole()
    {
        var d = ws.Fresh("source-appended");
        var src = Write(Path.Combine(d, "a.txt"), Mine);
        var dst = Write(Path.Combine(d, "out", "a.txt"), "old");
        var op = new FileOperation(new ProgressState(), (_, _) =>
        {
            File.AppendAllText(src, Theirs);
            return ConflictChoice.Overwrite;
        });

        op.Transfer([src], ws.ViaOtherVolume(Path.Combine(d, "out")) + "\\", true, default);

        Assert.Empty(op.Errors);
        Assert.False(File.Exists(src));
        Assert.Equal(Mine + Theirs, File.ReadAllText(dst));
    }

    [Fact]
    public async Task Source_gone_during_copying_is_reported()
    {
        var d = ws.Fresh("source-gone");
        var src = Write(Path.Combine(d, "a.txt"), Mine);

        var op = await Move(src, Path.Combine(d, "out"), () => File.Move(src, Path.Combine(d, "a.bak")));

        Assert.Contains("файл зник", Assert.Single(op.Errors));
        Assert.Equal(Mine, File.ReadAllText(Path.Combine(d, "a.bak")));
    }

    [Fact]
    public void Move_continued_from_a_partial_file_removes_the_source()
    {
        var d = ws.Fresh("source-resumed");
        var data = new byte[3_000_000];
        new Random(1).NextBytes(data);
        var src = Path.Combine(d, "a.bin");
        File.WriteAllBytes(src, data);
        File.SetLastWriteTimeUtc(src, Stamp);
        File.SetAttributes(src, FileAttributes.ReadOnly);
        var output = Directory.CreateDirectory(Path.Combine(d, "out")).FullName;
        var key = new PartialKey(src, data.Length, Stamp);
        File.WriteAllBytes(Path.Combine(output, key.NameFor("a.bin", PartialKey.Extension)), data[..2_000_000]);
        var state = new ProgressState();
        var op = new FileOperation(state, (_, _) => throw new InvalidOperationException());

        op.Transfer([src], ws.ViaOtherVolume(output) + "\\", true, default);

        Assert.Empty(op.Errors);
        Assert.False(File.Exists(src));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(output, "a.bin")));
        Assert.Equal(data.Length - 2_000_000, state.MovedBytes);
    }
}
