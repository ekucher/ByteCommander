using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ByteCommander.Core.Navigation;

namespace ByteCommander.Dialogs;

/// <summary>Меню швидких каталогів біля панелі: переходи (недоступний каталог — вимкнений), групи-підменю, зміна переліку.</summary>
public static class BookmarksMenu
{
    public static void Show(UIElement target, BookmarkList bookmarks, string currentPath, string? toggleGesture,
        Action<string> navigate, Action toggle, Action edit)
    {
        var m = new ContextMenu();
        int n = 1;
        foreach (var (group, entries) in Arrange(bookmarks.Entries))
        {
            if (group.Length == 0)
            {
                m.Items.Add(Item(entries[0], n++, navigate));
                continue;
            }
            var sub = new MenuItem { Header = Numbered(n++, group), Icon = UiKit.Glyph("\uE8B7") };
            int inner = 1;
            foreach (var entry in entries) sub.Items.Add(Item(entry, inner++, navigate));
            m.Items.Add(sub);
        }
        if (m.Items.Count > 0) m.Items.Add(new Separator());
        bool has = bookmarks.Contains(currentPath);
        m.Items.Add(UiKit.MakeMenuItem(has ? "\uE735" : "\uE734",
            has ? "Прибрати поточний каталог" : "Додати поточний каталог", toggleGesture, toggle));
        m.Items.Add(UiKit.MakeMenuItem("\uE713", "Налаштувати…", null, edit));
        m.PlacementTarget = target;
        m.Placement = PlacementMode.Relative;
        m.HorizontalOffset = 60;
        m.VerticalOffset = 80;
        m.IsOpen = true;
    }

    /// <summary>Рядки меню по порядку: каталог без групи — окремо, група — на місці свого першого каталогу.</summary>
    internal static List<(string Group, List<BookmarkEntry> Entries)> Arrange(IEnumerable<BookmarkEntry> entries)
    {
        var rows = new List<(string Group, List<BookmarkEntry> Entries)>();
        var groups = new Dictionary<string, List<BookmarkEntry>>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.Group.Length > 0 && groups.TryGetValue(entry.Group, out var known))
            {
                known.Add(entry);
                continue;
            }
            List<BookmarkEntry> row = [entry];
            if (entry.Group.Length > 0) groups.Add(entry.Group, row);
            rows.Add((entry.Group, row));
        }
        return rows;
    }

    /// <summary>Перші дев’ять рядків вибираються цифрою.</summary>
    static string Numbered(int n, string text) => (n <= 9 ? $"_{n}   " : "     ") + UiKit.EscapeAccess(text);

    static MenuItem Item(BookmarkEntry entry, int n, Action<string> navigate)
    {
        var item = new MenuItem
        {
            Header = Numbered(n, entry.Name.Length > 0 ? entry.Name : entry.Path),
            ToolTip = entry.Name.Length > 0 ? entry.Path : null,
            Icon = UiKit.Glyph("\uE734"),
        };
        ToolTipService.SetShowOnDisabled(item, true);
        item.Click += (_, _) => navigate(entry.Path);
        _ = DisableMissingAsync(item, entry.Path);
        return item;
    }

    /// <summary>Меню вже відкрите; пункт вимикається, коли диск відповість, що каталогу немає. Мережу не питаємо.</summary>
    static async Task DisableMissingAsync(MenuItem item, string path)
    {
        if (Core.Vfs.VfsPath.IsRemote(path) || Drives.IsNetwork(path)) return;
        item.IsEnabled = await Task.Run(() => LocalPaths.DirectoryExists(path) || LocalPaths.InArchive(path));
    }
}
