using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Операції над одним елементом (<see cref="FileOperation"/>): перейменування, створення, кошик.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class FileOperationItemsTests(TestWorkspace ws)
{
    static string Raw(string path) => @"\\?\" + path;

    [Fact]
    public void Rename_File_ReturnsNewPath_AndMoves()
    {
        var d = ws.Fresh("items-ren-file");
        var src = Path.Combine(d, "a.txt");
        File.WriteAllText(src, "X");

        var dst = FileOperation.Rename(src, "b.txt");

        Assert.Equal(Path.Combine(d, "b.txt"), dst);
        Assert.False(File.Exists(src));
        Assert.Equal("X", File.ReadAllText(dst));
    }

    [Fact]
    public void Rename_Directory_ReturnsNewPath_AndMoves()
    {
        var d = ws.Fresh("items-ren-dir");
        var src = Path.Combine(d, "old");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "f"), "X");

        var dst = FileOperation.Rename(src, "new");

        Assert.Equal(Path.Combine(d, "new"), dst);
        Assert.False(Directory.Exists(src));
        Assert.Equal("X", File.ReadAllText(Path.Combine(dst, "f")));
    }

    [Fact]
    public void Rename_DirectoryCaseOnly_ChangesTheName()
    {
        var d = ws.Fresh("items-ren-dircase");
        var src = Path.Combine(d, "folder");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "f"), "X");

        var dst = FileOperation.Rename(src, "FOLDER");

        Assert.Equal(Path.Combine(d, "FOLDER"), dst);
        Assert.Equal(["FOLDER"], new DirectoryInfo(d).GetDirectories().Select(x => x.Name));
        Assert.Equal("X", File.ReadAllText(Path.Combine(dst, "f")));
    }

    [Fact]
    public void Rename_FileCaseOnly_ChangesTheName()
    {
        var d = ws.Fresh("items-ren-filecase");
        var src = Path.Combine(d, "file.txt");
        File.WriteAllText(src, "X");

        var dst = FileOperation.Rename(src, "FILE.TXT");

        Assert.Equal(["FILE.TXT"], new DirectoryInfo(d).GetFiles().Select(x => x.Name));
        Assert.Equal("X", File.ReadAllText(dst));
    }

    [Fact]
    public void Rename_OddNamedFile_ByExactPath_MovesOnlyThatFile()
    {
        var d = ws.Fresh("items-ren-odd");
        File.WriteAllText(Path.Combine(d, "a"), "NEIGHBOUR");
        File.WriteAllText(Raw(Path.Combine(d, "a.")), "ODD");
        var listed = new DirectoryInfo(d).GetFiles().Single(f => f.Name == "a.").FullName;

        var dst = FileOperation.Rename(ExactPath.Exact(listed), "b");

        Assert.Equal(Path.Combine(d, "b"), dst);
        Assert.Equal("ODD", File.ReadAllText(dst));
        Assert.Equal("NEIGHBOUR", File.ReadAllText(Path.Combine(d, "a")));
        Assert.False(File.Exists(Raw(Path.Combine(d, "a."))));
    }

    [Fact]
    public void Rename_ToExistingFile_Throws_AndKeepsBoth()
    {
        var d = ws.Fresh("items-ren-exists-file");
        File.WriteAllText(Path.Combine(d, "a"), "A");
        File.WriteAllText(Path.Combine(d, "b"), "B");

        Assert.Throws<IOException>(() => FileOperation.Rename(Path.Combine(d, "a"), "b"));

        Assert.Equal("A", File.ReadAllText(Path.Combine(d, "a")));
        Assert.Equal("B", File.ReadAllText(Path.Combine(d, "b")));
    }

    [Fact]
    public void Rename_ToExistingDirectory_Throws()
    {
        var d = ws.Fresh("items-ren-exists-dir");
        Directory.CreateDirectory(Path.Combine(d, "a"));
        Directory.CreateDirectory(Path.Combine(d, "b"));

        Assert.Throws<IOException>(() => FileOperation.Rename(Path.Combine(d, "a"), "b"));

        Assert.True(Directory.Exists(Path.Combine(d, "a")));
    }

    [Theory]
    [InlineData(@"..\evil")]
    [InlineData("../evil")]
    [InlineData(@"sub\evil")]
    [InlineData(@"C:\evil")]
    [InlineData("a:stream")]
    [InlineData("..")]
    [InlineData("NUL")]
    public void Rename_ToPathOrReservedName_Throws_AndMovesNothing(string newName)
    {
        var d = ws.Fresh("items-ren-invalid");
        Directory.CreateDirectory(Path.Combine(d, "in", "sub"));
        var src = Path.Combine(d, "in", "a.txt");
        File.WriteAllText(src, "X");

        Assert.Throws<ArgumentException>(() => FileOperation.Rename(src, newName));

        Assert.Equal("X", File.ReadAllText(src));
        Assert.Equal([src], Directory.GetFiles(d, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(@"..\evil")]
    [InlineData(@"a\..\..\evil")]
    [InlineData(@"\evil")]
    [InlineData(@"C:\evil")]
    [InlineData("a:stream")]
    public void Create_OutsideParent_Throws_AndCreatesNothing(string relative)
    {
        var d = ws.Fresh("items-create-invalid");
        var parent = Path.Combine(d, "in");
        Directory.CreateDirectory(parent);

        Assert.Throws<ArgumentException>(() => FileOperation.CreateDirectory(parent, relative));
        Assert.Throws<ArgumentException>(() => FileOperation.CreateEmptyFile(parent, relative));

        Assert.Equal([parent], Directory.GetFileSystemEntries(d, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void CreateDirectory_Nested_CreatesAllLevels_AndExistingIsFine()
    {
        var d = ws.Fresh("items-mkdir");

        var full = FileOperation.CreateDirectory(d, @"a\b\c");
        var again = FileOperation.CreateDirectory(d, @"a\b\c");

        Assert.Equal(Path.Combine(d, "a", "b", "c"), full);
        Assert.Equal(full, again);
        Assert.True(Directory.Exists(full));
    }

    [Fact]
    public void CreateEmptyFile_CreatesIntermediateDirectories()
    {
        var d = ws.Fresh("items-newfile");

        var full = FileOperation.CreateEmptyFile(d, @"x\y\n.txt");

        Assert.Equal(Path.Combine(d, "x", "y", "n.txt"), full);
        Assert.Equal(0, new FileInfo(full).Length);
    }

    [Fact]
    public void CreateEmptyFile_ExistingFile_IsLeftUntouched()
    {
        var d = ws.Fresh("items-newfile-exists");
        var p = Path.Combine(d, "n.txt");
        File.WriteAllText(p, "KEEP");

        FileOperation.CreateEmptyFile(d, "n.txt");

        Assert.Equal("KEEP", File.ReadAllText(p));
    }

    [Fact]
    public void Recycle_OddName_ReturnsUnsupportedCode_AndDeletesNothing()
    {
        // Лише ім’я, яке кошик відхиляє до виклику системи: сміття в кошику користувача не з’являється.
        var d = ws.Fresh("items-recycle-odd");
        File.WriteAllText(Raw(Path.Combine(d, "a.")), "ODD");
        var listed = new DirectoryInfo(d).GetFiles().Single().FullName;

        var rc = FileOperation.Recycle([ExactPath.Exact(listed)]);

        Assert.Equal(NativeMethods.RecycleUnsupportedName, rc);
        Assert.True(File.Exists(Raw(Path.Combine(d, "a."))));
    }
}
