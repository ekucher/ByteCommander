using System.Windows;
using ByteCommander.Controls;
using ByteCommander.Core.Navigation;
using ByteCommander.Dialogs;

namespace ByteCommander;

/// <summary>Швидкі каталоги головного вікна: меню, додавання поточного каталогу, налаштування переліку.</summary>
sealed class BookmarkCommands(Window owner, BookmarkList bookmarks, Func<FilePanel> active, Action<string> navigate,
    Action<string> toast, Action save)
{
    public IReadOnlyList<BookmarkEntry> Entries => bookmarks.Entries;

    public void Show(string toggleGesture) =>
        BookmarksMenu.Show(active(), bookmarks, active().CurrentPath, toggleGesture, navigate, Toggle, Edit);

    public void Toggle()
    {
        var path = active().CurrentPath;
        toast((bookmarks.Toggle(path) == BookmarkChange.Removed ? "Прибрано зі швидких каталогів: " : "Додано до швидких каталогів: ") + path);
        save();
    }

    public void Edit()
    {
        if (BookmarksDialog.Show(owner, bookmarks.Entries, active().CurrentPath) is not { } changed) return;
        bookmarks.Replace(changed);
        save();
    }
}
