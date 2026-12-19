using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Dialogs;

/// <summary>
/// Вибране підключення; <see cref="Password"/> — null, якщо поле порожнє (запитається чи візьметься збережений).
/// <see cref="Connect"/> = false — лише зберегти.
/// </summary>
public sealed record ConnectRequest(ConnectionProfile? Profile, string? Password, bool SavePassword, bool Connect = true,
    ShareProfile? Share = null);

/// <summary>Форма одного підключення: створення й зміна.</summary>
public static class ConnectDialog
{
    /// <param name="source">Чим заповнити форму; null — порожня.</param>
    /// <param name="check">Чому профіль не можна зберегти; null — можна.</param>
    /// <param name="share">Чим заповнити форму SMB-шари.</param>
    /// <param name="checkShare">Те саме, що <paramref name="check"/>, для шари.</param>
    /// <param name="onlyShare">true — лише SMB, false — лише сервери, null — можна вибрати будь-що.</param>
    public static ConnectRequest? Show(Window owner, string title, ConnectionProfile? source, Func<ConnectionProfile, string?> check,
        ShareProfile? share, Func<ShareProfile, string?> checkShare, bool? onlyShare, string trustFile)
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
        const string Smb = "SMB (мережева шара, NAS)";
        const string Cloud = "Nextcloud";
        // Порядок — як у RemoteProtocol.
        string[] servers = ["SFTP (SSH)", "FTPS (FTP з TLS)", "FTP (без шифрування)", "WebDAV (HTTPS)", "WebDAV (HTTP, без шифрування)"];
        // SMB стоїть після серверів, тож номери серверних протоколів збігаються з RemoteProtocol.
        var protocol = new ComboBox
        {
            ItemsSource = onlyShare switch { true => new[] { Smb }, false => [.. servers, Cloud], _ => [.. servers, Smb, Cloud] },
            SelectedIndex = 0,
        };
        var path = new TextBox { ToolTip = @"Наприклад \\nas\media або \\192.0.2.10" };
        var host = new TextBox();
        var port = new TextBox { Text = "22" };
        var user = new TextBox();
        var auth = new ComboBox { ItemsSource = new[] { "SSH-агент (Bitwarden, ssh-agent)", "Пароль", "Файл ключа" }, SelectedIndex = 0 };
        var key = new TextBox();
        var password = new PasswordBox();
        var save = new CheckBox { Content = "Запам’ятати пароль", ToolTip = "Зберігається в диспетчері облікових даних Windows" };
        var directory = new TextBox { Text = "/" };
        using var nextcloud = new NextcloudForm(w, host, user, password, save, trustFile);
        var warning = new TextBlock { Text = "Без шифрування: пароль і файли передаються відкрито.", TextWrapping = TextWrapping.Wrap };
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
        var pathLabel = Row("Шлях", path);
        var hostLabel = Row("Сервер", host);
        var portLabel = Row("Порт", port);
        Row("Користувач", user);
        var authLabel = Row("Вхід", auth);
        var keyLabel = Row("Файл ключа", key);
        var passwordLabel = Row("Пароль", password);
        Row("", save);
        var directoryLabel = Row("Каталог", directory);
        var folderLabel = Row("Тека", nextcloud.Folder);
        Row("", nextcloud.BrowserLogin);
        Row("", warning);

        static void Show(bool visible, params FrameworkElement[] elements)
        {
            foreach (var element in elements) element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        bool filling = false;
        bool IsShare() => (string)protocol.SelectedItem == Smb;
        bool IsCloud() => (string)protocol.SelectedItem == Cloud;
        void UpdateState()
        {
            bool smb = IsShare(), cloud = IsCloud(), sftp = !smb && !cloud && protocol.SelectedIndex == 0;
            Show(smb, pathLabel, path);
            Show(!smb, hostLabel, host);
            Show(!smb && !cloud, portLabel, port, directoryLabel, directory);
            Show(cloud, folderLabel, nextcloud.Folder, nextcloud.BrowserLogin);
            host.ToolTip = cloud ? "Адреса, як у браузері: cloud.example.com чи example.com/nextcloud" : null;
            // Видно лише поля вибраного способу входу.
            var method = sftp ? (RemoteAuth)auth.SelectedIndex : RemoteAuth.Password;
            Show(sftp, authLabel, auth);
            Show(method == RemoteAuth.KeyFile, keyLabel, key);
            Show(method != RemoteAuth.Agent, passwordLabel, password);
            Show(method == RemoteAuth.Password, save);
            passwordLabel.Text = method == RemoteAuth.KeyFile ? "Парольна фраза" : "Пароль";
            bool open = cloud ? host.Text.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                : !smb && (RemoteProtocol)protocol.SelectedIndex is RemoteProtocol.Ftp or RemoteProtocol.WebDav;
            warning.Visibility = open ? Visibility.Visible : Visibility.Hidden;
        }
        protocol.SelectionChanged += (_, _) =>
        {
            if (!filling && !IsShare() && !IsCloud())
            {
                port.Text = VfsPath.DefaultPort((RemoteProtocol)protocol.SelectedIndex).ToString(CultureInfo.InvariantCulture);
                if (protocol.SelectedIndex != 0) auth.SelectedIndex = 1;
            }
            UpdateState();
        };
        auth.SelectionChanged += (_, _) => UpdateState();
        host.TextChanged += (_, _) => UpdateState();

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

        if (share != null)
        {
            filling = true;
            name.Text = share.Name;
            protocol.SelectedItem = Smb;
            path.Text = share.Path;
            user.Text = share.User;
            filling = false;
        }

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
            if (nextcloud.Load(source)) protocol.SelectedItem = Cloud;
            filling = false;
        }

        ConnectRequest? result = null;
        bool accepting = false;
        async Task AcceptAsync(bool connectNow)
        {
            if (accepting) return;
            accepting = true;
            try
            {
                var built = IsCloud() ? await nextcloud.BuildAsync(name.Text.Trim()) : null;
                if (!IsCloud() || built != null) Accept(connectNow, built);
            }
            finally
            {
                accepting = false;
            }
        }
        void Accept(bool connectNow, ConnectionProfile? cloud)
        {
            var smb = IsShare() ? new ShareProfile { Name = name.Text.Trim(), Path = path.Text.Trim(), User = user.Text.Trim() } : null;
            var profile = cloud ?? (smb == null ? Read() : null);
            if ((smb != null ? checkShare(smb) : check(profile!)) is { } error)
            {
                Prompts.Error(w, error);
                return;
            }
            bool remember = save.IsChecked == true && save.Visibility == Visibility.Visible;
            result = new ConnectRequest(profile, password.Visibility == Visibility.Visible && password.Password.Length > 0 ? password.Password : null,
                remember, connectNow, smb);
            w.Close();
        }
        var connect = new Button { Content = "Зберегти й підключитися", MinWidth = 180, IsDefault = true, Style = UiKit.Resource<Style>(StyleKeys.AccentButton) };
        connect.Click += async (_, _) => await AcceptAsync(true);
        var store = new Button { Content = "Зберегти", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        store.Click += async (_, _) => await AcceptAsync(false);
        var cancel = new Button { Content = "Скасувати", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var b in new[] { connect, store, cancel }) buttons.Children.Add(b);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(form);
        root.Children.Add(buttons);

        w.Content = root;
        UpdateState();
        w.Loaded += (_, _) => (source != null ? host : share != null ? path : name).Focus();
        w.ShowDialog();
        return result;
    }
}
