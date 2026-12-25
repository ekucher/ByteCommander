using System.Windows;

namespace ByteCommander.Dialogs;

// Незбережені зміни перед закриттям: той самий клас, окремий файл (див. Dialogs/ViewerWindow.cs).
public sealed partial class ViewerWindow : IUnsavedWindow
{
    bool IUnsavedWindow.HasUnsavedChanges => doc.Dirty;

    bool IUnsavedWindow.CloseConfirmed { get; set; }

    bool IUnsavedWindow.Asking { get; set; }

    bool IUnsavedWindow.ConfirmClose()
    {
        int r = Prompts.Ask(this, "Незбережені зміни", $"Зберегти зміни у «{Path.GetFileName(doc.Path)}»?",
            new[] { "Зберегти", "Не зберігати", "Скасувати" }, 0, 2);
        return r == 1 || (r == 0 && Save());
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!CloseGuard.MayClose(this)) e.Cancel = true;
    }
}
