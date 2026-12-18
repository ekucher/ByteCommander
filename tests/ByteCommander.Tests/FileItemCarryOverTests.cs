using ByteCommander.Models;

namespace ByteCommander.Tests;

/// <summary>Перенесення позначок і розмірів каталогів у новий список при оновленні панелі.</summary>
public sealed class FileItemCarryOverTests
{
    static FileItem Item(string name, bool dir = false) => new() { Name = name, FullPath = @"C:\x\" + name, IsDirectory = dir };

    [Fact]
    public void CarriesMarksAndDirSizes_ByNameIgnoringCase()
    {
        var oldFile = Item("A.txt"); oldFile.IsMarked = true;
        var oldDir = Item("Docs", dir: true); oldDir.DirSize = 42;
        var fresh = new[] { Item("a.TXT"), Item("DOCS", dir: true), Item("other") };

        FileItem.CarryOver([oldFile, oldDir], [oldFile, oldDir], fresh);

        Assert.True(fresh[0].IsMarked);
        Assert.Equal(42, fresh[1].DirSize);
        Assert.False(fresh[2].IsMarked);
        Assert.Null(fresh[2].DirSize);
    }

    [Fact]
    public void MarksAndSizesComeFromSeparateSources()
    {
        var shownMarked = Item("m"); shownMarked.IsMarked = true;
        var hiddenMarked = Item("h"); hiddenMarked.IsMarked = true;
        var sized = Item("d", dir: true); sized.DirSize = 7;
        var fresh = new[] { Item("m"), Item("h"), Item("d", dir: true) };

        FileItem.CarryOver([shownMarked], [hiddenMarked, sized], fresh);

        Assert.True(fresh[0].IsMarked);
        Assert.False(fresh[1].IsMarked);
        Assert.Equal(7, fresh[2].DirSize);
    }

    [Fact]
    public void DirSizeIsCarriedOnlyForDirectoriesWithKnownSize()
    {
        var file = Item("f"); file.DirSize = 5;
        var unknownDir = Item("u", dir: true);
        var fresh = new[] { Item("f"), Item("u", dir: true) };

        FileItem.CarryOver([], [file, unknownDir], fresh);

        Assert.Null(fresh[0].DirSize);
        Assert.Null(fresh[1].DirSize);
    }
}
