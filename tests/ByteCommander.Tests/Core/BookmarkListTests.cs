using ByteCommander.Core.Navigation;

namespace ByteCommander.Tests.Core;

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
}
