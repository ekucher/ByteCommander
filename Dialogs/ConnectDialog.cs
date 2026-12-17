using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Dialogs;

/// <summary>Вибране підключення; <see cref="Password"/> — null, якщо поле порожнє (запитається чи візьметься збережений).</summary>
public sealed record ConnectRequest(ConnectionProfile Profile, string? Password, bool SavePassword);

/// <summary>Вікно «Підключитися до сервера»: збережені підключення й параметри нового.</summary>
public static class ConnectDialog
{
    /// <param name="saved">Список профілів; «Зберегти» й «Прибрати» змінюють його, <paramref name="changed"/> записує.</param>
    public static ConnectRequest? Show(Window owner, IList<ConnectionProfile> saved, Action changed)
    {
        var w = new Window
        {
            Title = "Підключення до сервера",
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        UiKit.ApplyWindowTheme(w);

        var list = new ListBox { Width = 200, Height = 330, Margin = new Thickness(0, 0, 16, 0) };
        var name = new TextBox();
        var protocol = new ComboBox { ItemsSource = new[] { "SFTP (SSH)", "FTPS (FTP з TLS)", "FTP (без шифрування)" }, SelectedIndex = 0 };
        var host = new TextBox();
        var port = new TextBox { Text = "22" };
        var user = new TextBox();
        var auth = new ComboBox { ItemsSource = new[] { "SSH-агент (Bitwarden, ssh-agent)", "Пароль", "Файл ключа" }, SelectedIndex = 0 };
        var key = new TextBox();
        var password = new PasswordBox();
        var save = new CheckBox { Content = "Запам’ятати пароль (диспетчер облікових даних Windows)" };
        var directory = new TextBox { Text = "/" };
        var warning = new TextBlock { Text = "FTP передає пароль і файли відкритим текстом.", TextWrapping = TextWrapping.Wrap };
        warning.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.DangerBrush);

        var form = new Grid { Width = 420 };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(string label, FrameworkElement editor)
        {
            int row = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, row);
            form.Children.Add(text);
            editor.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(editor, row);
            Grid.SetColumn(editor, 1);
            form.Children.Add(editor);
        }
        Row("Назва", name);
        Row("Протокол", protocol);
        Row("Сервер", host);
        Row("Порт", port);
        Row("Користувач", user);
        Row("Вхід", auth);
        Row("Файл ключа", key);
        Row("Пароль / фраза", password);
        Row("", save);
        Row("Каталог", directory);
        Row("", warning);

        bool filling = false;
        void UpdateState()
        {
            bool sftp = protocol.SelectedIndex == 0;
            auth.IsEnabled = sftp;
            key.IsEnabled = sftp && auth.SelectedIndex == 2;
            password.IsEnabled = !sftp || auth.SelectedIndex != 0;
            save.IsEnabled = !sftp || auth.SelectedIndex == 1;
            warning.Visibility = protocol.SelectedIndex == 2 ? Visibility.Visible : Visibility.Hidden;
        }
        protocol.SelectionChanged += (_, _) =>
        {
            if (!filling)
            {
                port.Text = protocol.SelectedIndex == 0 ? "22" : "21";
                if (protocol.SelectedIndex != 0) auth.SelectedIndex = 1;
            }
            UpdateState();
        };
        auth.SelectionChanged += (_, _) => UpdateState();

        ConnectionProfile Read() => new()
        {
            Name = name.Text.Trim(),
            Protocol = (RemoteProtocol)protocol.SelectedIndex,
            Host = host.Text.Trim(),
            Port = int.TryParse(port.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : 0,
            User = user.Text.Trim(),
            Auth = protocol.SelectedIndex == 0 ? (RemoteAuth)auth.SelectedIndex : RemoteAuth.Password,
            KeyPath = key.Text.Trim().Trim('"'),
            Directory = directory.Text.Trim().Length == 0 ? "/" : directory.Text.Trim(),
        };

        void Refill()
        {
            list.Items.Clear();
            foreach (var profile in saved) list.Items.Add(new ListBoxItem { Content = profile.Name, Tag = profile });
        }
        Refill();
        list.SelectionChanged += (_, _) =>
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is not ConnectionProfile s) return;
            filling = true;
            name.Text = s.Name;
            protocol.SelectedIndex = (int)s.Protocol;
            host.Text = s.Host;
            port.Text = s.Port.ToString(CultureInfo.InvariantCulture);
            user.Text = s.User;
            auth.SelectedIndex = (int)s.Auth;
            key.Text = s.KeyPath;
            directory.Text = s.Directory;
            password.Clear();
            filling = false;
            UpdateState();
        };

        bool Valid(ConnectionProfile profile)
        {
            try
            {
                profile.ToPath();
                if (profile.Auth == RemoteAuth.KeyFile && profile.KeyPath.Length == 0) throw new FormatException("Вкажіть файл ключа.");
                return true;
            }
            catch (FormatException ex)
            {
                Prompts.Error(w, ex.Message);
                return false;
            }
        }

        ConnectRequest? result = null;
        var connect = new Button { Content = "Підключитися", MinWidth = 120, IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        connect.Click += (_, _) =>
        {
            var profile = Read();
            if (!Valid(profile)) return;
            result = new ConnectRequest(profile, password.Password.Length > 0 ? password.Password : null, save.IsChecked == true && save.IsEnabled);
            w.Close();
        };
        var store = new Button { Content = "Зберегти", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        store.Click += (_, _) =>
        {
            var profile = Read();
            if (!Valid(profile)) return;
            if (profile.Name.Length == 0) profile.Name = profile.ToPath().Endpoint;
            var old = saved.FirstOrDefault(s => s.Name == profile.Name);
            if (old != null) saved[saved.IndexOf(old)] = profile;
            else saved.Add(profile);
            changed();
            Refill();
        };
        var remove = new Button { Content = "Прибрати", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        remove.Click += (_, _) =>
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is not ConnectionProfile s) return;
            saved.Remove(s);
            changed();
            Refill();
        };
        var cancel = new Button { Content = "Скасувати", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var b in new[] { connect, store, remove, cancel }) buttons.Children.Add(b);
        var columns = new StackPanel { Orientation = Orientation.Horizontal };
        columns.Children.Add(list);
        columns.Children.Add(form);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(columns);
        root.Children.Add(buttons);

        w.Content = root;
        UpdateState();
        w.Loaded += (_, _) => host.Focus();
        w.ShowDialog();
        return result;
    }
}
