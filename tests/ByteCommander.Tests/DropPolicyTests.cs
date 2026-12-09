using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Політика скидання файлів: чисті обчислення над рядками шляхів, без доступу до диска.</summary>
public sealed class DropPolicyTests
{
    static DropAction Choose(string[] files, string target, bool shift = false, bool ctrl = false,
        bool allowCopy = true, bool allowMove = true) =>
        DropPolicy.Choose(files, target, shift, ctrl, allowCopy, allowMove);

    [Fact]
    public void DropOntoItself_IsNone() =>
        Assert.Equal(DropAction.None, Choose([@"C:\data\a"], @"C:\data\a"));

    [Fact]
    public void DropIntoOwnSubdirectory_IsNone() =>
        Assert.Equal(DropAction.None, Choose([@"C:\data\a"], @"C:\data\a\sub", ctrl: true));

    [Fact]
    public void AnyFileOntoItself_MakesWholeDropNone() =>
        Assert.Equal(DropAction.None, Choose([@"C:\data\a", @"C:\other\b"], @"C:\other\b"));

    [Fact]
    public void MoveIntoSameDirectory_IsNone() =>
        Assert.Equal(DropAction.None, Choose([@"C:\data\a.txt"], @"C:\data"));

    [Fact]
    public void CopyIntoSameDirectory_IsCopy() =>
        Assert.Equal(DropAction.Copy, Choose([@"C:\data\a.txt"], @"C:\data", ctrl: true));

    [Fact]
    public void Shift_ForcesMove_EvenAcrossVolumes() =>
        Assert.Equal(DropAction.Move, Choose([@"C:\data\a.txt"], @"D:\dst", shift: true));

    [Fact]
    public void Ctrl_ForcesCopy_EvenOnSameVolume() =>
        Assert.Equal(DropAction.Copy, Choose([@"C:\data\a.txt"], @"C:\dst", ctrl: true));

    [Fact]
    public void Shift_WinsOverCtrl() =>
        Assert.Equal(DropAction.Move, Choose([@"C:\data\a.txt"], @"C:\dst", shift: true, ctrl: true));

    [Fact]
    public void SameVolume_IsMove() =>
        Assert.Equal(DropAction.Move, Choose([@"C:\data\a.txt"], @"C:\dst"));

    [Fact]
    public void OtherVolume_IsCopy() =>
        Assert.Equal(DropAction.Copy, Choose([@"C:\data\a.txt"], @"D:\dst"));

    [Fact]
    public void MoveNotAllowed_FallsBackToCopy() =>
        Assert.Equal(DropAction.Copy, Choose([@"C:\data\a.txt"], @"C:\dst", allowMove: false));

    [Fact]
    public void CopyNotAllowed_MoveStillWorks() =>
        Assert.Equal(DropAction.Move, Choose([@"C:\data\a.txt"], @"C:\dst", allowCopy: false));

    [Fact]
    public void CopyNotAllowed_WhenCopyWanted_IsNone() =>
        Assert.Equal(DropAction.None, Choose([@"C:\data\a.txt"], @"D:\dst", allowCopy: false));

    [Fact]
    public void NothingAllowed_IsNone() =>
        Assert.Equal(DropAction.None, Choose([@"C:\data\a.txt"], @"C:\dst", allowCopy: false, allowMove: false));
}
