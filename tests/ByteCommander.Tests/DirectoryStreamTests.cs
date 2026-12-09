using ByteCommander.Platform.Windows;
using ByteCommander.Services;
using static ByteCommander.Tests.TestWorkspace;

namespace ByteCommander.Tests;

/// <summary>Іменовані потоки NTFS самих каталогів.</summary>
[Collection(WorkspaceCollection.Name)]
public sealed class DirectoryStreamTests(TestWorkspace ws)
{
    static readonly DateTime Stamp = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    (string d, string src, string dstParent) Arrange(string name)
    {
        var d = ws.Fresh(name);
        var src = Path.Combine(d, "src", "box");
        Directory.CreateDirectory(Path.Combine(src, "sub"));
        File.WriteAllText(Path.Combine(src, "sub", "f"), "F");
        File.WriteAllText(src + ":note", "BOX NOTE");
        File.WriteAllText(Path.Combine(src, "sub") + ":tag", "SUB TAG");
        Directory.SetLastWriteTimeUtc(Path.Combine(src, "sub"), Stamp);
        Directory.SetLastWriteTimeUtc(src, Stamp);
        var dstParent = Path.Combine(d, "dst");
        Directory.CreateDirectory(dstParent);
        return (d, src, dstParent);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Transfer_KeepsDirectoryStreams(bool move, bool otherVolume)
    {
        var (_, src, dstParent) = Arrange($"dirads-{move}-{otherVolume}");
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer([src], ExactPath.AsDirTarget(otherVolume ? ws.ViaOtherVolume(dstParent) : dstParent), move, default);

        var dst = Path.Combine(dstParent, "box");
        Assert.Empty(op.Errors);
        Assert.Equal("BOX NOTE", File.ReadAllText(dst + ":note"));
        Assert.Equal("SUB TAG", File.ReadAllText(Path.Combine(dst, "sub") + ":tag"));
        Assert.Equal(Stamp, Directory.GetLastWriteTimeUtc(dst));
        Assert.Equal(Stamp, Directory.GetLastWriteTimeUtc(Path.Combine(dst, "sub")));
        Assert.Equal(!move, Directory.Exists(src));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_DoesNotOverwriteDifferentStreamOfTarget(bool move)
    {
        var (_, src, dstParent) = Arrange($"dirads-merge-{move}");
        var dst = Path.Combine(dstParent, "box");
        Directory.CreateDirectory(dst);
        File.WriteAllText(dst + ":note", "TARGET NOTE");
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer([src], ExactPath.AsDirTarget(ws.ViaOtherVolume(dstParent)), move, default);

        Assert.Equal("TARGET NOTE", File.ReadAllText(dst + ":note"));
        Assert.Contains("note", Assert.Single(op.Errors));
        // Незаписаний потік лишається там, де був: під час переміщення каталог не видаляється.
        Assert.Equal("BOX NOTE", File.ReadAllText(src + ":note"));
        Assert.Equal("F", File.ReadAllText(Path.Combine(dst, "sub", "f")));
    }

    [Fact]
    public void Merge_SameStreamContent_IsNotAProblem()
    {
        var (_, src, dstParent) = Arrange("dirads-same");
        var dst = Path.Combine(dstParent, "box");
        Directory.CreateDirectory(dst);
        File.WriteAllText(dst + ":note", "BOX NOTE");
        var op = Op(ConflictChoice.Overwrite);

        op.Transfer([src], ExactPath.AsDirTarget(ws.ViaOtherVolume(dstParent)), true, default);

        Assert.Empty(op.Errors);
        Assert.False(Directory.Exists(src));
    }
}
