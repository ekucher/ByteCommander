using ByteCommander.Core.Compare;

namespace ByteCommander.Core.Tests;

/// <summary>Вибір пари порівняння з фейковими предикатами існування (без диска).</summary>
public sealed class ComparePairResolverTests
{
    static readonly string LeftDir = Path.Combine("root", "left");
    static readonly string RightDir = Path.Combine("root", "right");

    static PanelEntry File(string dir, string name) => new(name, Path.Combine(dir, name), false, false);
    static PanelEntry Dir(string dir, string name) => new(name, Path.Combine(dir, name), true, false);
    static PanelEntry Parent(string dir) => new("..", Path.GetDirectoryName(dir)!, true, true);

    static PanelSnapshot Panel(string dir, PanelEntry? current, params PanelEntry[] marked) =>
        new(dir, marked.Length > 0 ? marked : current is null ? [] : [current], current);

    static readonly Func<string, bool> Never = _ => false;

    static Func<string, bool> Exists(params string[] paths) => p => paths.Contains(p);

    [Fact]
    public void TwoMarkedFiles_AreComparedInMarkOrder()
    {
        var a = File(RightDir, "b.txt");
        var b = File(RightDir, "a.txt");
        var r = ComparePairResolver.Resolve(Panel(RightDir, a, a, b), Panel(LeftDir, null), activeIsLeft: false, Never, Never);

        Assert.Equal(new CompareRequest.Files(a.FullPath, b.FullPath), r);
    }

    [Fact]
    public void TwoTargetsWithDirectory_DoNotCountAsTwoFiles()
    {
        var f = File(LeftDir, "a.txt");
        var d = Dir(LeftDir, "sub");
        var r = ComparePairResolver.Resolve(Panel(LeftDir, f, f, d), Panel(RightDir, null), activeIsLeft: true, Never, Never);

        // гілка «два файли» не спрацювала; далі — файл під курсором без пари в іншій панелі
        Assert.Equal(new CompareRequest.AskFile(Path.Combine(RightDir, "a.txt"), f.FullPath, true), r);
    }

    [Fact]
    public void ThreeMarkedFiles_FallBackToCursorLogic()
    {
        var a = File(LeftDir, "a.txt");
        var r = ComparePairResolver.Resolve(Panel(LeftDir, a, a, File(LeftDir, "b"), File(LeftDir, "c")),
            Panel(RightDir, null), activeIsLeft: true, Never, Never);

        Assert.IsType<CompareRequest.AskFile>(r);
    }

    [Fact]
    public void NoCurrentItem_ComparesBothPanelFolders_InLeftRightOrder()
    {
        var l = ComparePairResolver.Resolve(Panel(LeftDir, null), Panel(RightDir, null), true, Never, Never);
        var r = ComparePairResolver.Resolve(Panel(RightDir, null), Panel(LeftDir, null), false, Never, Never);

        Assert.Equal(new CompareRequest.Folders(LeftDir, RightDir), l);
        Assert.Equal(new CompareRequest.Folders(LeftDir, RightDir), r);
    }

    [Fact]
    public void ParentEntryUnderCursor_ComparesPanelFolders()
    {
        var r = ComparePairResolver.Resolve(Panel(LeftDir, Parent(LeftDir)), Panel(RightDir, null), true, Never, Never);

        Assert.Equal(new CompareRequest.Folders(LeftDir, RightDir), r);
    }

    [Fact]
    public void DirectoryUnderCursor_SameNameExists_UsesIt()
    {
        var d = Dir(LeftDir, "sub");
        var same = Path.Combine(RightDir, "sub");
        var r = ComparePairResolver.Resolve(Panel(LeftDir, d), Panel(RightDir, null), true, Never, Exists(same));

        Assert.Equal(new CompareRequest.Folders(d.FullPath, same), r);
    }

    [Fact]
    public void DirectoryUnderCursor_NoSameName_UsesOtherPanelFolder()
    {
        var d = Dir(LeftDir, "sub");
        var r = ComparePairResolver.Resolve(Panel(LeftDir, d), Panel(RightDir, null), true, Never, Never);

        Assert.Equal(new CompareRequest.Folders(d.FullPath, RightDir), r);
    }

    [Fact]
    public void DirectoryUnderCursor_InRightPanel_KeepsLeftRightOrder()
    {
        var d = Dir(RightDir, "sub");
        var same = Path.Combine(LeftDir, "sub");
        var r = ComparePairResolver.Resolve(Panel(RightDir, d), Panel(LeftDir, null), false, Never, Exists(same));

        Assert.Equal(new CompareRequest.Folders(same, d.FullPath), r);
    }

    [Fact]
    public void FileUnderCursor_SameNameExists_Wins_OverOtherCursor()
    {
        var f = File(LeftDir, "a.txt");
        var same = Path.Combine(RightDir, "a.txt");
        var otherCursor = File(RightDir, "z.txt");
        var r = ComparePairResolver.Resolve(Panel(LeftDir, f), Panel(RightDir, otherCursor), true, Exists(same), Never);

        Assert.Equal(new CompareRequest.Files(f.FullPath, same), r);
    }

    [Fact]
    public void FileUnderCursor_NoSameName_UsesFileUnderOtherCursor()
    {
        var f = File(LeftDir, "a.txt");
        var otherCursor = File(RightDir, "z.txt");
        var r = ComparePairResolver.Resolve(Panel(LeftDir, f), Panel(RightDir, otherCursor), true, Never, Never);

        Assert.Equal(new CompareRequest.Files(f.FullPath, otherCursor.FullPath), r);
    }

    [Fact]
    public void FileUnderCursor_InRightPanel_KeepsLeftRightOrder()
    {
        var f = File(RightDir, "a.txt");
        var otherCursor = File(LeftDir, "z.txt");
        var r = ComparePairResolver.Resolve(Panel(RightDir, f), Panel(LeftDir, otherCursor), false, Never, Never);

        Assert.Equal(new CompareRequest.Files(otherCursor.FullPath, f.FullPath), r);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FileUnderCursor_OtherCursorIsDirOrParent_AsksUser(bool otherIsParent)
    {
        var f = File(LeftDir, "a.txt");
        PanelEntry otherCursor = otherIsParent ? Parent(RightDir) : Dir(RightDir, "sub");
        var r = ComparePairResolver.Resolve(Panel(LeftDir, f), Panel(RightDir, otherCursor), true, Never, Never);

        Assert.Equal(new CompareRequest.AskFile(Path.Combine(RightDir, "a.txt"), f.FullPath, true), r);
    }

    [Fact]
    public void FileUnderCursor_OtherPanelEmpty_AsksUser()
    {
        var f = File(LeftDir, "a.txt");
        var r = ComparePairResolver.Resolve(Panel(LeftDir, f), Panel(RightDir, null), true, Never, Never);

        Assert.Equal(new CompareRequest.AskFile(Path.Combine(RightDir, "a.txt"), f.FullPath, true), r);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AskFile_Complete_PutsActiveFileOnItsSide(bool activeIsLeft)
    {
        var ask = new CompareRequest.AskFile("s", "cur", activeIsLeft);

        var pair = ask.Complete("typed");

        Assert.Equal(activeIsLeft ? new CompareRequest.Files("cur", "typed") : new CompareRequest.Files("typed", "cur"), pair);
    }
}
