using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Dialogs;

/// <summary>Менеджер підключень: список збережених серверів, створення, зміна, копія, видалення.</summary>
public static class ConnectionsDialog
{
    /// <summary>Рядок списку: сервер (SFTP/FTP) або SMB-шара — рівно одне з двох.</summary>
    sealed record Row(ConnectionProfile? Profile, ShareProfile? Share = null)
    {
        public string Name => Profile?.Name ?? Share!.Name;
        public string Protocol => Profile is not { } s ? "SMB"
            : NextcloudAddress.TryRead(s, out _, out _, out _) ? "Nextcloud" : VfsPath.Label(s.Protocol);
        public string Server => Profile is { } p ? $"{p.Host}:{p.Port}" : Share!.Path;
        public string User => Profile?.User ?? Share!.User;
        public string Auth => Profile?.Auth switch
        {
            RemoteAuth.Agent => "SSH-агент",
            RemoteAuth.KeyFile => "файл ключа",
            null when Share!.User.Length == 0 => "Windows",
            _ => "пароль",
        };
    }

    /// <returns>Куди підключитися; null — вікно закрито.</returns>
    public static ConnectRequest? Show(Window owner, ConnectionCatalog catalog)
    {
        var w = new Window
        {
            Title = "Менеджер підключень",
            Owner = owner,
            Width = 980,
            Height = 420,
            MinWidth = 640,
            MinHeight = 300,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        UiKit.ApplyWindowTheme(w);

        var view = new GridView();
        GridViewColumn Column(string header, double width, string property)
        {
            // Довгий текст закінчується «…» і не впирається в сусідню колонку; повністю — у підказці.
            var cell = new FrameworkElementFactory(typeof(TextBlock));
            cell.SetBinding(TextBlock.TextProperty, new Binding(property));
            cell.SetBinding(FrameworkElement.ToolTipProperty, new Binding(property));
            cell.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            cell.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
            var column = new GridViewColumn { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = cell } };
            view.Columns.Add(column);
            return column;
        }
        var nameColumn = Column("Назва", 190, nameof(Row.Name));
        Column("Протокол", 100, nameof(Row.Protocol));
        var serverColumn = Column("Сервер", 220, nameof(Row.Server));
        var userColumn = Column("Користувач", 130, nameof(Row.User));
        Column("Вхід", 90, nameof(Row.Auth));
        var list = new ListView { View = view, SelectionMode = SelectionMode.Single };
        var empty = new TextBlock
        {
            Text = "Збережених підключень ще немає. Натисніть «Нове…».",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        empty.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextDimBrush);

        ConnectRequest? chosen = null;
        Row? Selected() => list.SelectedItem as Row;

        var connect = new Button { Content = "Підключитися", IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        var add = new Button { Content = "Нове…" };
        var change = new Button { Content = "Змінити…" };
        var copy = new Button { Content = "Копія…" };
        var remove = new Button { Content = "Видалити" };
        var close = new Button { Content = "Закрити", IsCancel = true };

        void UpdateState() => connect.IsEnabled = change.IsEnabled = copy.IsEnabled = remove.IsEnabled = Selected() != null;

        void Refill(string? select = null)
        {
            var rows = catalog.Items.Select(p => new Row(p))
                .Concat(catalog.Shares?.Items.Select(s => new Row(null, s)) ?? [])
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            list.ItemsSource = rows;
            list.SelectedItem = rows.FirstOrDefault(r => r.Name == select) ?? rows.FirstOrDefault();
            empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateState();
        }

        // Зміни в списку зберігаються одразу; помилка сховища паролів не повинна закривати застосунок.
        void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                Prompts.Error(w, ex.Message);
            }
        }

        void Edit(string title, Row? source, Row? original)
        {
            var request = ConnectDialog.Show(w, title, source?.Profile, p => catalog.Check(original?.Profile, p),
                source?.Share, s => catalog.Shares!.Check(original?.Share, s),
                // Зміна наявного запису не перетворює сервер на шару й навпаки.
                original == null ? null : original.Share != null, catalog.CertificateTrustFile);
            if (request == null) return;
            var password = request.SavePassword ? request.Password : null;
            Guard(() =>
            {
                if (request.Share is { } share)
                {
                    catalog.Shares!.Save(original?.Share, share, password);
                    if (password == null && request.Password != null) catalog.Shares.UseOnce(share, request.Password);
                }
                // «Зберегти й підключитися» запам’ятовує пароль сервера лише після вдалого входу.
                else catalog.Save(original?.Profile, request.Profile!, request.Connect ? null : password);
            });
            if (request.Connect)
            {
                chosen = request;
                w.Close();
            }
            else Refill(request.Share?.Name ?? request.Profile!.Name);
        }

        void ConnectSelected()
        {
            if (Selected() is not { } row) return;
            chosen = new ConnectRequest(row.Profile, null, false, Share: row.Share);
            w.Close();
        }

        void RemoveSelected()
        {
            if (Selected() is not { } row) return;
            if (!Prompts.Confirm(w, "Видалити підключення", $"Видалити «{row.Name}» разом зі збереженим паролем?", "Видалити")) return;
            Guard(() =>
            {
                if (row.Share is { } share) catalog.Shares!.Remove(share);
                else catalog.Remove(row.Profile!);
            });
            Refill();
        }

        connect.Click += (_, _) => ConnectSelected();
        add.Click += (_, _) => Edit("Нове підключення", null, null);
        change.Click += (_, _) => { if (Selected() is { } row) Edit("Змінити підключення", row, row); };
        copy.Click += (_, _) => { if (Selected() is { } row) Edit("Копія підключення", CopyOf(row), null); };
        remove.Click += (_, _) => RemoveSelected();
        list.SelectionChanged += (_, _) => UpdateState();
        // Вільну ширину ділять назва, сервер і користувач.
        list.SizeChanged += (_, _) =>
        {
            double free = list.ActualWidth - 100 - 90 - 30;
            if (free <= 0) return;
            nameColumn.Width = free * 0.34;
            serverColumn.Width = free * 0.42;
            userColumn.Width = free * 0.24;
        };
        list.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListViewItem) ConnectSelected();
        };
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Delete) return;
            e.Handled = true;
            RemoveSelected();
        };

        var side = new StackPanel { Width = 140, Margin = new Thickness(14, 0, 0, 0) };
        foreach (var b in new[] { connect, add, change, copy, remove, close })
        {
            b.Margin = new Thickness(0, 0, 0, 8);
            side.Children.Add(b);
        }
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(side, Dock.Right);
        root.Children.Add(side);
        var body = new Grid();
        body.Children.Add(list);
        body.Children.Add(empty);
        root.Children.Add(body);
        w.Content = root;

        Refill();
        w.Loaded += (_, _) =>
        {
            if (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) is ListViewItem item) item.Focus();
            else add.Focus();
        };
        w.ShowDialog();
        return chosen;
    }

    static Row CopyOf(Row row) => row.Share is { } s
        ? new Row(null, new ShareProfile { Name = s.Name + " (копія)", Path = s.Path, User = s.User })
        : new Row(CopyOf(row.Profile!));

    static ConnectionProfile CopyOf(ConnectionProfile p) => new()
    {
        Name = p.Name + " (копія)",
        Protocol = p.Protocol,
        Host = p.Host,
        Port = p.Port,
        User = p.User,
        Auth = p.Auth,
        KeyPath = p.KeyPath,
        Directory = p.Directory,
    };
}
