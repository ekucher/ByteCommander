namespace ByteCommander.Dialogs;

/// <summary>Записи палітри команд для переходу: закладки, потім корені дисків.</summary>
public static class PaletteEntries
{
    public static IEnumerable<PaletteEntry> Navigation(IEnumerable<string> bookmarks, IEnumerable<string> driveRoots, Action<string> goTo)
    {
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
