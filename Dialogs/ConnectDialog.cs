using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Dialogs;

/// <summary>
/// Вибране підключення; <see cref="Password"/> — null, якщо поле порожнє (запитається чи візьметься збережений).
/// <see cref="Connect"/> = false — лише зберегти.
/// </summary>
public sealed record ConnectRequest(ConnectionProfile Profile, string? Password, bool SavePassword, bool Connect = true);

/// <summary>Форма одного підключення: створення й зміна.</summary>
public static class ConnectDialog
{
    /// <param name="source">Чим заповнити форму; null — порожня.</param>
    /// <param name="check">Чому профіль не можна зберегти; null — можна.</param>
    public static ConnectRequest? Show(Window owner, string title, ConnectionProfile? source, Func<ConnectionProfile, string?> check)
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

        var name = new TextBox();
        var protocol = new ComboBox { ItemsSource = new[] { "SFTP (SSH)", "FTPS (FTP з TLS)", "FTP (без шифрування)" }, SelectedIndex = 0 };
        var host = new TextBox();
        var port = new TextBox { Text = "22" };
        var user = new TextBox();
        var auth = new ComboBox { ItemsSource = new[] { "SSH-агент (Bitwarden, ssh-agent)", "Пароль", "Файл ключа" }, SelectedIndex = 0 };
        var key = new TextBox();
        var password = new PasswordBox();
        var save = new CheckBox { Content = "Запам’ятати пароль", ToolTip = "Зберігається в диспетчері облікових даних Windows" };
        var directory = new TextBox { Text = "/" };
        var warning = new TextBlock { Text = "FTP передає пароль і файли відкритим текстом.", TextWrapping = TextWrapping.Wrap };
        warning.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.DangerBrush);

        var form = new Grid { Width = 420 };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        TextBlock Row(string label, FrameworkElement editor)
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
            return text;
        }
        Row("Назва", name);
        Row("Протокол", protocol);
        Row("Сервер", host);
        Row("Порт", port);
        Row("Користувач", user);
        var authLabel = Row("Вхід", auth);
        var keyLabel = Row("Файл ключа", key);
        var passwordLabel = Row("Пароль", password);
        Row("", save);
        Row("Каталог", directory);
        Row("", warning);

        static void Show(bool visible, params FrameworkElement[] elements)
        {
            foreach (var element in elements) element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        bool filling = false;
        void UpdateState()
        {
            bool sftp = protocol.SelectedIndex == 0;
            // Видно лише поля вибраного способу входу.
            var method = sftp ? (RemoteAuth)auth.SelectedIndex : RemoteAuth.Password;
            Show(sftp, authLabel, auth);
            Show(method == RemoteAuth.KeyFile, keyLabel, key);
            Show(method != RemoteAuth.Agent, passwordLabel, password);
            Show(method == RemoteAuth.Password, save);
            passwordLabel.Text = method == RemoteAuth.KeyFile ? "Парольна фраза" : "Пароль";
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

        if (source != null)
        {
            filling = true;
            name.Text = source.Name;
            protocol.SelectedIndex = (int)source.Protocol;
            host.Text = source.Host;
            port.Text = source.Port.ToString(CultureInfo.InvariantCulture);
            user.Text = source.User;
            auth.SelectedIndex = (int)source.Auth;
            key.Text = source.KeyPath;
            directory.Text = source.Directory;
            filling = false;
        }

        ConnectRequest? result = null;
        void Accept(bool connectNow)
        {
            var profile = Read();
            if (check(profile) is { } error)
            {
                Prompts.Error(w, error);
                return;
            }
            bool remember = save.IsChecked == true && save.Visibility == Visibility.Visible;
            result = new ConnectRequest(profile, password.Visibility == Visibility.Visible && password.Password.Length > 0 ? password.Password : null, remember, connectNow);
            w.Close();
        }
        var connect = new Button { Content = "Зберегти й підключитися", MinWidth = 180, IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        connect.Click += (_, _) => Accept(true);
        var store = new Button { Content = "Зберегти", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        store.Click += (_, _) => Accept(false);
        var cancel = new Button { Content = "Скасувати", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var b in new[] { connect, store, cancel }) buttons.Children.Add(b);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(form);
        root.Children.Add(buttons);

        w.Content = root;
        UpdateState();
        w.Loaded += (_, _) => (source == null ? name : host).Focus();
        w.ShowDialog();
        return result;
    }
}
