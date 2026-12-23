using ByteCommander.Dialogs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Продовження перерваного локального копіювання та кілька потоків.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class ResumeTests(TestWorkspace ws)
{
    static readonly DateTime Stamp = new(2024, 3, 2, 10, 20, 30, DateTimeKind.Utc);

    static byte[] Data(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    static string Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        File.SetLastWriteTimeUtc(path, Stamp);
        return path;
    }

    static string[] Parts(string dir) => Directory.GetFiles(dir, "*.bcpart");

    /// <summary>Скасовує копіювання, щойно передано <paramref name="after"/> байтів (порції обмежені швидкістю).</summary>
    static void Interrupt(string src, string dst, long after, bool keep = true)
    {
        var state = new ProgressState();
        state.Control.KeepPartial = keep;
        state.Control.BytesPerSecond = 40_000_000;
        using var cts = new CancellationTokenSource();
        var op = new FileOperation(state, (_, _) => throw new InvalidOperationException());
        bool finished = false;
        // Власний потік, а не таймер: той чекає на вільний потік пулу, і на завантаженій машині копіювання встигало закінчитися.
        var watcher = new Thread(() =>
        {
            while (!Volatile.Read(ref finished) && Interlocked.Read(ref state.MovedBytes) < after) Thread.Sleep(1);
            cts.Cancel();
        });
        watcher.Start();
        try
        {
            Assert.ThrowsAny<OperationCanceledException>(() => op.Transfer([src], dst, false, cts.Token));
        }
        finally
        {
            Volatile.Write(ref finished, true);
            watcher.Join();
        }
        Assert.Equal(keep ? 1 : 0, state.KeptPartials);
    }

    [Fact]
    public void Canceled_copy_continues_from_the_same_place()
    {
        var d = ws.Fresh("resume");
        var data = Data(30_000_000);
        var src = Write(Path.Combine(d, "a.bin"), data);
        var dst = Path.Combine(d, "out", "a.bin");
        Interrupt(src, dst, 5_000_000);
        Assert.False(File.Exists(dst));
        long have = new FileInfo(Assert.Single(Parts(Path.Combine(d, "out")))).Length;
        Assert.InRange(have, 5_000_000, data.Length - 1);

        var state = new ProgressState();
        var op = new FileOperation(state, (_, _) => throw new InvalidOperationException());
        op.Transfer([src], dst, false, default);

        Assert.Empty(op.Errors);
        Assert.Equal(data, File.ReadAllBytes(dst));
        Assert.Equal(Stamp, File.GetLastWriteTimeUtc(dst));
        Assert.Equal((data.Length - have, data.Length), (state.MovedBytes, state.DoneBytes));
        Assert.Equal([dst], Directory.GetFiles(Path.Combine(d, "out")));
    }

    [Fact]
    public void Changed_source_is_copied_from_the_beginning()
    {
        var d = ws.Fresh("resume-changed");
        var src = Write(Path.Combine(d, "a.bin"), Data(30_000_000));
        var dst = Path.Combine(d, "out", "a.bin");
        Interrupt(src, dst, 3_000_000);
        var changed = Data(30_000_000, seed: 2);
        File.WriteAllBytes(src, changed);

        var op = TestWorkspace.Op(ConflictChoice.Cancel);
        op.Transfer([src], dst, false, default);

        Assert.Equal(changed, File.ReadAllBytes(dst));
    }

    [Fact]
    public void Partial_file_is_removed_when_keeping_is_off()
    {
        var d = ws.Fresh("resume-off");
        var src = Write(Path.Combine(d, "a.bin"), Data(30_000_000));

        Interrupt(src, Path.Combine(d, "out", "a.bin"), 3_000_000, keep: false);

        Assert.Empty(Directory.GetFiles(Path.Combine(d, "out")));
    }

    [Fact]
    public void Tail_written_before_a_crash_is_not_trusted()
    {
        var d = ws.Fresh("resume-crash");
        var data = Data(10_000_000);
        var dst = Path.Combine(d, "a.bin");
        var key = new PartialKey("джерело", data.Length, Stamp);
        const int Checkpoint = 2_000_000;
        // Після збою живлення кінець файлу — нулі: дані не дійшли до диска.
        var torn = data[..8_000_000];
        Array.Clear(torn, 6_500_000, 1_500_000);
        File.WriteAllBytes(Path.Combine(d, key.NameFor("a.bin", AtomicWrite.TempExtension)), torn);

        using (var part = PartialFile.Open(dst, key, Checkpoint, new ProgressState()))
        {
            Assert.Equal(torn.Length - Checkpoint - PartialKey.MinSize, part.Length);
            part.Stream.Write(data.AsSpan((int)part.Length));
            part.Commit(dst, replace: false);
        }

        Assert.Equal(data, File.ReadAllBytes(dst));
        Assert.Single(Directory.GetFiles(d));
    }

    [Fact]
    public void The_same_file_copied_twice_at_once_uses_separate_files()
    {
        var d = ws.Fresh("resume-twice");
        var key = new PartialKey("джерело", 5_000_000, Stamp);
        using var first = PartialFile.Open(Path.Combine(d, "a"), key, 1, new ProgressState());
        using var second = PartialFile.Open(Path.Combine(d, "a"), key, 1, new ProgressState());

        Assert.Equal((true, false), (first.Resumable, second.Resumable));
    }

    [Fact]
    public void File_that_appeared_meanwhile_is_not_overwritten()
    {
        var d = ws.Fresh("resume-appeared");
        var dst = Path.Combine(d, "a");
        using (var part = PartialFile.Open(dst, default, 1, new ProgressState()))
        {
            part.Stream.Write([1]);
            File.WriteAllText(dst, "чужий");
            Assert.Throws<IOException>(() => part.Commit(dst, replace: false));
        }

        Assert.Equal("чужий", File.ReadAllText(dst));
        Assert.True(TestWorkspace.NoTempFiles(d));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void Tree_is_transferred_by_several_threads(int threads, bool move)
    {
        var d = ws.Fresh("threads");
        var src = Path.Combine(d, "src");
        for (int i = 0; i < 60; i++) Write(Path.Combine(src, "d" + i % 7, "e" + i % 3, $"f{i}.bin"), Data(1000 + i, i));
        Directory.CreateDirectory(Path.Combine(src, "empty"));
        Directory.SetLastWriteTimeUtc(Path.Combine(src, "d0"), Stamp);
        var state = new ProgressState();
        state.Control.Threads = threads;
        var op = new FileOperation(state, (_, _) => throw new InvalidOperationException());

        op.Transfer([src], ws.ViaOtherVolume(Path.Combine(d, "dst")) + "\\", move, default);

        Assert.Empty(op.Errors);
        for (int i = 0; i < 60; i++)
            Assert.Equal(Data(1000 + i, i), File.ReadAllBytes(Path.Combine(d, "dst", "src", "d" + i % 7, "e" + i % 3, $"f{i}.bin")));
        Assert.True(Directory.Exists(Path.Combine(d, "dst", "src", "empty")));
        Assert.Equal(Stamp, Directory.GetLastWriteTimeUtc(Path.Combine(d, "dst", "src", "d0")));
        Assert.Equal(!move, Directory.Exists(src));
        Assert.Equal((60, 60, state.TotalBytes), (state.TotalFiles, state.DoneFiles, state.DoneBytes));
    }

    [Fact]
    public void Files_with_the_same_name_do_not_overwrite_each_other_in_parallel()
    {
        var d = ws.Fresh("same-name");
        var sources = Enumerable.Range(0, 12).Select(i => Write(Path.Combine(d, "s" + i, "a.bin"), Data(200_000, i))).ToList();
        var state = new ProgressState();
        state.Control.Threads = 6;
        var op = new FileOperation(state, (_, _) => ConflictChoice.Rename);

        op.Transfer(sources, ws.ViaOtherVolume(Path.Combine(d, "out")) + "\\", move: true, default);

        Assert.Empty(op.Errors);
        var written = Directory.GetFiles(Path.Combine(d, "out")).Select(f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
        Assert.Equal(12, written.Distinct().Count());
    }

    [Fact]
    public async Task Paused_copy_stands_still_and_finishes_after_resume()
    {
        var d = ws.Fresh("paused");
        var data = Data(3_000_000);
        var src = Write(Path.Combine(d, "a.bin"), data);
        var state = new ProgressState();
        state.Control.Paused = true;
        var op = new FileOperation(state, (_, _) => throw new InvalidOperationException());
        var copy = Task.Run(() => op.Transfer([src], Path.Combine(d, "b.bin"), false, default));
        await Task.Delay(200);
        Assert.Equal((false, 0L), (copy.IsCompleted, state.MovedBytes));

        state.Control.Paused = false;

        await copy.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(d, "b.bin")));
    }

    [Fact]
    public void Settings_are_applied_within_limits()
    {
        var control = new Core.Operations.TransferControl();
        new TransferSettings { Threads = 99, SpeedLimitKb = long.MaxValue, KeepPartial = false }.ApplyTo(control);
        Assert.Equal((Core.Operations.TransferControl.MaxThreads, false), (control.Threads, control.KeepPartial));
        Assert.True(control.BytesPerSecond > 0);
        new TransferSettings { Threads = -1, SpeedLimitKb = -5 }.ApplyTo(control);
        Assert.Equal((1, 0L, true), (control.Threads, control.BytesPerSecond, control.KeepPartial));
    }

    [Fact]
    public void Settings_survive_restart_and_old_file()
    {
        var path = Path.Combine(ws.Fresh("transfer-settings"), "settings.json");
        File.WriteAllText(path, """{ "ShowHidden": true, "Transfer": null }""");
        var settings = AppSettings.Load(path);
        Assert.Equal((1, 0L, true), (settings.Transfer.Threads, settings.Transfer.SpeedLimitKb, settings.Transfer.KeepPartial));
        settings.Transfer.Threads = 4;
        settings.Transfer.SpeedLimitKb = 512;
        settings.Save();

        var again = AppSettings.Load(path);

        Assert.Equal((4, 512L, true), (again.Transfer.Threads, again.Transfer.SpeedLimitKb, again.ShowHidden));
    }

    [Theory]
    [InlineData("1,5", 1536L)]
    [InlineData("1.5", 1536L)]
    [InlineData("0", 0L)]
    [InlineData("0.0001", 1L)]
    [InlineData("-1", null)]
    [InlineData("швидко", null)]
    [InlineData(null, null)]
    public void Speed_limit_is_typed_in_megabytes(string? text, long? expected) =>
        Assert.Equal(expected, TransferOptionsBar.ParseMegabytes(text));

    [Fact]
    public void Speed_is_measured_over_the_last_seconds()
    {
        var meter = new SpeedMeter();
        for (int s = 0; s <= 10; s++) meter.Sample(s * 1000, TimeSpan.FromSeconds(s));
        Assert.Equal(1000, meter.BytesPerSecond);
        for (int s = 11; s <= 20; s++) meter.Sample(10_000 + (s - 10) * 100, TimeSpan.FromSeconds(s));
        Assert.Equal(100, meter.BytesPerSecond);
        meter.Reset();
        Assert.Equal(0, meter.BytesPerSecond);
    }
}
