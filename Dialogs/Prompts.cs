using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ByteCommander.Dialogs;

/// <summary>Прості модальні діалоги у темному стилі.</summary>
public static class Prompts
{
    static Window Make(Window? owner, string title)
    {
        owner ??= Application.Current?.MainWindow;
        var w = new Window
        {
            Title = title,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        UiKit.ApplyWindowTheme(w);
        if (owner != null && owner.IsVisible)
        {
            w.Owner = owner;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            // Немає вікна-власника (напр. помилка в режимі --view) — діалог має бути видно на панелі задач.
            w.ShowInTaskbar = true;
            w.Topmost = true;
        }
        return w;
    }

    static WrapPanel ButtonRow(Window w, string[] labels, int def, Action<int> onClick, out Button? defaultButton)
    {
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        defaultButton = null;
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            var b = new Button { Content = labels[i], MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsDefault = i == def };
            if (i == def)
            {
                b.Style = UiKit.Resource<Style>(StyleKeys.AccentButton);
                defaultButton = b;
            }
            b.Click += (_, _) => { onClick(idx); w.Close(); };
            row.Children.Add(b);
        }
        return row;
    }

    /// <param name="extra">Додаткові параметри під полем введення.</param>
    public static string? Input(Window? owner, string title, string prompt, string initial, bool selectStem = false, FrameworkElement? extra = null)
    {
        var w = Make(owner, title);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 580, Margin = new Thickness(0, 0, 0, 10) });
        var tb = new TextBox { Text = initial, Width = 580 };
        root.Children.Add(tb);
        if (extra != null)
        {
            extra.Margin = new Thickness(0, 14, 0, 0);
            root.Children.Add(extra);
        }
        string? result = null;
        root.Children.Add(ButtonRow(w, new[] { "OK", "Скасувати" }, 0, i => { if (i == 0) result = tb.Text; }, out _));
        w.Content = root;
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; w.Close(); } };
        w.Loaded += (_, _) =>
        {
            tb.Focus();
            int dot = initial.LastIndexOf('.');
            if (selectStem && dot > 0) tb.Select(0, dot);
            else tb.SelectAll();
        };
        w.ShowDialog();
        return result;
    }

    /// <param name="extra">Додатковий елемент під текстом, напр. прапорець.</param>
    /// <returns>Індекс натиснутої кнопки або <paramref name="cancel"/> при Esc / закритті.</returns>
    public static int Ask(Window? owner, string title, string message, string[] buttons, int def = 0, int cancel = -1, FrameworkElement? extra = null)
    {
        var w = Make(owner, title);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18), MinWidth = 380 };
        root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 680 });
        if (extra != null) root.Children.Add(extra);
        int result = cancel;
        root.Children.Add(ButtonRow(w, buttons, def, i => result = i, out var defButton));
        w.Content = root;
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; result = cancel; w.Close(); } };
        w.Loaded += (_, _) => defButton?.Focus();
        w.ShowDialog();
        return result;
    }

    public static void Error(Window? owner, string message) => Ask(owner, "Помилка", message, new[] { "OK" }, 0, 0);

    /// <param name="dangerous">
    /// Незворотна чи небезпечна дія: типова кнопка — «Скасувати», тож випадковий Enter нічого не видалить і не запустить.
    /// </param>
    public static bool Confirm(Window? owner, string title, string message, string yes, bool dangerous = false) =>
        Ask(owner, title, message, new[] { yes, "Скасувати" }, dangerous ? 1 : 0, 1) == 0;
}
