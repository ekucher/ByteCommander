using ByteCommander.Controls;
using ByteCommander.Core.Navigation;

namespace ByteCommander.Tests;

/// <summary>Зірочки обох панелей і перелік швидких каталогів (BookmarkCommands) — без вікна.</summary>
public sealed class BookmarkStarTests
{
    sealed class Star(string path) : IBookmarkStar
    {
        public string Path { get; set; } = path;
        public bool Filled { get; private set; }
        public Func<string, bool> IsBookmarked { get; set; } = _ => false;
        public event Action<string>? BookmarkToggled;
        public void UpdateStar() => Filled = IsBookmarked(Path);
        public void Click() => BookmarkToggled?.Invoke(Path);
    }

    readonly BookmarkList list = new([]);
    readonly Star left = new(@"C:\Left"), right = new(@"C:\Right");
    readonly BookmarkCommands commands;
    int saves;

    public BookmarkStarTests()
    {
        // Активної панелі зірочка питати не повинна: діє каталог тієї панелі, де натиснуто.
        commands = new(null!, list, () => throw new InvalidOperationException("active"), _ => { }, _ => { }, () => saves++);
        commands.Attach(left);
        commands.Attach(right);
    }

    [Fact]
    public void Click_adds_the_folder_of_its_own_panel_and_saves()
    {
        right.Click();

        Assert.Equal([@"C:\Right"], list.Items);
        Assert.Equal((false, true, 1), (left.Filled, right.Filled, saves));
    }

    [Fact]
    public void Second_click_removes_the_folder()
    {
        left.Click();
        left.Click();

        Assert.Empty(list.Items);
        Assert.Equal((false, 2), (left.Filled, saves));
    }

    [Fact]
    public void Both_stars_change_when_panels_show_the_same_folder()
    {
        right.Path = left.Path;

        left.Click();
        Assert.True(left.Filled && right.Filled);

        right.Click();
        Assert.False(left.Filled || right.Filled);
    }

    [Fact]
    public void Edited_list_refreshes_the_stars()
    {
        left.Click();

        commands.Replace([new(@"C:\Right", "Правий")]);

        Assert.Equal((false, true, 2), (left.Filled, right.Filled, saves));
    }
}
