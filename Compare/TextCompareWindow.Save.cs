using System.Windows;
using ByteCommander.Services;

namespace ByteCommander.Compare;

// Збереження змінених сторін: той самий клас, окремий файл (див. Compare/TextCompareWindow.xaml.cs).
public partial class TextCompareWindow : IUnsavedWindow
{
    bool IUnsavedWindow.HasUnsavedChanges => left.Dirty || right.Dirty;

    bool IUnsavedWindow.CloseConfirmed { get; set; }

    bool IUnsavedWindow.Asking { get; set; }

    bool IUnsavedWindow.ConfirmClose() => ConfirmDiscard();

    bool SaveAll()
    {
        var dirty = new[] { left, right }.Where(s => s.Dirty).ToList();
        var outcome = TextSaveDialogs.Run(this, dirty.Select(s => s.Pending()).ToList());
        // Записані файли йдуть у тому самому порядку, що й змінені сторони.
        for (int i = 0; i < outcome.Saved.Count; i++) dirty[i].MarkSaved(outcome.Saved[i]);
        UpdateHeaders();
        UpdateStatus();

        if (outcome.Error != null)
        {
            var done = outcome.Saved.Count > 0 ? "\n\nУже збережено: " + string.Join(", ", outcome.Saved.Select(s => s.Path)) : "";
            Prompts.Error(this, $"Не вдалося зберегти «{outcome.FailedPath}»:\n{outcome.Error}{done}");
            StatusText.Text = outcome.Saved.Count > 0 ? "Збережено лише один файл із двох." : "Не збережено.";
            return false;
        }
        if (outcome.Canceled)
        {
            StatusText.Text = "Збереження скасовано — жоден файл не змінено.";
            return false;
        }
        StatusText.Text = $"Збережено о {DateTime.Now:HH:mm:ss}";
        return true;
    }
}
