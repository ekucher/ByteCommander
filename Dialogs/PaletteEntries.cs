using ByteCommander.Core.Navigation;

namespace ByteCommander.Dialogs;

/// <summary>Записи палітри команд для переходу: збережені підключення, швидкі каталоги, потім корені дисків.</summary>
public static class PaletteEntries
{
    public static IEnumerable<PaletteEntry> Navigation(IEnumerable<BookmarkEntry> bookmarks, IEnumerable<string> driveRoots, Action<string> goTo,
        IEnumerable<SavedConnection>? connections = null)
    {
        foreach (var c in connections ?? [])
        {
            var location = c.Location;
            yield return new PaletteEntry("Підключення: " + c.Name, location, c.IsShare ? "\uE8CE" : "\uE968", () => goTo(location));
        }
        foreach (var b in bookmarks)
        {
            var path = b.Path;
            var title = b.Name.Length > 0 ? $"{b.Name} — {path}" : path;
            yield return new PaletteEntry("Перейти: " + title, "швидкий каталог", "\uE734", () => goTo(path));
        }
        foreach (var d in driveRoots)
        {
            var root = d;
            yield return new PaletteEntry("Диск " + root, "", "\uEDA2", () => goTo(root));
        }
    }
}
