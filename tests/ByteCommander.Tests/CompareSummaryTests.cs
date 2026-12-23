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
            + "  ·  імен, різних лише регістром: 1  ·  не прочитано каталогів: 1  ·  порівняно за вмістом", CompareSummary.Of(root, byContent: true));
    }
}
