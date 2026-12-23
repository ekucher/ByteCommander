using ByteCommander.Core.Navigation;

namespace ByteCommander.Core.Tests;

/// <summary>Закладки: пошук і перемикання без урахування регістру, зміни йдуть у переданий список.</summary>
public sealed class BookmarkListTests
{
    [Fact]
    public void Contains_IgnoresCase()
    {
        var list = new BookmarkList(["C:\\Work"]);

        Assert.True(list.Contains("c:\\WORK"));
        Assert.False(list.Contains("C:\\Other"));
    }

    [Fact]
    public void Toggle_NewPath_AddsAsIs_ToSameList()
    {
        var backing = new List<string>();
        var list = new BookmarkList(backing);

        var change = list.Toggle("C:\\Work");

        Assert.Equal(BookmarkChange.Added, change);
        Assert.Equal(["C:\\Work"], backing);
        Assert.Equal(backing, list.Items);
    }

    [Fact]
    public void Toggle_ExistingDifferentCase_RemovesStoredEntry()
    {
        var backing = new List<string> { "D:\\A", "C:\\Work", "E:\\B" };
        var list = new BookmarkList(backing);

        var change = list.Toggle("c:\\work");

        Assert.Equal(BookmarkChange.Removed, change);
        Assert.Equal(["D:\\A", "E:\\B"], backing);
    }

    [Fact]
    public void Toggle_Twice_RestoresOriginal()
    {
        var backing = new List<string> { "D:\\A" };
        var list = new BookmarkList(backing);

        list.Toggle("C:\\Work");
        list.Toggle("C:\\Work");

        Assert.Equal(["D:\\A"], backing);
    }

    [Fact]
    public void Entries_TakePathsFromTheListAndLabelsByPath()
    {
        var list = new BookmarkList([@"C:\Work", @"D:\A"], [new(@"d:\a", "Архів", "Диск D"), new(@"E:\Gone", "Зайвий")]);

        Assert.Equal([new(@"C:\Work"), new(@"D:\A", "Архів", "Диск D")], list.Entries);
    }

    [Fact]
    public void Toggle_RemovesTheLabelToo()
    {
        var labels = new List<BookmarkEntry> { new(@"D:\A", "Архів") };
        var list = new BookmarkList([@"D:\A"], labels);

        list.Toggle(@"d:\a");
        list.Toggle(@"D:\A");

        Assert.Empty(labels);
        Assert.Equal([new BookmarkEntry(@"D:\A")], list.Entries);
    }

    [Fact]
    public void Toggle_AddedAgainAfterAnOlderVersionRemovedIt_HasNoOldName()
    {
        var list = new BookmarkList([], [new(@"D:\A", "Стара назва")]);

        list.Toggle(@"D:\A");

        Assert.Equal([new BookmarkEntry(@"D:\A")], list.Entries);
    }

    [Fact]
    public void Check_NeedsAPathThatIsNotListedYet()
    {
        BookmarkEntry[] others = [new(@"C:\Work")];

        Assert.NotNull(BookmarkList.Check(new(""), others));
        Assert.NotNull(BookmarkList.Check(new(@"c:\work", "Інша назва"), others));
        Assert.Null(BookmarkList.Check(new(@"C:\Other"), others));
    }

    [Fact]
    public void Replace_KeepsOrder_DropsRepeatedPath_AndStoresOnlyRealLabels()
    {
        var paths = new List<string> { @"C:\Old" };
        var labels = new List<BookmarkEntry> { new(@"C:\Old", "Старий") };
        var list = new BookmarkList(paths, labels);

        list.Replace([new(@"D:\B", "", "Робота"), new(@"C:\A"), new(@"d:\b", "Повтор")]);

        Assert.Equal([@"D:\B", @"C:\A"], paths);
        Assert.Equal([new BookmarkEntry(@"D:\B", "", "Робота")], labels);
    }
}
