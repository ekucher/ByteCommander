using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ByteCommander.Core.Archives;

namespace ByteCommander.Dialogs;

/// <summary>Запит пароля зашифрованого архіву.</summary>
public static class PasswordPrompt
{
    /// <summary>Можна кликати з робочого потоку операції: вікно відкриється в UI-потоці.</summary>
    public static ArchivePasswordAnswer? Ask(string archive, bool retry) =>
        Application.Current.Dispatcher.Invoke(() => Show(Application.Current.MainWindow, archive, retry));

    static ArchivePasswordAnswer? Show(Window? owner, string archive, bool retry)
    {
        var w = new Window
        {
            Title = "Пароль архіву",
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        UiKit.ApplyWindowTheme(w);
        if (owner is { IsVisible: true })
        {
            w.Owner = owner;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Width = 420 };
        root.Children.Add(new TextBlock
        {
            Text = (retry ? "Пароль не підійшов або дані пошкоджені. Спробуйте ще раз.\n\n" : "")
                   + $"Архів «{Path.GetFileName(archive)}» зашифрований. Введіть пароль:",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });
        var box = new PasswordBox();
        root.Children.Add(box);
        var save = new CheckBox { Content = "Запам’ятати на цьому комп’ютері (захист Windows)", Margin = new Thickness(0, 10, 0, 0) };
        root.Children.Add(save);

        ArchivePasswordAnswer? result = null;
        var ok = new Button { Content = "OK", MinWidth = 100, IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        ok.Click += (_, _) =>
        {
            result = new ArchivePasswordAnswer(box.Password, save.IsChecked == true);
            w.Close();
        };
        var cancel = new Button { Content = "Скасувати", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        root.Children.Add(row);

        w.Content = root;
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; w.Close(); } };
        w.Loaded += (_, _) => box.Focus();
        w.ShowDialog();
        return result;
    }
}
