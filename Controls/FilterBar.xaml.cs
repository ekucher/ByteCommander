using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ByteCommander.Controls;

/// <summary>
/// Рядок фільтра панелі (Ctrl+F): введення й клавіші. Сам фільтр застосовує панель (<c>PanelView</c>);
/// рядок лише повідомляє про зміну тексту й про наміри закрити або повернути фокус у список.
/// </summary>
public partial class FilterBar : UserControl
{
    bool suppressChanged;

    /// <summary>Змінився текст (з обрізаними пробілами); не викликається при <see cref="Reset"/>.</summary>
    public event Action<string>? FilterChanged;
    /// <summary>Esc у полі введення.</summary>
    public event Action? CloseRequested;
    /// <summary>Стрілка вниз або Enter у полі введення.</summary>
    public event Action? FocusListRequested;

    public FilterBar() => InitializeComponent();

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Show()
    {
        Visibility = Visibility.Visible;
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    /// <summary>Очищає текст без події й ховає рядок.</summary>
    /// <param name="keepOpen">Не ховати: користувач саме вводить фільтр.</param>
    public void Reset(bool keepOpen = false)
    {
        suppressChanged = true;
        FilterBox.Text = "";
        suppressChanged = false;
        if (!keepOpen) Visibility = Visibility.Collapsed;
    }

    void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (suppressChanged) return;
        FilterChanged?.Invoke(FilterBox.Text.Trim());
    }

    void FilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key is Key.Down or Key.Enter)
        {
            FocusListRequested?.Invoke();
            e.Handled = true;
        }
    }
}
