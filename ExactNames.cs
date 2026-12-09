using System.Windows;
using ByteCommander.Models;
using ByteCommander.Services;

namespace ByteCommander;

/// <summary>
/// Дії для імен із крапкою чи пробілом у кінці (див. <see cref="ExactPath.NeedsExact"/>): Провідник, кошик і
/// контекстне меню Windows прочитали б їх як сусідній об’єкт без цього кінця.
/// </summary>
static class ExactNames
{
    /// <summary>Каталог, у якому лежить <paramref name="path"/>, у вигляді, придатному для побудови нового імені.</summary>
    public static string Parent(string path)
    {
        var parent = Path.GetDirectoryName(path)!;
        return ExactPath.NeedsExact(parent) ? parent : ExactPath.Plain(parent);
    }

    /// <summary>Показати помилку кошика (код <paramref name="rc"/> ≠ 0 і не «скасовано»).</summary>
    public static void RecycleError(Window owner, int rc)
    {
        if (rc == NativeMethods.RecycleUnsupportedName)
            Prompts.Error(owner, "Кошик не працює з іменами, що закінчуються крапкою чи пробілом. Нічого не видалено.\n\n"
                                 + "Видаліть такі об’єкти назавжди (Shift+F8).");
        else
            Prompts.Error(owner, $"Не вдалося видалити (код 0x{rc:X}).");
    }

    /// <summary>true — меню Провідника для цих об’єктів недоступне (про це вже повідомлено).</summary>
    public static bool RefuseShellMenu(Window owner, IEnumerable<FileItem> targets)
    {
        if (!targets.Any(t => ExactPath.NeedsExact(t.FullPath))) return false;
        Prompts.Error(owner, "Контекстне меню Windows недоступне для імен, що закінчуються крапкою чи пробілом.");
        return true;
    }
}
