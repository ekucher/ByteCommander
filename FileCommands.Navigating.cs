namespace ByteCommander;

// Повільний перехід: доки новий каталог не прочитано, команди над старим списком не виконуються.
sealed partial class FileCommands
{
    /// <summary>Групи команд, які діють на елементи панелі або пишуть у її каталог.</summary>
    static readonly string[] ListGroups = ["file.", "archive.", "clipboard.", "compare.", "select.", "panel.size."];

    static readonly HashSet<string> OnList =
        ["nav.enter", "panel.context.menu", "panel.folder.properties", "cmdline.insertname", "explorer.open"];

    /// <summary>Обгортає команди: під час переходу замість дії над старим списком — пояснення. Навігація, вкладки, меню дисків працюють.</summary>
    /// <param name="navigating">Чи триває перехід в активній панелі.</param>
    /// <param name="otherNavigating">Те саме для іншої панелі: порівняння бере елементи обох.</param>
    internal static Dictionary<string, Action> GuardNavigation(Dictionary<string, Action> actions,
        Func<bool> navigating, Func<bool> otherNavigating, Action<string> showToast)
    {
        foreach (var (id, run) in actions.ToList())
        {
            if (!OnList.Contains(id) && !ListGroups.Any(g => id.StartsWith(g, StringComparison.Ordinal))) continue;
            bool both = id.StartsWith("compare.", StringComparison.Ordinal);
            actions[id] = () =>
            {
                if (navigating() || (both && otherNavigating())) showToast("Каталог ще відкривається. Esc — скасувати перехід");
                else run();
            };
        }
        return actions;
    }
}
