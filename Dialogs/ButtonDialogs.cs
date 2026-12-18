using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.ButtonBars;
using Microsoft.Win32;

namespace ByteCommander.Dialogs;

/// <summary>Вікна панелей кнопок: кнопка, змінні, звіт імпорту.</summary>
public static class ButtonDialogs
{
    /// <returns>Змінена копія кнопки; null — скасовано.</returns>
    public static BarButton? Edit(Window owner, BarButton source, ButtonBarSet set)
    {
        var w = Make(owner, "Кнопка панелі");
        var kind = new ComboBox
        {
            ItemsSource = new[] { "Програма або файл", "Каталог або сервер", "Інша панель", "Роздільник" },
            SelectedIndex = (int)source.Kind,
        };
        var title = new TextBox { Text = source.Title };
        var target = new TextBox { Text = source.Kind == ButtonKind.Bar ? "" : source.Target };
        var bar = new ComboBox
        {
            ItemsSource = set.Bars.Select(b => b.Name).ToList(),
            SelectedIndex = Math.Max(0, set.Bars.FindIndex(b => b.Id == source.Target)),
        };
        var arguments = new TextBox
        {
            Text = source.Arguments,
            ToolTip = "%P — каталог панелі, %N — файл під курсором, %S — виділені, %T — каталог другої панелі",
        };
        var directory = new TextBox { Text = source.WorkingDirectory, ToolTip = "Порожньо — каталог активної панелі" };
        var icon = new TextBox { Text = source.Icon, ToolTip = "Файл або «файл,номер»; порожньо — значок програми" };
        var admin = new CheckBox { Content = "Запускати від адміністратора", IsChecked = source.RunAsAdmin };

        var form = new Grid { Width = 520 };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        FrameworkElement Row(string label, FrameworkElement editor, TextBox? browse = null)
        {
            int row = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, row);
            form.Children.Add(text);
            var cell = editor;
            if (browse != null)
            {
                var dock = new DockPanel();
                var pick = new Button { Content = "…", Width = 34, Margin = new Thickness(6, 0, 0, 0) };
                pick.Click += (_, _) =>
                {
                    var file = new OpenFileDialog { DereferenceLinks = false };
                    if (file.ShowDialog(w) == true) browse.Text = file.FileName;
                };
                DockPanel.SetDock(pick, Dock.Right);
                dock.Children.Add(pick);
                dock.Children.Add(editor);
                cell = dock;
            }
            cell.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, 1);
            form.Children.Add(cell);
            return cell;
        }
        Row("Тип", kind);
        Row("Підпис", title);
        var targetRow = Row("Шлях", target, target);
        var barRow = Row("Панель", bar);
        var argumentsRow = Row("Параметри", arguments);
        var directoryRow = Row("Робочий каталог", directory);
        Row("Значок", icon, icon);
        var adminRow = Row("", admin);

        void UpdateState()
        {
            var k = (ButtonKind)kind.SelectedIndex;
            targetRow.IsEnabled = k is ButtonKind.Launch or ButtonKind.Folder;
            barRow.IsEnabled = k == ButtonKind.Bar;
            argumentsRow.IsEnabled = directoryRow.IsEnabled = adminRow.IsEnabled = k == ButtonKind.Launch;
        }
        kind.SelectionChanged += (_, _) => UpdateState();
        UpdateState();

        BarButton? result = null;
        Buttons(w, form, "Зберегти", () =>
        {
            var k = (ButtonKind)kind.SelectedIndex;
            var value = k switch
            {
                ButtonKind.Bar => bar.SelectedIndex >= 0 ? set.Bars[bar.SelectedIndex].Id : "",
                ButtonKind.Separator => "",
                _ => target.Text.Trim(),
            };
            if (k != ButtonKind.Separator && value.Length == 0)
            {
                Prompts.Error(w, "Вкажіть, що відкриває кнопка.");
                return false;
            }
            result = new BarButton
            {
                Kind = k,
                Title = title.Text.Trim(),
                Target = value,
                Arguments = arguments.Text.Trim(),
                WorkingDirectory = directory.Text.Trim(),
                Icon = icon.Text.Trim(),
                RunAsAdmin = admin.IsChecked == true,
            };
            return true;
        });
        return result;
    }

    /// <summary>Редагування змінних рядками «ІМ’Я=значення».</summary>
    public static Dictionary<string, string>? Variables(Window owner, IReadOnlyDictionary<string, string> variables)
    {
        var w = Make(owner, "Змінні панелей кнопок");
        var box = new TextBox
        {
            Width = 620,
            Height = 300,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = string.Join(Environment.NewLine,
                variables.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => $"{v.Key}={v.Value}")),
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "По одній на рядок: ІМ’Я=значення. У кнопках пишуться як %ІМ’Я%.",
            Margin = new Thickness(0, 0, 0, 8),
        });
        panel.Children.Add(box);
        Dictionary<string, string>? result = null;
        Buttons(w, panel, "Зберегти", () =>
        {
            result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in box.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) result[line[..eq].Trim().Trim('%')] = line[(eq + 1)..].Trim();
            }
            return true;
        }, enterAccepts: false);
        return result;
    }

    public static void Report(Window owner, string title, string text)
    {
        var w = Make(owner, title);
        var box = new TextBox
        {
            Width = 720,
            Height = 380,
            IsReadOnly = true,
            Text = text,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Buttons(w, box, "Закрити", () => true);
    }

    static Window Make(Window owner, string title)
    {
        var w = new Window
        {
            Title = title,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        UiKit.ApplyWindowTheme(w);
        return w;
    }

    static void Buttons(Window w, FrameworkElement body, string accept, Func<bool> accepted, bool enterAccepts = true)
    {
        var ok = new Button { Content = accept, MinWidth = 120, IsDefault = enterAccepts, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        ok.Click += (_, _) => { if (accepted()) w.Close(); };
        var cancel = new Button { Content = "Скасувати", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(body);
        root.Children.Add(row);
        w.Content = root;
        w.ShowDialog();
    }
}
