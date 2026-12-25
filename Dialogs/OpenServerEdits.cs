using System.Windows;

namespace ByteCommander.Dialogs;

/// <summary>
/// Відкриті редактори файлів із сервера, зміни з яких ще не завантажені. Поки такі є, не можна ні закрити
/// головне вікно, ні завершити сеанс Windows.
/// </summary>
public sealed class OpenServerEdits
{
    int count;

    public void Opened() => count++;

    public void Closed() => count--;

    /// <returns>true — виходити не можна: є незбережені на сервер зміни (про це вже повідомлено).</returns>
    public bool RefuseExit(Window? owner)
    {
        if (count == 0) return false;
        Prompts.Error(owner, "Спершу закрийте редактори файлів із сервера, щоб зміни встигли завантажитися.");
        return true;
    }
}
