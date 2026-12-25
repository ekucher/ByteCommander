using System.Windows;
using System.Windows.Threading;

namespace ByteCommander.Dialogs;

/// <summary>Вікно, яке може мати незбережені зміни.</summary>
interface IUnsavedWindow
{
    bool HasUnsavedChanges { get; }

    /// <summary>Користувач уже відповів «зберегти» чи «не зберігати», і вікно закривається: вдруге не питати.</summary>
    bool CloseConfirmed { get; set; }

    /// <summary>Запитання про це вікно вже на екрані: другого не показувати, а закриття скасувати.</summary>
    bool Asking { get; set; }

    /// <summary>Запитати про зміни (і зберегти, якщо вибрано). false — «Скасувати» або зберегти не вдалося.</summary>
    bool ConfirmClose();
}

/// <summary>
/// Перевірка незбережених змін перед закриттям вікна разом з усіма, що йому належать. WPF ігнорує e.Cancel
/// вікон із власником (а часто й не викликає їхній Closing), тож питати треба з Closing самого власника.
/// </summary>
static class CloseGuard
{
    /// <summary>Чи можна закрити вікно й усі дочірні на будь-якій глибині.</summary>
    public static bool MayClose(Window window) => MayCloseAll([window]);

    public static bool MayCloseAll(IEnumerable<Window> windows)
    {
        var roots = windows.ToList();
        // Повторне Closing чи кінець сеансу, поки користувач ще не відповів.
        if (roots.SelectMany(Tree).Any(w => w is IUnsavedWindow { Asking: true })) return false;
        var confirmed = new List<IUnsavedWindow>();
        if (roots.All(w => Ask(w, confirmed))) return true;
        // Усе лишається відкритим, тож «не зберігати» вже нічого не означає: наступного разу питати знову.
        foreach (var w in confirmed) w.CloseConfirmed = false;
        return false;
    }

    static bool Ask(Window window, List<IUnsavedWindow> confirmed)
    {
        if (!window.OwnedWindows.Cast<Window>().ToList().All(child => Ask(child, confirmed))) return false;
        if (window is not IUnsavedWindow { HasUnsavedChanges: true, CloseConfirmed: false } unsaved) return true;
        Reveal(window);
        unsaved.Asking = true;
        try
        {
            if (!unsaved.ConfirmClose()) return false;
        }
        finally
        {
            unsaved.Asking = false;
        }
        unsaved.CloseConfirmed = true;
        confirmed.Add(unsaved);
        return true;
    }

    static IEnumerable<Window> Tree(Window window) =>
        window.OwnedWindows.Cast<Window>().SelectMany(Tree).Prepend(window);

    /// <summary>Показує вікно й усіх його власників: згорнуте будь-яке з них сховало б і запитання.</summary>
    static void Reveal(Window window)
    {
        if (window.Owner is { } owner) Reveal(owner);
        if (window.WindowState == WindowState.Minimized)
        {
            // Повертає й розгорнутий стан. Повідомлення лише ставиться в чергу, тож дочекатися його до запитання.
            SystemCommands.RestoreWindow(window);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        }
        window.Activate();
    }
}
