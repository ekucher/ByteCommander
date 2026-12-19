namespace ByteCommander.Dialogs;

/// <summary>Записи палітри команд для переходу: збережені підключення, закладки, потім корені дисків.</summary>
public static class PaletteEntries
{
    public static IEnumerable<PaletteEntry> Navigation(IEnumerable<string> bookmarks, IEnumerable<string> driveRoots, Action<string> goTo,
        IEnumerable<SavedConnection>? connections = null)
    {
        foreach (var c in connections ?? [])
        {
            var location = c.Location;
            yield return new PaletteEntry("Підключення: " + c.Name, location, c.IsShare ? "\uE8CE" : "\uE968", () => goTo(location));
        }
        foreach (var b in bookmarks)
        {
            var path = b;
            yield return new PaletteEntry("Перейти: " + path, "закладка", "\uE734", () => goTo(path));
        }
        foreach (var d in driveRoots)
        {
            var root = d;
            yield return new PaletteEntry("Диск " + root, "", "\uEDA2", () => goTo(root));
        }
    }
}
