using ByteCommander.Compare;
using ByteCommander.Core.Compare;

namespace ByteCommander.Tests;

public sealed class CompareSummaryTests
{
    static FolderEntry Entry(string name, EntryStatus status, bool folder = false, string? error = null) =>
        new() { Name = name, RelativePath = name, IsDirectory = folder, Status = status, Error = error };

    [Fact]
    public void Unusual_rows_are_mentioned_only_when_present()
    {
        var root = Entry("", EntryStatus.Different, true);
        root.Children.Add(Entry("d", EntryStatus.Different));
        Assert.Equal("однакових 0  ·  різних 1  ·  лише зліва 0  ·  лише справа 0  ·  порівняно за розміром і датою", CompareSummary.Of(root, byContent: false));

        var inner = Entry("i", EntryStatus.Different, true);
        inner.Children.Add(Entry("bad", EntryStatus.Different, true, "немає доступу"));
        root.Children.AddRange([Entry("u", EntryStatus.Uncertain), Entry("n", EntryStatus.NameConflict), inner]);
        Assert.Equal("однакових 0  ·  різних 1  ·  лише зліва 0  ·  лише справа 0  ·  не визначено (час на сервері ненадійний) 1"
            + "  ·  імен, різних лише регістром: 1  ·  не прочитано каталогів: 1  ·  точно — «За вмістом»  ·  порівняно за розміром і датою", CompareSummary.Of(root, byContent: false));
    }

    [Fact]
    public void Contents_comparison_is_named()
    {
        var root = Entry("", EntryStatus.Different, true);
        root.Children.Add(Entry("d", EntryStatus.Different));
        Assert.EndsWith("  ·  порівняно за вмістом", CompareSummary.Of(root, byContent: true));
        Assert.EndsWith("вміст звірено не в усіх файлів, решту — за розміром і датою", CompareSummary.Of(root, byContent: true, refused: true));
    }

    [Theory]
    [InlineData(false, false, "порівняно за розміром і датою")]
    [InlineData(true, false, "порівняно за вмістом")]
    [InlineData(true, true, "вміст звірено не в усіх файлів, решту — за розміром і датою")]
    public void Equal_folders_say_how_they_were_compared(bool byContent, bool refused, string how) =>
        Assert.Equal("Каталоги однакові  ·  0 файлів  ·  " + how, CompareSummary.Of(Entry("", EntryStatus.Same, true), byContent, refused));

    [Fact]
    public void Downloaded_side_is_read_only_and_shows_its_address()
    {
        var path = Path.GetTempFileName();
        try
        {
            var here = TextCompareSide.Load(path);
            var there = TextCompareSide.Load(path, "sftp://h/f");
            Assert.Equal((false, path, true, "sftp://h/f", path), (here.ReadOnly, here.Shown, there.ReadOnly, there.Shown, there.Path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
