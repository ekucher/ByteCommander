using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ByteCommander.Core.Navigation;
using Microsoft.Win32;

namespace ByteCommander.Dialogs;

/// <summary>Налаштування меню швидких каталогів: назви, групи, порядок. Зміни діють лише після «Зберегти».</summary>
public static class BookmarksDialog
{
    /// <param name="suggested">Шлях, який підставляє «Додати…», якщо його ще немає в переліку.</param>
    /// <returns>Новий перелік; null — скасовано.</returns>
    public static List<BookmarkEntry>? Show(Window owner, IEnumerable<BookmarkEntry> entries, string suggested)
    {
        var w = Make(owner, "Швидкі каталоги");
        w.Width = 860;
        w.Height = 440;
        w.MinWidth = 560;
        w.MinHeight = 380;

        var rows = new ObservableCollection<BookmarkEntry>(entries);
        var view = new GridView();
        GridViewColumn Column(string header, string property)
        {
            var cell = new FrameworkElementFactory(typeof(TextBlock));
            cell.SetBinding(TextBlock.TextProperty, new Binding(property));
            cell.SetBinding(FrameworkElement.ToolTipProperty, new Binding(property));
            cell.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            cell.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
            var column = new GridViewColumn { Header = header, Width = 160, CellTemplate = new DataTemplate { VisualTree = cell } };
            view.Columns.Add(column);
            return column;
        }
        var name = Column("Назва", nameof(BookmarkEntry.Name));
        var path = Column("Каталог", nameof(BookmarkEntry.Path));
        var group = Column("Група", nameof(BookmarkEntry.Group));
        var list = new ListView { View = view, SelectionMode = SelectionMode.Single, ItemsSource = rows };
        list.SizeChanged += (_, _) =>
        {
            double free = list.ActualWidth - 30;
            if (free <= 0) return;
            name.Width = free * 0.28;
            path.Width = free * 0.52;
            group.Width = free * 0.20;
        };
        var empty = new TextBlock
        {
            Text = "Швидких каталогів ще немає. Натисніть «Додати…».",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        empty.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);

        var save = new Button { Content = "Зберегти", IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        var add = new Button { Content = "Додати…" };
        var change = new Button { Content = "Змінити…" };
        var remove = new Button { Content = "Видалити" };
        var up = new Button { Content = "Вгору", ToolTip = "Alt+↑" };
        var down = new Button { Content = "Вниз", ToolTip = "Alt+↓" };
        var cancel = new Button { Content = "Скасувати", IsCancel = true };

        void UpdateState()
        {
            int at = list.SelectedIndex;
            change.IsEnabled = remove.IsEnabled = at >= 0;
            up.IsEnabled = at > 0;
            down.IsEnabled = at >= 0 && at < rows.Count - 1;
            empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Фокус лишається на рядку, інакше після зміни переліку стрілки й Delete перестали б діяти.
        void Select(int index)
        {
            list.SelectedIndex = Math.Min(index, rows.Count - 1);
            UpdateState();
            if (list.SelectedItem == null) return;
            list.ScrollIntoView(list.SelectedItem);
            list.UpdateLayout();
            (list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as ListViewItem)?.Focus();
        }

        void Edit(int at)
        {
            var source = at >= 0 ? rows[at]
                : new BookmarkEntry(rows.Any(r => Same(r.Path, suggested)) ? "" : suggested);
            var others = rows.Where((_, i) => i != at).ToList();
            if (EditEntry(w, at >= 0 ? "Змінити каталог" : "Новий швидкий каталог", source, others) is not { } edited) return;
            if (at >= 0) rows[at] = edited;
            else rows.Add(edited);
            Select(at >= 0 ? at : rows.Count - 1);
        }

        void Remove()
        {
            int at = list.SelectedIndex;
            if (at < 0) return;
            rows.RemoveAt(at);
            Select(at);
        }

        void Move(int step)
        {
            int at = list.SelectedIndex, to = at + step;
            if (at < 0 || to < 0 || to >= rows.Count) return;
            rows.Move(at, to);
            Select(to);
        }

        List<BookmarkEntry>? result = null;
        save.Click += (_, _) => { result = [.. rows]; w.Close(); };
        add.Click += (_, _) => Edit(-1);
        change.Click += (_, _) => Edit(list.SelectedIndex);
        remove.Click += (_, _) => Remove();
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        list.SelectionChanged += (_, _) => UpdateState();
        list.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListViewItem) Edit(list.SelectedIndex);
        };
        list.PreviewKeyDown += (_, e) =>
        {
            // З Alt справжня клавіша приходить у SystemKey.
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            Action? run = (key, Keyboard.Modifiers) switch
            {
                (Key.Delete, ModifierKeys.None) => Remove,
                (Key.Up, ModifierKeys.Alt) => () => Move(-1),
                (Key.Down, ModifierKeys.Alt) => () => Move(1),
                _ => null,
            };
            if (run == null) return;
            e.Handled = true;
            run();
        };

        var side = new StackPanel { Width = 140, Margin = new Thickness(14, 0, 0, 0) };
        foreach (var b in new[] { save, add, change, remove, up, down, cancel })
        {
            b.Margin = new Thickness(0, 0, 0, 8);
            side.Children.Add(b);
        }
        var body = new Grid();
        body.Children.Add(list);
        body.Children.Add(empty);
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(side, Dock.Right);
        root.Children.Add(side);
        root.Children.Add(body);
        w.Content = root;
        w.Loaded += (_, _) =>
        {
            if (rows.Count > 0) Select(0);
            else add.Focus();
        };
        UpdateState();
        w.ShowDialog();
        return result;
    }

    static BookmarkEntry? EditEntry(Window owner, string title, BookmarkEntry source, List<BookmarkEntry> others)
    {
        var w = Make(owner, title);
        w.ResizeMode = ResizeMode.NoResize;
        w.SizeToContent = SizeToContent.WidthAndHeight;

        var path = new TextBox { Text = source.Path };
        var name = new TextBox { Text = source.Name, ToolTip = "Порожньо — у меню буде шлях" };
        var group = new TextBox { Text = source.Group, ToolTip = "Каталоги однієї групи — в окремому підменю; порожньо — без групи" };
        var browse = new Button { Content = "…", Width = 34, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Вибрати каталог" };
        browse.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "Швидкий каталог" };
            if (picker.ShowDialog(w) == true) path.Text = picker.FolderName;
        };
        var groups = others.Select(o => o.Group).Where(g => g.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        var pick = new Button { Content = "▾", Width = 34, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Наявні групи", IsEnabled = groups.Count > 0 };
        pick.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = pick };
            foreach (var g in groups)
            {
                var item = new MenuItem { Header = UiKit.EscapeAccess(g) };
                item.Click += (_, _) => group.Text = g;
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };

        var form = new Grid { Width = 560 };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(string label, TextBox editor, Button? button)
        {
            int row = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var cell = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            if (button != null)
            {
                DockPanel.SetDock(button, Dock.Right);
                cell.Children.Add(button);
            }
            cell.Children.Add(editor);
            Grid.SetRow(text, row);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, 1);
            form.Children.Add(text);
            form.Children.Add(cell);
        }
        Row("Каталог", path, browse);
        Row("Назва", name, null);
        Row("Група", group, pick);

        BookmarkEntry? result = null;
        var ok = new Button { Content = "OK", MinWidth = 100, IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        ok.Click += (_, _) =>
        {
            // «Копіювати як шлях» у Провіднику бере шлях у лапки.
            var entry = new BookmarkEntry(path.Text.Trim().Trim('"').Trim(), name.Text.Trim(), group.Text.Trim());
            if (Problem(entry, others) is { } problem)
            {
                Prompts.Error(w, problem);
                return;
            }
            result = entry;
            w.Close();
        };
        var cancel = new Button { Content = "Скасувати", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(form);
        root.Children.Add(buttons);
        w.Content = root;
        w.Loaded += (_, _) =>
        {
            var first = path.Text.Length == 0 ? path : name;
            first.Focus();
            first.SelectAll();
        };
        w.ShowDialog();
        return result;
    }

    /// <summary>Чому запис не можна зберегти; null — можна.</summary>
    internal static string? Problem(BookmarkEntry entry, IEnumerable<BookmarkEntry> others) =>
        entry.Path.Length == 0 ? "Вкажіть каталог."
        : others.Any(o => Same(o.Path, entry.Path)) ? "Цей каталог уже є в переліку."
        : null;

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static Window Make(Window owner, string title)
    {
        var w = new Window
        {
            Title = title,
            Owner = owner,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        UiKit.ApplyWindowTheme(w);
        return w;
    }
}
