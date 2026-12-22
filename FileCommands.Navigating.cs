namespace ByteCommander;

// Повільний перехід: доки новий каталог не прочитано, команди над старим списком не виконуються.
sealed partial class FileCommands
{
    /// <summary>Групи команд, які діють на елементи панелі або пишуть у її каталог.</summary>
    static readonly string[] ListGroups = ["file.", "archive.", "clipboard.", "compare.", "select.", "panel.size."];

    static readonly HashSet<string> OnList =
    [
        "nav.enter", "panel.context.menu", "panel.folder.properties", "cmdline.insertname", "explorer.open", "terminal.open", "search.files",
    ];

    /// <summary>Команди, яким потрібна й інша панель: порівняння бере її елементи, решта пише в її каталог.</summary>
    static readonly HashSet<string> OnBothPanels =
        ["compare.files", "compare.folders", "file.copy", "file.move", "archive.pack", "archive.unpack"];

    public const string NavigatingMessage = "Каталог ще відкривається. Esc — скасувати перехід";

    /// <summary>Чи має команда зачекати. Навігація, вкладки, меню дисків, сортування й фільтр працюють і під час переходу.</summary>
    /// <param name="navigating">Чи триває перехід в активній панелі.</param>
    /// <param name="otherNavigating">Те саме для іншої панелі.</param>
    internal static bool WaitsForNavigation(string id, bool navigating, bool otherNavigating) =>
        (navigating && (OnList.Contains(id) || ListGroups.Any(g => id.StartsWith(g, StringComparison.Ordinal))))
        || (otherNavigating && OnBothPanels.Contains(id));

    /// <returns>true — команда над старим списком: замість неї показано пояснення.</returns>
    public bool RefuseWhileNavigating(string id)
    {
        if (!WaitsForNavigation(id, active().IsNavigating, other().IsNavigating)) return false;
        showToast(NavigatingMessage);
        return true;
    }

    /// <summary>Обгортає команди перевіркою <paramref name="refuse"/> в мить виконання.</summary>
    internal static Dictionary<string, Action> GuardNavigation(Dictionary<string, Action> actions, Func<string, bool> refuse)
    {
        foreach (var (id, run) in actions.ToList())
            actions[id] = () => { if (!refuse(id)) run(); };
        return actions;
    }
}
