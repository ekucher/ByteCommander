using ByteCommander.Core.Navigation;
using ByteCommander.Dialogs;

namespace ByteCommander.Tests;

/// <summary>Швидкі каталоги: порядок рядків меню, перевірка запису, назви в палітрі команд.</summary>
public sealed class BookmarksMenuTests
{
    [Fact]
    public void Group_stands_where_its_first_folder_is_and_collects_the_rest()
    {
        var rows = BookmarksMenu.Arrange([new(@"C:\1"), new(@"C:\2", "", "Робота"), new(@"C:\3"), new(@"C:\4", "", "робота")]);

        Assert.Equal(["", "Робота", ""], rows.Select(r => r.Group));
        Assert.Equal([[@"C:\1"], [@"C:\2", @"C:\4"], [@"C:\3"]], rows.Select(r => r.Entries.Select(e => e.Path).ToArray()));
    }

    [Fact]
    public void Folders_without_a_group_are_not_joined() =>
        Assert.Equal(2, BookmarksMenu.Arrange([new(@"C:\1"), new(@"C:\2")]).Count);

    [Fact]
    public void Menu_item_template_of_the_theme_can_open_a_submenu()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "FileManager.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var xaml = System.Xml.Linq.XDocument.Load(Path.Combine(dir.FullName, "Themes", "Controls.xaml"));
        var template = Assert.Single(xaml.Descendants(), e => e.Name.LocalName == "ControlTemplate" && e.Attribute("TargetType")?.Value == "MenuItem");
        var popup = Assert.Single(template.Descendants(), e => e.Name.LocalName == "Popup");

        Assert.Contains("IsSubmenuOpen", popup.Attribute("IsOpen")?.Value);
        Assert.Contains(popup.Descendants(), e => e.Name.LocalName == "ItemsPresenter");
    }

    [Fact]
    public void Entry_needs_a_path_that_is_not_listed_yet()
    {
        BookmarkEntry[] others = [new(@"C:\Work")];

        Assert.NotNull(BookmarksDialog.Problem(new(""), others));
        Assert.NotNull(BookmarksDialog.Problem(new(@"c:\work", "Інша назва"), others));
        Assert.Null(BookmarksDialog.Problem(new(@"C:\Other"), others));
    }

    [Fact]
    public void Palette_finds_a_folder_by_name_and_opens_its_path()
    {
        var opened = "";
        var entries = PaletteEntries.Navigation([new(@"C:\Work", "Проєкти"), new(@"D:\A")], [], p => opened = p).ToList();

        Assert.Equal([@"Перейти: Проєкти — C:\Work", @"Перейти: D:\A"], entries.Select(e => e.Title));
        entries[0].Run();
        Assert.Equal(@"C:\Work", opened);
    }
}
