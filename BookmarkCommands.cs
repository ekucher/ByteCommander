using System.Windows;
using ByteCommander.Controls;
using ByteCommander.Core.Navigation;
using ByteCommander.Dialogs;

namespace ByteCommander;

/// <summary>Швидкі каталоги головного вікна: меню, додавання поточного каталогу, налаштування переліку.</summary>
sealed class BookmarkCommands(Window owner, BookmarkList bookmarks, Func<FilePanel> active, Action<string> navigate,
    Action<string> toast, Action save)
{
    readonly List<IBookmarkStar> stars = [];

    /// <summary>Зірочка в рядку шляху панелі показує й змінює швидкі каталоги.</summary>
    public void Attach(IBookmarkStar star)
    {
        star.IsBookmarked = bookmarks.Contains;
        star.BookmarkToggled += Toggle;
        stars.Add(star);
    }

    public IReadOnlyList<BookmarkEntry> Entries => bookmarks.Entries;

    public void Show(string toggleGesture) =>
        BookmarksMenu.Show(active(), bookmarks, active().CurrentPath, toggleGesture, navigate, Toggle, Edit);

    public void Toggle() => Toggle(active().CurrentPath);

    void Toggle(string path)
    {
        toast((bookmarks.Toggle(path) == BookmarkChange.Removed ? "Прибрано зі швидких каталогів: " : "Додано до швидких каталогів: ") + path);
        Saved();
    }

    public void Edit()
    {
        if (BookmarksDialog.Show(owner, bookmarks.Entries, active().CurrentPath) is not { } changed) return;
        Replace(changed);
    }

    internal void Replace(IEnumerable<BookmarkEntry> changed)
    {
        bookmarks.Replace(changed);
        Saved();
    }

    void Saved()
    {
        save();
        foreach (var star in stars) star.UpdateStar();
    }
}
