using System.Diagnostics;
using System.IO.Compression;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;
using static ByteCommander.Tests.TestWorkspace;

namespace ByteCommander.Tests;

/// <summary>Пакування, іменовані потоки, посилання в призначенні та атрибути після невдалої заміни.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class DataSafetyTests(TestWorkspace ws)
{
    string Dir(string name, params string[] sub)
    {
        var d = ws.Fresh(name);
        foreach (var s in sub) Directory.CreateDirectory(Path.Combine(d, s));
        return d;
    }

    /// <summary>Відкрити з указаним спільним доступом; щойно записаний файл на мить може тримати сторонній процес.</summary>
    static FileStream Hold(string path, FileShare share)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, share); }
            catch (IOException) when (sw.Elapsed < TimeSpan.FromSeconds(10)) { Thread.Sleep(20); }
        }
    }

    // ------------------------------------------------------------------ H2: неповний архів

    [Fact]
    public void Pack_WithUnreadableFile_KeepsExistingArchive()
    {
        var d = Dir("pack-keep", "src");
        File.WriteAllText(Path.Combine(d, "src", "a.txt"), "A");
        File.WriteAllText(Path.Combine(d, "src", "b.txt"), "B");
        var zip = Path.Combine(d, "out.zip");
        File.WriteAllText(zip, "OLD ARCHIVE");
        var op = Op(ConflictChoice.Overwrite);

        using (Hold(Path.Combine(d, "src", "b.txt"), FileShare.None))
        {
            var ex = Assert.Throws<IOException>(() => op.Pack(new[] { Path.Combine(d, "src") }, zip, default));
            Assert.Contains("b.txt", ex.Message);
        }

        Assert.Equal("OLD ARCHIVE", File.ReadAllText(zip));
        Assert.True(NoTempFiles(d));
    }

    [Fact]
    public void Pack_NewArchive_WithUnreadableFile_HasNoEmptyEntry()
    {
        var d = Dir("pack-new", "src");
        File.WriteAllText(Path.Combine(d, "src", "a.txt"), "A");
        File.WriteAllText(Path.Combine(d, "src", "b.txt"), "B");
        var zip = Path.Combine(d, "out.zip");
        var op = Op(ConflictChoice.Overwrite);

        using (Hold(Path.Combine(d, "src", "b.txt"), FileShare.None))
            op.Pack(new[] { Path.Combine(d, "src") }, zip, default);

        Assert.Single(op.Errors);
        using var a = ZipFile.OpenRead(zip);
        Assert.Equal(new[] { "src/", "src/a.txt" }, a.Entries.Select(e => e.FullName).Order());
    }

    // ------------------------------------------------------------------ H4: іменовані потоки

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Transfer_KeepsAlternateDataStreams(bool move, bool otherVolume)
    {
        var d = Dir($"ads-{move}-{otherVolume}", "src", "dst");
        var src = Path.Combine(d, "src", "a.txt");
        File.WriteAllText(src, "MAIN");
        File.WriteAllText(src + ":note", "SECRET NOTE");
        File.WriteAllText(src + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(src, stamp);
        var dstDir = Path.Combine(d, "dst");
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer(new[] { src }, ExactPath.AsDirTarget(otherVolume ? ws.ViaOtherVolume(dstDir) : dstDir), move, default);

        var dst = Path.Combine(dstDir, "a.txt");
        Assert.Empty(op.Errors);
        Assert.Equal("MAIN", File.ReadAllText(dst));
        Assert.Equal("SECRET NOTE", File.ReadAllText(dst + ":note"));
        Assert.Contains("ZoneId=3", File.ReadAllText(dst + ":Zone.Identifier"));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(dst));
        Assert.Equal(!move, File.Exists(src));
    }

    // ------------------------------------------------------------------ H5: посилання в призначенні

    (string d, string outside) LinkInDestination(string name)
    {
        var d = Dir(name, "src\\data\\sub", "dst", "outside");
        File.WriteAllText(Path.Combine(d, "src", "data", "sub", "canary.txt"), "NEW");
        File.WriteAllText(Path.Combine(d, "outside", "canary.txt"), "CANARY");
        return (d, Path.Combine(d, "outside"));
    }

    static void AssertUntouched(string outside)
    {
        Assert.Equal(new[] { "canary.txt" }, Directory.EnumerateFileSystemEntries(outside).Select(Path.GetFileName));
        Assert.Equal("CANARY", File.ReadAllText(Path.Combine(outside, "canary.txt")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Transfer_DoesNotWriteThroughJunctionInDestination(bool move, bool nested)
    {
        var (d, outside) = LinkInDestination($"dstlink-{move}-{nested}");
        // Посилання з іменем копійованого каталогу — або на місці самого data, або всередині нього.
        var link = nested ? Path.Combine(d, "dst", "data", "sub") : Path.Combine(d, "dst", "data");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        CreateJunction(link, outside);
        var op = Op(ConflictChoice.OverwriteAll);

        op.Transfer(new[] { Path.Combine(d, "src", "data") }, ExactPath.AsDirTarget(Path.Combine(d, "dst")), move, default);

        AssertUntouched(outside);
        Assert.NotEmpty(op.Errors);
        Assert.True(File.Exists(Path.Combine(d, "src", "data", "sub", "canary.txt")));
    }

    [Fact]
    public void Transfer_IntoJunctionChosenAsDestination_StillWorks()
    {
        var (d, _) = LinkInDestination("dstlink-chosen");
        var real = Path.Combine(d, "real");
        Directory.CreateDirectory(real);
        var link = Path.Combine(d, "chosen");
        CreateJunction(link, real);
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer(new[] { Path.Combine(d, "src", "data") }, ExactPath.AsDirTarget(link), false, default);

        Assert.Empty(op.Errors);
        Assert.True(File.Exists(Path.Combine(real, "data", "sub", "canary.txt")));
    }

    [Theory]
    [InlineData("data/canary.txt")]
    [InlineData("data/new/deeper/file.txt")]
    [InlineData("data/newdir/")]
    public void Unpack_DoesNotWriteThroughJunctionInDestination(string entry)
    {
        var (d, outside) = LinkInDestination($"unziplink-{entry.Length}");
        var zip = Path.Combine(d, "a.zip");
        using (var a = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var e = a.CreateEntry(entry);
            if (!entry.EndsWith('/'))
            {
                using var w = new StreamWriter(e.Open());
                w.Write("EVIL");
            }
        }
        CreateJunction(Path.Combine(d, "dst", "data"), outside);
        var op = Op(ConflictChoice.OverwriteAll);

        op.Unpack(new[] { zip }, Path.Combine(d, "dst"), default);

        AssertUntouched(outside);
        Assert.Single(op.Errors);
    }

    // ------------------------------------------------------------------ H6: ReadOnly після невдалої заміни

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void FailedOverwrite_KeepsReadOnlyAttribute(bool move, bool otherVolume)
    {
        var d = Dir($"ro-{move}-{otherVolume}", "src", "dst");
        var src = Path.Combine(d, "src", "a.txt");
        var dstDir = Path.Combine(d, "dst");
        var dst = Path.Combine(dstDir, "a.txt");
        File.WriteAllText(src, "NEW");
        File.WriteAllText(dst, "OLD");
        File.SetAttributes(dst, FileAttributes.ReadOnly);
        var op = Op(ConflictChoice.Overwrite);

        // Без FileShare.Delete заміна файлу неможлива.
        using (Hold(dst, FileShare.Read))
            op.Transfer(new[] { src }, ExactPath.AsDirTarget(otherVolume ? ws.ViaOtherVolume(dstDir) : dstDir), move, default);

        Assert.Single(op.Errors);
        Assert.Equal("OLD", File.ReadAllText(dst));
        Assert.True(File.GetAttributes(dst).HasFlag(FileAttributes.ReadOnly));
        Assert.True(File.Exists(src));
        File.SetAttributes(dst, FileAttributes.Normal);
    }

    [Fact]
    public void FailedDelete_KeepsReadOnlyAttribute()
    {
        var d = Dir("ro-delete");
        var file = Path.Combine(d, "a.txt");
        File.WriteAllText(file, "A");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        var op = Op(ConflictChoice.Overwrite);

        using (Hold(file, FileShare.Read)) op.DeletePermanent(new[] { file }, default);

        Assert.Single(op.Errors);
        Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(file, FileAttributes.Normal);
    }
}
