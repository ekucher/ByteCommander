using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ByteCommander.Core.Navigation;
using ByteCommander.Themes;

namespace ByteCommander.Dialogs;

/// <summary>Меню закладок біля панелі: пункти переходу (недоступний каталог — вимкнений) і додавання/прибирання поточного каталогу.</summary>
public static class BookmarksMenu
{
    public static void Show(UIElement target, BookmarkList bookmarks, string currentPath, string? toggleGesture,
        Action<string> navigate, Action toggle)
    {
        var m = new ContextMenu();
        int n = 1;
        foreach (var b in bookmarks.Items)
        {
            var path = b;
            var mi = new MenuItem
            {
                Header = (n <= 9 ? $"_{n}   " : "     ") + UiKit.EscapeAccess(path),
                Icon = UiKit.Glyph("\uE734"),
            };
            mi.Click += (_, _) => navigate(path);
            m.Items.Add(mi);
            _ = DisableMissingAsync(mi, path);
            n++;
        }
        if (bookmarks.Items.Count > 0) m.Items.Add(new Separator());
        bool has = bookmarks.Contains(currentPath);
        m.Items.Add(UiKit.MakeMenuItem(has ? "\uE735" : "\uE734",
            has ? "Прибрати поточний каталог із закладок" : "Додати поточний каталог до закладок", toggleGesture, toggle));
        m.PlacementTarget = target;
        m.Placement = PlacementMode.Relative;
        m.HorizontalOffset = 60;
        m.VerticalOffset = 80;
        m.IsOpen = true;
    }

    /// <summary>Меню вже відкрите; пункт вимикається, коли диск відповість, що каталогу немає. Мережу не питаємо.</summary>
    static async Task DisableMissingAsync(MenuItem item, string path)
    {
        if (Core.Vfs.VfsPath.IsRemote(path) || Drives.IsNetwork(path)) return;
        item.IsEnabled = await Task.Run(() => LocalPaths.DirectoryExists(path) || LocalPaths.InArchive(path));
    }
}
