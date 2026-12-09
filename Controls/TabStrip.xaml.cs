using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ByteCommander.Models;

namespace ByteCommander.Controls;

/// <summary>
/// Смуга вкладок панелі: лише відображення й жести користувача. Стан вкладок (<see cref="PanelTab"/>)
/// належить панелі; смуга повідомляє про наміри подіями й не знає ні про диск, ні про <see cref="FilePanel"/>.
/// </summary>
public partial class TabStrip : UserControl
{
    /// <summary>Кнопка «нова вкладка».</summary>
    public event Action? NewTabRequested;
    /// <summary>Клік лівою кнопкою по вкладці (панель сама вирішує, чи вона вже активна).</summary>
    public event Action<PanelTab>? TabClicked;
    /// <summary>Закриття вкладки: кнопка «×» або середня кнопка миші.</summary>
    public event Action<PanelTab>? TabCloseRequested;

    public TabStrip() => InitializeComponent();

    /// <summary>Колекція вкладок, що відображається.</summary>
    public void SetTabs(ObservableCollection<PanelTab> tabs) => TabsList.ItemsSource = tabs;

    void NewTab_Click(object sender, RoutedEventArgs e) => NewTabRequested?.Invoke();

    void Tab_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PanelTab t) return;
        TabClicked?.Invoke(t);
        e.Handled = true;
    }

    void Tab_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && (sender as FrameworkElement)?.DataContext is PanelTab t)
        {
            TabCloseRequested?.Invoke(t);
            e.Handled = true;
        }
    }

    void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PanelTab t) TabCloseRequested?.Invoke(t);
    }
}
