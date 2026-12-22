using System.Collections.ObjectModel;
using ByteCommander.Models;

namespace ByteCommander.Controls;

// Сервери: стан з’єднання в панелі.
public partial class FilePanel
{
    /// <summary>У меню дисків вибрано «Підключитися до сервера».</summary>
    public event Action<FilePanel>? ConnectRequested;

    void IPanelNavigationHost.ShowStatus(string message, bool clear)
    {
        if (clear)
        {
            // Зміни в попередньому каталозі порожньої панелі вже не стосуються.
            watcher.Dispose();
            refreshTimer.Stop();
            dragItem = null;
            // Рядок у фокусі зараз зникне: фокус має лишитися в панелі.
            if (List.IsKeyboardFocusWithin) List.Focus();
            sizes.Cancel();
            Filter.Reset();
            view.SetFilter("");
            ClearQuickSearch();
            allItems = new List<FileItem>();
            view.SetItems(allItems);
            items = new ObservableCollection<FileItem>();
            List.ItemsSource = items;
            PathBar.Update();
            PathChanged?.Invoke(this, EventArgs.Empty);
        }
        if (message.Length == 0) UpdateStatus();
        else (StatusLeft.Text, StatusRight.Text) = (message, "");
    }
}
